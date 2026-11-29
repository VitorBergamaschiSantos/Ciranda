using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ciranda.App.Infrastructure;
using Ciranda.App.Localization;
using Ciranda.App.Services;
using Ciranda.App.Wheel;
using Ciranda.Core.Catalog;
using Ciranda.Core.Wheel;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using Image = System.Windows.Controls.Image;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Ciranda.App.FirstRun;

/// <summary>
/// First run: a short interactive tutorial with a sample file to drag ("arraste este arquivo e toque Shift").
/// Each step ticks itself off when the user actually does it (the wheel opens / a job starts).
/// </summary>
public sealed class TutorialWindow : FluentWindow
{
    private readonly WheelController _wheel;
    private readonly JobLauncher _launcher;
    private readonly SettingsService _settings;
    private readonly string _sample;
    private readonly (Border Card, SymbolIcon Check, string Key)[] _steps;
    private readonly Button _done;
    private readonly bool[] _completed = new bool[3];

    public TutorialWindow(WheelController wheel, JobLauncher launcher, SettingsService settings)
    {
        _wheel = wheel;
        _launcher = launcher;
        _settings = settings;
        _sample = CreateSample();
        Title = UiText.Get("Tutorial_Title");
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowBackdropType = WindowBackdropType.Mica;
        ExtendsContentIntoTitleBar = true;
        WindowCornerPreference = WindowCornerPreference.Round;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var body = new StackPanel { Margin = new Thickness(24, 4, 24, 20) };
        body.Children.Add(new TextBlock { Text = UiText.Get("Tutorial_Heading"), FontSize = 22, FontWeight = FontWeights.SemiBold });
        body.Children.Add(Secondary(UiText.Get("Tutorial_Intro"), new Thickness(0, 6, 0, 16)));

        var sampleCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 16),
            Cursor = Cursors.Hand,
            ToolTip = UiText.Get("Tutorial_DragMe"),
        };
        sampleCard.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
        var sampleRow = new StackPanel { Orientation = Orientation.Horizontal };
        sampleRow.Children.Add(new Image { Source = new BitmapImage(new Uri(_sample)), Width = 72, Height = 54, Stretch = Stretch.UniformToFill, Margin = new Thickness(0, 0, 14, 0) });
        var sampleText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sampleText.Children.Add(new TextBlock { Text = Path.GetFileName(_sample), FontWeight = FontWeights.SemiBold });
        sampleText.Children.Add(Secondary(UiText.Get("Tutorial_DragMe"), new Thickness(0, 2, 0, 0)));
        sampleRow.Children.Add(sampleText);
        sampleCard.Child = sampleRow;
        Point start = default;
        sampleCard.MouseLeftButtonDown += (_, e) => start = e.GetPosition(this);
        sampleCard.MouseMove += (_, e) =>
        {
            var delta = e.GetPosition(this) - start;
            if (e.LeftButton == MouseButtonState.Pressed && (Math.Abs(delta.X) > SystemParameters.MinimumHorizontalDragDistance || Math.Abs(delta.Y) > SystemParameters.MinimumVerticalDragDistance))
            {
                var data = new DataObject(DataFormats.FileDrop, new[] { _sample });
                DragDrop.DoDragDrop(sampleCard, data, DragDropEffects.Copy | DragDropEffects.Link);
            }
        };
        body.Children.Add(sampleCard);

        var hk = settings.Current.Hotkeys;
        _steps =
        [
            Step(body, 1, UiText.Format("Tutorial_Step1", Settings.ShortcutsPage.KeyLabel(hk.ConvertKey)), "Tutorial_Step1Hint"),
            Step(body, 2, UiText.Format("Tutorial_Step2", Settings.ShortcutsPage.KeyLabel(hk.ToolsKey)), "Tutorial_Step2Hint"),
            Step(body, 3, UiText.Format("Tutorial_Step3", Settings.ShortcutsPage.KeyLabel(hk.ActionsKey)), "Tutorial_Step3Hint"),
        ];
        body.Children.Add(Secondary(UiText.Format("Tutorial_Shortcut", hk.GlobalHotkey), new Thickness(0, 12, 0, 16)));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var skip = new Button { Content = UiText.Get("Tutorial_Skip"), Margin = new Thickness(0, 0, 8, 0) };
        skip.Click += (_, _) => Close();
        _done = new Button { Content = UiText.Get("Tutorial_Done") };
        _done.Click += (_, _) => Close();
        buttons.Children.Add(skip);
        buttons.Children.Add(_done);
        body.Children.Add(buttons);

        var root = new StackPanel();
        root.Children.Add(new TitleBar { Title = Title, ShowMaximize = false, ShowMinimize = false });
        root.Children.Add(body);
        Content = root;

        _wheel.WheelShown += OnWheelShown;
        _launcher.JobEnqueued += OnJob;
        Closed += (_, _) =>
        {
            _wheel.WheelShown -= OnWheelShown;
            _launcher.JobEnqueued -= OnJob;
            _settings.Update(s => s.General.FirstRunCompleted = true);
        };
    }

    private static TextBlock Secondary(string text, Thickness margin)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = margin };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return block;
    }

    private static (Border, SymbolIcon, string) Step(StackPanel parent, int number, string title, string hintKey)
    {
        var check = new SymbolIcon { Symbol = SymbolRegular.Circle24, FontSize = 22, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 12, 0) };
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = $"{number.ToString(CultureInfo.CurrentCulture)}. {title}", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        text.Children.Add(Secondary(UiText.Get(hintKey), new Thickness(0, 2, 0, 0)));
        var row = new DockPanel();
        row.Children.Add(check);
        row.Children.Add(text);
        var card = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 6), Child = row, BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        parent.Children.Add(card);
        return (card, check, hintKey);
    }

    private void OnWheelShown(WheelModel model)
    {
        switch (model.Kind)
        {
            case WheelKind.Tools:
                Complete(1);
                break;
            case WheelKind.Actions:
                Complete(2);
                break;
        }
    }

    private void OnJob(Core.Jobs.Job job, Category? category, string caption)
    {
        if (job.Request.Inputs.Any(i => string.Equals(i, _sample, StringComparison.OrdinalIgnoreCase)) && job.Request.Operation is Core.Jobs.ConvertOperation)
        {
            Dispatcher.BeginInvoke(() => Complete(0));
        }
    }

    private void Complete(int index)
    {
        if (_completed[index])
        {
            return;
        }

        _completed[index] = true;
        var (card, check, _) = _steps[index];
        check.Symbol = SymbolRegular.CheckmarkCircle24;
        check.Filled = true;
        check.Foreground = new SolidColorBrush(Color.FromRgb(0x34, 0xC7, 0x59));
        card.BorderBrush = check.Foreground;
        if (_completed.All(c => c))
        {
            _done.Appearance = ControlAppearance.Primary;
            _done.Content = UiText.Get("Tutorial_AllDone");
        }
    }

    /// <summary>A small, pretty PNG to practise with (regenerated if it was converted away or deleted).</summary>
    private static string CreateSample()
    {
        string folder = Path.Combine(AppPaths.LocalData, "Tutorial");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, UiText.Get("Tutorial_SampleName"));
        if (File.Exists(path))
        {
            return path;
        }

        const int w = 640, h = 480;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var sky = new LinearGradientBrush(Color.FromRgb(0xFF, 0x9A, 0x8B), Color.FromRgb(0x8E, 0x6C, 0xEF), 45);
            dc.DrawRectangle(sky, null, new Rect(0, 0, w, h));
            var sun = new RadialGradientBrush(Color.FromArgb(0xFF, 0xFF, 0xF1, 0xB8), Color.FromArgb(0x00, 0xFF, 0xE0, 0x80));
            dc.DrawEllipse(sun, null, new Point(w * 0.72, h * 0.32), 120, 120);
            for (int i = 0; i < 8; i++)
            {
                double angle = i * Math.PI / 4;
                var center = new Point((w / 2.0) + (Math.Cos(angle) * 120), (h * 0.62) + (Math.Sin(angle) * 60));
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF)), null, center, 18, 18);
            }

            var text = new FormattedText("Ciranda", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), 64, Brushes.White, 1.0);
            dc.DrawText(text, new Point((w - text.Width) / 2, 40));
        }

        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
        return path;
    }
}
