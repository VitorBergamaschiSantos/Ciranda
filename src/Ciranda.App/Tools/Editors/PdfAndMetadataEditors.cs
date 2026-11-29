using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ciranda.Core.Catalog;
using Ciranda.Core.Tools;
using Ciranda.Engines.Documents;
using Ciranda.Engines.Images;
using Ciranda.Engines.Tools;
using ImageMagick;
using Wpf.Ui.Controls;
using Image = System.Windows.Controls.Image;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Ciranda.App.Tools.Editors;

// ======================================================================= Metadata (image, video, audio, PDF)
public sealed class MetadataEditor : EditorBase
{
    private readonly StackPanel _options = new();
    private readonly Dictionary<string, string> _original = [];
    private readonly Dictionary<string, string> _current = [];
    private readonly List<(string Key, string Label)> _fields = [];
    private bool _strip;
    private bool _hasLocation;
    private string? _cover;

    public override UIElement? Preview => null;

    public override UIElement Options => _options;

    private bool Multi => Context.Inputs.Count > 1;

    /// <summary>Values read from the file (tests check the pre-filled fields).</summary>
    internal IReadOnlyDictionary<string, string> OriginalValues => _original;

    private bool CanSetCover => Context.Category == Category.Audio && Context.FormatId is "mp3" or "m4a" or "flac";

    private IEnumerable<string> Changed => _fields.Select(f => f.Key).Where(k => _current.GetValueOrDefault(k, string.Empty) != _original.GetValueOrDefault(k, string.Empty));

    public override string? ValidationError => Multi || _strip || _cover is not null || Changed.Any() ? null : T("Tool_NothingChanged");

    protected override async Task OnLoadAsync(CancellationToken ct)
    {
        if (Multi)
        {
            _strip = true;
            _options.Children.Add(Ui.Header(T("Tool_RemoveAllMetadata")));
            _options.Children.Add(Ui.Hint(string.Format(CultureInfo.CurrentCulture, T("Tool_MetadataMultiHint"), Context.Inputs.Count)));
            _options.Children.Add(Ui.Hint(T(PrivacyHintKey)));
            Status = Localization.UiText.Format("Tool_Files", Context.Inputs.Count);
            return;
        }

        switch (Context.Category)
        {
            case Category.Image:
                await Task.Run(ReadImage, ct);
                break;
            case Category.Pdf:
                await Task.Run(ReadPdf, ct);
                break;
            default:
                ReadMedia(await Context.Engines.Ffmpeg.ProbeAsync(Context.FirstInput, ct));
                break;
        }

        foreach (var (key, value) in _original)
        {
            _current[key] = value;
        }

        Build();
    }

    private string PrivacyHintKey => Context.Category switch
    {
        Category.Image => "Tool_MetadataImagePrivacy",
        Category.Pdf => "Tool_MetadataPdfPrivacy",
        _ => "Tool_MetadataMediaPrivacy",
    };

    private void ReadImage()
    {
        using var image = ImageIO.Load(Context.FirstInput, Context.FormatId);
        var exif = image.GetExifProfile();
        void Field(string key, string label, ExifTag<string> tag)
        {
            _fields.Add((key, label));
            _original[key] = exif?.GetValue(tag)?.Value?.Trim('\0', ' ') ?? string.Empty;
        }

        Field(MetadataKeys.Title, T("Meta_Description"), ExifTag.ImageDescription);
        Field(MetadataKeys.Author, T("Meta_Author"), ExifTag.Artist);
        Field(MetadataKeys.CameraMake, T("Meta_CameraMake"), ExifTag.Make);
        Field(MetadataKeys.CameraModel, T("Meta_CameraModel"), ExifTag.Model);
        _fields.Add((MetadataKeys.DateTaken, T("Meta_DateTaken")));
        _original[MetadataKeys.DateTaken] = exif?.GetValue(ExifTag.DateTimeOriginal)?.Value is { } raw
            && DateTime.TryParseExact(raw.Trim('\0', ' '), "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var taken)
            ? taken.ToString("g", CultureInfo.CurrentCulture)
            : string.Empty;
        double? lat = exif is null ? null : Gps(exif, ExifTag.GPSLatitude, ExifTag.GPSLatitudeRef);
        double? lon = exif is null ? null : Gps(exif, ExifTag.GPSLongitude, ExifTag.GPSLongitudeRef);
        _hasLocation = lat is not null && lon is not null;
        _fields.Add((MetadataKeys.Latitude, T("Meta_Latitude")));
        _fields.Add((MetadataKeys.Longitude, T("Meta_Longitude")));
        _original[MetadataKeys.Latitude] = lat?.ToString("0.######", CultureInfo.InvariantCulture) ?? string.Empty;
        _original[MetadataKeys.Longitude] = lon?.ToString("0.######", CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static double? Gps(IExifProfile exif, ExifTag<Rational[]> tag, ExifTag<string> refTag)
    {
        var parts = exif.GetValue(tag)?.Value;
        if (parts is not { Length: 3 } || parts.Any(p => p.Denominator == 0))
        {
            return null;
        }

        double degrees = parts[0].ToDouble() + (parts[1].ToDouble() / 60) + (parts[2].ToDouble() / 3600);
        return exif.GetValue(refTag)?.Value?.Trim('\0') is "S" or "W" ? -degrees : degrees;
    }

    private void ReadPdf()
    {
        using var document = PdfOpen.ForImport(Context.FirstInput);
        var info = document.Info;
        void Field(string key, string label, string? value)
        {
            _fields.Add((key, label));
            _original[key] = value ?? string.Empty;
        }

        Field(MetadataKeys.Title, T("Meta_Title"), info.Title);
        Field(MetadataKeys.Author, T("Meta_Author"), info.Author);
        Field(MetadataKeys.Subject, T("Meta_Subject"), info.Subject);
        Field(MetadataKeys.Keywords, T("Meta_Keywords"), info.Keywords);
        Field(MetadataKeys.Creator, T("Meta_Creator"), info.Creator);
    }

    private void ReadMedia(Engines.Media.MediaInfo info)
    {
        void Field(string key, string label, string tag)
        {
            _fields.Add((key, label));
            _original[key] = info.Tags.GetValueOrDefault(tag, string.Empty);
        }

        Field(MetadataKeys.Title, T("Meta_Title"), "title");
        Field(MetadataKeys.Artist, T("Meta_Artist"), "artist");
        if (Context.Category == Category.Audio)
        {
            Field(MetadataKeys.Album, T("Meta_Album"), "album");
            Field(MetadataKeys.Genre, T("Meta_Genre"), "genre");
        }

        Field(MetadataKeys.Year, T("Meta_Year"), "date");
        Field(MetadataKeys.Comment, T("Meta_Comment"), "comment");
    }

    private void Build()
    {
        _options.Children.Clear();
        _options.Children.Add(Ui.Toggle(T("Tool_RemoveAllMetadata"), _strip, on => { _strip = on; Build(); Notify(); }));
        _options.Children.Add(Ui.Hint(T(PrivacyHintKey)));
        if (_strip)
        {
            return;
        }

        if (_hasLocation)
        {
            _options.Children.Add(Ui.Hint(T("Tool_HasLocation")));
        }

        foreach (var (key, label) in _fields)
        {
            string k = key;
            _options.Children.Add(Ui.Labeled(label, Ui.Text(string.Empty, _current.GetValueOrDefault(k, string.Empty), v => { _current[k] = v.Trim(); Notify(); })));
        }

        if (Context.Category == Category.Image)
        {
            _options.Children.Add(Ui.Action(T("Tool_RemoveLocation"), SymbolRegular.LocationDismiss24, () =>
            {
                _current[MetadataKeys.Latitude] = string.Empty;
                _current[MetadataKeys.Longitude] = string.Empty;
                _hasLocation = false;
                Build();
                Notify();
            }));
        }

        if (CanSetCover)
        {
            _options.Children.Add(Ui.Header(T("Meta_Cover")));
            _options.Children.Add(Ui.Hint(_cover is null ? T("Tool_CoverUnchanged") : Path.GetFileName(_cover)));
            _options.Children.Add(Ui.Action(T("Tool_ChooseImage"), SymbolRegular.Image24, () =>
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Filter = T("Tool_CoverFilter") };
                if (dialog.ShowDialog() == true)
                {
                    _cover = dialog.FileName;
                    Build();
                    Notify();
                }
            }));
        }
    }

    public override object? BuildOptions()
    {
        if (Multi || _strip)
        {
            return MetadataOptions.Strip;
        }

        var fields = new Dictionary<string, string?>();
        foreach (var key in Changed)
        {
            fields[key] = _current.GetValueOrDefault(key, string.Empty);
        }

        // Latitude and longitude only make sense together.
        if (fields.ContainsKey(MetadataKeys.Latitude) || fields.ContainsKey(MetadataKeys.Longitude))
        {
            fields[MetadataKeys.Latitude] = _current.GetValueOrDefault(MetadataKeys.Latitude, string.Empty);
            fields[MetadataKeys.Longitude] = _current.GetValueOrDefault(MetadataKeys.Longitude, string.Empty);
        }

        return new MetadataOptions(false, fields, _cover);
    }
}

// ======================================================================= Compress PDF
public sealed class CompressPdfEditor : EditorBase
{
    private readonly StackPanel _options = new();
    private CompressPdfOptions _o = new();

    public override UIElement? Preview => null;

    public override UIElement Options => _options;

    public override Type? MementoType => typeof(CompressPdfOptions);

    public override object? CreateMemento() => _o;

    public override void ApplyMemento(object memento) => _o = (CompressPdfOptions)memento;

    protected override Task OnLoadAsync(CancellationToken ct)
    {
        long size = Context.Inputs.Sum(p => new FileInfo(p).Length);
        Status = string.Format(CultureInfo.CurrentCulture, T("Tool_OriginalSize"), Ui.Size(size));
        Build();
        return Task.CompletedTask;
    }

    private void Build()
    {
        _options.Children.Clear();
        _options.Children.Add(Ui.Header(T("Tool_Quality")));
        _options.Children.Add(Ui.Chips<CompressPreset>([(CompressPreset.High, T("Tool_High")), (CompressPreset.Balanced, T("Tool_Balanced")), (CompressPreset.Small, T("Tool_Small"))],
            _o.Preset, p => { _o = new CompressPdfOptions(p); Build(); }));
        _options.Children.Add(Ui.Hint(T(_o.Preset switch
        {
            CompressPreset.High => "Tool_PdfHighHint",
            CompressPreset.Balanced => "Tool_PdfBalancedHint",
            _ => "Tool_PdfSmallHint",
        })));
        _options.Children.Add(Ui.Hint(T("Tool_PdfCompressHint")));
    }

    public override object? BuildOptions() => _o;
}

// ======================================================================= Organize PDF
public sealed class OrganizePdfEditor : EditorBase
{
    private const int ThumbDpi = 20;

    private sealed class Page(int source)
    {
        public int Source { get; } = source;

        public int Rotation { get; set; }

        public bool Selected { get; set; }
    }

    private readonly WrapPanel _grid = new() { Margin = new Thickness(8) };
    private readonly ScrollViewer _scroll;
    private readonly StackPanel _options = new();
    private readonly List<Page> _pages = [];
    private readonly Dictionary<int, BitmapSource> _thumbs = [];
    private int _count;
    private int _anchor = -1;
    private Point _dragStart;

    public OrganizePdfEditor()
    {
        _scroll = new ScrollViewer { Content = _grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = true };
        _scroll.PreviewKeyDown += OnKey;
    }

    public override UIElement? Preview => _scroll;

    public override UIElement Options => _options;

    private bool Unchanged => _pages.Count == _count && _pages.Select((p, i) => p.Source == i && p.Rotation % 360 == 0).All(x => x);

    public override string? ValidationError => _pages.Count == 0 ? T("Tool_NoPagesLeft") : Unchanged ? T("Tool_NothingChanged") : null;

    protected override async Task OnLoadAsync(CancellationToken ct)
    {
        string path = Context.FirstInput;
        await Task.Run(() => PdfOpen.ForImport(path).Dispose(), ct); // password / damage check with the engine that writes the output
        _count = await Task.Run(() => PdfRender.PageCount(path), ct);
        for (int i = 0; i < _count; i++)
        {
            _pages.Add(new Page(i));
        }

        BuildOptions_();
        Render();
        _ = RenderThumbnailsAsync(path, ct);
    }

    private void BuildOptions_()
    {
        _options.Children.Add(Ui.Header(T("Tool_SelectedPages")));
        _options.Children.Add(new WrapPanel
        {
            Children =
            {
                Ui.Action(T("Tool_RotateLeft"), SymbolRegular.ArrowRotateCounterclockwise24, () => Rotate(-90)),
                Ui.Action(T("Tool_RotateRight"), SymbolRegular.ArrowRotateClockwise24, () => Rotate(90)),
                Ui.Action(T("Tool_Duplicate"), SymbolRegular.Copy24, Duplicate),
                Ui.Action(T("Tool_Delete"), SymbolRegular.Delete24, Delete),
            },
        });
        _options.Children.Add(Ui.Header(T("Tool_AllPages")));
        _options.Children.Add(new WrapPanel
        {
            Children =
            {
                Ui.Action(T("Tool_SelectAll"), SymbolRegular.SelectAllOn24, () => { _pages.ForEach(p => p.Selected = true); Render(); }),
                Ui.Action(T("Tool_Reverse"), SymbolRegular.ArrowSort24, () => { _pages.Reverse(); Render(); }),
                Ui.Action(T("Tool_Reset"), SymbolRegular.ArrowReset24, () =>
                {
                    _pages.Clear();
                    for (int i = 0; i < _count; i++)
                    {
                        _pages.Add(new Page(i));
                    }

                    Render();
                }),
            },
        });
        _options.Children.Add(Ui.Hint(T("Tool_OrganizeHint")));
    }

    private async Task RenderThumbnailsAsync(string path, CancellationToken ct)
    {
        for (int i = 0; i < _count && !ct.IsCancellationRequested; i++)
        {
            int index = i;
            try
            {
                byte[] png = await Task.Run(() => PdfRender.RenderPng(path, index, ThumbDpi), ct);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = new MemoryStream(png);
                bitmap.EndInit();
                bitmap.Freeze();
                _thumbs[index] = bitmap;
                foreach (var tile in _grid.Children.OfType<Border>().Where(b => b.Tag is Page p && p.Source == index))
                {
                    ((Image)((Grid)tile.Child).Children[0]).Source = bitmap;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is Core.Jobs.CirandaException or IOException or InvalidOperationException)
            {
                Serilog.Log.Debug(ex, "Thumbnail {Page} failed", index);
            }
        }
    }

    private void Render()
    {
        _grid.Children.Clear();
        var accent = new SolidColorBrush(Context.Accent);
        for (int i = 0; i < _pages.Count; i++)
        {
            var page = _pages[i];
            var image = new Image
            {
                Source = _thumbs.GetValueOrDefault(page.Source),
                Stretch = Stretch.Uniform,
                LayoutTransform = new RotateTransform(page.Rotation),
                Margin = new Thickness(6, 6, 6, 22),
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var label = new TextBlock
            {
                Text = (page.Source + 1).ToString(CultureInfo.CurrentCulture),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 3),
                FontSize = 12,
            };
            var content = new Grid();
            content.Children.Add(image);
            content.Children.Add(label);
            var tile = new Border
            {
                Width = 118,
                Height = 150,
                Margin = new Thickness(5),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(page.Selected ? 3 : 1),
                BorderBrush = page.Selected ? accent : Brushes.Gray,
                Background = new SolidColorBrush(Color.FromArgb(0x18, 0x80, 0x80, 0x80)),
                Child = content,
                Tag = page,
                AllowDrop = true,
                ToolTip = string.Format(CultureInfo.CurrentCulture, T("Tool_PageOf"), page.Source + 1, _count),
            };
            int position = i;
            tile.MouseLeftButtonDown += (_, e) =>
            {
                _dragStart = e.GetPosition(_grid);
                Select(position);
                _scroll.Focus();
                e.Handled = true;
            };
            tile.MouseMove += (_, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed)
                {
                    return;
                }

                var delta = e.GetPosition(_grid) - _dragStart;
                if (Math.Abs(delta.X) > SystemParameters.MinimumHorizontalDragDistance || Math.Abs(delta.Y) > SystemParameters.MinimumVerticalDragDistance)
                {
                    DragDrop.DoDragDrop(tile, new DataObject(typeof(Page), page), DragDropEffects.Move);
                }
            };
            tile.Drop += (_, e) => DropOn(position, e, tile);
            _grid.Children.Add(tile);
        }

        int selected = _pages.Count(p => p.Selected);
        Status = string.Format(CultureInfo.CurrentCulture, T("Tool_PagesStatus"), _pages.Count, selected);
        Notify();
    }

    private void Select(int index)
    {
        var mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Shift) && _anchor >= 0)
        {
            int from = Math.Min(_anchor, index), to = Math.Max(_anchor, index);
            for (int i = 0; i < _pages.Count; i++)
            {
                _pages[i].Selected = i >= from && i <= to;
            }
        }
        else if (mods.HasFlag(ModifierKeys.Control))
        {
            _pages[index].Selected = !_pages[index].Selected;
            _anchor = index;
        }
        else
        {
            for (int i = 0; i < _pages.Count; i++)
            {
                _pages[i].Selected = i == index;
            }

            _anchor = index;
        }

        Render();
    }

    /// <summary>Moves the dragged page (and the rest of the selection) before or after the target tile.</summary>
    private void DropOn(int target, DragEventArgs e, FrameworkElement tile)
    {
        if (e.Data.GetData(typeof(Page)) is not Page dragged)
        {
            return;
        }

        var moving = dragged.Selected ? _pages.Where(p => p.Selected).ToList() : [dragged];
        var targetPage = _pages[target];
        if (moving.Contains(targetPage))
        {
            return;
        }

        bool after = e.GetPosition(tile).X > tile.ActualWidth / 2;
        _pages.RemoveAll(moving.Contains);
        int insert = _pages.IndexOf(targetPage) + (after ? 1 : 0);
        _pages.InsertRange(insert, moving);
        Render();
    }

    private void Rotate(int degrees)
    {
        foreach (var page in _pages.Where(p => p.Selected))
        {
            page.Rotation = (((page.Rotation + degrees) % 360) + 360) % 360;
        }

        Render();
    }

    private void Duplicate()
    {
        for (int i = _pages.Count - 1; i >= 0; i--)
        {
            if (_pages[i].Selected)
            {
                _pages.Insert(i + 1, new Page(_pages[i].Source) { Rotation = _pages[i].Rotation });
            }
        }

        Render();
    }

    private void Delete()
    {
        _pages.RemoveAll(p => p.Selected);
        _anchor = -1;
        Render();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Delete:
                Delete();
                break;
            case Key.A when Keyboard.Modifiers == ModifierKeys.Control:
                _pages.ForEach(p => p.Selected = true);
                Render();
                break;
            case Key.R:
                Rotate(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -90 : 90);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    public override object? BuildOptions() => new OrganizePdfOptions(_pages.Select(p => new OrganizedPage(p.Source, p.Rotation)).ToList());
}

// ======================================================================= Merge PDFs
public sealed class MergePdfsEditor : EditorBase
{
    private readonly StackPanel _options = new();
    private readonly ReorderableList _list = new() { Height = 320 };

    public override UIElement? Preview => null;

    public override UIElement Options => _options;

    protected override async Task OnLoadAsync(CancellationToken ct)
    {
        _options.Children.Add(Ui.Header(T("Tool_Order")));
        _options.Children.Add(_list);
        _options.Children.Add(_list.Buttons());
        _options.Children.Add(Ui.Hint(T("Tool_MergeHint")));
        int pages = 0;
        foreach (var path in Context.Inputs.OrderBy(p => Path.GetFileName(p), StringComparer.CurrentCultureIgnoreCase))
        {
            var (count, thumb) = await Task.Run(() =>
            {
                int n = PdfRender.PageCount(path);
                using var first = new MagickImage(PdfRender.RenderPng(path, 0, 14));
                return (n, Bitmap(first));
            }, ct);
            pages += count;
            _list.Items.Add(new ReorderableList.Item(path, Path.GetFileName(path), string.Format(CultureInfo.CurrentCulture, T("Tool_PageCount"), count), thumb));
        }

        Status = string.Format(CultureInfo.CurrentCulture, T("Tool_MergeStatus"), Context.Inputs.Count, pages);
    }

    public override object? BuildOptions() => new OrderOptions(_list.Items.Select(i => i.Path).ToList());
}
