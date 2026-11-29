using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Ciranda.Core.Tools;
using Ciranda.Engines.Documents;
using Ciranda.Engines.Media;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using Image = System.Windows.Controls.Image;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Ciranda.App.Tools;

/// <summary>
/// Timeline for video/audio tools: a filmstrip (video) or waveform (audio) rendered by FFmpeg, a draggable
/// playhead, optional start/end handles, cut markers and highlighted ranges, frame stepping with exact frames
/// extracted by FFmpeg, and playback through MediaElement.
/// </summary>
public sealed class MediaTimeline : Grid, IDisposable
{
    private readonly ToolContext _context;
    private readonly bool _range;
    private readonly ImageStage? _stage;
    private readonly WorkDir _work = new();
    private readonly Image _frame = new() { Stretch = Stretch.Uniform };
    private readonly MediaElement _player = new() { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, ScrubbingEnabled = true, Visibility = Visibility.Collapsed };
    private readonly Image _strip = new() { Stretch = Stretch.Fill };
    private readonly Canvas _overlay = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private readonly Rectangle _playhead = new() { Width = 2, Fill = Brushes.White, IsHitTestVisible = false };
    private readonly Rectangle _shadeLeft = new() { Fill = new SolidColorBrush(Color.FromArgb(0xA0, 0, 0, 0)), IsHitTestVisible = false };
    private readonly Rectangle _shadeRight = new() { Fill = new SolidColorBrush(Color.FromArgb(0xA0, 0, 0, 0)), IsHitTestVisible = false };
    private readonly Rectangle _startHandle;
    private readonly Rectangle _endHandle;
    private readonly TextBlock _time = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), FontFamily = new FontFamily("Cascadia Mono, Consolas") };
    private readonly Button _play;
    private readonly DispatcherTimer _playTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly DispatcherTimer _frameDebounce = new() { Interval = TimeSpan.FromMilliseconds(110) };
    private CancellationTokenSource? _frameCts;
    private int _dragging; // 0 none, 1 playhead, 2 start, 3 end
    private bool _playing;

    /// <param name="stage">When given, exact frames are shown in this stage (so overlays can be drawn on them).</param>
    public MediaTimeline(ToolContext context, bool range, bool tall = true, ImageStage? stage = null)
    {
        _context = context;
        _range = range;
        _stage = stage;
        var accent = new SolidColorBrush(context.Accent);
        _startHandle = Handle(accent);
        _endHandle = Handle(accent);
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(tall ? 72 : 56) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Margin = new Thickness(12);

        var preview = new Grid();
        preview.Children.Add(stage ?? (UIElement)_frame);
        preview.Children.Add(_player);
        Children.Add(preview);

        var stripHost = new Grid { Margin = new Thickness(0, 10, 0, 6), ClipToBounds = true };
        stripHost.Children.Add(_strip);
        stripHost.Children.Add(_overlay);
        Grid.SetRow(stripHost, 1);
        Children.Add(stripHost);
        _overlay.Children.Add(_shadeLeft);
        _overlay.Children.Add(_shadeRight);
        _overlay.Children.Add(_playhead);
        if (range)
        {
            _overlay.Children.Add(_startHandle);
            _overlay.Children.Add(_endHandle);
        }

        _play = new Button { Icon = new SymbolIcon { Symbol = SymbolRegular.Play24 }, ToolTip = Localization.UiText.Get("Tool_Play") };
        _play.Click += (_, _) => TogglePlay();
        var back = new Button { Icon = new SymbolIcon { Symbol = SymbolRegular.Previous24 }, ToolTip = Localization.UiText.Get("Tool_FrameBack"), Margin = new Thickness(6, 0, 0, 0) };
        back.Click += (_, _) => Step(-1);
        var forward = new Button { Icon = new SymbolIcon { Symbol = SymbolRegular.Next24 }, ToolTip = Localization.UiText.Get("Tool_FrameForward"), Margin = new Thickness(6, 0, 0, 0) };
        forward.Click += (_, _) => Step(1);
        Controls.Children.Add(_play);
        Controls.Children.Add(back);
        Controls.Children.Add(forward);
        Controls.Children.Add(_time);
        Grid.SetRow(Controls, 2);
        Children.Add(Controls);

        _overlay.MouseLeftButtonDown += OnDown;
        _overlay.MouseMove += OnMove;
        _overlay.MouseLeftButtonUp += (_, _) =>
        {
            _dragging = 0;
            _overlay.ReleaseMouseCapture();
        };
        _overlay.SizeChanged += (_, _) => Layout();
        _playTimer.Tick += (_, _) => OnPlayTick();
        _frameDebounce.Tick += async (_, _) =>
        {
            _frameDebounce.Stop();
            await ShowFrameAsync();
        };
        _player.MediaFailed += (_, _) =>
        {
            _play.IsEnabled = false;
            _play.ToolTip = Localization.UiText.Get("Tool_PlaybackUnavailable");
        };
        Focusable = true;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Left)
            {
                Step(-1);
                e.Handled = true;
            }
            else if (e.Key == Key.Right)
            {
                Step(1);
                e.Handled = true;
            }
            else if (e.Key == Key.Space)
            {
                TogglePlay();
                e.Handled = true;
            }
        };
    }

    /// <summary>Row for extra buttons (Set start, Add cut…).</summary>
    public StackPanel Controls { get; } = new() { Orientation = Orientation.Horizontal };

    public MediaInfo? Info { get; private set; }

    public TimeSpan Duration { get; private set; }

    public TimeSpan Position { get; private set; }

    public TimeSpan Start { get; private set; }

    public TimeSpan End { get; private set; }

    public List<TimeSpan> Markers { get; } = [];

    public List<TimeRange> Ranges { get; } = [];

    public bool IsVideo => Info?.Video is not null;

    public double FrameRate => Info?.Video?.FrameRate is > 0 and var f ? f : 30;

    public event Action? Changed;

    public event Action? PositionChanged;

    /// <summary>Raised after the exact frame at the playhead is on screen.</summary>
    public event Action? FrameShown;

    public async Task LoadAsync(CancellationToken ct)
    {
        Info = await _context.Engines.Ffmpeg.ProbeAsync(_context.FirstInput, ct);
        Duration = TimeSpan.FromSeconds(Info.Duration ?? 0);
        End = Duration;
        string strip = _work.File("strip.png");
        string color = $"0x{_context.Accent.R:X2}{_context.Accent.G:X2}{_context.Accent.B:X2}";
        if (IsVideo)
        {
            const int tiles = 14;
            double fps = tiles / Math.Max(0.5, Duration.TotalSeconds);
            await _context.Engines.Ffmpeg.RunAsync(["-i", _context.FirstInput, "-vf", $"fps={fps.ToString("0.#####", CultureInfo.InvariantCulture)},scale=-2:72,tile={tiles}x1", "-frames:v", "1", "-update", "1", strip],
                null, _ => { }, _context.FirstInput, ct);
        }
        else
        {
            await _context.Engines.Ffmpeg.RunAsync(["-i", _context.FirstInput, "-filter_complex", $"showwavespic=s=1400x140:colors={color}:split_channels=0", "-frames:v", "1", "-update", "1", strip],
                null, _ => { }, _context.FirstInput, ct);
            _frame.Visibility = Visibility.Collapsed;
            RowDefinitions[0].Height = GridLength.Auto;
        }

        _strip.Source = LoadBitmap(strip);
        _player.Source = new Uri(_context.FirstInput);
        if (IsVideo)
        {
            await ShowFrameAsync();
        }

        Layout();
        UpdateTime();
    }

    public void SetRange(TimeSpan start, TimeSpan end)
    {
        Start = Clamp(start);
        End = Clamp(end);
        Layout();
        Changed?.Invoke();
    }

    public void Seek(TimeSpan position)
    {
        Position = Clamp(position);
        Layout();
        UpdateTime();
        PositionChanged?.Invoke();
        if (!_playing && IsVideo)
        {
            _frameDebounce.Stop();
            _frameDebounce.Start();
        }
    }

    public void AddMarker(TimeSpan at)
    {
        if (!Markers.Any(m => Math.Abs((m - at).TotalMilliseconds) < 50))
        {
            Markers.Add(at);
            Markers.Sort();
            Layout();
            Changed?.Invoke();
        }
    }

    public void AddRange(TimeRange range)
    {
        Ranges.Add(range);
        Layout();
        Changed?.Invoke();
    }

    public void RemoveMarker(TimeSpan at)
    {
        if (Markers.Remove(at))
        {
            Layout();
            Changed?.Invoke();
        }
    }

    public void RemoveRange(TimeRange range)
    {
        if (Ranges.Remove(range))
        {
            Layout();
            Changed?.Invoke();
        }
    }

    public void ClearMarks()
    {
        Markers.Clear();
        Ranges.Clear();
        Layout();
        Changed?.Invoke();
    }

    private TimeSpan Clamp(TimeSpan t) => TimeSpan.FromSeconds(Math.Clamp(t.TotalSeconds, 0, Duration.TotalSeconds));

    private static Rectangle Handle(Brush brush) => new() { Width = 8, Fill = brush, RadiusX = 3, RadiusY = 3, Cursor = Cursors.SizeWE };

    private double X(TimeSpan t) => Duration.TotalSeconds <= 0 ? 0 : t.TotalSeconds / Duration.TotalSeconds * _overlay.ActualWidth;

    private TimeSpan At(double x) => TimeSpan.FromSeconds(Math.Clamp(x / Math.Max(1, _overlay.ActualWidth), 0, 1) * Duration.TotalSeconds);

    private void Layout()
    {
        double h = _overlay.ActualHeight;
        _playhead.Height = h;
        Canvas.SetLeft(_playhead, X(Position) - 1);
        if (_range)
        {
            _shadeLeft.Width = Math.Max(0, X(Start));
            _shadeLeft.Height = h;
            Canvas.SetLeft(_shadeRight, X(End));
            _shadeRight.Width = Math.Max(0, _overlay.ActualWidth - X(End));
            _shadeRight.Height = h;
            _startHandle.Height = _endHandle.Height = h;
            Canvas.SetLeft(_startHandle, X(Start) - 4);
            Canvas.SetLeft(_endHandle, X(End) - 4);
        }
        else
        {
            _shadeLeft.Width = _shadeRight.Width = 0;
        }

        foreach (var old in _overlay.Children.OfType<Rectangle>().Where(r => r.Tag is "mark").ToList())
        {
            _overlay.Children.Remove(old);
        }

        var accent = new SolidColorBrush(_context.Accent);
        foreach (var marker in Markers)
        {
            var line = new Rectangle { Width = 3, Height = h, Fill = Brushes.Yellow, Tag = "mark", IsHitTestVisible = false };
            Canvas.SetLeft(line, X(marker) - 1.5);
            _overlay.Children.Add(line);
        }

        foreach (var range in Ranges)
        {
            var band = new Rectangle
            {
                Width = Math.Max(2, X(range.End) - X(range.Start)),
                Height = h,
                Fill = new SolidColorBrush(Color.FromArgb(0x70, _context.Accent.R, _context.Accent.G, _context.Accent.B)),
                Stroke = accent,
                Tag = "mark",
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(band, X(range.Start));
            _overlay.Children.Add(band);
        }
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        double x = e.GetPosition(_overlay).X;
        _dragging = _range && Math.Abs(x - X(Start)) < 8 ? 2 : _range && Math.Abs(x - X(End)) < 8 ? 3 : 1;
        _overlay.CaptureMouse();
        OnMove(sender, e);
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_dragging == 0)
        {
            return;
        }

        var t = At(e.GetPosition(_overlay).X);
        switch (_dragging)
        {
            case 2:
                Start = t < End ? t : End;
                Seek(Start);
                Changed?.Invoke();
                break;
            case 3:
                End = t > Start ? t : Start;
                Seek(End);
                Changed?.Invoke();
                break;
            default:
                if (_playing)
                {
                    _player.Position = t;
                }

                Seek(t);
                break;
        }
    }

    /// <summary>Moves by whole frames (video) or 10 ms (audio).</summary>
    public void Step(int frames)
    {
        double step = IsVideo ? 1.0 / FrameRate : 0.01;
        Seek(Position + TimeSpan.FromSeconds(frames * step));
    }

    private void TogglePlay()
    {
        if (_playing)
        {
            _player.Pause();
            _playing = false;
            _playTimer.Stop();
            _play.Icon = new SymbolIcon { Symbol = SymbolRegular.Play24 };
            _player.Visibility = Visibility.Collapsed;
            if (IsVideo)
            {
                _ = ShowFrameAsync();
            }

            return;
        }

        if (_range && (Position < Start || Position >= End))
        {
            Seek(Start);
        }

        _player.Position = Position;
        _player.Visibility = IsVideo ? Visibility.Visible : Visibility.Collapsed;
        _player.Play();
        _playing = true;
        _playTimer.Start();
        _play.Icon = new SymbolIcon { Symbol = SymbolRegular.Pause24 };
    }

    private void OnPlayTick()
    {
        var now = _player.Position;
        if ((_range && now >= End) || now >= Duration)
        {
            TogglePlay();
            Seek(_range ? End : Duration);
            return;
        }

        Position = now;
        Layout();
        UpdateTime();
        PositionChanged?.Invoke();
    }

    /// <summary>Exact frame at the playhead (FFmpeg), so frame stepping shows what will be exported.</summary>
    private async Task ShowFrameAsync()
    {
        _frameCts?.Cancel();
        _frameCts = new CancellationTokenSource();
        var ct = _frameCts.Token;
        string png = _work.File($"frame-{Guid.NewGuid():N}.png");
        try
        {
            await _context.Engines.MediaTools.ExtractFrameAsync(_context.FirstInput, Position, png, ct, maxWidth: 960);
            if (!ct.IsCancellationRequested && File.Exists(png))
            {
                var bitmap = LoadBitmap(png);
                if (_stage is not null)
                {
                    var (w, h) = Info?.DisplaySize ?? (bitmap.PixelWidth, bitmap.PixelHeight);
                    _stage.SetImage(bitmap, w, h);
                }
                else
                {
                    _frame.Source = bitmap;
                }

                FrameShown?.Invoke();
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or Core.Jobs.CirandaException)
        {
        }
        finally
        {
            try
            {
                File.Delete(png);
            }
            catch (IOException)
            {
            }
        }
    }

    private void UpdateTime() => _time.Text = $"{Ui.Seconds(Position)} / {Ui.Seconds(Duration)}";

    private static BitmapImage LoadBitmap(string path)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.UriSource = new Uri(path);
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    public void Dispose()
    {
        _playTimer.Stop();
        _frameCts?.Cancel();
        _player.Close();
        _work.Dispose();
    }
}
