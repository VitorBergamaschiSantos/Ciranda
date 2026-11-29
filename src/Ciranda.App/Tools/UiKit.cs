using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = Wpf.Ui.Controls.TextBox;

namespace Ciranda.App.Tools;

/// <summary>Small builders for the option panels (WPF-UI controls with consistent spacing).</summary>
public static class Ui
{
    public static StackPanel Column(params UIElement[] children)
    {
        var panel = new StackPanel();
        foreach (var child in children)
        {
            panel.Children.Add(child);
        }

        return panel;
    }

    public static TextBlock Header(string text) => new()
    {
        Text = text,
        FontWeight = FontWeights.SemiBold,
        FontSize = 14,
        Margin = new Thickness(0, 14, 0, 6),
    };

    public static TextBlock Hint(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 2, 0, 6) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return block;
    }

    /// <summary>A labelled slider showing its formatted value.</summary>
    public static UIElement Slider(string label, double min, double max, double value, Func<double, string> format, Action<double> changed, double step = 1)
    {
        var caption = new TextBlock { Text = label };
        var valueText = new TextBlock { Text = format(value), HorizontalAlignment = HorizontalAlignment.Right };
        valueText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, SmallChange = step, LargeChange = step * 5, IsSnapToTickEnabled = step > 0, TickFrequency = step, Margin = new Thickness(0, 2, 0, 8) };
        slider.ValueChanged += (_, e) =>
        {
            valueText.Text = format(e.NewValue);
            changed(e.NewValue);
        };
        var top = new Grid();
        top.Children.Add(caption);
        top.Children.Add(valueText);
        return Column(top, slider);
    }

    /// <summary>Mutually exclusive options shown as chips.</summary>
    public static UIElement Chips<T>(IReadOnlyList<(T Value, string Label)> items, T selected, Action<T> changed)
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        var buttons = new List<ToggleButton>();
        foreach (var (value, label) in items)
        {
            var button = new ToggleButton
            {
                Content = label,
                IsChecked = EqualityComparer<T>.Default.Equals(value, selected),
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(10, 4, 10, 4),
            };
            button.Click += (_, _) =>
            {
                foreach (var other in buttons)
                {
                    other.IsChecked = other == button;
                }

                changed(value);
            };
            buttons.Add(button);
            panel.Children.Add(button);
        }

        return panel;
    }

    public static ToggleSwitch Toggle(string label, bool value, Action<bool> changed)
    {
        var toggle = new ToggleSwitch { Content = label, IsChecked = value, Margin = new Thickness(0, 4, 0, 8) };
        toggle.Checked += (_, _) => changed(true);
        toggle.Unchecked += (_, _) => changed(false);
        return toggle;
    }

    public static UIElement Number(string label, double value, double min, double max, Action<double> changed, string? unit = null)
    {
        var box = new NumberBox { Value = value, Minimum = min, Maximum = max, SmallChange = 1, ClearButtonEnabled = false, MaxDecimalPlaces = 2, Margin = new Thickness(0, 2, 0, 8) };
        box.ValueChanged += (_, _) =>
        {
            if (box.Value is { } v)
            {
                changed(Math.Clamp(v, min, max));
            }
        };
        var caption = new TextBlock { Text = unit is null ? label : $"{label} ({unit})" };
        return Column(caption, box);
    }

    public static TextBox Text(string placeholder, string value, Action<string> changed)
    {
        var box = new TextBox { PlaceholderText = placeholder, Text = value, Margin = new Thickness(0, 2, 0, 8) };
        box.TextChanged += (_, _) => changed(box.Text);
        return box;
    }

    public static UIElement Labeled(string label, UIElement control) => Column(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 2) }, control);

    public static Button Action(string text, SymbolRegular icon, Action click)
    {
        var button = new Button { Content = text, Icon = new SymbolIcon { Symbol = icon }, Margin = new Thickness(0, 0, 6, 6) };
        button.Click += (_, _) => click();
        return button;
    }

    public static readonly string[] Palette = ["#FF3B30", "#FF9500", "#FFCC00", "#34C759", "#00C7BE", "#0A84FF", "#5E5CE6", "#BF5AF2", "#000000", "#FFFFFF"];

    /// <summary>Colour swatches plus a hex box.</summary>
    public static UIElement Swatches(string selected, Action<string> changed, IReadOnlyList<string>? palette = null)
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        var hex = new TextBox { Text = selected, Width = 96, Margin = new Thickness(0, 0, 0, 6) };
        var borders = new List<Border>();
        foreach (var color in palette ?? Palette)
        {
            var swatch = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Margin = new Thickness(0, 0, 6, 6),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),
                BorderThickness = new Thickness(color.Equals(selected, StringComparison.OrdinalIgnoreCase) ? 3 : 1),
                BorderBrush = Brushes.Gray,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = color,
            };
            swatch.MouseLeftButtonUp += (_, _) =>
            {
                foreach (var b in borders)
                {
                    b.BorderThickness = new Thickness(b == swatch ? 3 : 1);
                }

                hex.Text = color;
                changed(color);
            };
            borders.Add(swatch);
            panel.Children.Add(swatch);
        }

        hex.TextChanged += (_, _) =>
        {
            string text = hex.Text.Trim();
            if (System.Text.RegularExpressions.Regex.IsMatch(text, "^#[0-9A-Fa-f]{6}$"))
            {
                changed(text);
            }
        };
        return Column(panel, hex);
    }

    public static string Seconds(TimeSpan t) => t.TotalHours >= 1
        ? t.ToString(@"h\:mm\:ss\.fff", CultureInfo.InvariantCulture)
        : t.ToString(@"mm\:ss\.fff", CultureInfo.InvariantCulture);

    public static string Size(long bytes) => Engines.Media.MediaArgs.FormatSize(bytes);
}
