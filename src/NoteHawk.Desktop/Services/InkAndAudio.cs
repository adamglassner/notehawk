using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NoteHawk.Models;
using NoteHawk.Views;

namespace NoteHawk.Services;

/// <summary>
/// Drawings in a page. Each is a white sheet you draw on with a pen, highlighter or eraser. The strokes are kept in an
/// ink file (.isf) in the attachments folder, so they sync like attached files; the page stores only
/// "ink:{file}|{height}".
/// </summary>
public static class InkBlocks
{
    public const string Prefix = "ink:";
    public const double DefaultHeight = 280;

    public sealed record Info(string Stored, double Height);

    public static Info? Parse(string? tag)
    {
        if (tag == null || !tag.StartsWith(Prefix)) return null;
        var parts = tag[Prefix.Length..].Split('|');
        double h = parts.Length > 1 && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : DefaultHeight;
        return new Info(parts[0], Math.Clamp(h, 100, 2000));
    }

    public static string Tag(Info i) => $"{Prefix}{i.Stored}|{Math.Round(i.Height).ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>Adds an empty drawing after the caret and starts drawing.</summary>
    public static Border Insert(RichTextBox box)
    {
        var holder = new Border { Tag = Tag(new Info("", DefaultHeight)) };
        var view = new InkBlockView(holder);
        holder.Child = view;
        Embeds.InsertBlockAfterCaret(box, new BlockUIContainer(holder) { Margin = new Thickness(0, 6, 0, 6) });
        view.Dispatcher.BeginInvoke(() => view.StartDrawing(), DispatcherPriority.Loaded);
        return holder;
    }

    public static StrokeCollection Load(string stored)
    {
        if (stored.Length == 0 || Attachments.Bytes(stored) is not { } bytes) return [];
        try { using var ms = new MemoryStream(bytes); return new StrokeCollection(ms); }
        catch { return []; }
    }

    /// <summary>Saves strokes as an ink file. Returns its stored name ("" for an empty drawing).</summary>
    public static string Save(StrokeCollection strokes)
    {
        if (strokes.Count == 0) return "";
        using var ms = new MemoryStream();
        strokes.Save(ms, compress: true);
        var bytes = ms.ToArray();
        string stored = Convert.ToHexString(SHA256.HashData(bytes))[..24].ToLowerInvariant() + ".isf";
        Directory.CreateDirectory(Attachments.Folder);
        if (!File.Exists(Attachments.PathOf(stored))) File.WriteAllBytes(Attachments.PathOf(stored), bytes);
        return stored;
    }

    /// <summary>The drawing as a picture (white background, cropped to what's drawn), for print and export.</summary>
    public static BitmapSource? Render(string stored, out double width, out double height)
    {
        width = height = 0;
        var strokes = Load(stored);
        if (strokes.Count == 0) return null;
        var b = strokes.GetBounds();
        width = Math.Min(Math.Max(b.Right + 12, 40), 1400);
        height = Math.Min(Math.Max(b.Bottom + 12, 30), 2000);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            strokes.Draw(dc);
        }
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(width * 2), (int)Math.Ceiling(height * 2), 192, 192, PixelFormats.Pbgra32);
        bmp.Render(dv);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>The drawing as a PNG file in the temp folder (for Word and PDF export).</summary>
    public static string? RenderToFile(string stored, out double width, out double height)
    {
        var bmp = Render(stored, out width, out height);
        if (bmp == null) return null;
        string dir = Path.Combine(Path.GetTempPath(), "NoteHawk", "ink");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, Path.ChangeExtension(stored, ".png"));
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using (var fs = File.Create(path)) enc.Save(fs);
        return path;
    }
}

/// <summary>The drawing sheet inside a page: click to draw; pen colors, highlighter, eraser, undo, clear and a resize grip.</summary>
public sealed class InkBlockView : Border
{
    private static readonly (string Name, Color Color)[] Pens =
    [
        ("Black", Color.FromRgb(0x1F, 0x1F, 0x24)), ("Blue", Color.FromRgb(0x25, 0x63, 0xEB)), ("Red", Color.FromRgb(0xDC, 0x26, 0x26)),
        ("Green", Color.FromRgb(0x16, 0xA3, 0x4A)), ("Purple", Color.FromRgb(0x6D, 0x4A, 0xFF)),
    ];

    private readonly Border _holder;
    private readonly InkCanvas _canvas = new() { Background = Brushes.Transparent, EditingMode = InkCanvasEditingMode.None, ClipToBounds = true, Cursor = Cursors.Hand };
    private readonly Border _tools = new() { CornerRadius = new CornerRadius(10), Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
    private readonly Border _hint = new() { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private readonly List<ToggleButton> _toolButtons = [];
    private double _height;
    private bool _drawing;

    public InkCanvas Canvas => _canvas;
    public bool IsDrawing => _drawing;

    public InkBlockView(Border holder)
    {
        _holder = holder;
        var info = InkBlocks.Parse(holder.Tag as string) ?? new InkBlocks.Info("", InkBlocks.DefaultHeight);
        _height = info.Height;
        CornerRadius = new CornerRadius(12);
        BorderThickness = new Thickness(1);
        Background = Brushes.White; // a sheet of paper in light and dark mode, so ink colors read the same and print the same
        SetResourceReference(BorderBrushProperty, "Brush.Border");
        Height = _height;
        Margin = new Thickness(0, 2, 0, 2);
        System.Windows.Automation.AutomationProperties.SetName(this, "Drawing");

        _canvas.Strokes = InkBlocks.Load(info.Stored);
        _canvas.DefaultDrawingAttributes = Pen(Pens[0].Color);
        _canvas.StrokeCollected += (_, _) => Dirty();
        _canvas.StrokeErased += (_, _) => Dirty();
        _canvas.Strokes.StrokesChanged += (_, _) => Dirty();
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); Persist(); };

        _tools.Background = new SolidColorBrush(Color.FromArgb(0xF2, 0xF6, 0xF6, 0xF8));
        _tools.BorderBrush = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xE3));
        _tools.BorderThickness = new Thickness(1);
        _tools.Child = BuildTools();

        _hint.Background = new SolidColorBrush(Color.FromArgb(0xE6, 0xF0, 0xF0, 0xF4));
        _hint.Child = new TextBlock { Text = "Drawing · click to draw", FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x6B, 0x78)) };

        var grip = new Thumb { Height = 10, Cursor = Cursors.SizeNS, VerticalAlignment = VerticalAlignment.Bottom, Opacity = 0.01, ToolTip = "Drag to make the drawing taller or shorter" };
        grip.DragDelta += (_, e) => { _height = Math.Clamp(_height + e.VerticalChange, 100, 2000); Height = _height; };
        grip.DragCompleted += (_, _) => Persist();

        var grid = new Grid();
        grid.Children.Add(_canvas);
        grid.Children.Add(_hint);
        grid.Children.Add(_tools);
        grid.Children.Add(grip);
        Child = grid;
        UpdateHint();

        _canvas.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (_drawing || ReadOnly()) return;
            e.Handled = true;
            StartDrawing();
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && _drawing) { e.Handled = true; StopDrawing(); } };
        Unloaded += (_, _) => { if (_saveTimer.IsEnabled) { _saveTimer.Stop(); Persist(); } };
    }

    private UIElement BuildTools()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (name, color) in Pens)
        {
            var dot = new System.Windows.Shapes.Ellipse { Width = 16, Height = 16, Fill = new SolidColorBrush(color) };
            var b = Tool(dot, $"{name} pen", () => { _canvas.EditingMode = InkCanvasEditingMode.Ink; _canvas.DefaultDrawingAttributes = Pen(color); });
            row.Children.Add(b);
        }
        row.Children.Add(Tool(Icon(Ic.Highlighter, Color.FromRgb(0xCA, 0x8A, 0x04)), "Highlighter", () =>
        {
            _canvas.EditingMode = InkCanvasEditingMode.Ink;
            _canvas.DefaultDrawingAttributes = new DrawingAttributes { Color = Color.FromArgb(0xFF, 0xFA, 0xE0, 0x4D), Width = 14, Height = 14, IsHighlighter = true, StylusTip = StylusTip.Rectangle, FitToCurve = true };
        }));
        row.Children.Add(Tool(Icon(Ic.Eraser, Color.FromRgb(0x44, 0x44, 0x50)), "Eraser (erases whole strokes)", () => _canvas.EditingMode = InkCanvasEditingMode.EraseByStroke));
        row.Children.Add(new Border { Width = 1, Margin = new Thickness(4, 4, 4, 4), Background = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xE3)) });
        row.Children.Add(Plain(Ic.Undo, "Undo the last stroke", () => { if (_canvas.Strokes.Count > 0) _canvas.Strokes.RemoveAt(_canvas.Strokes.Count - 1); }));
        row.Children.Add(Plain(Ic.Delete, "Clear the drawing", () => _canvas.Strokes.Clear()));
        row.Children.Add(Plain(Ic.Check, "Done (Esc)", StopDrawing));
        ((ToggleButton)row.Children[0]).IsChecked = true;
        return row;
    }

    private static TextBlock Icon(string glyph, Color color) =>
        Ui.Icon(glyph, 15).Also(t => { t.Foreground = new SolidColorBrush(color); t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; });

    private ToggleButton Tool(UIElement content, string tip, Action pick)
    {
        var b = new ToggleButton { Content = content, Width = 30, Height = 30, Margin = new Thickness(1), ToolTip = tip, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Focusable = false, Style = Ui.S("InkToggleButton") };
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) =>
        {
            foreach (var t in _toolButtons) t.IsChecked = t == b;
            pick();
        };
        _toolButtons.Add(b);
        return b;
    }

    private static Button Plain(string glyph, string tip, Action click)
    {
        var b = new Button { Content = Icon(glyph, Color.FromRgb(0x44, 0x44, 0x50)), Width = 30, Height = 30, Margin = new Thickness(1), ToolTip = tip, Focusable = false, Style = Ui.S("InkToolButton") };
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    private static DrawingAttributes Pen(Color c) => new() { Color = c, Width = 2.6, Height = 2.6, FitToCurve = true, StylusTip = StylusTip.Ellipse };

    private bool ReadOnly()
    {
        DependencyObject? d = this;
        while (d != null)
        {
            if (d is RichTextBox box) return box.IsReadOnly;
            d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    public void StartDrawing()
    {
        if (ReadOnly()) return;
        _drawing = true;
        _canvas.EditingMode = InkCanvasEditingMode.Ink;
        _canvas.Cursor = Cursors.Pen;
        _tools.Visibility = Visibility.Visible;
        UpdateHint();
    }

    public void StopDrawing()
    {
        _drawing = false;
        _canvas.EditingMode = InkCanvasEditingMode.None;
        _canvas.Cursor = Cursors.Hand;
        _tools.Visibility = Visibility.Collapsed;
        if (_saveTimer.IsEnabled) { _saveTimer.Stop(); Persist(); }
        UpdateHint();
    }

    private void UpdateHint()
    {
        _hint.Visibility = _drawing ? Visibility.Collapsed : Visibility.Visible;
        ((TextBlock)_hint.Child).Text = _canvas.Strokes.Count == 0 ? "Empty drawing · click to draw" : "Drawing · click to draw";
    }

    private void Dirty()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Writes the strokes and updates the page.</summary>
    public void Persist()
    {
        string tag = InkBlocks.Tag(new InkBlocks.Info(InkBlocks.Save(_canvas.Strokes), _height));
        if (tag == _holder.Tag as string) return;
        _holder.Tag = tag;
        UpdateHint();
        Embeds.Touch(_holder);
    }
}

/// <summary>
/// Audio recordings in a page. The sound file is kept in the attachments folder (so it syncs); the page stores
/// "audio:{file}|{name}|{size}|{seconds}" and shows a player card.
/// </summary>
public static class AudioClips
{
    public const string Prefix = "audio:";

    public sealed record Info(string Stored, string Name, long Size, double Seconds);

    public static Info? Parse(string? tag)
    {
        if (tag == null || !tag.StartsWith(Prefix)) return null;
        var p = tag[Prefix.Length..].Split('|');
        if (p.Length < 4 || !long.TryParse(p[2], out var size)) return null;
        double.TryParse(p[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sec);
        return new Info(p[0], p[1], size, sec);
    }

    public static string Tag(Info i) => $"{Prefix}{i.Stored}|{i.Name.Replace("|", "_")}|{i.Size}|{Math.Round(i.Seconds, 1).ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>Puts a recording (a sound file) into the page after the caret.</summary>
    public static Border? Insert(RichTextBox box, string file, string name, double seconds)
    {
        if (Attachments.Save(file) is not { } saved) return null;
        var holder = new Border { Tag = Tag(new Info(saved.Stored, name, saved.Size, seconds)) };
        holder.Child = new AudioCard(holder);
        Embeds.InsertBlockAfterCaret(box, new BlockUIContainer(holder) { Margin = new Thickness(0, 4, 0, 4) });
        return holder;
    }

    public static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    /// <summary>Turns a WAV recording into a much smaller .m4a with Windows' own encoder. Null if Windows can't.</summary>
    public static async Task<string?> Compress(string wav)
    {
        try
        {
            string m4a = Path.ChangeExtension(wav, ".m4a");
            var src = await Windows.Storage.StorageFile.GetFileFromPathAsync(wav);
            var folder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(wav)!);
            var dst = await folder.CreateFileAsync(Path.GetFileName(m4a), Windows.Storage.CreationCollisionOption.ReplaceExisting);
            var profile = Windows.Media.MediaProperties.MediaEncodingProfile.CreateM4a(Windows.Media.MediaProperties.AudioEncodingQuality.Medium);
            var prepared = await new Windows.Media.Transcoding.MediaTranscoder().PrepareFileTranscodeAsync(src, dst, profile);
            if (!prepared.CanTranscode) return null;
            await prepared.TranscodeAsync();
            return new FileInfo(m4a).Length > 0 ? m4a : null;
        }
        catch { return null; }
    }
}

/// <summary>The player shown for a recording: play/pause, a seek bar and the time.</summary>
public sealed class AudioCard : Grid
{
    private readonly Border _card = new();
    private static MediaPlayer? _player;
    private static AudioCard? _playing;

    private readonly Border _holder;
    private readonly AudioClips.Info? _info;
    private readonly Button _play = new() { Width = 38, Height = 38, Margin = new Thickness(0, 0, 12, 0) };
    private readonly Slider _seek = new() { Minimum = 0, Maximum = 1, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _time = Ui.Text("", muted: true, size: 11.5);
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private bool _dragging;

    public AudioCard(Border holder)
    {
        _holder = holder;
        _info = AudioClips.Parse(holder.Tag as string);
        // As wide as the page allows, up to 460.
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 460 });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.0001, GridUnitType.Star) });
        _card.CornerRadius = new CornerRadius(12);
        _card.BorderThickness = new Thickness(1);
        _card.Padding = new Thickness(10, 8, 14, 8);
        _card.SetResourceReference(Border.BackgroundProperty, "Brush.Surface");
        _card.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
        Children.Add(_card);
        System.Windows.Automation.AutomationProperties.SetName(this, "Recording " + _info?.Name);

        _play.Style = Ui.S("PrimaryButton");
        _play.Padding = new Thickness(0);
        _play.Content = Ui.Icon(Ic.Play, 16);
        _play.ToolTip = "Play";
        System.Windows.Automation.AutomationProperties.SetName(_play, "Play recording");
        _play.Click += (_, _) => Toggle();

        var row = new DockPanel();
        DockPanel.SetDock(_play, Dock.Left);
        row.Children.Add(_play);
        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var top = new DockPanel();
        DockPanel.SetDock(_time, Dock.Right);
        top.Children.Add(_time);
        top.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { Ui.Icon(Ic.Mic, 13, "Brush.Accent").Also(i => i.Margin = new Thickness(0, 0, 6, 0)), Ui.Text(_info?.Name ?? "Recording", size: 13, weight: FontWeights.SemiBold).Also(t => t.TextTrimming = TextTrimming.CharacterEllipsis) },
        });
        right.Children.Add(top);
        right.Children.Add(_seek);
        row.Children.Add(right);
        _card.Child = row;
        ShowTime(0);

        _seek.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _dragging = true));
        _seek.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => { _dragging = false; SeekTo(_seek.Value); }));
        _seek.PreviewMouseLeftButtonUp += (_, _) => { if (!_dragging) SeekTo(_seek.Value); };
        _tick.Tick += (_, _) => Update();
        Unloaded += (_, _) => { if (_playing == this) Stop(); };

        if (_info != null)
        {
            var menu = new ContextMenu();
            var asFile = new Attachments.Info(_info.Stored, _info.Name + Path.GetExtension(_info.Stored), _info.Size);
            menu.Items.Add(NotesView.Item(Ic.Open, "Open in another app", () => Attachments.Open(asFile)));
            menu.Items.Add(NotesView.Item(Ic.Download, "Save a copy…", () => SaveCopy(asFile)));
            menu.Items.Add(NotesView.Item(Ic.Delete, "Remove from page", () => Remove(), danger: true));
            ContextMenu = menu;
        }
    }

    private double Length => _info?.Seconds > 0 ? _info.Seconds : _player?.NaturalDuration.HasTimeSpan == true && _playing == this ? _player.NaturalDuration.TimeSpan.TotalSeconds : 0;

    private void ShowTime(double at) => _time.Text = Length > 0 ? $"{AudioClips.Clock(at)} / {AudioClips.Clock(Length)}" : AudioClips.Clock(at);

    public void Toggle()
    {
        if (_info == null) return;
        if (_playing == this && _player != null)
        {
            if (_tick.IsEnabled) { _player.Pause(); _tick.Stop(); SetIcon(false); }
            else { _player.Play(); _tick.Start(); SetIcon(true); }
            return;
        }
        string path = Attachments.PathOf(_info.Stored);
        if (!File.Exists(path)) { Toaster.Show("This recording isn't on this PC yet. It arrives the next time NoteHawk syncs."); return; }
        _playing?.Stop();
        _player ??= new MediaPlayer();
        _player.MediaEnded += Ended;
        _player.MediaFailed += Failed;
        _player.Open(new Uri(path));
        _playing = this;
        if (_seek.Value > 0 && _seek.Value < 1 && Length > 0) _player.Position = TimeSpan.FromSeconds(_seek.Value * Length);
        _player.Play();
        _tick.Start();
        SetIcon(true);
    }

    private void Ended(object? s, EventArgs e) { if (_playing == this) { Stop(); _seek.Value = 0; ShowTime(0); } }
    private void Failed(object? s, ExceptionEventArgs e) { if (_playing == this) { Stop(); Toaster.Show("Couldn't play this recording on this PC."); } }

    public void Stop()
    {
        _tick.Stop();
        SetIcon(false);
        if (_playing != this || _player == null) return;
        _player.MediaEnded -= Ended;
        _player.MediaFailed -= Failed;
        _player.Stop();
        _player.Close();
        _playing = null;
    }

    private void SetIcon(bool playing)
    {
        _play.Content = Ui.Icon(playing ? Ic.Pause : Ic.Play, 16);
        _play.ToolTip = playing ? "Pause" : "Play";
    }

    private void Update()
    {
        if (_player == null || _playing != this || _dragging) return;
        double at = _player.Position.TotalSeconds;
        if (Length > 0) _seek.Value = Math.Clamp(at / Length, 0, 1);
        ShowTime(at);
    }

    private void SeekTo(double fraction)
    {
        if (Length <= 0) return;
        if (_playing == this && _player != null) _player.Position = TimeSpan.FromSeconds(fraction * Length);
        ShowTime(fraction * Length);
    }

    private static void SaveCopy(Attachments.Info info)
    {
        var bytes = Attachments.Bytes(info.Stored);
        if (bytes == null) { Toaster.Show("This recording isn't on this PC yet."); return; }
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = string.Concat(info.Name.Split(Path.GetInvalidFileNameChars())), Title = "Save a copy" };
        if (dlg.ShowDialog() != true) return;
        File.WriteAllBytes(dlg.FileName, bytes);
        Toaster.Show($"Saved {Path.GetFileName(dlg.FileName)}");
    }

    private void Remove()
    {
        Stop();
        if (_holder.Parent is BlockUIContainer block && block.SiblingBlocks is { } siblings)
        {
            Embeds.Touch(block);
            siblings.Remove(block);
        }
    }
}

/// <summary>Records from the microphone with Windows' built-in recorder (no extra software).</summary>
public static class Recorder
{
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern int mciSendString(string command, StringBuilder? result, int length, IntPtr callback);

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern bool mciGetErrorString(int error, StringBuilder text, int length);

    [DllImport("winmm.dll")]
    private static extern int waveInGetNumDevs();

    private const string Alias = "nhrec";
    private static readonly Stopwatch Clock = new();

    public static bool Recording { get; private set; }
    public static TimeSpan Elapsed => Clock.Elapsed;
    public static bool HasMicrophone { get { try { return waveInGetNumDevs() > 0; } catch { return false; } } }

    /// <summary>Starts recording. Returns an error message, or null when it started.</summary>
    public static string? Start()
    {
        if (Recording) return null;
        if (!HasMicrophone) return "No microphone was found. Plug one in (or turn it on in Windows Settings › Privacy › Microphone) and try again.";
        Send($"close {Alias}");
        string? err = Send($"open new type waveaudio alias {Alias}")
            ?? Send($"set {Alias} time format ms bitspersample 16 channels 1 samplespersec 22050 bytespersec 44100 alignment 2")
            ?? Send($"record {Alias}");
        if (err != null) { Send($"close {Alias}"); return "Couldn't start recording: " + err; }
        Recording = true;
        Clock.Restart();
        return null;
    }

    /// <summary>Stops and saves the recording as a WAV file. Returns the file, or null.</summary>
    public static string? Stop()
    {
        if (!Recording) return null;
        Clock.Stop();
        Recording = false;
        Send($"stop {Alias}");
        string dir = Path.Combine(Path.GetTempPath(), "NoteHawk", "recordings");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"rec-{DateTime.Now:yyyyMMdd-HHmmss}.wav");
        string? err = Send($"save {Alias} \"{path}\"");
        Send($"close {Alias}");
        return err == null && File.Exists(path) ? path : null;
    }

    public static void Cancel()
    {
        if (!Recording) return;
        Clock.Stop();
        Recording = false;
        Send($"stop {Alias}");
        Send($"close {Alias}");
    }

    private static string? Send(string command)
    {
        try
        {
            int code = mciSendString(command, null, 0, IntPtr.Zero);
            if (code == 0) return null;
            var sb = new StringBuilder(256);
            return mciGetErrorString(code, sb, sb.Capacity) ? sb.ToString() : $"error {code}";
        }
        catch (Exception e) { return e.Message; }
    }
}
