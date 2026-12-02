using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NoteHawk.Models;

namespace NoteHawk.Views;

/// <summary>Name + color, for creating or renaming a notebook or section.</summary>
public sealed class NameColorDialog : DialogShell
{
    private readonly TextBox _name;
    private readonly WrapPanel _colors = new();

    public string NameText => _name.Text.Trim();
    public string ColorHex { get; private set; }

    public NameColorDialog(string title, string subtitle, string saveText, string name, string color, string what)
        : base(title, subtitle, allowDelete: false, saveText, width: 480)
    {
        ColorHex = color;
        _name = AddField("Name", new TextBox { Text = name, FontSize = 15, MaxLength = 80 }, required: true);
        foreach (var hex in StarterContent.Palette)
        {
            var swatch = new RadioButton
            {
                GroupName = "color", Tag = hex, Width = 34, Height = 34, Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand,
                IsChecked = string.Equals(hex, color, StringComparison.OrdinalIgnoreCase), ToolTip = hex,
                FocusVisualStyle = null,
            };
            swatch.Template = SwatchTemplate();
            swatch.Background = (Brush)new BrushConverter().ConvertFromString(hex)!;
            swatch.Checked += (_, _) => ColorHex = hex;
            _colors.Children.Add(swatch);
        }
        // Custom color: the full color picker. Shown as its own swatch once picked.
        var custom = new RadioButton
        {
            GroupName = "color", Width = 34, Height = 34, Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand, FocusVisualStyle = null,
            ToolTip = "Pick any color…", Template = SwatchTemplate(),
        };
        bool isCustom = !StarterContent.Palette.Contains(color, StringComparer.OrdinalIgnoreCase);
        custom.Background = isCustom ? (Brush)new BrushConverter().ConvertFromString(color)! : RainbowBrush();
        custom.IsChecked = isCustom;
        custom.PreviewMouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            var start = ColorPickerDialog.TryParseHex(ColorHex, out var c) ? c : Colors.MediumPurple;
            if (ColorPickerDialog.Pick($"{what} color", start) is Color picked)
            {
                ColorHex = $"#{picked.R:X2}{picked.G:X2}{picked.B:X2}";
                custom.Background = new SolidColorBrush(picked);
                custom.IsChecked = true;
            }
        };
        System.Windows.Automation.AutomationProperties.SetName(custom, "Custom color");
        _colors.Children.Add(custom);
        AddField($"{what} color", _colors);
        Loaded += (_, _) => { _name.Focus(); _name.SelectAll(); };
    }

    private static Brush RainbowBrush()
    {
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        string[] stops = ["#FF5A5A", "#FFC23D", "#3DDC84", "#3DA9FF", "#B36BFF"];
        for (int i = 0; i < stops.Length; i++) b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(stops[i]), i / (stops.Length - 1.0)));
        return b;
    }

    private static ControlTemplate SwatchTemplate()
    {
        var t = new ControlTemplate(typeof(RadioButton));
        var ring = new FrameworkElementFactory(typeof(Border), "ring");
        ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(17));
        ring.SetValue(Border.BorderThicknessProperty, new Thickness(3));
        ring.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
        ring.SetValue(Border.PaddingProperty, new Thickness(3));
        var dot = new FrameworkElementFactory(typeof(Border));
        dot.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
        dot.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        ring.AppendChild(dot);
        t.VisualTree = ring;
        var check = new Trigger { Property = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Value = true };
        check.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("Brush.Text"), "ring"));
        t.Triggers.Add(check);
        return t;
    }

    protected override string? TrySave() =>
        NameText.Length == 0 ? "Please enter a name." : null;
}

/// <summary>"Are you sure?" for deleting things. Red badge, red confirm button text.</summary>
public sealed class ConfirmDialog : DialogShell
{
    public ConfirmDialog(string title, string message, string confirmText)
        : base(title, "", allowDelete: false, confirmText, width: 460)
    {
        UseDangerTone();
        Body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, LineHeight = 21, Margin = new Thickness(0, 0, 0, 10) });
    }

    protected override string? TrySave() => null;
}

/// <summary>Shortcuts for the dialogs used around the app.</summary>
public static class Prompts
{
    public static (string Name, string Color)? AskName(string title, string subtitle, string saveText, string name, string color, string what)
    {
        var d = new NameColorDialog(title, subtitle, saveText, name, color, what);
        return d.ShowDialog() == true ? (d.NameText, d.ColorHex) : null;
    }

    public static bool Confirm(string title, string message, string confirmText) =>
        new ConfirmDialog(title, message, confirmText).ShowDialog() == true;
}
