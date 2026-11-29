using System.Runtime.ExceptionServices;
using System.Text.Json;
using Colors = System.Windows.Media.Colors;
using MediaTimeline = Ciranda.App.Tools.MediaTimeline;
using System.Windows.Threading;
using Ciranda.App.Tools;
using Ciranda.App.Tools.Editors;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Core.Settings;
using Ciranda.Core.Tools;
using Ciranda.Engines;
using Ciranda.Engines.Conversion;
using Ciranda.Fixtures;
using Microsoft.Extensions.Logging.Abstractions;
using static Ciranda.Core.Catalog.FormatCatalog;

namespace Ciranda.App.Tests;

/// <summary>
/// Loads every tool window editor on real sample files (on an STA thread with a dispatcher, like the app), checks
/// what it would let the user save, and runs the runner with the options it builds.
/// </summary>
public sealed class ToolEditorTests
{
    private static readonly CirandaSettings Settings = new();
    private static readonly Lazy<EngineSet> EnginesLazy = new(() => new EngineSet(SampleFiles.Locator, () => Settings));

    private static EngineSet Engines => EnginesLazy.Value;

    public enum Expect
    {
        /// <summary>Valid as opened: save and run the job.</summary>
        Run,

        /// <summary>Needs user input before saving: ValidationError must be set.</summary>
        NeedsInput,
    }

    public sealed record Case(Category Category, string ToolId, string[] Samples, Func<IToolEditor> Create, Expect Expect, Action<IToolEditor>? Interact = null);

    private static MediaTimeline Timeline(IToolEditor editor) => (MediaTimeline)editor.Preview!;

    private static readonly Dictionary<string, Case> Cases = new()
    {
        ["image-compress"] = new(Category.Image, ToolIds.Compress, ["jpg"], () => new CompressImageEditor(), Expect.Run),
        ["image-compress-multi"] = new(Category.Image, ToolIds.Compress, ["jpg", "png"], () => new CompressImageEditor(), Expect.Run),
        ["image-metadata-single"] = new(Category.Image, ToolIds.Metadata, ["photo-gps.jpg"], () => new MetadataEditor(), Expect.NeedsInput),
        ["image-metadata-multi"] = new(Category.Image, ToolIds.Metadata, ["jpg", "png"], () => new MetadataEditor(), Expect.Run),
        ["image-edit"] = new(Category.Image, ToolIds.Edit, ["jpg"], () => new EditImageEditor(), Expect.Run),
        ["image-annotate"] = new(Category.Image, ToolIds.Annotate, ["png"], () => new AnnotateEditor(), Expect.NeedsInput),
        ["image-background"] = new(Category.Image, ToolIds.Background, ["png"], () => new BackgroundEditor(), Expect.Run),
        ["image-crop"] = new(Category.Image, ToolIds.Crop, ["jpg"], () => new CropEditor(), Expect.Run),
        ["image-crop-multi"] = new(Category.Image, ToolIds.Crop, ["jpg", "png"], () => new CropEditor(), Expect.Run),
        ["image-redact"] = new(Category.Image, ToolIds.Redact, ["jpg"], () => new RedactImageEditor(), Expect.NeedsInput),
        ["image-collage"] = new(Category.Image, ToolIds.Collage, ["jpg", "png", "webp"], () => new CollageEditor(), Expect.Run),
        ["video-compress"] = new(Category.Video, ToolIds.Compress, ["mp4"], () => new CompressVideoEditor(), Expect.Run),
        ["video-metadata"] = new(Category.Video, ToolIds.Metadata, ["mp4"], () => new MetadataEditor(), Expect.NeedsInput),
        ["video-trim"] = new(Category.Video, ToolIds.Trim, ["mp4"], () => new TrimEditor(), Expect.Run,
            e => Timeline(e).SetRange(TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1.5))),
        ["video-trim-untouched"] = new(Category.Video, ToolIds.Trim, ["mp4"], () => new TrimEditor(), Expect.NeedsInput),
        ["video-crop"] = new(Category.Video, ToolIds.Crop, ["mp4"], () => new CropEditor(), Expect.Run),
        ["video-speed"] = new(Category.Video, ToolIds.Speed, ["mp4"], () => new SpeedEditor(), Expect.Run),
        ["video-frame"] = new(Category.Video, ToolIds.Frame, ["mp4"], () => new FrameEditor(), Expect.Run),
        ["video-split"] = new(Category.Video, ToolIds.Split, ["mp4"], () => new SplitEditor(), Expect.Run,
            e => Timeline(e).AddMarker(TimeSpan.FromSeconds(1))),
        ["video-split-empty"] = new(Category.Video, ToolIds.Split, ["mp4"], () => new SplitEditor(), Expect.NeedsInput),
        ["video-redact"] = new(Category.Video, ToolIds.Redact, ["mp4"], () => new RedactVideoEditor(), Expect.NeedsInput),
        ["video-join"] = new(Category.Video, ToolIds.JoinVideos, ["mp4", "long.mp4"], () => new JoinVideosEditor(), Expect.Run),
        ["audio-compress"] = new(Category.Audio, ToolIds.Compress, ["wav"], () => new CompressAudioEditor(), Expect.Run),
        ["audio-metadata"] = new(Category.Audio, ToolIds.Metadata, ["mono.wav"], () => new MetadataEditor(), Expect.NeedsInput),
        ["audio-normalize"] = new(Category.Audio, ToolIds.Normalize, ["wav"], () => new NormalizeEditor(), Expect.Run),
        ["audio-visualize"] = new(Category.Audio, ToolIds.Visualize, ["mp3"], () => new VisualizeEditor(), Expect.Run),
        ["audio-trim"] = new(Category.Audio, ToolIds.Trim, ["wav"], () => new TrimEditor(), Expect.Run,
            e => Timeline(e).SetRange(TimeSpan.FromSeconds(0.25), TimeSpan.FromSeconds(1.25))),
        ["audio-beep"] = new(Category.Audio, ToolIds.Beep, ["wav"], () => new BeepEditor(), Expect.Run,
            e => Timeline(e).SetRange(TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1))),
        ["pdf-compress"] = new(Category.Pdf, ToolIds.Compress, ["pdf"], () => new CompressPdfEditor(), Expect.Run),
        ["pdf-metadata"] = new(Category.Pdf, ToolIds.Metadata, ["pdf"], () => new MetadataEditor(), Expect.NeedsInput),
        ["pdf-organize"] = new(Category.Pdf, ToolIds.Organize, ["pdf"], () => new OrganizePdfEditor(), Expect.NeedsInput),
        ["pdf-merge"] = new(Category.Pdf, ToolIds.MergePdfs, ["pdf", "scanned.pdf"], () => new MergePdfsEditor(), Expect.Run),
    };

    public static TheoryData<string> CaseNames => new(Cases.Keys);

    [Fact]
    public void Every_window_tool_in_the_catalog_has_an_editor()
    {
        var registry = ToolEditors.CreateRegistry();
        var missing = FormatCatalog.Categories
            .SelectMany(c => c.Tools.Concat(c.MultiTools).Where(t => t.Mode == ToolMode.Window).Select(t => (c.Category, t.Id)))
            .Where(t => !registry.Has(t.Category, t.Id))
            .ToList();
        missing.Should().BeEmpty();
    }

    [Fact]
    public void Every_registered_editor_is_exercised_here()
    {
        var covered = Cases.Values.Select(c => (c.Category, c.ToolId)).ToHashSet();
        ToolEditors.CreateRegistry().Registered.Where(r => !covered.Contains(r)).Should().BeEmpty();
    }

    [SkippableTheory]
    [MemberData(nameof(CaseNames))]
    public void Editor_loads_and_its_options_run(string name)
    {
        var c = Cases[name];
        var inputs = c.Samples.Select(s => s.Contains('.') ? SampleFiles.Variant(s) : SampleFiles.For(s)).ToList();
        Skip.If(inputs.Any(i => i is null), "sample not available on this machine");
        Skip.If(c.Category is Category.Video or Category.Audio && !SampleFiles.Locator.IsAvailable(Core.Catalog.EngineId.Ffmpeg), "FFmpeg not installed");

        RunOnSta(async () =>
        {
            using var editor = c.Create();
            var context = new ToolContext
            {
                Inputs = inputs!,
                Category = c.Category,
                ToolId = c.ToolId,
                Engines = Engines,
                Settings = Settings,
                Accent = Colors.DodgerBlue,
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            await editor.LoadAsync(context, timeout.Token);
            editor.Options.Should().NotBeNull();
            c.Interact?.Invoke(editor);
            await Settle();

            if (c.Expect == Expect.NeedsInput)
            {
                editor.ValidationError.Should().NotBeNullOrWhiteSpace("{0} should ask for input before saving", name);
                return;
            }

            editor.ValidationError.Should().BeNull();
            var options = editor.BuildOptions();
            if (editor.MementoType is { } type)
            {
                var memento = editor.CreateMemento();
                memento.Should().NotBeNull().And.BeAssignableTo(type);
                var json = System.Text.Json.JsonSerializer.SerializeToElement(memento, type, SettingsStore.JsonOptions);
                c.Create().ApplyMemento(json.Deserialize(type, SettingsStore.JsonOptions)!);
            }

            using var output = new TempOutput();
            var job = await RunJobAsync(new JobRequest(inputs!, new ToolOperation(c.ToolId, options), output.Path));
            job.State.Should().Be(JobState.Succeeded, $"{job.Error?.UserMessage} {job.Error?.Details}");
            job.Result!.Outputs.Should().NotBeEmpty();
            job.Result.Outputs.Should().OnlyContain(o => File.Exists(o) || Directory.Exists(o));
        });
    }

    [SkippableFact]
    public void Metadata_editor_prefills_existing_tags()
    {
        var wav = SampleFiles.Variant("mono.wav");
        Skip.If(wav is null, "sample not available");
        RunOnSta(async () =>
        {
            using var editor = new MetadataEditor();
            await editor.LoadAsync(new ToolContext
            {
                Inputs = [wav!],
                Category = Category.Audio,
                ToolId = ToolIds.Metadata,
                Engines = Engines,
                Settings = Settings,
                Accent = Colors.DodgerBlue,
            }, CancellationToken.None);
            editor.OriginalValues[MetadataKeys.Title].Should().Be("Ciranda");
            editor.OriginalValues[MetadataKeys.Artist].Should().Be("Fixtures");
        });
    }

    [SkippableFact]
    public void Metadata_editor_reads_photo_location()
    {
        var jpg = SampleFiles.Variant("photo-gps.jpg");
        Skip.If(jpg is null, "sample not available");
        RunOnSta(async () =>
        {
            using var editor = new MetadataEditor();
            await editor.LoadAsync(new ToolContext
            {
                Inputs = [jpg!],
                Category = Category.Image,
                ToolId = ToolIds.Metadata,
                Engines = Engines,
                Settings = Settings,
                Accent = Colors.DodgerBlue,
            }, CancellationToken.None);
            editor.OriginalValues[MetadataKeys.Latitude].Should().NotBeEmpty();
            editor.OriginalValues[MetadataKeys.Longitude].Should().NotBeEmpty();
        });
    }

    /// <summary>Lets debounced previews run (they use DispatcherTimers).</summary>
    private static async Task Settle()
    {
        for (int i = 0; i < 10; i++)
        {
            await Task.Delay(100);
        }
    }

    private static async Task<Job> RunJobAsync(JobRequest request)
    {
        var executor = new ConversionExecutor(Engines.Converters, Engines.Tools, SampleFiles.Locator, () => Settings, NullLogger<ConversionExecutor>.Instance);
        await using var queue = new JobQueue(executor, 1, NullLogger<JobQueue>.Instance);
        var job = queue.Enqueue(request, Path.GetFileName(request.Inputs[0]));
        var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(5);
        while (!job.IsFinished && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        job.IsFinished.Should().BeTrue();
        return job;
    }

    /// <summary>Runs <paramref name="body"/> on an STA thread with a WPF dispatcher, rethrowing its failure.</summary>
    private static void RunOnSta(Func<Task> body)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await body();
                }
                catch (Exception ex)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                }
                finally
                {
                    frame.Continue = false;
                }
            });
            Dispatcher.PushFrame(frame);
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private sealed class TempOutput : IDisposable
    {
        public string Path { get; } = Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ciranda-app-tests", Guid.NewGuid().ToString("N")[..8])).FullName;

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
