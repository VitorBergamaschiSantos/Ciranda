using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ciranda.App.Infrastructure;
using Ciranda.App.Localization;
using Ciranda.App.Services;
using Ciranda.App.Tools;
using Ciranda.Core.Catalog;
using Ciranda.Core.Engines;
using Ciranda.Core.Output;
using Ciranda.Core.Settings;
using Ciranda.Engines;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using Image = System.Windows.Controls.Image;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = Wpf.Ui.Controls.TextBox;

namespace Ciranda.App.Settings;

/// <summary>Everything the Settings pages need.</summary>
public sealed record SettingsContext(SettingsService Settings, EngineLocator Engines, SystemIntegration System, Action ShowTutorial, Func<string, string?> ValidateGlobalHotkey);

/// <summary>Configurações: WPF-UI window with side navigation; every change is saved immediately.</summary>
public sealed class SettingsWindow : FluentWindow
{
    private readonly NavigationView _nav;

    public SettingsWindow(SettingsContext context)
    {
        Title = UiText.Get("Settings_Title");
        Width = 980;
        Height = 700;
        MinWidth = 760;
        MinHeight = 520;
        WindowBackdropType = WindowBackdropType.Mica;
        ExtendsContentIntoTitleBar = true;
        WindowCornerPreference = WindowCornerPreference.Round;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Ciranda;component/Assets/ciranda.ico"));

        var pages = new Dictionary<Type, Page>
        {
            [typeof(GeneralPage)] = new GeneralPage(context),
            [typeof(ShortcutsPage)] = new ShortcutsPage(context),
            [typeof(AppearancePage)] = new AppearancePage(context),
            [typeof(OutputPage)] = new OutputPage(context),
            [typeof(QualityPage)] = new QualityPage(context),
            [typeof(EnginesPage)] = new EnginesPage(context),
            [typeof(FormatsPage)] = new FormatsPage(),
            [typeof(AboutPage)] = new AboutPage(context),
        };
        _nav = new NavigationView
        {
            PaneDisplayMode = NavigationViewPaneDisplayMode.Left,
            IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsPaneToggleVisible = false,
            OpenPaneLength = 230,
            Margin = new Thickness(0, 0, 0, 0),
        };
        void Item(string key, SymbolRegular icon, Type page) =>
            _nav.MenuItems.Add(new NavigationViewItem { Content = UiText.Get(key), Icon = new SymbolIcon { Symbol = icon }, TargetPageType = page });
        Item("Settings_General", SymbolRegular.Settings24, typeof(GeneralPage));
        Item("Settings_Shortcuts", SymbolRegular.Keyboard24, typeof(ShortcutsPage));
        Item("Settings_Appearance", SymbolRegular.PaintBrush24, typeof(AppearancePage));
        Item("Settings_Output", SymbolRegular.FolderArrowRight24, typeof(OutputPage));
        Item("Settings_Quality", SymbolRegular.Options24, typeof(QualityPage));
        Item("Settings_Engines", SymbolRegular.PuzzlePiece24, typeof(EnginesPage));
        Item("Settings_Formats", SymbolRegular.Table24, typeof(FormatsPage));
        _nav.FooterMenuItems.Add(new NavigationViewItem { Content = UiText.Get("Settings_About"), Icon = new SymbolIcon { Symbol = SymbolRegular.Info24 }, TargetPageType = typeof(AboutPage) });
        _nav.SetPageProviderService(new PageProvider(pages));

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(new TitleBar { Title = Title, Icon = new ImageIcon { Source = (ImageSource)Icon } });
        Grid.SetRow(_nav, 1);
        root.Children.Add(_nav);
        Content = root;
        Loaded += (_, _) => _nav.Navigate(typeof(GeneralPage));
    }

    public void ShowPage(Type page) => _nav.Navigate(page);

    private sealed class PageProvider(Dictionary<Type, Page> pages) : INavigationViewPageProvider
    {
        public object? GetPage(Type pageType) => pages.GetValueOrDefault(pageType);
    }
}

/// <summary>Common layout for the settings pages: a title and a scrolling column of cards.</summary>
public abstract class SettingsPage : Page
{
    protected SettingsPage(string titleKey)
    {
        Column.Children.Add(new TextBlock { Text = UiText.Get(titleKey), FontSize = 26, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 16) });
        Content = new ScrollViewer { Content = Column, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(24, 12, 28, 24) };
    }

    protected StackPanel Column { get; } = new() { MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Stretch };

    protected static string T(string key) => UiText.Get(key);

    protected void Section(string titleKey) =>
        Column.Children.Add(new TextBlock { Text = T(titleKey), FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(2, 18, 0, 8) });

    /// <summary>A Fluent card row: icon, title, description and a control on the right.</summary>
    protected CardControl Card(SymbolRegular icon, string titleKey, string? descriptionKey, UIElement? control)
    {
        var header = new StackPanel();
        header.Children.Add(new TextBlock { Text = T(titleKey), FontSize = 14 });
        if (descriptionKey is not null)
        {
            var description = new TextBlock { Text = T(descriptionKey), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 12, 0) };
            description.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            header.Children.Add(description);
        }

        var card = new CardControl { Header = header, Icon = new SymbolIcon { Symbol = icon }, Content = control, Margin = new Thickness(0, 0, 0, 6) };
        Column.Children.Add(card);
        return card;
    }

    protected static ComboBox Combo<TValue>(IReadOnlyList<(TValue Value, string Label)> items, TValue selected, Action<TValue> changed)
    {
        var box = new ComboBox { MinWidth = 200 };
        foreach (var (value, label) in items)
        {
            box.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            if (EqualityComparer<TValue>.Default.Equals(value, selected))
            {
                box.SelectedIndex = box.Items.Count - 1;
            }
        }

        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is ComboBoxItem { Tag: TValue value })
            {
                changed(value);
            }
        };
        return box;
    }

    protected static ToggleSwitch Switch(bool value, Action<bool> changed)
    {
        var toggle = new ToggleSwitch { IsChecked = value };
        toggle.Checked += (_, _) => changed(true);
        toggle.Unchecked += (_, _) => changed(false);
        return toggle;
    }

    protected static UIElement SliderWithValue(double min, double max, double value, double step, Func<double, string> format, Action<double> changed)
    {
        var label = new TextBlock { Text = format(value), MinWidth = 64, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, Width = 220, SmallChange = step, LargeChange = step * 5, TickFrequency = step, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        slider.ValueChanged += (_, e) =>
        {
            label.Text = format(e.NewValue);
            changed(e.NewValue);
        };
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(slider);
        panel.Children.Add(label);
        return panel;
    }

    protected static InfoBar Info(string? message, InfoBarSeverity severity) => new()
    {
        Message = message ?? string.Empty,
        Severity = severity,
        IsOpen = message is not null,
        IsClosable = false,
        Margin = new Thickness(0, 0, 0, 8),
    };
}

// =================================================================== Geral
public sealed class GeneralPage : SettingsPage
{
    public GeneralPage(SettingsContext c)
        : base("Settings_General")
    {
        var s = c.Settings;
        var restart = Info(null, InfoBarSeverity.Informational);
        var restartButton = new Button { Content = T("Settings_RestartNow"), Appearance = ControlAppearance.Primary, Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
        restartButton.Click += (_, _) => c.System.Restart();
        Column.Children.Add(restart);
        Column.Children.Add(restartButton);

        Card(SymbolRegular.Power24, "Settings_StartWithWindows", "Settings_StartWithWindowsHint",
            Switch(c.System.IsStartupEnabled(), on =>
            {
                c.System.SetStartup(on);
                s.Update(x => x.General.StartWithWindows = on);
            }));
        Card(SymbolRegular.Globe24, "Settings_Language", "Settings_LanguageHint",
            Combo<string>([("system", T("Settings_LanguageSystem")), ("pt-BR", "Português (Brasil)"), ("en", "English")], s.Current.General.Language, v =>
            {
                s.Update(x => x.General.Language = v);
                restart.Message = T("Settings_LanguageRestart");
                restart.IsOpen = true;
                restartButton.Visibility = Visibility.Visible;
            }));
        Card(SymbolRegular.DarkTheme24, "Settings_Theme", null,
            Combo<ThemePreference>([(ThemePreference.System, T("Settings_ThemeSystem")), (ThemePreference.Light, T("Settings_ThemeLight")), (ThemePreference.Dark, T("Settings_ThemeDark"))],
                s.Current.General.Theme, v =>
                {
                    s.Update(x => x.General.Theme = v);
                    SystemIntegration.ApplyTheme(v);
                }));
        Card(SymbolRegular.Alert24, "Settings_Notifications", "Settings_NotificationsHint",
            Combo<NotificationMode>([(NotificationMode.Always, T("Settings_NotifyAlways")), (NotificationMode.LongTasksAndErrors, T("Settings_NotifyLong")), (NotificationMode.Never, T("Settings_NotifyNever"))],
                s.Current.General.Notifications, v => s.Update(x => x.General.Notifications = v)));
        Card(SymbolRegular.TextBulletListSquare24, "Settings_ContextMenu", "Settings_ContextMenuHint",
            Switch(c.System.IsContextMenuEnabled(), on => c.System.SetContextMenu(on)));
        Card(SymbolRegular.ShieldError24, "Settings_WarnElevated", "Settings_WarnElevatedHint",
            Switch(s.Current.General.WarnWhenElevated, on => s.Update(x => x.General.WarnWhenElevated = on)));
        var tutorial = new Button { Content = T("Settings_ShowTutorial"), Icon = new SymbolIcon { Symbol = SymbolRegular.HatGraduation24 } };
        tutorial.Click += (_, _) => c.ShowTutorial();
        Card(SymbolRegular.HatGraduation24, "Settings_Tutorial", "Settings_TutorialHint", tutorial);
    }
}

// =================================================================== Atalhos
public sealed class ShortcutsPage : SettingsPage
{
    private static readonly string[] TapKeys = ["Shift", "Ctrl", "Alt", "CapsLock", "Win"];

    public ShortcutsPage(SettingsContext c)
        : base("Settings_Shortcuts")
    {
        var s = c.Settings;
        var conflict = Info(null, InfoBarSeverity.Error);
        Column.Children.Add(conflict);
        Column.Children.Add(new TextBlock { Text = T("Settings_TapHint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 10) });

        void KeyCard(SymbolRegular icon, string title, string description, Func<HotkeySettings, string> get, Action<HotkeySettings, string> set)
        {
            ComboBox? box = null;
            box = Combo<string>(TapKeys.Select(k => (k, KeyLabel(k))).ToList(), get(s.Current.Hotkeys), value =>
            {
                var hk = s.Current.Hotkeys;
                var others = new[] { hk.ConvertKey, hk.ToolsKey, hk.ActionsKey }.Where(k => k != get(hk));
                if (others.Contains(value, StringComparer.OrdinalIgnoreCase))
                {
                    conflict.Message = string.Format(CultureInfo.CurrentCulture, T("Settings_KeyConflict"), KeyLabel(value));
                    conflict.IsOpen = true;
                    box!.SelectedIndex = Array.IndexOf(TapKeys, get(hk));
                    return;
                }

                conflict.IsOpen = false;
                s.Update(x => set(x.Hotkeys, value));
            });
            Card(icon, title, description, box);
        }

        KeyCard(SymbolRegular.ArrowSwap24, "Settings_ConvertKey", "Settings_ConvertKeyHint", h => h.ConvertKey, (h, v) => h.ConvertKey = v);
        KeyCard(SymbolRegular.Wrench24, "Settings_ToolsKey", "Settings_ToolsKeyHint", h => h.ToolsKey, (h, v) => h.ToolsKey = v);
        KeyCard(SymbolRegular.Flash24, "Settings_ActionsKey", "Settings_ActionsKeyHint", h => h.ActionsKey, (h, v) => h.ActionsKey = v);
        Card(SymbolRegular.Timer24, "Settings_TapTimeout", "Settings_TapTimeoutHint",
            SliderWithValue(200, 800, s.Current.Hotkeys.TapTimeoutMs, 50, v => $"{v:0} ms", v => s.Update(x => x.Hotkeys.TapTimeoutMs = (int)v)));

        Section("Settings_GlobalShortcut");
        var recorder = new TextBox { Text = s.Current.Hotkeys.GlobalHotkey, MinWidth = 200, IsReadOnly = true, PlaceholderText = T("Settings_PressShortcut"), ClearButtonEnabled = false };
        var hotkeyError = Info(c.ValidateGlobalHotkey(s.Current.Hotkeys.GlobalHotkey), InfoBarSeverity.Warning);
        recorder.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            {
                return;
            }

            var parts = new List<string>();
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                parts.Add("Ctrl");
            }

            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            {
                parts.Add("Alt");
            }

            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                parts.Add("Shift");
            }

            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows))
            {
                parts.Add("Win");
            }

            if (parts.Count == 0)
            {
                hotkeyError.Message = T("Settings_ShortcutNeedsModifier");
                hotkeyError.IsOpen = true;
                return;
            }

            parts.Add(key == Key.Space ? "Space" : key.ToString());
            string gesture = string.Join("+", parts);
            string? problem = c.ValidateGlobalHotkey(gesture);
            if (problem is not null)
            {
                hotkeyError.Message = problem;
                hotkeyError.IsOpen = true;
                return;
            }

            hotkeyError.IsOpen = false;
            recorder.Text = gesture;
            s.Update(x => x.Hotkeys.GlobalHotkey = gesture);
        };
        Column.Children.Add(hotkeyError);
        Card(SymbolRegular.KeyCommand24, "Settings_GlobalShortcutTitle", "Settings_GlobalShortcutHint", recorder);
        Card(SymbolRegular.Pause24, "Settings_Pause", "Settings_PauseHint",
            Switch(s.Current.Hotkeys.Paused, on => s.Update(x => x.Hotkeys.Paused = on)));
    }

    public static string KeyLabel(string key) => key switch
    {
        "CapsLock" => "Caps Lock",
        "Win" => "Windows",
        _ => key,
    };
}

// =================================================================== Aparência
public sealed class AppearancePage : SettingsPage
{
    private readonly SettingsService _settings;
    private readonly Image _preview = new() { Width = 280, Height = 280, Stretch = Stretch.Uniform, Margin = new Thickness(0, 4, 0, 12), HorizontalAlignment = HorizontalAlignment.Left };

    public AppearancePage(SettingsContext c)
        : base("Settings_Appearance")
    {
        _settings = c.Settings;
        var s = c.Settings;
        Column.Children.Add(_preview);
        Card(SymbolRegular.CircleHalfFill24, "Settings_WheelStyle", "Settings_WheelStyleHint",
            Combo<WheelStyle>([(WheelStyle.Neumorphic, T("Settings_StyleNeumorphic")), (WheelStyle.Glass, T("Settings_StyleGlass")), (WheelStyle.Liquid, T("Settings_StyleLiquid"))],
                s.Current.Appearance.WheelStyle, v =>
            {
                s.Update(x => x.Appearance.WheelStyle = v);
                RefreshPreview();
            }));
        Card(SymbolRegular.ZoomFit24, "Settings_WheelSize", null,
            Combo<WheelSize>([(WheelSize.Small, T("Settings_SizeSmall")), (WheelSize.Medium, T("Settings_SizeMedium")), (WheelSize.Large, T("Settings_SizeLarge"))], s.Current.Appearance.WheelSize, v =>
            {
                s.Update(x => x.Appearance.WheelSize = v);
                RefreshPreview();
            }));
        Card(SymbolRegular.Sparkle24, "Settings_Animations", "Settings_AnimationsHint",
            Combo<AnimationPreference>([(AnimationPreference.System, T("Settings_AnimSystem")), (AnimationPreference.Full, T("Settings_AnimFull")), (AnimationPreference.Reduced, T("Settings_AnimReduced"))],
                s.Current.Appearance.Animations, v => s.Update(x => x.Appearance.Animations = v)));

        Section("Settings_Accent");
        var useSystem = Switch(s.Current.Appearance.AccentColor is null, on =>
        {
            s.Update(x => x.Appearance.AccentColor = on ? null : x.Appearance.AccentColor ?? "#0A84FF");
            RefreshPreview();
        });
        Card(SymbolRegular.Color24, "Settings_AccentSystem", "Settings_AccentSystemHint", useSystem);
        var swatches = Ui.Swatches(s.Current.Appearance.AccentColor ?? "#0A84FF", color =>
        {
            s.Update(x => x.Appearance.AccentColor = color);
            useSystem.IsChecked = false;
            RefreshPreview();
        });
        Card(SymbolRegular.ColorBackground24, "Settings_AccentCustom", null, swatches);
        Card(SymbolRegular.PaintBucket24, "Settings_FormatColors", "Settings_FormatColorsHint", Switch(s.Current.Appearance.FormatColors, on =>
        {
            s.Update(x => x.Appearance.FormatColors = on);
            RefreshPreview();
        }));
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        var a = _settings.Current.Appearance;
        var accent = a.AccentColor is { } hex && ColorConverter.ConvertFromString(hex) is Color c ? c : Wpf.Ui.Appearance.ApplicationAccentColorManager.GetColorizationColor();
        _preview.Source = Wheel.WheelPreview.RenderOne(a.WheelStyle, Wheel.WheelPalette.IsDark(_settings.Current.General.Theme), accent, a.WheelSize, a.FormatColors);
    }
}

// =================================================================== Saída
public sealed class OutputPage : SettingsPage
{
    public OutputPage(SettingsContext c)
        : base("Settings_Output")
    {
        var s = c.Settings;
        var folder = new TextBox { Text = s.Current.Output.FixedFolder ?? string.Empty, MinWidth = 260, IsReadOnly = true, PlaceholderText = T("Settings_NoFolder") };
        var browse = new Button { Content = T("Settings_Browse"), Margin = new Thickness(8, 0, 0, 0) };
        browse.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = s.Current.Output.FixedFolder ?? AppPaths.Downloads };
            if (dialog.ShowDialog() == true)
            {
                folder.Text = dialog.FolderName;
                s.Update(x =>
                {
                    x.Output.FixedFolder = dialog.FolderName;
                    x.Output.Location = OutputLocation.FixedFolder;
                });
            }
        };
        var folderRow = new StackPanel { Orientation = Orientation.Horizontal };
        folderRow.Children.Add(folder);
        folderRow.Children.Add(browse);

        Card(SymbolRegular.FolderArrowRight24, "Settings_OutputLocation", "Settings_OutputLocationHint",
            Combo<OutputLocation>([(OutputLocation.NextToOriginal, T("Settings_NextToOriginal")), (OutputLocation.FixedFolder, T("Settings_FixedFolder")), (OutputLocation.AskEveryTime, T("Settings_AskEveryTime"))],
                s.Current.Output.Location, v => s.Update(x => x.Output.Location = v)));
        Card(SymbolRegular.Folder24, "Settings_FixedFolderTitle", "Settings_FixedFolderHint", folderRow);
        Card(SymbolRegular.Rename24, "Settings_Naming", "Settings_NamingHint",
            Combo<ConflictStyle>([(ConflictStyle.Parenthesized, "foto (2).png"), (ConflictStyle.Underscore, "foto_2.png"), (ConflictStyle.Timestamp, "foto 2026-11-29 14.05.33.png")],
                s.Current.Output.ConflictStyle, v => s.Update(x => x.Output.ConflictStyle = v)));
        Card(SymbolRegular.WindowConsole20, "Settings_Terminal", "Settings_TerminalHint",
            Combo<TerminalPreference>([(TerminalPreference.WindowsTerminal, "Windows Terminal"), (TerminalPreference.PowerShell7, "PowerShell 7"), (TerminalPreference.WindowsPowerShell, "Windows PowerShell"), (TerminalPreference.CommandPrompt, T("Settings_Cmd"))],
                s.Current.Shelf.Terminal, v => s.Update(x => x.Shelf.Terminal = v)));
    }
}

// =================================================================== Qualidade
public sealed class QualityPage : SettingsPage
{
    public QualityPage(SettingsContext c)
        : base("Settings_Quality")
    {
        var s = c.Settings;
        Section("Settings_Images");
        Card(SymbolRegular.Image24, "Settings_JpegQuality", null, SliderWithValue(50, 100, s.Current.Quality.JpegQuality, 1, v => $"{v:0}", v => s.Update(x => x.Quality.JpegQuality = (int)v)));
        Card(SymbolRegular.Image24, "Settings_WebpQuality", null, SliderWithValue(40, 100, s.Current.Quality.WebpQuality, 1, v => $"{v:0}", v => s.Update(x => x.Quality.WebpQuality = (int)v)));
        Card(SymbolRegular.Image24, "Settings_AvifQuality", null, SliderWithValue(30, 100, s.Current.Quality.AvifQuality, 1, v => $"{v:0}", v => s.Update(x => x.Quality.AvifQuality = (int)v)));
        Card(SymbolRegular.Image24, "Settings_HeicQuality", null, SliderWithValue(30, 100, s.Current.Quality.HeicQuality, 1, v => $"{v:0}", v => s.Update(x => x.Quality.HeicQuality = (int)v)));
        Section("Settings_VideoAudio");
        Card(SymbolRegular.Video24, "Settings_VideoCrf", "Settings_VideoCrfHint", SliderWithValue(16, 35, s.Current.Quality.VideoCrf, 1, v => $"CRF {v:0}", v => s.Update(x => x.Quality.VideoCrf = (int)v)));
        Card(SymbolRegular.MusicNote224, "Settings_AudioBitrate", null,
            Combo<int>([(96, "96 kbps"), (128, "128 kbps"), (160, "160 kbps"), (192, "192 kbps"), (256, "256 kbps"), (320, "320 kbps")], s.Current.Quality.AudioBitrateKbps, v => s.Update(x => x.Quality.AudioBitrateKbps = v)));
        Section("Settings_Performance");
        int cores = Environment.ProcessorCount;
        Card(SymbolRegular.TopSpeed24, "Settings_Parallel", "Settings_ParallelHint",
            SliderWithValue(0, cores, s.Current.Performance.MaxParallelJobs, 1, v => v == 0 ? string.Format(CultureInfo.CurrentCulture, T("Settings_ParallelAuto"), Math.Max(1, cores / 2)) : $"{v:0}",
                v => s.Update(x => x.Performance.MaxParallelJobs = (int)v)));
        Card(SymbolRegular.Archive24, "Settings_ArchiveLimit", "Settings_ArchiveLimitHint",
            SliderWithValue(1, 64, s.Current.Performance.ArchiveMaxUncompressedMegabytes / 1024.0, 1, v => $"{v:0} GB", v => s.Update(x => x.Performance.ArchiveMaxUncompressedMegabytes = (long)v * 1024)));
    }
}

// =================================================================== Mecanismos
public sealed class EnginesPage : SettingsPage
{
    private readonly SettingsContext _c;
    private readonly StackPanel _list = new();

    public EnginesPage(SettingsContext c)
        : base("Settings_Engines")
    {
        _c = c;
        Column.Children.Add(new TextBlock { Text = T("Settings_EnginesHint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 10) });
        var refresh = new Button { Content = T("Settings_CheckAgain"), Icon = new SymbolIcon { Symbol = SymbolRegular.ArrowSync24 }, Margin = new Thickness(0, 0, 0, 10) };
        refresh.Click += (_, _) =>
        {
            c.Engines.Refresh();
            Fill();
        };
        Column.Children.Add(refresh);
        Column.Children.Add(_list);
        Fill();
    }

    private void Fill()
    {
        _list.Children.Clear();
        foreach (var status in _c.Engines.All())
        {
            var header = new StackPanel();
            var title = new StackPanel { Orientation = Orientation.Horizontal };
            title.Children.Add(new TextBlock { Text = EngineInfo.DisplayName(status.Id), FontSize = 14 });
            var badge = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 1, 8, 2),
                Margin = new Thickness(10, 0, 0, 0),
                Background = new SolidColorBrush(status.IsAvailable ? Color.FromArgb(0x40, 0x34, 0xC7, 0x59) : Color.FromArgb(0x40, 0xFF, 0x9F, 0x0A)),
                Child = new TextBlock { Text = T($"Settings_Engine{status.State}"), FontSize = 11 },
            };
            title.Children.Add(badge);
            header.Children.Add(title);
            string detail = string.Join(" · ", new[] { status.Version, status.Path, status.Detail }.Where(x => !string.IsNullOrWhiteSpace(x)));
            if (!status.IsAvailable && EngineInfo.InstallHint(status.Id) is { } hint)
            {
                detail = hint;
            }

            if (detail.Length > 0)
            {
                var d = new TextBlock { Text = detail, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 12, 0) };
                d.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
                header.Children.Add(d);
            }

            UIElement? action = null;
            if (!status.IsAvailable && EngineInfo.InstallUrl(status.Id) is { } url)
            {
                var install = new Button { Content = T("Settings_HowToInstall"), Icon = new SymbolIcon { Symbol = SymbolRegular.Open24 } };
                install.Click += (_, _) => SystemIntegration.OpenUrl(url);
                action = install;
            }

            _list.Children.Add(new CardControl { Header = header, Icon = new SymbolIcon { Symbol = status.IsAvailable ? SymbolRegular.CheckmarkCircle24 : SymbolRegular.Warning24 }, Content = action, Margin = new Thickness(0, 0, 0, 6) });
        }
    }
}

// =================================================================== Formatos
public sealed class FormatsPage : SettingsPage
{
    public FormatsPage()
        : base("Settings_Formats")
    {
        Column.Children.Add(new TextBlock { Text = T("Settings_FormatsHint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 12) });
        foreach (var category in FormatCatalog.Categories)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int row = 0;
            void Row(string label, string value)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var l = new TextBlock { Text = label, Margin = new Thickness(0, 3, 12, 3) };
                l.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
                var v = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) };
                Grid.SetRow(l, row);
                Grid.SetRow(v, row);
                Grid.SetColumn(v, 1);
                grid.Children.Add(l);
                grid.Children.Add(v);
                row++;
            }

            string Names(IEnumerable<string> ids) => string.Join(", ", ids.Select(id => FormatCatalog.GetFormat(id).Label));
            string Tools(IEnumerable<ToolEntry> tools) => string.Join(", ", tools.Select(t => Core.Localization.L.Get($"Tool_{t.Id}_Name")));
            Row(T("Settings_Inputs"), Names(category.Inputs));
            if (category.ConvertTargets.Count > 0)
            {
                Row(T("Settings_ConvertTo"), Names(category.ConvertTargets));
            }

            if (category.Tools.Count > 0)
            {
                Row(T("Settings_ToolsList"), Tools(category.Tools));
            }

            if (category.MultiTools.Count > 0)
            {
                Row(T("Settings_MultiTools"), Tools(category.MultiTools));
            }

            Column.Children.Add(new CardExpander
            {
                Header = new TextBlock { Text = T($"Category_{category.Category}"), FontSize = 14 },
                Content = grid,
                IsExpanded = false,
                Margin = new Thickness(0, 0, 0, 6),
            });
        }
    }
}

// =================================================================== Sobre
public sealed class AboutPage : SettingsPage
{
    public AboutPage(SettingsContext c)
        : base("Settings_About")
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0);
        var logo = new Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Ciranda;component/Assets/ciranda-256.png")), Width = 96, Height = 96, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };
        Column.Children.Add(logo);
        Column.Children.Add(new TextBlock { Text = $"Ciranda {version.ToString(3)}", FontSize = 18, FontWeight = FontWeights.SemiBold });
        Column.Children.Add(new TextBlock { Text = T("Settings_AboutText"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12) });
        var buttons = new WrapPanel();
        var logs = new Button { Content = T("Settings_OpenLogs"), Icon = new SymbolIcon { Symbol = SymbolRegular.DocumentText24 }, Margin = new Thickness(0, 0, 8, 8) };
        logs.Click += (_, _) => SystemIntegration.OpenFolder(AppPaths.Logs);
        var data = new Button { Content = T("Settings_OpenSettingsFolder"), Icon = new SymbolIcon { Symbol = SymbolRegular.FolderOpen24 }, Margin = new Thickness(0, 0, 8, 8) };
        data.Click += (_, _) => SystemIntegration.OpenFolder(Path.GetDirectoryName(SettingsStore.DefaultPath)!);
        buttons.Children.Add(logs);
        buttons.Children.Add(data);
        Column.Children.Add(buttons);
        Section("Settings_Licenses");
        string notices = LoadNotices();
        var text = new System.Windows.Controls.TextBox
        {
            Text = notices,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            Height = 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
        };
        text.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        Column.Children.Add(new CardControl { Content = text, HorizontalContentAlignment = HorizontalAlignment.Stretch });
    }

    private static string LoadNotices()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.md");
        return File.Exists(path) ? File.ReadAllText(path) : "THIRD-PARTY-NOTICES.md";
    }
}
