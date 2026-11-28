using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Ciranda.Interop.Native;
using static Ciranda.Interop.Native.NativeMethods;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace Ciranda.Interop.Drop;

/// <summary>A file that exists only inside the drag data (Outlook attachment, browser image).</summary>
/// <param name="Index">lindex for FileContents.</param>
/// <param name="Name">File name from FileGroupDescriptorW.</param>
/// <param name="IsDirectory">FILE_ATTRIBUTE_DIRECTORY was set.</param>
/// <param name="Size">Size if the source declared it.</param>
public sealed record VirtualFile(int Index, string Name, bool IsDirectory, long? Size);

/// <summary>What a drag carries: real paths (CF_HDROP) or virtual files.</summary>
public sealed class DropPayload
{
    private DropPayload(IReadOnlyList<string> paths, IReadOnlyList<VirtualFile> virtualFiles)
    {
        Paths = paths;
        VirtualFiles = virtualFiles;
    }

    public static DropPayload Empty { get; } = new([], []);

    public IReadOnlyList<string> Paths { get; }

    public IReadOnlyList<VirtualFile> VirtualFiles { get; }

    public bool HasFiles => Paths.Count > 0 || VirtualFiles.Count > 0;

    public bool IsVirtual => Paths.Count == 0 && VirtualFiles.Count > 0;

    /// <summary>Names used to classify the selection before anything is materialised.</summary>
    public IReadOnlyList<(string Name, bool IsDirectory)> Entries =>
        Paths.Count > 0
            ? Paths.Select(p => (p, Directory.Exists(p))).ToList()
            : VirtualFiles.Select(v => (v.Name, v.IsDirectory)).ToList();

    private static readonly short CfHdrop = 15;
    private static readonly short CfFileGroupDescriptorW = (short)RegisterClipboardFormat("FileGroupDescriptorW");
    private static readonly short CfFileContents = (short)RegisterClipboardFormat("FileContents");

    /// <summary>Reads file paths or virtual-file descriptors. Never throws for foreign data.</summary>
    public static DropPayload Read(ComDataObject data)
    {
        try
        {
            var paths = ReadHdrop(data);
            if (paths.Count > 0)
            {
                return new DropPayload(paths, []);
            }

            var virtualFiles = ReadFileGroupDescriptor(data);
            return virtualFiles.Count > 0 ? new DropPayload([], virtualFiles) : Empty;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            return Empty;
        }
    }

    /// <summary>
    /// Copies the virtual files' contents into <paramref name="folder"/>. Must be called during Drop, while the
    /// data object is still valid. Returns the materialised paths in the same order.
    /// </summary>
    public IReadOnlyList<string> Materialize(ComDataObject data, string folder)
    {
        Directory.CreateDirectory(folder);
        var result = new List<string>();
        foreach (var vf in VirtualFiles.Where(v => !v.IsDirectory))
        {
            string safeName = string.Join("_", Path.GetFileName(vf.Name).Split(Path.GetInvalidFileNameChars()));
            string target = Path.Combine(folder, string.IsNullOrWhiteSpace(safeName) ? $"arquivo-{vf.Index}" : safeName);
            var format = new FORMATETC
            {
                cfFormat = CfFileContents,
                dwAspect = DVASPECT.DVASPECT_CONTENT,
                lindex = vf.Index,
                tymed = TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL,
            };
            data.GetData(ref format, out var medium);
            try
            {
                using var output = File.Create(target);
                if (medium.tymed == TYMED.TYMED_ISTREAM)
                {
                    var stream = (IStream)Marshal.GetObjectForIUnknown(medium.unionmember);
                    CopyStream(stream, output);
                }
                else if (medium.tymed == TYMED.TYMED_HGLOBAL)
                {
                    CopyHGlobal(medium.unionmember, output, vf.Size);
                }
                else
                {
                    throw new COMException("Unsupported storage medium for FileContents.");
                }
            }
            finally
            {
                ReleaseStgMedium(ref medium);
            }

            result.Add(target);
        }

        return result;
    }

    private static List<string> ReadHdrop(ComDataObject data)
    {
        var format = new FORMATETC { cfFormat = CfHdrop, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        if (data.QueryGetData(ref format) != 0)
        {
            return [];
        }

        data.GetData(ref format, out var medium);
        try
        {
            IntPtr hdrop = medium.unionmember;
            uint count = DragQueryFile(hdrop, 0xFFFFFFFF, null, 0);
            var paths = new List<string>((int)count);
            for (uint i = 0; i < count; i++)
            {
                uint len = DragQueryFile(hdrop, i, null, 0);
                var buffer = new char[len + 1];
                DragQueryFile(hdrop, i, buffer, len + 1);
                paths.Add(new string(buffer, 0, (int)len));
            }

            return paths;
        }
        finally
        {
            ReleaseStgMedium(ref medium);
        }
    }

    private static unsafe List<VirtualFile> ReadFileGroupDescriptor(ComDataObject data)
    {
        var format = new FORMATETC { cfFormat = CfFileGroupDescriptorW, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        if (data.QueryGetData(ref format) != 0)
        {
            return [];
        }

        data.GetData(ref format, out var medium);
        try
        {
            IntPtr ptr = GlobalLock(medium.unionmember);
            try
            {
                const int descriptorSize = 592;
                const uint fdAttributes = 0x4;
                const uint fdFileSize = 0x40;
                byte* p = (byte*)ptr;
                uint count = *(uint*)p;
                var files = new List<VirtualFile>((int)count);
                for (int i = 0; i < count; i++)
                {
                    byte* d = p + 4 + (i * descriptorSize);
                    uint flags = *(uint*)d;
                    uint attributes = *(uint*)(d + 36);
                    uint sizeHigh = *(uint*)(d + 64);
                    uint sizeLow = *(uint*)(d + 68);
                    string name = new((char*)(d + 72));
                    bool isDir = (flags & fdAttributes) != 0 && (attributes & 0x10) != 0;
                    long? size = (flags & fdFileSize) != 0 ? ((long)sizeHigh << 32) | sizeLow : null;
                    files.Add(new VirtualFile(i, name, isDir, size));
                }

                return files;
            }
            finally
            {
                GlobalUnlock(medium.unionmember);
            }
        }
        finally
        {
            ReleaseStgMedium(ref medium);
        }
    }

    private static void CopyStream(IStream stream, Stream output)
    {
        var buffer = new byte[81920];
        IntPtr readPtr = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            while (true)
            {
                stream.Read(buffer, buffer.Length, readPtr);
                int read = Marshal.ReadInt32(readPtr);
                if (read <= 0)
                {
                    break;
                }

                output.Write(buffer, 0, read);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(readPtr);
        }
    }

    private static unsafe void CopyHGlobal(IntPtr hglobal, Stream output, long? declaredSize)
    {
        IntPtr ptr = GlobalLock(hglobal);
        try
        {
            long size = (long)GlobalSize(hglobal);
            if (declaredSize is { } d && d >= 0 && d < size)
            {
                size = d; // GlobalSize may round up
            }

            using var source = new UnmanagedMemoryStream((byte*)ptr, size);
            source.CopyTo(output);
        }
        finally
        {
            GlobalUnlock(hglobal);
        }
    }
}
