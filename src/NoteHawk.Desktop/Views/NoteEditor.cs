using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>
/// The page editor: formatting toolbar, title, date/notebook/tags line and a rich text body.
/// Changes save automatically (NoteStore.UpdateContent). Checklist lines start with ☐ / ☑; clicking the box ticks it.
/// </summary>
public sealed class NoteEditor : DockPanel
{
    public Note? Note { get; private set; }
    public RichTextBox Body { get; } = new();
    public TextBox TitleBox { get; } = new();

    private readonly TextBlock _meta = Ui.Text("", muted: true, size: 12.5);
    private readonly WrapPanel _chips = new();
    private readonly TextBlock _status = Ui.Text("", muted: true, size: 11.5);
    private readonly TextBlock _saved = Ui.Text("", muted: true, size: 11.5);
    private readonly Grid _empty = new();
    private readonly DockPanel _canvas = new() { MaxWidth = 820, Margin = new Thickness(48, 18, 48, 0) };
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(1.2) };
    private bool _loading;

    /// <summary>Raised when the title or text changes (the list updates its card).</summary>
    public event EventHandler? Edited;

    public NoteEditor()
    {
        SetResourceReference(BackgroundProperty, "Brush.Paper");
        LastChildFill = true;

        var format = BuildFormatBar();
        SetDock(format, Dock.Top);
        Children.Add(format);

        var status = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(24, 7, 24, 7) };
        status.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
        var statusRow = new DockPanel();
        var savedRow = new StackPanel { Orientation = Orientation.Horizontal };
        savedRow.Children.Add(Ui.Icon(Ic.CloudDone, 13, "Brush.TextMuted").Also(i => i.Margin = new Thickness(0, 0, 6, 0)));
        savedRow.Children.Add(_saved);
        SetDock(savedRow, Dock.Right);
        statusRow.Children.Add(savedRow);
        statusRow.Children.Add(_status);
        status.Child = statusRow;
        SetDock(status, Dock.Bottom);
        Children.Add(status);

        // Title
        TitleBox.FontSize = 32;
        TitleBox.FontWeight = FontWeights.Bold;
        TitleBox.SetResourceReference(Control.FontFamilyProperty, "DisplayFont");
        TitleBox.Style = BareTextBox();
        TitleBox.TextWrapping = TextWrapping.Wrap;
        TitleBox.MaxLength = 200;
        TitleBox.Tag = "Title";
        System.Windows.Automation.AutomationProperties.SetName(TitleBox, "Note title");
        TitleBox.TextChanged += (_, _) => Changed();
        TitleBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Down) { e.Handled = true; Body.Focus(); Body.CaretPosition = Body.Document.ContentStart; }
        };
        var titleHost = new Grid();
        var placeholder = Ui.Text("Untitled", muted: true, size: 32).Also(t => { t.FontWeight = FontWeights.Bold; t.IsHitTestVisible = false; t.Opacity = 0.5; t.Margin = new Thickness(2, 0, 0, 0); t.VerticalAlignment = VerticalAlignment.Top; });
        placeholder.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        TitleBox.TextChanged += (_, _) => placeholder.Visibility = TitleBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        titleHost.Children.Add(placeholder);
        titleHost.Children.Add(TitleBox);
        SetDock(titleHost, Dock.Top);
        _canvas.Children.Add(titleHost);

        var meta = new WrapPanel { Margin = new Thickness(2, 8, 0, 4) };
        meta.Children.Add(_meta.Also(t => t.Margin = new Thickness(0, 0, 14, 6)));
        meta.Children.Add(_chips);
        SetDock(meta, Dock.Top);
        _canvas.Children.Add(meta);
        var rule = Ui.Separator(vertical: false).Also(s => s.Margin = new Thickness(0, 6, 0, 10));
        SetDock(rule, Dock.Top);
        _canvas.Children.Add(rule);

        // Body
        Body.Background = Brushes.Transparent;
        Body.BorderThickness = new Thickness(0);
        Body.Padding = new Thickness(0);
        Body.FontSize = 15;
        Body.FontFamily = new FontFamily("Segoe UI");
        Body.AcceptsTab = true;
        Body.IsDocumentEnabled = true;
        Body.SetResourceReference(Control.ForegroundProperty, "Brush.Text");
        Body.SetResourceReference(TextBoxBase.CaretBrushProperty, "Brush.Text");
        Body.SetResourceReference(TextBoxBase.SelectionBrushProperty, "Brush.Accent");
        Body.Template = BareRichTemplate();
        Body.TextChanged += (_, _) => Changed();
        Body.PreviewMouseLeftButtonUp += Body_Click;
        Body.PreviewKeyDown += Body_KeyDown;
        DataObject.AddPastingHandler(Body, OnPaste);
        System.Windows.Automation.AutomationProperties.SetName(Body, "Note text");
        _canvas.Children.Add(Body); // fills the rest and scrolls

        var emptyStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        emptyStack.Children.Add(Ui.Icon(Ic.Note, 30, "Brush.Accent").Also(i => i.HorizontalAlignment = HorizontalAlignment.Center));
        emptyStack.Children.Add(Ui.Text("No page open", size: 16, weight: FontWeights.SemiBold).Also(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.Margin = new Thickness(0, 10, 0, 4); }));
        emptyStack.Children.Add(Ui.Text("Pick a page on the left, or make a new one.", muted: true).Also(t => t.HorizontalAlignment = HorizontalAlignment.Center));
        var make = new Button { Style = Ui.S("PrimaryButton"), Content = "New page", Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        make.Click += (_, _) => NewPageRequested?.Invoke(this, EventArgs.Empty);
        emptyStack.Children.Add(make);
        _empty.Children.Add(emptyStack);

        var host = new Grid();
        host.Children.Add(_canvas);
        host.Children.Add(_empty);
        Children.Add(host);

        _statusTimer.Tick += (_, _) => { _statusTimer.Stop(); _saved.Text = "Saved on this PC"; };
        Show(null);
    }

    /// <summary>The empty-state "New page" button.</summary>
    public event EventHandler? NewPageRequested;

    // ===== Loading and saving =====

    public void Show(Note? note)
    {
        Flush();
        Note = note;
        _loading = true;
        try
        {
            _canvas.Visibility = note == null ? Visibility.Collapsed : Visibility.Visible;
            _empty.Visibility = note == null ? Visibility.Visible : Visibility.Collapsed;
            IsEnabledToolbar(note != null);
            if (note == null) { _status.Text = ""; _saved.Text = ""; return; }

            TitleBox.Text = note.Title;
            Body.Document = LoadDocument(note.Xaml);
            Body.CaretPosition = Body.Document.ContentEnd;
            UpdateMeta();
            _saved.Text = "Saved on this PC";
            Body.ScrollToHome();
        }
        finally { _loading = false; }
    }

    public static FlowDocument LoadDocument(string xaml)
    {
        FlowDocument doc;
        try
        {
            doc = string.IsNullOrWhiteSpace(xaml) ? new FlowDocument(new Paragraph()) : (FlowDocument)XamlReader.Parse(xaml);
        }
        catch
        {
            doc = new FlowDocument(new Paragraph(new Run("(This page couldn't be read.)")));
        }
        // Colors, font and spacing come from the editor so pages follow light/dark mode.
        foreach (var dp in new[] { FlowDocument.ForegroundProperty, FlowDocument.BackgroundProperty, FlowDocument.FontFamilyProperty,
                                   FlowDocument.FontSizeProperty, FlowDocument.PagePaddingProperty, FlowDocument.ColumnWidthProperty,
                                   FlowDocument.TextAlignmentProperty, FlowDocument.LineHeightProperty })
            doc.ClearValue(dp);
        doc.PagePadding = new Thickness(0);
        doc.LineHeight = 24;
        if (doc.Blocks.Count == 0) doc.Blocks.Add(new Paragraph());
        return doc;
    }

    public static string SaveDocument(FlowDocument doc)
    {
        // PagePadding/LineHeight are editor settings, not part of the page.
        doc.ClearValue(FlowDocument.PagePaddingProperty);
        doc.ClearValue(FlowDocument.LineHeightProperty);
        try { return XamlWriter.Save(doc); }
        finally
        {
            doc.PagePadding = new Thickness(0);
            doc.LineHeight = 24;
        }
    }

    public static string PlainText(FlowDocument doc)
    {
        var sb = new StringBuilder();
        foreach (var p in AllParagraphs(doc.Blocks))
            sb.Append(new TextRange(p.ContentStart, p.ContentEnd).Text).Append('\n');
        return sb.ToString().TrimEnd('\n');
    }

    private static IEnumerable<Paragraph> AllParagraphs(BlockCollection blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case Paragraph p: yield return p; break;
                case List list:
                    foreach (var item in list.ListItems)
                        foreach (var p in AllParagraphs(item.Blocks)) yield return p;
                    break;
                case System.Windows.Documents.Section s:
                    foreach (var p in AllParagraphs(s.Blocks)) yield return p;
                    break;
            }
        }
    }

    private void Changed()
    {
        if (_loading || Note == null) return;
        _pending = true;
        _saved.Text = "Saving…";
        _flushTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(450), DispatcherPriority.Background, (_, _) => Flush(), Dispatcher);
        _flushTimer.Stop();
        _flushTimer.Start();
    }

    private DispatcherTimer? _flushTimer;
    private bool _pending;

    /// <summary>Copies the editor into the note (if anything changed) and schedules a save.</summary>
    public void Flush()
    {
        _flushTimer?.Stop();
        if (!_pending || Note == null) return;
        _pending = false;
        NoteStore.UpdateContent(Note, TitleBox.Text, SaveDocument(Body.Document), PlainText(Body.Document));
        UpdateMeta();
        _statusTimer.Stop();
        _statusTimer.Start();
        Edited?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateMeta()
    {
        if (Note == null) return;
        _meta.Text = Note.Created.ToString("dddd, MMMM d, yyyy   h:mm tt");
        _chips.Children.Clear();
        if (NoteStore.Locate(Note) is { } where)
            _chips.Children.Add(Ui.Chip($"{where.Book.Name} › {where.Section.Name}", Ic.Notebook).Also(c => c.Margin = new Thickness(0, 0, 6, 6)));
        foreach (var tag in Note.Tags) _chips.Children.Add(Ui.Chip(tag, Ic.Tag).Also(c => c.Margin = new Thickness(0, 0, 6, 6)));
        var addTag = new Button { Style = Ui.S("LinkButton"), Content = "+ Tag", Tag = "Adding tags", Margin = new Thickness(0, -4, 0, 2) };
        addTag.Click += (s, _) => Toaster.Soon(s);
        _chips.Children.Add(addTag);
        int tasks = NoteFormat.Tasks(Note.Text).Count(), open = NoteFormat.Tasks(Note.Text).Count(t => !t.Done);
        _status.Text = $"Edited {NoteFormat.Friendly(Note.Edited)}  ·  {Note.WordCount} words" + (tasks > 0 ? $"  ·  {open} of {tasks} tasks open" : "");
    }

    // ===== Checklists =====

    private void Body_Click(object sender, MouseButtonEventArgs e)
    {
        var pos = Body.GetPositionFromPoint(e.GetPosition(Body), snapToText: false);
        if (pos == null) return;
        foreach (var dir in new[] { LogicalDirection.Forward, LogicalDirection.Backward })
        {
            string run = pos.GetTextInRun(dir);
            if (run.Length == 0) continue;
            char c = dir == LogicalDirection.Forward ? run[0] : run[^1];
            if (c is not (NoteFormat.Open or NoteFormat.Done)) continue;
            var start = dir == LogicalDirection.Forward ? pos : pos.GetPositionAtOffset(-1, LogicalDirection.Backward);
            var end = start?.GetPositionAtOffset(1, LogicalDirection.Forward);
            if (start == null || end == null) return;
            new TextRange(start, end).Text = (c == NoteFormat.Open ? NoteFormat.Done : NoteFormat.Open).ToString();
            e.Handled = true;
            return;
        }
    }

    private static bool IsChecklist(Paragraph? p, out TextRange box)
    {
        box = null!;
        if (p == null) return false;
        var start = p.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
        string text = start.GetTextInRun(LogicalDirection.Forward);
        if (text.Length == 0 || text[0] is not (NoteFormat.Open or NoteFormat.Done)) return false;
        var end = start.GetPositionAtOffset(text.Length > 1 && text[1] == ' ' ? 2 : 1) ?? start;
        box = new TextRange(start, end);
        return true;
    }

    /// <summary>Checklist button: adds "☐ " to the start of the current line, or removes it.</summary>
    public void ToggleChecklist()
    {
        var p = Body.CaretPosition.Paragraph;
        if (p == null) return;
        if (IsChecklist(p, out var box)) box.Text = "";
        else p.ContentStart.GetInsertionPosition(LogicalDirection.Forward).InsertTextInRun(NoteFormat.Open + " ");
        Body.Focus();
    }

    private void Body_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        var p = Body.CaretPosition.Paragraph;
        if (!IsChecklist(p, out var box)) return;
        // Enter on an empty checklist line ends the list; otherwise the next line gets a box too.
        string rest = new TextRange(box.End, p!.ContentEnd).Text.Trim();
        if (rest.Length == 0)
        {
            box.Text = "";
            e.Handled = true;
            return;
        }
        Dispatcher.BeginInvoke(() =>
        {
            var next = Body.CaretPosition.Paragraph;
            if (next != null && next != p && !IsChecklist(next, out _))
            {
                next.ContentStart.GetInsertionPosition(LogicalDirection.Forward).InsertTextInRun(NoteFormat.Open + " ");
                Body.CaretPosition = next.ContentEnd.GetInsertionPosition(LogicalDirection.Backward);
            }
        }, DispatcherPriority.Input);
    }

    private void OnPaste(object sender, DataObjectPastingEventArgs e)
    {
        // Text from other apps and websites comes in as plain text, so it can't bring along colors that
        // would be unreadable in dark mode. Copying within NoteHawk keeps its formatting.
        if (e.DataObject.GetDataPresent(DataFormats.Xaml) || e.DataObject.GetDataPresent(DataFormats.XamlPackage)) return;
        if (e.DataObject.GetData(DataFormats.UnicodeText) is string text)
        {
            var plain = new DataObject();
            plain.SetData(DataFormats.UnicodeText, text);
            e.DataObject = plain;
        }
    }

    // ===== Toolbar =====

    private readonly List<Button> _tools = [];

    private void IsEnabledToolbar(bool on)
    {
        foreach (var b in _tools) b.IsEnabled = on;
    }

    private Button Cmd(string glyph, string tip, Action run)
    {
        var b = new Button { Style = Ui.S("BaseButton"), Padding = new Thickness(7), MinHeight = 32, MinWidth = 32, ToolTip = tip, Focusable = false };
        b.SetResourceReference(Control.ForegroundProperty, "Brush.Text");
        b.Content = Ui.Icon(glyph, 15);
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => { if (Note != null) { run(); Body.Focus(); } };
        _tools.Add(b);
        return b;
    }

    private Button Editing(string glyph, string tip, RoutedUICommand command) =>
        Cmd(glyph, tip, () => command.Execute(null, Body));

    private Button Menu(string label, double width, string tip, Func<IEnumerable<(string Label, Action Run, bool Checked)>> items)
    {
        var b = new Button { Style = Ui.S("BaseButton"), Width = width, Padding = new Thickness(10, 6, 8, 6), MinHeight = 32, HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = tip, Margin = new Thickness(1, 0, 1, 0), Focusable = false };
        var dock = new DockPanel();
        dock.Children.Add(Ui.Icon(Ic.ChevronDown, 10, "Brush.TextMuted").Also(i => SetDock(i, Dock.Right)));
        var text = Ui.Text(label, size: 13);
        dock.Children.Add(text);
        b.Content = dock;
        b.Click += (_, _) =>
        {
            if (Note == null) return;
            var (selStart, selEnd) = (Body.Selection.Start.GetPositionAtOffset(0)!, Body.Selection.End.GetPositionAtOffset(0)!);
            var menu = new ContextMenu { PlacementTarget = b, Placement = PlacementMode.Bottom };
            foreach (var (itemLabel, run, isChecked) in items())
            {
                var row = new DockPanel();
                row.Children.Add(Ui.Icon(Ic.Check, 11, "Brush.Accent").Also(i => { i.Width = 20; i.Opacity = isChecked ? 1 : 0; SetDock(i, Dock.Left); }));
                row.Children.Add(new TextBlock { Text = itemLabel });
                var mi = new MenuItem { Header = row };
                mi.Click += (_, _) => { Body.Focus(); Body.Selection.Select(selStart, selEnd); run(); };
                menu.Items.Add(mi);
            }
            menu.IsOpen = true;
        };
        _tools.Add(b);
        return b;
    }

    private static readonly (string Label, double Size, FontWeight Weight)[] Styles =
    [
        ("Normal text", 15, FontWeights.Normal),
        ("Heading 1", 26, FontWeights.Bold),
        ("Heading 2", 20, FontWeights.Bold),
        ("Heading 3", 17, FontWeights.SemiBold),
    ];

    private static readonly string[] Fonts = ["Segoe UI", "Calibri", "Arial", "Georgia", "Cambria", "Times New Roman", "Consolas", "Comic Sans MS"];
    private static readonly double[] Sizes = [10, 11, 12, 14, 15, 16, 18, 20, 24, 28, 32, 40];

    private static readonly (string Label, string Hex)[] TextColors =
    [
        ("Automatic", ""), ("Red", "#E0483E"), ("Orange", "#E8851A"), ("Green", "#22A06B"), ("Blue", "#2F7FD8"), ("Purple", "#7C5CFF"), ("Gray", "#8A8799"),
    ];

    private static readonly (string Label, string Hex)[] Highlights =
    [
        ("No highlight", ""), ("Yellow", "#66FFD43B"), ("Green", "#5534D399"), ("Blue", "#5560A5FA"), ("Pink", "#55F472B6"), ("Orange", "#55FB923C"),
    ];

    private UIElement BuildFormatBar()
    {
        var bar = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(20, 0, 20, 6) };
        bar.SetResourceReference(Border.BackgroundProperty, "Brush.Surface");
        bar.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
        var row = new WrapPanel();
        row.Children.Add(Editing(Ic.Undo, "Undo (Ctrl+Z)", ApplicationCommands.Undo));
        row.Children.Add(Editing(Ic.Redo, "Redo (Ctrl+Y)", ApplicationCommands.Redo));
        row.Children.Add(Ui.Separator());
        row.Children.Add(Menu("Style", 96, "Paragraph style", () => Styles.Select(s => (s.Label, (Action)(() => ApplyStyle(s.Size, s.Weight)), false))));
        row.Children.Add(Menu("Font", 96, "Font", () => Fonts.Select(f => (f, (Action)(() => Apply(TextElement.FontFamilyProperty, new FontFamily(f))), CurrentFont() == f))));
        row.Children.Add(Menu("Size", 66, "Font size", () => Sizes.Select(s => (s.ToString(), (Action)(() => Apply(TextElement.FontSizeProperty, s)), CurrentSize() == s))));
        row.Children.Add(Ui.Separator());
        row.Children.Add(Editing(Ic.Bold, "Bold (Ctrl+B)", EditingCommands.ToggleBold));
        row.Children.Add(Editing(Ic.Italic, "Italic (Ctrl+I)", EditingCommands.ToggleItalic));
        row.Children.Add(Editing(Ic.Underline, "Underline (Ctrl+U)", EditingCommands.ToggleUnderline));
        row.Children.Add(Cmd(Ic.Strike, "Strikethrough", ToggleStrike));
        row.Children.Add(ColorMenu(Ic.TextColor, "Text color", TextColors, hex => Apply(TextElement.ForegroundProperty, hex.Length == 0 ? DependencyProperty.UnsetValue : ToBrush(hex))));
        row.Children.Add(ColorMenu(Ic.Highlight, "Highlight", Highlights, hex => Apply(TextElement.BackgroundProperty, hex.Length == 0 ? DependencyProperty.UnsetValue : ToBrush(hex))));
        row.Children.Add(Ui.Separator());
        row.Children.Add(Editing(Ic.Bullets, "Bulleted list", EditingCommands.ToggleBullets));
        row.Children.Add(Editing(Ic.Numbers, "Numbered list", EditingCommands.ToggleNumbering));
        row.Children.Add(Cmd(Ic.Checked, "Checklist", ToggleChecklist));
        row.Children.Add(Editing(Ic.Indent, "Indent", EditingCommands.IncreaseIndentation));
        row.Children.Add(Ui.Separator());
        row.Children.Add(Ui.ToolButton("Links", Ic.Link, "Insert link (coming soon)"));
        row.Children.Add(Ui.ToolButton("Tables", Ic.Table, "Insert table (coming soon)"));
        row.Children.Add(Ui.ToolButton("Images", Ic.Image, "Insert image (coming soon)"));
        row.Children.Add(Ui.ToolButton("Attachments", Ic.Attach, "Attach a file (coming soon)"));
        row.Children.Add(Ui.ToolButton("Drawing and ink", Ic.Ink, "Draw (coming soon)"));
        row.Children.Add(Ui.ToolButton("Audio recording", Ic.Mic, "Record audio (coming soon)"));
        bar.Child = row;
        return bar;
    }

    private Button ColorMenu(string glyph, string tip, (string Label, string Hex)[] colors, Action<string> apply)
    {
        var b = Cmd(glyph, tip, () => { });
        b.Click += (_, _) =>
        {
            if (Note == null) return;
            var (selStart, selEnd) = (Body.Selection.Start.GetPositionAtOffset(0)!, Body.Selection.End.GetPositionAtOffset(0)!);
            var menu = new ContextMenu { PlacementTarget = b, Placement = PlacementMode.Bottom };
            foreach (var (label, hex) in colors)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var dot = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 10, 0), BorderThickness = new Thickness(1) };
                dot.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
                if (hex.Length > 0) dot.Background = ToBrush(hex);
                row.Children.Add(dot);
                row.Children.Add(new TextBlock { Text = label });
                var mi = new MenuItem { Header = row };
                mi.Click += (_, _) => { Body.Focus(); Body.Selection.Select(selStart, selEnd); apply(hex); };
                menu.Items.Add(mi);
            }
            menu.IsOpen = true;
        };
        return b;
    }

    private static SolidColorBrush ToBrush(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    private void Apply(DependencyProperty property, object value)
    {
        if (value != DependencyProperty.UnsetValue)
        {
            // With nothing selected this sets the formatting for what's typed next.
            Body.Selection.ApplyPropertyValue(property, value);
            return;
        }
        // "Automatic" / "No highlight": clear it from the selected text (or the current line).
        TextRange range = Body.Selection.IsEmpty && Body.CaretPosition.Paragraph is { } p
            ? new TextRange(p.ContentStart, p.ContentEnd)
            : new TextRange(Body.Selection.Start, Body.Selection.End);
        foreach (var para in AllParagraphs(Body.Document.Blocks))
        {
            if (para.ContentEnd.CompareTo(range.Start) < 0 || para.ContentStart.CompareTo(range.End) > 0) continue;
            foreach (var inline in para.Inlines)
                if (inline.ContentEnd.CompareTo(range.Start) >= 0 && inline.ContentStart.CompareTo(range.End) <= 0) inline.ClearValue(property);
        }
    }

    private void ApplyStyle(double size, FontWeight weight)
    {
        var start = Body.Selection.Start.Paragraph ?? Body.CaretPosition.Paragraph;
        var end = Body.Selection.End.Paragraph ?? start;
        if (start == null) return;
        foreach (var p in AllParagraphs(Body.Document.Blocks).SkipWhile(p => p != start))
        {
            p.FontSize = size;
            p.FontWeight = weight;
            p.Margin = size > 15 ? new Thickness(0, 12, 0, 4) : new Thickness(0, 0, 0, 0);
            foreach (var inline in p.Inlines) { inline.ClearValue(TextElement.FontSizeProperty); inline.ClearValue(TextElement.FontWeightProperty); }
            if (p == end) break;
        }
    }

    private void ToggleStrike()
    {
        var current = Body.Selection.GetPropertyValue(Inline.TextDecorationsProperty);
        bool on = current is TextDecorationCollection d && d.Any(x => x.Location == TextDecorationLocation.Strikethrough);
        Body.Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, on ? new TextDecorationCollection() : TextDecorations.Strikethrough);
    }

    private string? CurrentFont() => (Body.Selection.GetPropertyValue(TextElement.FontFamilyProperty) as FontFamily)?.Source;

    private double? CurrentSize() => Body.Selection.GetPropertyValue(TextElement.FontSizeProperty) is double d ? d : null;

    // ===== Templates =====

    private static Style BareTextBox()
    {
        var style = new Style(typeof(TextBox));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("Brush.Text")));
        style.Setters.Add(new Setter(TextBoxBase.CaretBrushProperty, new DynamicResourceExtension("Brush.Text")));
        style.Setters.Add(new Setter(TextBoxBase.SelectionBrushProperty, new DynamicResourceExtension("Brush.Accent")));
        var t = new ControlTemplate(typeof(TextBox));
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        host.SetValue(FocusableProperty, false);
        t.VisualTree = host;
        style.Setters.Add(new Setter(Control.TemplateProperty, t));
        return style;
    }

    private static ControlTemplate BareRichTemplate()
    {
        var t = new ControlTemplate(typeof(RichTextBox));
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        host.SetValue(ScrollViewer.PaddingProperty, new Thickness(0, 0, 8, 60));
        host.SetValue(FocusableProperty, false);
        t.VisualTree = host;
        return t;
    }
}
