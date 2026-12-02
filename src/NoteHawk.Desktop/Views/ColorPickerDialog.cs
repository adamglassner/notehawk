using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NoteHawk.Models;

namespace NoteHawk.Views;

/// <summary>
/// Pick any color: a saturation/brightness square, a hue bar, a hex box, preset swatches and your recent colors.
/// </summary>
public sealed class ColorPickerDialog : DialogShell
{
    private const double SquareW = 300, SquareH = 190, HueH = 16;

    private double _h, _s, _v; // hue 0–360, saturation and value 0–1
    private bool _updating;

    private readonly Rectangle _hueFill = new() { Width = SquareW, Height = SquareH };
    private readonly Ellipse _svThumb = new() { Width = 16, Height = 16, Stroke = Brushes.White, StrokeThickness = 2.5, IsHitTestVisible = false };
    private readonly Border _hueThumb = new() { Width = 8, Height = HueH + 6, CornerRadius = new CornerRadius(3), BorderBrush = Brushes.White, BorderThickness = new Thickness(2), IsHitTestVisible = false };
    private readonly Canvas _square = new() { Width = SquareW, Height = SquareH, ClipToBounds = true, Cursor = Cursors.Cross };
    private readonly Canvas _hue = new() { Width = SquareW, Height = HueH + 6, Cursor = Cursors.Hand };
    private readonly Border _newSwatch = new() { Width = 56, Height = 28, CornerRadius = new CornerRadius(0, 8, 8, 0) };
    private readonly TextBox _hex = new() { Width = 110, FontFamily = new FontFamily("Consolas"), FontSize = 15, MaxLength = 7, HorizontalAlignment = HorizontalAlignment.Left };

    public Color Picked { get; private set; }

    public string PickedHex => $"#{Picked.R:X2}{Picked.G:X2}{Picked.B:X2}";

    public ColorPickerDialog(string title, Color start)
        : base(title, "Drag in the square and the color bar, type a hex code, or pick a swatch.", allowDelete: false, "Use color", width: 420)
    {
        HeaderGlyph = Ic.Palette;
        Picked = start;
        (_h, _s, _v) = ToHsv(start);

        // Saturation (left→right) and brightness (top→bottom) over the current hue
        var white = new Rectangle { Width = SquareW, Height = SquareH, Fill = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0) };
        var black = new Rectangle { Width = SquareW, Height = SquareH, Fill = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90) };
        _square.Children.Add(_hueFill);
        _square.Children.Add(white);
        _square.Children.Add(black);
        _svThumb.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 4, ShadowDepth = 0, Opacity = 0.6 };
        _square.Children.Add(_svThumb);
        _square.MouseLeftButtonDown += (_, e) => { _square.CaptureMouse(); PickSquare(e.GetPosition(_square)); };
        _square.MouseMove += (_, e) => { if (_square.IsMouseCaptured) PickSquare(e.GetPosition(_square)); };
        _square.MouseLeftButtonUp += (_, _) => _square.ReleaseMouseCapture();
        var squareFrame = new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, Child = _square, HorizontalAlignment = HorizontalAlignment.Left };
        squareFrame.Clip = new RectangleGeometry(new Rect(0, 0, SquareW, SquareH), 10, 10);
        AddField("Color", squareFrame);

        // Hue bar
        var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (int i = 0; i <= 6; i++) rainbow.GradientStops.Add(new GradientStop(FromHsv(i == 6 ? 359.9 : i * 60, 1, 1), i / 6.0));
        var bar = new Border { Width = SquareW, Height = HueH, CornerRadius = new CornerRadius(8), Background = rainbow };
        Canvas.SetTop(bar, 3);
        _hue.Children.Add(bar);
        _hueThumb.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 4, ShadowDepth = 0, Opacity = 0.6 };
        _hue.Children.Add(_hueThumb);
        _hue.MouseLeftButtonDown += (_, e) => { _hue.CaptureMouse(); PickHue(e.GetPosition(_hue).X); };
        _hue.MouseMove += (_, e) => { if (_hue.IsMouseCaptured) PickHue(e.GetPosition(_hue).X); };
        _hue.MouseLeftButtonUp += (_, _) => _hue.ReleaseMouseCapture();
        AddField("Hue", _hue);

        // Before/after + hex
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var oldSwatch = new Border { Width = 56, Height = 28, CornerRadius = new CornerRadius(8, 0, 0, 8), Background = new SolidColorBrush(start), ToolTip = "Current color", Cursor = Cursors.Hand };
        oldSwatch.MouseLeftButtonUp += (_, _) => SetColor(start);
        row.Children.Add(oldSwatch);
        row.Children.Add(_newSwatch.Also(s => s.ToolTip = "New color"));
        row.Children.Add(_hex.Also(h => h.Margin = new Thickness(14, 0, 0, 0)));
        _hex.TextChanged += (_, _) =>
        {
            if (_updating) return;
            if (TryParseHex(_hex.Text, out var c)) { (_h, _s, _v) = ToHsv(c); Picked = c; Refresh(updateHex: false); }
        };
        System.Windows.Automation.AutomationProperties.SetName(_hex, "Hex color");
        AddField("Before / after   ·   Hex", row);

        // Presets and recent
        AddField("Presets", Swatches(Presets));
        if (App.Settings.RecentColors.Count > 0) AddField("Recent", Swatches(App.Settings.RecentColors));

        Refresh();
    }

    private static readonly string[] Presets =
    [
        "#000000", "#3F3D4A", "#7A7789", "#B8B5C6", "#FFFFFF",
        "#E0483E", "#E8851A", "#F2C230", "#22A06B", "#14B8A6",
        "#2F7FD8", "#5B3FD9", "#9C5CFF", "#D45EAE", "#8B5A2B",
        "#FFD43B", "#A7F3D0", "#BFDBFE", "#FBCFE8", "#FED7AA",
    ];

    private WrapPanel Swatches(IEnumerable<string> hexes)
    {
        var wrap = new WrapPanel { MaxWidth = SquareW + 20, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var hex in hexes)
        {
            if (!TryParseHex(hex, out var c)) continue;
            var b = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 6, 6), Background = new SolidColorBrush(c), BorderThickness = new Thickness(1), Cursor = Cursors.Hand, ToolTip = hex };
            b.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
            b.MouseLeftButtonUp += (_, _) => SetColor(c);
            wrap.Children.Add(b);
        }
        return wrap;
    }

    public void SetColor(Color c)
    {
        (_h, _s, _v) = ToHsv(c);
        Picked = c;
        Refresh();
    }

    private void PickSquare(Point p)
    {
        _s = Math.Clamp(p.X / SquareW, 0, 1);
        _v = 1 - Math.Clamp(p.Y / SquareH, 0, 1);
        Picked = FromHsv(_h, _s, _v);
        Refresh();
    }

    private void PickHue(double x)
    {
        _h = Math.Clamp(x / SquareW, 0, 0.9999) * 360;
        Picked = FromHsv(_h, _s, _v);
        Refresh();
    }

    private void Refresh(bool updateHex = true)
    {
        _hueFill.Fill = new SolidColorBrush(FromHsv(_h, 1, 1));
        Canvas.SetLeft(_svThumb, _s * SquareW - 8);
        Canvas.SetTop(_svThumb, (1 - _v) * SquareH - 8);
        _svThumb.Stroke = _v < 0.45 || _s > 0.5 ? Brushes.White : Brushes.Black;
        Canvas.SetLeft(_hueThumb, _h / 360 * SquareW - 4);
        _newSwatch.Background = new SolidColorBrush(Picked);
        if (updateHex)
        {
            _updating = true;
            _hex.Text = PickedHex;
            _updating = false;
        }
    }

    protected override string? TrySave()
    {
        if (!TryParseHex(_hex.Text, out _)) return "Type a hex color like #5B3FD9.";
        App.Settings.AddRecentColor(PickedHex);
        return null;
    }

    // ===== Color math =====

    public static bool TryParseHex(string text, out Color color)
    {
        color = default;
        string t = text.Trim().TrimStart('#');
        if (t.Length == 3) t = string.Concat(t.Select(ch => $"{ch}{ch}"));
        if (t.Length == 8) t = t[2..]; // ignore alpha
        if (t.Length != 6 || !int.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v)) return false;
        color = Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    public static (double H, double S, double V) ToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = 0;
        if (d > 0)
        {
            if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
        }
        if (h < 0) h += 360;
        return (h, max == 0 ? 0 : d / max, max);
    }

    public static Color FromHsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    /// <summary>Shows the picker; returns the chosen color or null if cancelled.</summary>
    public static Color? Pick(string title, Color start)
    {
        var d = new ColorPickerDialog(title, start);
        return d.ShowDialog() == true ? d.Picked : null;
    }
}
