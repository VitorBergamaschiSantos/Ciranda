using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Ciranda.Core.Catalog;
using Ciranda.Core.Jobs;
using Ciranda.Core.Localization;
using Ciranda.Core.Tools;
using Ciranda.Engines.Documents;
using Ciranda.Engines.Images;
using Ciranda.Engines.Media;
using ImageMagick;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Ciranda.App.Tools.Editors;

/// <summary>Rows of times/ranges with "go to" and "remove" actions.</summary>
internal static class TimeRows
{
    public static void Fill(StackPanel panel, IEnumerable<(string Text, Action Go, Action Remove)> rows, string empty)
    {
        panel.Children.Clear();
        foreach (var (text, go, remove) in rows)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new Button
            {
                Content = text,
                Appearance = ControlAppearance.Transparent,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
                ToolTip = Localization.UiText.Get("Tool_GoTo"),
            };
            label.Click += (_, _) => go();
            var delete = new Button
            {
                Icon = new SymbolIcon { Symbol = SymbolRegular.Dismiss16 },
                Appearance = ControlAppearance.Transparent,
                ToolTip = Localization.UiText.Get("Tool_Remove"),
            };
            delete.Click += (_, _) => remove();
            Grid.SetColumn(delete, 1);
            row.Children.Add(label);
            row.Children.Add(delete);
            panel.Children.Add(row);
        }

        if (panel.Children.Count == 0)
        {
            panel.Children.Add(Ui.Hint(empty));
        }
    }
}

/// <summary>Shared plumbing for editors built around a <see cref="MediaTimeline"/>.</summary>
public abstract class TimelineEditor : EditorBase
{
    protected StackPanel Panel { get; } = new();

    protected MediaTimeline Timeline { get; private set; } = null!;

    public override UIElement? Preview => Timeline;

    public override UIElement Options => Panel;

    protected abstract bool Range { get; }

    protected virtual ImageStage? Stage => null;

    protected override async Task OnLoadAsync(CancellationToken ct)
    {
        Timeline = new MediaTimeline(Context, Range, tall: Stage is null, stage: Stage);
        await Timeline.LoadAsync(ct);
        if (Context.Category == Category.Video && !Timeline.IsVideo)
        {
            throw new CirandaException(L.Get("Error_NoVideo"), filePath: Context.FirstInput);
        }

        if (Context.Category == Category.Audio && Timeline.Info?.Audio is null)
        {
            throw new CirandaException(L.Get("Error_NoAudio"), filePath: Context.FirstInput);
        }

        Timeline.Changed += () =>
        {
            Refresh();
            Notify();
        };
        Timeline.PreviewKeyDown += (_, e) =>
        {
            if (OnKey(e.Key))
            {
                e.Handled = true;
            }
        };
        await OnTimelineReadyAsync(ct);
        Refresh();
    }

    protected virtual Task OnTimelineReadyAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>Extra keyboard shortcuts (the timeline has focus after a click).</summary>
    protected virtual bool OnKey(Key key) => false;

    protected virtual void Refresh()
    {
    }

    protected Button AddControl(string text, SymbolRegular icon, Action click)
    {
        var button = Ui.Action(text, icon, () =>
        {
            click();
            Timeline.Focus();
        });
        button.Margin = new Thickness(8, 0, 0, 0);
        Timeline.Controls.Children.Insert(Timeline.Controls.Children.Count - 1, button);
        return button;
    }

    protected static string Time(TimeSpan t) => Ui.Seconds(t);

    public override void Dispose()
    {
        base.Dispose();
        (Timeline as IDisposable)?.Dispose();
    }
}

// ======================================================================= Compress video
public sealed class CompressVideoEditor : EditorBase
{
    private readonly StackPanel _options = new();
    private CompressVideoOptions _o = new();
    private MediaInfo? _info;
    private long _size;
    private string? _error;

    public override UIElement? Preview => null;

    public override UIElement Options => _options;

    public override Type? MementoType => typeof(CompressVideoOptions);

    public override object? CreateMemento() => _o;

    public override void ApplyMemento(object memento) => _o = (CompressVideoOptions)memento;

    public override string? ValidationError => _error;

    protected override async Task OnLoadAsync(CancellationToken ct)
    {
        _info = await Context.Engines.Ffmpeg.ProbeAsync(Context.FirstInput, ct);
        if (_info.Video is null)
        {
            throw new CirandaException(L.Get("Error_NoVideo"), filePath: Context.FirstInput);
        }

        _size = new FileInfo(Context.FirstInput).Length;
        if (_o.Mode == CompressMode.Percent)
        {
            _o = _o with { Mode = CompressMode.Preset };
        }

        Build();
    }

    private void Build()
    {
        _options.Children.Clear();
        var (w, h) = _info!.DisplaySize ?? (0, 0);
        string about = Context.Inputs.Count == 1
            ? $"{w}×{h} · {Ui.Seconds(TimeSpan.FromSeconds(_info.Duration ?? 0))} · {Ui.Size(_size)}"
            : Localization.UiText.Format("Tool_Files", Context.Inputs.Count);
        _options.Children.Add(Ui.Hint(about));
        _options.Children.Add(Ui.Header(T("Tool_Mode")));
        _options.Children.Add(Ui.Chips<CompressMode>([(CompressMode.Preset, T("Tool_Preset")), (CompressMode.TargetSize, T("Tool_TargetSize"))],
            _o.Mode, m => Set(_o with { Mode = m }, rebuild: true)));
        if (_o.Mode == CompressMode.Preset)
        {
            _options.Children.Add(Ui.Chips<CompressPreset>([(CompressPreset.High, T("Tool_High")), (CompressPreset.Balanced, T("Tool_Balanced")), (CompressPreset.Small, T("Tool_Small"))],
                _o.Preset, p => Set(_o with { Preset = p })));
            _options.Children.Add(Ui.Hint(T("Tool_VideoPresetHint")));
        }
        else
        {
            const long mb = 1024 * 1024;
            _options.Children.Add(Ui.Chips<long>([(8 * mb, "8 MB"), (10 * mb, "10 MB"), (16 * mb, "16 MB"), (25 * mb, "25 MB"), (50 * mb, "50 MB")],
                _o.TargetBytes, b => Set(_o with { TargetBytes = b }, rebuild: true)));
            _options.Children.Add(Ui.Number(T("Tool_UpTo"), Math.Round(_o.TargetBytes / (double)mb, 1), 0.5, 100_000, v => Set(_o with { TargetBytes = (long)(v * mb) }), "MB"));
            _options.Children.Add(Ui.Hint(T("Tool_VideoTargetHint")));
        }

        _options.Children.Add(Ui.Header(T("Tool_Resolution")));
        _options.Children.Add(Ui.Chips<int?>([(null, T("Tool_Automatic")), (1080, "1080p"), (720, "720p"), (480, "480p")],
            _o.MaxHeight, v => Set(_o with { MaxHeight = v })));
        Estimate();
    }

    private void Set(CompressVideoOptions o, bool rebuild = false)
    {
        _o = o;
        if (rebuild)
        {
            Build();
        }
        else
        {
            Estimate();
        }
    }

    /// <summary>Same arithmetic as the runner: says up front when a size goal is impossible.</summary>
    private void Estimate()
    {
        _error = null;
        if (_o.Mode == CompressMode.TargetSize)
        {
            double seconds = Math.Max(0.5, _info!.Duration ?? 0);
            int audioKbps = _o.Preset == CompressPreset.Small ? 96 : 128;
            double totalKbps = _o.TargetBytes * 8 * 0.96 / seconds / 1000;
            double videoKbps = totalKbps - (_info.Audio is null ? 0 : audioKbps);
            if (videoKbps < 80)
            {
                long minimum = (long)((80 + audioKbps) * 1000 * seconds / 8 / 0.96);
                _error = L.Format("Error_Impossible", Ui.Size(minimum));
            }
            else
            {
                Status = string.Format(CultureInfo.CurrentCulture, T("Tool_VideoTargetStatus"), Ui.Size(_size), Ui.Size(_o.TargetBytes), (int)videoKbps);
            }
        }
        else
        {
            Status = string.Format(CultureInfo.CurrentCulture, T("Tool_VideoPresetStatus"), Ui.Size(_size));
        }

        Notify();
    }

    public override object? BuildOptions() => _o;
}

// ======================================================================= Compress audio
public sealed class CompressAudioEditor : EditorBase
{
    private readonly StackPanel _options = new();
    private CompressAudioOptions _o = new();
    private double _seconds;
    private long _size;

    public override UIElement? Preview => null;

    public override UIElement Options => _options;

    public override Type? MementoType => typeof(CompressAudioOptions);

    public override object? CreateMemento() => _o;

    public override void ApplyMemento(object memento) => _o = (CompressAudioOptions)memento;

    protected override async Task OnLoadAsync(CancellationToken ct)
    {
        foreach (var path in Context.Inputs)
        {
            var info = await Context.Engines.Ffmpeg.ProbeAsync(path, ct);
            _seconds += info.Duration ?? 0;
            _size += new FileInfo(path).Length;
        }

        _options.Children.Add(Ui.Header(T("Tool_Quality")));
        _options.Children.Add(Ui.Chips<int>([(64, "64 kbps"), (96, "96 kbps"), (128, "128 kbps"), (160, "160 kbps"), (192, "192 kbps"), (256, "256 kbps")],
            _o.BitrateKbps, v => { _o = _o with { BitrateKbps = v }; Estimate(); }));
        _options.Children.Add(Ui.Hint(T("Tool_AudioBitrateHint")));
        _options.Children.Add(Ui.Toggle(T("Tool_Mono"), _o.Mono, on => { _o = _o with { Mono = on }; Estimate(); }));
        _options.Children.Add(Ui.Hint(T("Tool_MonoHint")));
        Estimate();
    }

    private void Estimate()
    {
        long estimate = (long)(_seconds * _o.BitrateKbps * 1000 / 8 * 1.02);
        Status = string.Format(CultureInfo.CurrentCulture, T("Tool_EstimateSimple"), Ui.Size(_size), Ui.Size(estimate));
        Notify();
    }

    public override object? BuildOptions() => _o;
}

// ======================================================================= Trim
public sealed class TrimEditor : TimelineEditor
{
    public sealed record Memento(bool RemoveSilence);

    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private bool _removeSilence;

    protected override bool Range => true;

    public override Type? MementoType => typeof(Memento);

    public override object? CreateMemento() => new Memento(_removeSilence);

    public override void ApplyMemento(object memento) => _removeSilence = ((Memento)memento).RemoveSilence;

    protected override Task OnTimelineReadyAsync(CancellationToken ct)
    {
        AddControl(T("Tool_SetStart"), SymbolRegular.ArrowStepInLeft24, SetStart);
        AddControl(T("Tool_SetEnd"), SymbolRegular.ArrowStepInRight24, SetEnd);
        Panel.Children.Add(Ui.Header(T("Tool_Keep")));
        Panel.Children.Add(_summary);
        Panel.Children.Add(Ui.Hint(T("Tool_TrimHint")));
        if (Context.Category == Category.Audio)
        {
            Panel.Children.Add(Ui.Toggle(T("Tool_RemoveSilence"), _removeSilence, on => { _removeSilence = on; Notify(); }));
            Panel.Children.Add(Ui.Hint(T("Tool_RemoveSilenceHint")));
        }

        return Task.CompletedTask;
    }

    private void SetStart() => Timeline.SetRange(Timeline.Position < Timeline.End ? Timeline.Position : Timeline.Start, Timeline.End);

    private void SetEnd() => Timeline.SetRange(Timeline.Start, Timeline.Position > Timeline.Start ? Timeline.Position : Timeline.End);

    protected override bool OnKey(Key key)
    {
        switch (key)
        {
            case Key.I:
                SetStart();
                return true;
            case Key.O:
                SetEnd();
                return true;
            default:
                return false;
        }
    }

    protected override void Refresh() =>
        _summary.Text = string.Format(CultureInfo.CurrentCulture, T("Tool_RangeSummary"), Time(Timeline.Start), Time(Timeline.End), Time(Timeline.End - Timeline.Start));

    private bool Untouched => Timeline.Start <= TimeSpan.FromMilliseconds(1) && Timeline.End >= Timeline.Duration - TimeSpan.FromMilliseconds(1);

    public override string? ValidationError => Timeline is null ? null
        : (Timeline.End - Timeline.Start).TotalSeconds < 0.05 ? L.Get("Error_EmptyRange")
        : Untouched && !(_removeSilence && Context.Category == Category.Audio) ? T("Tool_TrimMoveHandles")
        : null;

    public override object? BuildOptions() => new TrimOptions(Timeline.Start, Timeline.End, _removeSilence && Context.Category == Category.Audio);
}

// ======================================================================= Speed
public sealed class SpeedEditor : EditorBase
{
    private readonly StackPanel _options = new();
    private double _factor = 2;
    private double _seconds;
    private bool _hasAudio;

    public override UIElement? Preview => null;

    public override UIElement Options => _options;

    public override Type? MementoType => typeof(SpeedOptions);

    public override object? CreateMemento() => new SpeedOptions(_factor);

    public override void ApplyMemento(object memento) => _factor = Math.Clamp(((SpeedOptions)memento).Factor, 0.25, 4);

    public override string? ValidationError => Math.Abs(_factor - 1) < 0.01 ? T("Tool_SpeedSame") : null;

    protected override async Task OnLoadAsync(CancellationToken ct)
    {
        var info = await Context.Engines.Ffmpeg.ProbeAsync(Context.FirstInput, ct);
        _seconds = info.Duration ?? 0;
        _hasAudio = info.Audio is not null;
        Build();
    }

    private void Build()
    {
        _options.Children.Clear();
        _options.Children.Add(Ui.Header(T("Tool_Speed")));
        _options.Children.Add(Ui.Chips<double>([(0.25, "0,25×"), (0.5, "0,5×"), (0.75, "0,75×"), (1.25, "1,25×"), (1.5, "1,5×"), (2, "2×"), (3, "3×"), (4, "4×")],
            _factor, f => { _factor = f; Build(); }));
        _options.Children.Add(Ui.Slider(T("Tool_Custom"), 0.25, 4, _factor, v => v.ToString("0.##", CultureInfo.CurrentCulture) + "×", v => { _factor = v; Estimate(); }, 0.05));
        if (_hasAudio)
        {
            _options.Children.Add(Ui.Hint(T("Tool_SpeedAudioHint")));
        }

        Estimate();
    }

    private void Estimate()
    {
        Status = string.Format(CultureInfo.CurrentCulture, T("Tool_SpeedStatus"), Ui.Seconds(TimeSpan.FromSeconds(_seconds / _factor)), Ui.Seconds(TimeSpan.FromSeconds(_seconds)));
        Notify();
    }

    public override object? BuildOptions() => new SpeedOptions(Math.Round(_factor, 2));
}

// ======================================================================= Frame
public sealed class FrameEditor : TimelineEditor
{
    private readonly StackPanel _list = new();

    protected override bool Range => false;

    protected override Task OnTimelineReadyAsync(CancellationToken ct)
    {
        AddControl(T("Tool_MarkFrame"), SymbolRegular.Bookmark24, () => Timeline.AddMarker(Timeline.Position));
        Panel.Children.Add(Ui.Header(T("Tool_Frames")));
        Panel.Children.Add(_list);
        Panel.Children.Add(Ui.Hint(T("Tool_FrameHint")));
        Timeline.PositionChanged += UpdateStatus;
        return Task.CompletedTask;
    }

    protected override bool OnKey(Key key)
    {
        if (key == Key.M)
        {
            Timeline.AddMarker(Timeline.Position);
            return true;
        }

        return false;
    }

    protected override void Refresh()
    {
        TimeRows.Fill(_list, Timeline.Markers.ToList().Select(m => (Time(m), (Action)(() => Timeline.Seek(m)), (Action)(() => Timeline.RemoveMarker(m)))), T("Tool_NoFramesYet"));
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        Status = Timeline.Markers.Count == 0
            ? string.Format(CultureInfo.CurrentCulture, T("Tool_FrameCurrent"), Time(Timeline.Position))
            : string.Format(CultureInfo.CurrentCulture, T("Tool_FramesCount"), Timeline.Markers.Count);
        Notify();
    }

    public override object? BuildOptions() => new FrameOptions(Timeline.Markers.Count > 0 ? Timeline.Markers.ToList() : [Timeline.Position]);
}

// ======================================================================= Split
public sealed class SplitEditor : TimelineEditor
{
    private readonly StackPanel _list = new();
    private int _parts = 2;

    protected override bool Range => false;

    public override string? ValidationError => Timeline is { Markers.Count: 0 } ? T("Tool_AddCuts") : null;

    protected override Task OnTimelineReadyAsync(CancellationToken ct)
    {
        AddControl(T("Tool_CutHere"), SymbolRegular.Cut24, () => Timeline.AddMarker(Timeline.Position));
        Panel.Children.Add(Ui.Header(T("Tool_Cuts")));
        Panel.Children.Add(_list);
        Panel.Children.Add(Ui.Hint(T("Tool_SplitHint")));
        Panel.Children.Add(Ui.Header(T("Tool_EqualParts")));
        Panel.Children.Add(Ui.Number(T("Tool_Parts"), _parts, 2, 100, v => _parts = (int)v));
        Panel.Children.Add(Ui.Action(T("Tool_SplitEqually"), SymbolRegular.SplitVertical24, () =>
        {
            Timeline.ClearMarks();
            for (int i = 1; i < _parts; i++)
            {
                Timeline.AddMarker(Timeline.Duration * i / _parts);
            }
        }));
        return Task.CompletedTask;
    }

    protected override bool OnKey(Key key)
    {
        if (key == Key.C)
        {
            Timeline.AddMarker(Timeline.Position);
            return true;
        }

        return false;
    }

    protected override void Refresh()
    {
        TimeRows.Fill(_list, Timeline.Markers.ToList().Select(m => (Time(m), (Action)(() => Timeline.Seek(m)), (Action)(() => Timeline.RemoveMarker(m)))), T("Tool_NoCutsYet"));
        Status = Timeline.Markers.Count == 0 ? null : string.Format(CultureInfo.CurrentCulture, T("Tool_PartsCount"), Timeline.Markers.Count + 1);
    }

    public override object? BuildOptions() => new SplitOptions(Timeline.Markers.ToList());
}

// ======================================================================= Beep
public sealed class BeepEditor : TimelineEditor
{
    private readonly StackPanel _list = new();

    protected override bool Range => true;

    private bool SelectionIsPartial => Timeline.Start > TimeSpan.Zero || Timeline.End < Timeline.Duration;

    public override string? ValidationError => Timeline is null ? null : Timeline.Ranges.Count == 0 && !SelectionIsPartial ? T("Tool_MarkRanges") : null;

    protected override Task OnTimelineReadyAsync(CancellationToken ct)
    {
        AddControl(T("Tool_BeepRange"), SymbolRegular.Speaker224, AddCurrent);
        Panel.Children.Add(Ui.Header(T("Tool_Ranges")));
        Panel.Children.Add(_list);
        Panel.Children.Add(Ui.Hint(T("Tool_BeepHint")));
        return Task.CompletedTask;
    }

    private void AddCurrent()
    {
        if (Timeline.End - Timeline.Start >= TimeSpan.FromMilliseconds(30))
        {
            Timeline.AddRange(new TimeRange(Timeline.Start, Timeline.End));
            Timeline.SetRange(TimeSpan.Zero, Timeline.Duration);
        }
    }

    protected override bool OnKey(Key key)
    {
        if (key == Key.B)
        {
            AddCurrent();
            return true;
        }

        return false;
    }

    protected override void Refresh()
    {
        TimeRows.Fill(_list, Timeline.Ranges.ToList().Select(r => ($"{Time(r.Start)} – {Time(r.End)}", (Action)(() => Timeline.Seek(r.Start)), (Action)(() => Timeline.RemoveRange(r)))), T("Tool_NoRangesYet"));
        Status = Timeline.Ranges.Count > 0 ? string.Format(CultureInfo.CurrentCulture, T("Tool_RangesCount"), Timeline.Ranges.Count) : null;
    }

    public override object? BuildOptions()
    {
        var ranges = Timeline.Ranges.ToList();
        if (ranges.Count == 0 && SelectionIsPartial)
        {
            ranges.Add(new TimeRange(Timeline.Start, Timeline.End));
        }

        return new BeepOptions(ranges);
    }
}

// ======================================================================= Redact (video)
public sealed class RedactVideoEditor : TimelineEditor
{
    private readonly ImageStage _stage = new();
    private readonly WorkDir _work = new();
    private RegionsOverlay? _regions;
    private RedactStyle _style = RedactStyle.Blur;
    private string _color = "#000000";

    protected override bool Range => true;

    protected override ImageStage? Stage => _stage;

    public override Type? MementoType => typeof(RedactImageEditor.Memento);

    public override object? CreateMemento() => new RedactImageEditor.Memento(_style, _color);

    public override void ApplyMemento(object memento)
    {
        var m = (RedactImageEditor.Memento)memento;
        (_style, _color) = (m.Style, m.Color);
    }

    public override string? ValidationError => _regions is null || !_regions.Regions.Any(r => r.Selected) ? T("Tool_MarkAreas") : null;

    protected override Task OnTimelineReadyAsync(CancellationToken ct)
    {
        _regions = new RegionsOverlay(_stage, Context.Accent, T("Region_Manual"))
        {
            // New areas cover the range chosen on the timeline (the whole video by default).
            OnAdded = r =>
            {
                if (Timeline.Start > TimeSpan.Zero || Timeline.End < Timeline.Duration)
                {
                    (r.Start, r.End) = (Timeline.Start, Timeline.End);
                }
            },
        };
        _regions.Changed += () =>
        {
            Status = string.Format(CultureInfo.CurrentCulture, T("Tool_AreasSelected"), _regions.Regions.Count(r => r.Selected));
            Notify();
        };
        Build();
        return Task.CompletedTask;
    }

    private void Build()
    {
        Panel.Children.Clear();
        Panel.Children.Add(Ui.Hint(T("Tool_RedactVideoHint")));
        Panel.Children.Add(Ui.Header(T("Tool_Detect")));
        Panel.Children.Add(new WrapPanel
        {
            Children =
            {
                Ui.Action(T("Tool_DetectFaces"), SymbolRegular.PersonSquare24, () => _ = DetectAsync(true)),
                Ui.Action(T("Tool_DetectText"), SymbolRegular.TextT24, () => _ = DetectAsync(false)),
                Ui.Action(T("Tool_Clear"), SymbolRegular.Delete24, () => _regions!.Clear()),
            },
        });
        Panel.Children.Add(Ui.Hint(T("Tool_DetectFrameHint")));
        Panel.Children.Add(Ui.Header(T("Tool_Cover")));
        Panel.Children.Add(Ui.Chips<RedactStyle>([(RedactStyle.Blur, T("Redact_Pixelate")), (RedactStyle.Solid, T("Redact_Solid"))], _style, s => { _style = s; Build(); }));
        if (_style == RedactStyle.Solid)
        {
            Panel.Children.Add(Ui.Swatches(_color, c => _color = c));
        }
    }

    /// <summary>Runs detection on the full-resolution frame at the playhead.</summary>
    private async Task DetectAsync(bool faces)
    {
        Status = T("Tool_Detecting");
        Notify();
        string png = _work.File($"detect-{Guid.NewGuid():N}.png");
        try
        {
            await Context.Engines.MediaTools.ExtractFrameAsync(Context.FirstInput, Timeline.Position, png, Token);
            using var frame = new MagickImage(png);
            var boxes = faces ? await Detection.FacesAsync(frame, Token) : await Detection.TextAsync(frame, Token);
            foreach (var box in boxes)
            {
                _regions!.Add(box, T(faces ? "Region_Face" : "Region_Text"));
            }

            Status = boxes.Count == 0 ? T("Tool_NothingFound") : string.Format(CultureInfo.CurrentCulture, T("Tool_AreasSelected"), _regions!.Regions.Count(r => r.Selected));
        }
        catch (Exception ex) when (ex is CirandaException or MagickException)
        {
            Status = ex.Message;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Notify();
    }

    public override object? BuildOptions() => new RedactOptions(
        _regions!.Regions.Where(r => r.Selected).Select(r => new RedactRegion(r.Box, r.Start, r.End)).ToList(), _style, _color);

    public override void Dispose()
    {
        base.Dispose();
        _work.Dispose();
    }
}

// ======================================================================= Normalize
public sealed class NormalizeEditor : EditorBase
{
    private readonly StackPanel _options = new();
    private NormalizeOptions _o = new();
    private double? _measured;
    private bool _measuring = true;

    public override UIElement? Preview => null;

    public override UIElement Options => _options;

    public override Type? MementoType => typeof(NormalizeOptions);

    public override object? CreateMemento() => _o;

    public override void ApplyMemento(object memento) => _o = (NormalizeOptions)memento;

    protected override Task OnLoadAsync(CancellationToken ct)
    {
        Build();
        _ = MeasureAsync(ct);
        return Task.CompletedTask;
    }

    private void Build()
    {
        _options.Children.Clear();
        _options.Children.Add(Ui.Header(T("Tool_Target")));
        _options.Children.Add(Ui.Chips<double>([(-14, T("Lufs_Streaming")), (-16, T("Lufs_Podcast")), (-23, T("Lufs_Broadcast"))],
            _o.TargetLufs, v => { _o = new NormalizeOptions(v); Build(); }));
        _options.Children.Add(Ui.Slider(T("Tool_Custom"), -30, -9, _o.TargetLufs, v => $"{v:0} LUFS", v => { _o = new NormalizeOptions(v); UpdateStatus(); }));
        _options.Children.Add(Ui.Hint(T("Tool_NormalizeHint")));
        UpdateStatus();
    }

    private async Task MeasureAsync(CancellationToken ct)
    {
        try
        {
            _measured = await Context.Engines.MediaTools.MeasureLoudnessAsync(Context.FirstInput, ct);
        }
        catch (CirandaException ex)
        {
            Serilog.Log.Debug(ex, "Loudness measurement failed");
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _measuring = false;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        Status = _measuring ? T("Tool_Measuring")
            : _measured is { } lufs ? string.Format(CultureInfo.CurrentCulture, T("Tool_LoudnessStatus"), lufs, _o.TargetLufs, _o.TargetLufs - lufs)
            : null;
        Notify();
    }

    public override object? BuildOptions() => _o;
}

// ======================================================================= Visualize
public sealed class VisualizeEditor : EditorBase
{
    private readonly ImageStage _stage = new();
    private readonly StackPanel _options = new();
    private readonly WorkDir _work = new();
    private VisualizeOptions _o = new();
    private double _seconds;

    public override UIElement? Preview => _stage;

    public override UIElement Options => _options;

    public override Type? MementoType => typeof(VisualizeOptions);

    public override object? CreateMemento() => _o;

    public override void ApplyMemento(object memento)
    {
        _o = (VisualizeOptions)memento;
        if (_o.BackgroundImagePath is { } p && !File.Exists(p))
        {
            _o = _o with { BackgroundImagePath = null };
        }
    }

    protected override async Task OnLoadAsync(CancellationToken ct)
    {
        var info = await Context.Engines.Ffmpeg.ProbeAsync(Context.FirstInput, ct);
        if (info.Audio is null)
        {
            throw new CirandaException(L.Get("Error_NoAudio"), filePath: Context.FirstInput);
        }

        _seconds = info.Duration ?? 0;
        Status = string.Format(CultureInfo.CurrentCulture, T("Tool_VisualizeStatus"), Ui.Seconds(TimeSpan.FromSeconds(_seconds)));
        Build();
        await RenderAsync();
    }

    private void Build()
    {
        _options.Children.Clear();
        _options.Children.Add(Ui.Header(T("Tool_Format")));
        _options.Children.Add(Ui.Chips<VisualizeLayout>([(VisualizeLayout.Landscape, T("Layout_Landscape")), (VisualizeLayout.Portrait, T("Layout_Portrait")), (VisualizeLayout.Square, T("Layout_Square"))],
            _o.Layout, l => Set(_o with { Layout = l })));
        _options.Children.Add(Ui.Header(T("Tool_WaveColor")));
        _options.Children.Add(Ui.Swatches(_o.WaveColor, c => Set(_o with { WaveColor = c })));
        _options.Children.Add(Ui.Header(T("Tool_Backdrop")));
        _options.Children.Add(Ui.Hint(_o.BackgroundImagePath is { } p ? Path.GetFileName(p) : T("Tool_BlackBackdrop")));
        _options.Children.Add(new WrapPanel
        {
            Children =
            {
                Ui.Action(T("Tool_ChooseImage"), SymbolRegular.Image24, () =>
                {
                    var dialog = new Microsoft.Win32.OpenFileDialog { Filter = T("Tool_ImageFilter") };
                    if (dialog.ShowDialog() == true)
                    {
                        Set(_o with { BackgroundImagePath = dialog.FileName }, rebuild: true);
                    }
                }),
                Ui.Action(T("Tool_Clear"), SymbolRegular.Delete24, () => Set(_o with { BackgroundImagePath = null }, rebuild: true)),
            },
        });
    }

    private void Set(VisualizeOptions o, bool rebuild = false)
    {
        _o = o;
        if (rebuild)
        {
            Build();
        }

        Debounce("render", 200, RenderAsync);
    }

    private async Task RenderAsync()
    {
        string png = _work.File($"preview-{Guid.NewGuid():N}.png");
        await Context.Engines.MediaTools.RenderVisualizePreviewAsync(Context.FirstInput, _o, TimeSpan.FromSeconds(_seconds * 0.3), png, Token);
        using var frame = new MagickImage(png);
        _stage.SetImage(Bitmap(frame), frame.Width, frame.Height);
        Notify();
    }

    public override object? BuildOptions() => _o;

    public override void Dispose()
    {
        base.Dispose();
        _work.Dispose();
    }
}

// ======================================================================= Join videos
public sealed class JoinVideosEditor : EditorBase
{
    private readonly StackPanel _options = new();
    private readonly ReorderableList _list = new() { Height = 300 };
    private readonly WorkDir _work = new();
    private readonly Dictionary<string, MediaInfo> _info = [];

    public override UIElement? Preview => null;

    public override UIElement Options => _options;

    protected override async Task OnLoadAsync(CancellationToken ct)
    {
        _options.Children.Add(Ui.Header(T("Tool_Order")));
        _options.Children.Add(_list);
        _options.Children.Add(_list.Buttons());
        _options.Children.Add(Ui.Hint(T("Tool_JoinHint")));
        foreach (var path in Context.Inputs.OrderBy(p => Path.GetFileName(p), StringComparer.CurrentCultureIgnoreCase))
        {
            var info = await Context.Engines.Ffmpeg.ProbeAsync(path, ct);
            _info[path] = info;
            System.Windows.Media.Imaging.BitmapSource? thumb = null;
            if (info.Video is not null)
            {
                string png = _work.File($"thumb-{_info.Count}.png");
                await Context.Engines.MediaTools.ExtractFrameAsync(path, TimeSpan.FromSeconds(Math.Min(1, (info.Duration ?? 0) / 2)), png, ct, maxWidth: 160);
                using var frame = new MagickImage(png);
                thumb = Bitmap(frame);
            }

            var (w, h) = info.DisplaySize ?? (0, 0);
            _list.Items.Add(new ReorderableList.Item(path, Path.GetFileName(path), $"{Ui.Seconds(TimeSpan.FromSeconds(info.Duration ?? 0))} · {w}×{h}", thumb));
        }

        var total = TimeSpan.FromSeconds(_info.Values.Sum(i => i.Duration ?? 0));
        Status = string.Format(CultureInfo.CurrentCulture, T("Tool_JoinStatus"), _info.Count, Ui.Seconds(total));
        if (_info.Values.Select(i => i.DisplaySize).Distinct().Count() > 1)
        {
            _options.Children.Add(Ui.Hint(T("Tool_JoinSizesDiffer")));
        }
    }

    public override object? BuildOptions() => new OrderOptions(_list.Items.Select(i => i.Path).ToList());

    public override void Dispose()
    {
        base.Dispose();
        _work.Dispose();
    }
}
