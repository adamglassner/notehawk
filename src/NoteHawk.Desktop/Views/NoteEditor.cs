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
public sealed partial class NoteEditor : DockPanel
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
        _find = new FindBar(Body, Changed);
        SetDock(_find, Dock.Top);
        Children.Add(_find);
        SetDock(_recBar, Dock.Top);
        Children.Add(_recBar);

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
        SetDock(_orphanBar, Dock.Top);
        _canvas.Children.Add(_orphanBar);

        // Body
        Body.Background = Brushes.Transparent;
        Body.BorderThickness = new Thickness(0);
        Body.Padding = new Thickness(0);
        Body.FontSize = App.Settings.EditorFontSize;
        Body.FontFamily = new FontFamily(App.Settings.EditorFont);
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
        Body.AllowDrop = true;
        Body.PreviewDragOver += (_, e) =>
        {
            if (!_readOnly && e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Any(File.Exists)) { e.Effects = DragDropEffects.Copy; e.Handled = true; }
        };
        Body.PreviewDrop += (_, e) =>
        {
            if (_readOnly || e.Data.GetData(DataFormats.FileDrop) is not string[] files || !files.Any(File.Exists)) return;
            e.Handled = true;
            var pos = Body.GetPositionFromPoint(e.GetPosition(Body), snapToText: true);
            if (pos != null) Body.CaretPosition = pos;
            // Pictures go in as pictures; any other file becomes an attachment card.
            foreach (var f in files.Where(f => File.Exists(f) && ImageStore.IsImageFile(f))) InsertImageFile(f);
            AttachFiles(files.Where(f => File.Exists(f) && !ImageStore.IsImageFile(f)).ToList());
        };
        System.Windows.Automation.AutomationProperties.SetName(Body, "Note text");
        // Its own adorner layer, for the TaskHawk tags drawn after linked lines (and so screenshots include them).
        _canvas.Children.Add(new AdornerDecorator { Child = Body }); // fills the rest and scrolls

        var emptyStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        emptyStack.Children.Add(Ui.Icon(Ic.Note, 30, "Brush.Accent").Also(i => i.HorizontalAlignment = HorizontalAlignment.Center));
        emptyStack.Children.Add(Ui.Text("No page open", size: 16, weight: FontWeights.SemiBold).Also(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.Margin = new Thickness(0, 10, 0, 4); }));
        emptyStack.Children.Add(Ui.Text("Pick a page on the left, or make a new one.", muted: true).Also(t => t.HorizontalAlignment = HorizontalAlignment.Center));
        var make = new Button { Style = Ui.S("PrimaryButton"), Content = "New page", Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        make.Click += (_, _) => NewPageRequested?.Invoke(this, EventArgs.Empty);
        emptyStack.Children.Add(make);
        _empty.Children.Add(emptyStack);

        // "Linked from" strip, above the status line
        SetDock(_backlinks, Dock.Bottom);
        Children.Add(_backlinks);

        var host = new Grid();
        host.ColumnDefinitions.Add(new ColumnDefinition());
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        host.Children.Add(_canvas);
        host.Children.Add(_empty);
        host.Children.Add(BuildOutlinePanel().At(1));
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _comments = new CommentsPanel(this);
        host.Children.Add(_comments.At(2));
        Children.Add(host);
        Body.PreviewTextInput += (_, e) => { if (e.Text == "]") Dispatcher.BeginInvoke(ConvertWikiLink, DispatcherPriority.Input); };
        Body.TextChanged += (_, _) => { if (!_loading) RefreshOutlineSoon(); };

        _statusTimer.Tick += (_, _) => { _statusTimer.Stop(); _saved.Text = SavedText; };
        PageStyleChanged += OnPageStyleChanged;
        App.ThemeChanged += OnPageStyleChanged;
        Unloaded += (_, _) => { PageStyleChanged -= OnPageStyleChanged; App.ThemeChanged -= OnPageStyleChanged; };
        Loaded += (_, _) => { PageStyleChanged -= OnPageStyleChanged; App.ThemeChanged -= OnPageStyleChanged; PageStyleChanged += OnPageStyleChanged; App.ThemeChanged += OnPageStyleChanged; ApplyPageStyle(); };
        SetUpTaskHawk();
        SetUpExtras();
        Show(null);
    }

    /// <summary>The empty-state "New page" button.</summary>
    public event EventHandler? NewPageRequested;

    // ===== Loading and saving =====

    public void Show(Note? note)
    {
        if (Recorder.Recording && note != Note) StopRecording(); // the recording goes into the page it was started on
        Flush();
        // Leaving a page with removed linked items unanswered: keep their tasks in TaskHawk.
        if (Note != null && Note != note && Note.TaskLinks.Any(l => l.Orphan)) TaskHawkLink.ResolveOrphans(Note, deleteTasks: false);
        Note = note;
        _comments?.Show(note);
        _loading = true;
        try
        {
            _canvas.Visibility = note == null ? Visibility.Collapsed : Visibility.Visible;
            _empty.Visibility = note == null ? Visibility.Visible : Visibility.Collapsed;
            IsEnabledToolbar(note != null);
            if (note == null) { _status.Text = ""; _saved.Text = ""; return; }

            TitleBox.Text = note.Title;
            _folds.Clear();
            Body.Document = LoadDocument(note.Xaml);
            ApplyPageStyle();
            HookImages();
            HookLinks();
            RestoreFolds();
            RefreshOutline();
            Body.CaretPosition = Body.Document.ContentEnd;
            UpdateMeta();
            _saved.Text = SavedText;
            Body.ScrollToHome();
        }
        finally { _loading = false; RefreshTaskHawk(); }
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
        doc.LineHeight = LineHeight;
        if (doc.Blocks.Count == 0) doc.Blocks.Add(new Paragraph());
        ImageStore.Rehydrate(doc);
        Embeds.Rehydrate(doc);
        return doc;
    }

    public static string SaveDocument(FlowDocument doc)
    {
        // PagePadding/LineHeight are editor settings, not part of the page.
        var paper = doc.ReadLocalValue(FlowDocument.BackgroundProperty);
        doc.ClearValue(FlowDocument.PagePaddingProperty);
        doc.ClearValue(FlowDocument.LineHeightProperty);
        doc.ClearValue(FlowDocument.BackgroundProperty);
        try { return ImageStore.WithoutSources(doc, () => Embeds.WithoutCards(doc, () => XamlWriter.Save(doc))); }
        finally
        {
            doc.PagePadding = new Thickness(0);
            doc.LineHeight = LineHeight;
            if (paper != DependencyProperty.UnsetValue) doc.Background = (Brush)paper;
        }
    }

    // ===== Page style (Settings › Page style) =====

    /// <summary>Raised when the default font or page style changes in Settings.</summary>
    public static event EventHandler? PageStyleChanged;

    public static void RaisePageStyleChanged() => PageStyleChanged?.Invoke(null, EventArgs.Empty);

    /// <summary>Line height for the default text size and line spacing.</summary>
    public static double LineHeight => Math.Round(App.Settings.EditorFontSize * App.Settings.LineSpacing switch { "compact" => 1.35, "relaxed" => 1.95, _ => 1.6 });

    public static double PageMaxWidth => App.Settings.PageWidth switch { "wide" => 1100, "full" => double.PositiveInfinity, _ => 820 };

    private void OnPageStyleChanged(object? sender, EventArgs e) => ApplyPageStyle();

    public void ApplyPageStyle()
    {
        Body.FontFamily = new FontFamily(App.Settings.EditorFont);
        Body.FontSize = App.Settings.EditorFontSize;
        _canvas.MaxWidth = PageMaxWidth;
        SpellCheck.SetIsEnabled(Body, App.Settings.SpellCheck && !_readOnly);
        if (Body.Document is { } doc)
        {
            doc.LineHeight = LineHeight;
            doc.Background = Paper(App.Settings.PagePaper, LineHeight);
        }
    }

    /// <summary>Plain, lined or grid paper (drawn behind the text, scrolling with it).</summary>
    public static Brush Paper(string kind, double lineHeight)
    {
        if (kind is not ("lined" or "grid")) return Brushes.Transparent;
        var line = Application.Current.TryFindResource("Brush.Border") is SolidColorBrush b ? b.Color : Color.FromRgb(0xDD, 0xDD, 0xE5);
        var pen = new Pen(new SolidColorBrush(line), 1);
        pen.Freeze();
        double h = lineHeight;
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, h, h))));
        group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(0, h - 0.5), new Point(h, h - 0.5))));
        if (kind == "grid") group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(h - 0.5, 0), new Point(h - 0.5, h))));
        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile, Stretch = Stretch.None,
            Viewport = new Rect(0, 0, h, h), ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, h, h), ViewboxUnits = BrushMappingMode.Absolute,
        };
        brush.Freeze();
        return brush;
    }

    public static string PlainText(FlowDocument doc)
    {
        var sb = new StringBuilder();
        foreach (var p in AllParagraphs(doc.Blocks))
            sb.Append(new TextRange(p.ContentStart, p.ContentEnd).Text).Append('\n');
        sb.Append(Embeds.SearchText(doc));
        return sb.ToString().TrimEnd('\n');
    }

    internal static IEnumerable<Paragraph> AllParagraphs(IEnumerable<Block> blocks)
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
                case Table t:
                    foreach (var g in t.RowGroups) foreach (var r in g.Rows) foreach (var c in r.Cells) foreach (var p in AllParagraphs(c.Blocks)) yield return p;
                    break;
            }
        }
    }

    private void Changed()
    {
        if (_loading || Note == null) return;
        _pending = true;
        _touch = true;
        _saved.Text = "Saving…";
        _flushTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(450), DispatcherPriority.Background, (_, _) => Flush(), Dispatcher);
        _flushTimer.Stop();
        _flushTimer.Start();
    }

    private DispatcherTimer? _flushTimer;
    private bool _pending, _touch;

    /// <summary>TaskHawk linking changed the page (an item's id, or a checkmark from TaskHawk): save it.</summary>
    public void SaveFromLink(bool touch)
    {
        if (Note == null) return;
        _pending = true;
        _touch |= touch;
        Flush();
    }

    /// <summary>Copies the editor into the note (if anything changed) and schedules a save.</summary>
    public void Flush()
    {
        _flushTimer?.Stop();
        if (!_pending || Note == null) return;
        _pending = false;
        var (xaml, text) = Serialize();
        NoteStore.UpdateContent(Note, TitleBox.Text, xaml, text, _touch);
        _touch = false;
        TaskHawkLink.SyncSoon();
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
        foreach (var tag in Note.Tags) _chips.Children.Add(TagChip(tag));
        if (TaskHawkChip() is { } th) _chips.Children.Add(th);
        var addTag = new Button { Style = Ui.S("LinkButton"), Content = "+ Tag", Margin = new Thickness(0, -4, 0, 2), ToolTip = "Add a tag (use / to nest, like Projects/NoteHawk)" };
        addTag.Click += (_, _) => ShowTagPopup(addTag);
        System.Windows.Automation.AutomationProperties.SetName(addTag, "Add tag");
        if (!_readOnly) _chips.Children.Add(addTag);
        UpdateBacklinks();
        int tasks = NoteFormat.Tasks(Note.Text).Count(), open = NoteFormat.Tasks(Note.Text).Count(t => !t.Done);
        _status.Text = $"Edited {NoteFormat.Friendly(Note.Edited)}  ·  {Note.WordCount} words" + (tasks > 0 ? $"  ·  {open} of {tasks} tasks open" : "");
    }

    // ===== Checklists =====

    private void Body_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not Image && SelectedImage != null) Select(null);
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
        if (ExtrasKeyDown(e)) return;
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; ShowLinkDialog(); return; }
        if (SelectedImage is Image selected)
        {
            switch (e.Key)
            {
                case Key.Delete or Key.Back: e.Handled = true; RemoveSelectedImage(); return;
                case Key.OemPlus or Key.Add: e.Handled = true; ImageStore.Resize(selected, selected.Width * 1.15); Changed(); return;
                case Key.OemMinus or Key.Subtract: e.Handled = true; ImageStore.Resize(selected, selected.Width / 1.15); Changed(); return;
                case Key.Escape: e.Handled = true; Select(null); return;
                default: Select(null); break;
            }
        }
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
        // Pictures: copied images and copied image files become pictures in the page.
        bool hasText = e.DataObject.GetDataPresent(DataFormats.UnicodeText);
        if (!hasText && e.DataObject.GetData(DataFormats.FileDrop) is string[] files && files.Any(ImageStore.IsImageFile))
        {
            e.CancelCommand();
            foreach (var f in files.Where(ImageStore.IsImageFile)) InsertImageFile(f);
            return;
        }
        if (!hasText && e.DataObject.GetDataPresent(DataFormats.Bitmap) && Clipboard.ContainsImage() && Clipboard.GetImage() is { } bitmap)
        {
            e.CancelCommand();
            InsertImage(ImageStore.Save(bitmap));
            return;
        }
        if (e.DataObject.GetDataPresent(DataFormats.Xaml) || e.DataObject.GetDataPresent(DataFormats.XamlPackage))
        {
            // Copying within NoteHawk: keep formatting, and make sure pasted pictures show.
            Dispatcher.BeginInvoke(() => { ImageStore.Rehydrate(Body.Document); HookImages(); HookLinks(); }, DispatcherPriority.Background);
            return;
        }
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
        foreach (var b in _tools) b.IsEnabled = on && !_readOnly;
    }

    private bool _readOnly;

    private static string SavedText => SyncService.IsConnected ? "Saved · " + SyncService.StatusText : "Saved on this PC";

    /// <summary>View-only shared notebooks: the page can be read and copied but not changed.</summary>
    public bool ReadOnly
    {
        get => _readOnly;
        set
        {
            _readOnly = value;
            Body.IsReadOnly = value;
            SpellCheck.SetIsEnabled(Body, App.Settings.SpellCheck && !value);
            TitleBox.IsReadOnly = value;
            IsEnabledToolbar(Note != null);
        }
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
        row.Children.Add(ColorMenu(Ic.TextColor, "Text color", TextColors, hex => Apply(TextElement.ForegroundProperty, hex.Length == 0 ? DependencyProperty.UnsetValue : ToBrush(hex)), alpha: null));
        row.Children.Add(ColorMenu(Ic.Highlight, "Highlight", Highlights, hex => Apply(TextElement.BackgroundProperty, hex.Length == 0 ? DependencyProperty.UnsetValue : ToBrush(hex)), alpha: 0x66));
        row.Children.Add(Ui.Separator());
        row.Children.Add(Editing(Ic.Bullets, "Bulleted list", EditingCommands.ToggleBullets));
        row.Children.Add(Editing(Ic.Numbers, "Numbered list", EditingCommands.ToggleNumbering));
        row.Children.Add(Cmd(Ic.Checked, "Checklist", ToggleChecklist));
        row.Children.Add(Editing(Ic.Indent, "Indent", EditingCommands.IncreaseIndentation));
        row.Children.Add(Ui.Separator());
        row.Children.Add(Cmd(Ic.AlignLeft, "Align left (Ctrl+L). With a picture selected, moves it left", () => Align(TextAlignment.Left)));
        row.Children.Add(Cmd(Ic.AlignCenter, "Center (Ctrl+E). With a picture selected, centers it", () => Align(TextAlignment.Center)));
        row.Children.Add(Cmd(Ic.AlignRight, "Align right (Ctrl+R). With a picture selected, moves it right", () => Align(TextAlignment.Right)));
        row.Children.Add(Cmd(Ic.AlignJustify, "Justify (Ctrl+J)", () => Align(TextAlignment.Justify)));
        row.Children.Add(Ui.Separator());
        row.Children.Add(Cmd(Ic.ImageAdd, "Insert picture (you can also paste or drag one in)", PickImage));
        row.Children.Add(Cmd(Ic.Link, "Link to a page or web address (Ctrl+K). Tip: type [[Page name]]", ShowLinkDialog));
        row.Children.Add(DropCmd(Ic.Table, "Table: insert one, or change the table you're in", () => TableUi.Menu(Body, Changed)));
        row.Children.Add(Cmd(Ic.Attach, "Attach files (or drag them onto the page)", PickAttachments));
        row.Children.Add(DropCmd(Ic.CodeBlock, "Code block", CodeMenu));
        row.Children.Add(Cmd(Ic.Math, "Equation, like x^2 + y^2 = r^2", InsertMath));
        row.Children.Add(Ui.Separator());
        row.Children.Add(Cmd(Ic.Header, "Outline: headings in this page; jump to them and fold sections", ToggleOutline));
        row.Children.Add(Cmd(Ic.Ink, "Drawing: draw or write by hand with a pen, highlighter and eraser", () => InsertDrawing()));
        row.Children.Add(Cmd(Ic.Mic, "Record audio into this page", ToggleRecording));
        row.Children.Add(Cmd(Ic.Comment, "Comments (Ctrl+Alt+M): comment on what's selected, or on the page", CommentOnSelection));
        bar.Child = row;
        return bar;
    }

    private Button ColorMenu(string glyph, string tip, (string Label, string Hex)[] colors, Action<string> apply, byte? alpha)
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
            foreach (var recent in App.Settings.RecentColors.Take(6))
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var dot = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 10, 0), Background = ToBrush(recent) };
                row.Children.Add(dot);
                row.Children.Add(new TextBlock { Text = recent });
                var mi = new MenuItem { Header = row, ToolTip = "Recent color" };
                string hex = alpha is byte a ? $"#{a:X2}{recent.TrimStart('#')}" : recent;
                mi.Click += (_, _) => { Body.Focus(); Body.Selection.Select(selStart, selEnd); apply(hex); };
                menu.Items.Add(mi);
            }
            var more = NotesView.Item(Ic.Palette, "More colors…", () =>
            {
                var current = Body.Selection.GetPropertyValue(alpha == null ? TextElement.ForegroundProperty : TextElement.BackgroundProperty) as SolidColorBrush;
                var start = current?.Color ?? (alpha == null ? Color.FromRgb(0x5B, 0x3F, 0xD9) : Color.FromRgb(0xFF, 0xD4, 0x3B));
                start.A = 255;
                if (ColorPickerDialog.Pick(tip, start) is Color c)
                {
                    Body.Focus();
                    Body.Selection.Select(selStart, selEnd);
                    apply(alpha is byte a ? $"#{a:X2}{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.R:X2}{c.G:X2}{c.B:X2}");
                }
            });
            menu.Items.Add(new Separator());
            menu.Items.Add(more);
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

    // ===== Alignment =====

    /// <summary>Aligns the selected picture if one is selected, otherwise the selected paragraphs.</summary>
    public void Align(TextAlignment alignment)
    {
        if (SelectedImage is Image img && alignment != TextAlignment.Justify)
        {
            var layout = LayoutFor(ImageStore.LayoutOf(img), alignment);
            ImageStore.ChangeLayout(Body, img, layout);
            ShowImageBar(img);
            Changed();
            return;
        }
        Body.Selection.ApplyPropertyValue(Paragraph.TextAlignmentProperty, alignment);
        Changed();
    }

    /// <summary>Wrapped pictures stay wrapped (on the chosen side); others move to their own line.</summary>
    private static ImageLayout LayoutFor(ImageLayout current, TextAlignment alignment) => (current, alignment) switch
    {
        (ImageLayout.WrapLeft or ImageLayout.WrapRight, TextAlignment.Right) => ImageLayout.WrapRight,
        (ImageLayout.WrapLeft or ImageLayout.WrapRight, _) => ImageLayout.WrapLeft,
        (_, TextAlignment.Center) => ImageLayout.Center,
        (_, TextAlignment.Right) => ImageLayout.Right,
        _ => ImageLayout.Left,
    };

    // ===== Pictures =====

    public Image? SelectedImage { get; private set; }
    private Popup? _imageBar;

    private void PickImage()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Insert picture",
            Filter = "Pictures|" + string.Join(";", ImageStore.Extensions.Select(e => "*" + e)) + "|All files|*.*",
            Multiselect = true,
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        foreach (var f in dlg.FileNames) InsertImageFile(f);
    }

    public Image? InsertImageFile(string file)
    {
        try { return InsertImage(ImageStore.SaveFile(file)); }
        catch (Exception ex) { Toaster.Show($"Couldn't add {Path.GetFileName(file)}: {ex.Message}"); return null; }
    }

    public Image InsertImage(string name, ImageLayout layout = ImageLayout.Center)
    {
        var img = ImageStore.Insert(Body, name, layout, Math.Min(ImageStore.DefaultWidth, Math.Max(120, Body.ActualWidth - 40)));
        Hook(img);
        Changed();
        return img;
    }

    /// <summary>Makes every picture in the page clickable (select it to change its layout and size).</summary>
    private void HookImages()
    {
        foreach (var img in ImageStore.AllImages(Body.Document)) Hook(img);
    }

    private void Hook(Image img)
    {
        img.Cursor = Cursors.Hand;
        img.MouseLeftButtonDown -= Image_Click;
        img.MouseLeftButtonDown += Image_Click;
        img.ToolTip = "Click for picture options";
    }

    private void Image_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Image img) return;
        e.Handled = true;
        Select(img);
    }

    public void Select(Image? img)
    {
        if (SelectedImage != null) SelectedImage.Effect = null;
        SelectedImage = img;
        if (img == null) { if (_imageBar != null) _imageBar.IsOpen = false; return; }
        img.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = ((SolidColorBrush)FindResource("Brush.Accent")).Color, BlurRadius = 12, ShadowDepth = 0, Opacity = 0.9 };
        ShowImageBar(img);
    }

    private void ShowImageBar(Image img)
    {
        _imageBar ??= new Popup { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Top, VerticalOffset = -6, PopupAnimation = PopupAnimation.Fade };
        _imageBar.Closed -= ImageBarClosed;
        _imageBar.Closed += ImageBarClosed;
        _imageBar.PlacementTarget = img;
        var layout = ImageStore.LayoutOf(img);

        var bar = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(8) };
        bar.SetResourceReference(Border.BackgroundProperty, "Brush.Surface");
        bar.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
        bar.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.22 };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(LayoutButton(img, Ic.Note, "In line with text", ImageLayout.Inline, layout));
        row.Children.Add(Ui.Separator());
        row.Children.Add(LayoutButton(img, Ic.BlockLeft, "Own line, left", ImageLayout.Left, layout));
        row.Children.Add(LayoutButton(img, Ic.BlockCenter, "Own line, centered", ImageLayout.Center, layout));
        row.Children.Add(LayoutButton(img, Ic.BlockRight, "Own line, right", ImageLayout.Right, layout));
        row.Children.Add(Ui.Separator());
        row.Children.Add(LayoutButton(img, Ic.TextWrap, "Text wraps on the right (picture left)", ImageLayout.WrapLeft, layout, mirrored: false));
        row.Children.Add(LayoutButton(img, Ic.TextWrap, "Text wraps on the left (picture right)", ImageLayout.WrapRight, layout, mirrored: true));
        row.Children.Add(Ui.Separator());
        foreach (var (label, fraction) in new[] { ("S", 0.25), ("M", 0.45), ("L", 0.7), ("Full", 1.0) })
        {
            var b = new Button { Style = Ui.S("BaseButton"), Content = label, Padding = new Thickness(9, 5, 9, 5), MinHeight = 30, MinWidth = 30, ToolTip = $"Size: {label switch { "S" => "small", "M" => "medium", "L" => "large", _ => "full width" }}", Focusable = false };
            b.SetResourceReference(Control.ForegroundProperty, "Brush.Text");
            b.Click += (_, _) => { ImageStore.Resize(img, Math.Max(60, (Body.ActualWidth - 30) * fraction)); Changed(); };
            row.Children.Add(b);
        }
        foreach (var (label, factor, tip) in new[] { ("−", 1 / 1.15, "Smaller (− key)"), ("+", 1.15, "Larger (+ key)") })
        {
            var b = new Button { Style = Ui.S("BaseButton"), Content = label, FontSize = 16, Padding = new Thickness(9, 2, 9, 4), MinHeight = 30, MinWidth = 30, ToolTip = tip, Focusable = false };
            b.SetResourceReference(Control.ForegroundProperty, "Brush.Text");
            b.Click += (_, _) => { ImageStore.Resize(img, Math.Min(Body.ActualWidth - 20, img.Width * factor)); Changed(); };
            System.Windows.Automation.AutomationProperties.SetName(b, tip);
            row.Children.Add(b);
        }
        row.Children.Add(Ui.Separator());
        row.Children.Add(ImageButton(Ic.Delete, "Remove picture (Delete)", () => RemoveSelectedImage(), danger: true));
        bar.Child = row;
        _imageBar.Child = bar;
        _reopening = true;
        _imageBar.IsOpen = false;
        _reopening = false;
        _imageBar.IsOpen = true;
    }

    private bool _reopening;

    private void ImageBarClosed(object? sender, EventArgs e)
    {
        if (_reopening) return;
        if (SelectedImage != null && !(_imageBar?.IsMouseOver ?? false)) { SelectedImage.Effect = null; SelectedImage = null; }
    }

    private Button LayoutButton(Image img, string glyph, string tip, ImageLayout layout, ImageLayout current, bool mirrored = false)
    {
        var icon = Ui.Icon(glyph, 15, layout == current ? "Brush.Accent" : null, filled: layout == current);
        if (mirrored) { icon.RenderTransformOrigin = new Point(0.5, 0.5); icon.RenderTransform = new ScaleTransform(-1, 1); }
        var b = new Button { Style = Ui.S("BaseButton"), Content = icon, Padding = new Thickness(7), MinHeight = 30, MinWidth = 30, ToolTip = tip, Focusable = false };
        b.SetResourceReference(Control.ForegroundProperty, "Brush.Text");
        if (layout == current) b.SetResourceReference(Control.BackgroundProperty, "Brush.AccentSoft");
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) =>
        {
            ImageStore.ChangeLayout(Body, img, layout);
            Changed();
            Dispatcher.BeginInvoke(() => Select(img), DispatcherPriority.Background);
        };
        return b;
    }

    private Button ImageButton(string glyph, string tip, Action run, bool danger = false)
    {
        var b = new Button { Style = Ui.S("BaseButton"), Content = Ui.Icon(glyph, 15, danger ? "Brush.Danger" : null), Padding = new Thickness(7), MinHeight = 30, MinWidth = 30, ToolTip = tip, Focusable = false };
        b.SetResourceReference(Control.ForegroundProperty, "Brush.Text");
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => run();
        return b;
    }

    public void RemoveSelectedImage()
    {
        if (SelectedImage is not Image img) return;
        Select(null);
        ImageStore.Remove(Body.Document, img);
        Changed();
    }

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
