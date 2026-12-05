using System.Globalization;
using System.IO;
using System.IO.Packaging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Xps.Packaging;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>Tables in pages: insert one, add and remove rows and columns, change column widths, a header row.</summary>
public static class TableUi
{
    private static Brush Line => new SolidColorBrush(Color.FromArgb(0x80, 0x80, 0x80, 0x90));
    private static Brush HeaderShade => new SolidColorBrush(Color.FromArgb(0x22, 0x80, 0x80, 0x90));

    public static Table Create(int rows, int columns)
    {
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 6, 0, 6), BorderThickness = new Thickness(0) };
        for (int c = 0; c < columns; c++) table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        var group = new TableRowGroup();
        for (int r = 0; r < rows; r++) group.Rows.Add(NewRow(columns));
        table.RowGroups.Add(group);
        SetHeader(table, true);
        return table;
    }

    private static TableRow NewRow(int columns)
    {
        var row = new TableRow();
        for (int c = 0; c < columns; c++) row.Cells.Add(NewCell());
        return row;
    }

    private static TableCell NewCell() => new(new Paragraph { Margin = new Thickness(0) })
    {
        BorderBrush = Line, BorderThickness = new Thickness(1), Padding = new Thickness(8, 5, 8, 5),
    };

    public static Table Insert(RichTextBox box, int rows, int columns)
    {
        var table = Create(rows, columns);
        Embeds.InsertBlockAfterCaret(box, table);
        box.CaretPosition = table.RowGroups[0].Rows[0].Cells[0].ContentStart;
        return table;
    }

    /// <summary>The table cell the caret is in.</summary>
    public static (Table Table, TableRowGroup Group, TableRow Row, TableCell Cell, int RowIndex, int Column)? At(TextPointer? pos)
    {
        DependencyObject? d = pos?.Parent;
        while (d != null && d is not TableCell) d = LogicalTreeHelper.GetParent(d);
        if (d is not TableCell cell || cell.Parent is not TableRow row || row.Parent is not TableRowGroup group || group.Parent is not Table table) return null;
        return (table, group, row, cell, group.Rows.IndexOf(row), row.Cells.IndexOf(cell));
    }

    public static bool InTable(RichTextBox box) => At(box.CaretPosition) != null;

    public static void AddRow(RichTextBox box, bool above)
    {
        if (At(box.CaretPosition) is not { } t) return;
        var row = NewRow(Math.Max(t.Row.Cells.Count, t.Table.Columns.Count));
        t.Group.Rows.Insert(above ? t.RowIndex : t.RowIndex + 1, row);
        box.CaretPosition = row.Cells[Math.Min(t.Column, row.Cells.Count - 1)].ContentStart;
    }

    public static void AddColumn(RichTextBox box, bool left)
    {
        if (At(box.CaretPosition) is not { } t) return;
        int at = left ? t.Column : t.Column + 1;
        t.Table.Columns.Insert(Math.Min(at, t.Table.Columns.Count), new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var g in t.Table.RowGroups)
            foreach (var r in g.Rows)
                r.Cells.Insert(Math.Min(at, r.Cells.Count), NewCell());
        bool header = IsHeader(t.Table);
        SetHeader(t.Table, header);
        box.CaretPosition = t.Row.Cells[Math.Min(at, t.Row.Cells.Count - 1)].ContentStart;
    }

    public static void DeleteRow(RichTextBox box)
    {
        if (At(box.CaretPosition) is not { } t) return;
        if (t.Table.RowGroups.Sum(g => g.Rows.Count) <= 1) { DeleteTable(box); return; }
        t.Group.Rows.Remove(t.Row);
        var next = t.Group.Rows.Count > 0 ? t.Group.Rows[Math.Min(t.RowIndex, t.Group.Rows.Count - 1)] : null;
        if (next != null && next.Cells.Count > 0) box.CaretPosition = next.Cells[Math.Min(t.Column, next.Cells.Count - 1)].ContentStart;
    }

    public static void DeleteColumn(RichTextBox box)
    {
        if (At(box.CaretPosition) is not { } t) return;
        if (t.Table.Columns.Count <= 1) { DeleteTable(box); return; }
        foreach (var g in t.Table.RowGroups)
            foreach (var r in g.Rows)
                if (t.Column < r.Cells.Count) r.Cells.RemoveAt(t.Column);
        if (t.Column < t.Table.Columns.Count) t.Table.Columns.RemoveAt(t.Column);
        var cells = t.Row.Cells;
        if (cells.Count > 0) box.CaretPosition = cells[Math.Min(t.Column, cells.Count - 1)].ContentStart;
    }

    public static void DeleteTable(RichTextBox box)
    {
        if (At(box.CaretPosition) is not { } t || t.Table.SiblingBlocks is not { } blocks) return;
        var after = t.Table.NextBlock;
        blocks.Remove(t.Table);
        if (after != null) box.CaretPosition = after.ContentStart;
    }

    /// <summary>Makes the caret's column wider (factor &gt; 1) or narrower.</summary>
    public static void Resize(RichTextBox box, double factor)
    {
        if (At(box.CaretPosition) is not { } t) return;
        Normalize(t.Table);
        var col = t.Table.Columns[Math.Min(t.Column, t.Table.Columns.Count - 1)];
        col.Width = new GridLength(Math.Clamp(col.Width.Value * factor, 0.2, 8), GridUnitType.Star);
    }

    public static void EvenColumns(RichTextBox box)
    {
        if (At(box.CaretPosition) is not { } t) return;
        foreach (var c in t.Table.Columns) c.Width = new GridLength(1, GridUnitType.Star);
    }

    private static void Normalize(Table table)
    {
        int cols = table.RowGroups.SelectMany(g => g.Rows).Select(r => r.Cells.Count).DefaultIfEmpty(1).Max();
        while (table.Columns.Count < cols) table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var c in table.Columns) if (!c.Width.IsStar) c.Width = new GridLength(1, GridUnitType.Star);
    }

    public static bool IsHeader(Table table) =>
        table.RowGroups.FirstOrDefault()?.Rows.FirstOrDefault() is { } first && first.FontWeight == FontWeights.Bold;

    public static void SetHeader(Table table, bool on)
    {
        if (table.RowGroups.FirstOrDefault()?.Rows.FirstOrDefault() is not { } first) return;
        if (on) { first.FontWeight = FontWeights.Bold; first.Background = HeaderShade; }
        else { first.ClearValue(TextElement.FontWeightProperty); first.ClearValue(TableRow.BackgroundProperty); }
    }

    public static void ToggleHeader(RichTextBox box)
    {
        if (At(box.CaretPosition) is { } t) SetHeader(t.Table, !IsHeader(t.Table));
    }

    /// <summary>Tab / Shift+Tab move between cells; Tab in the last cell adds a row. Returns true if handled.</summary>
    public static bool Tab(RichTextBox box, bool back)
    {
        if (At(box.CaretPosition) is not { } t) return false;
        var cells = t.Table.RowGroups.SelectMany(g => g.Rows).SelectMany(r => r.Cells).ToList();
        int i = cells.IndexOf(t.Cell) + (back ? -1 : 1);
        if (i < 0) return true;
        if (i >= cells.Count)
        {
            var row = NewRow(t.Row.Cells.Count);
            t.Group.Rows.Add(row);
            box.CaretPosition = row.Cells[0].ContentStart;
            return true;
        }
        var target = cells[i];
        box.Selection.Select(target.ContentStart, target.ContentEnd);
        return true;
    }

    /// <summary>The Table menu on the toolbar.</summary>
    public static ContextMenu Menu(RichTextBox box, Action changed)
    {
        var menu = new ContextMenu();
        if (!InTable(box))
        {
            foreach (var (r, c) in new[] { (2, 2), (3, 3), (4, 3), (4, 4), (6, 4) })
            {
                int rows = r, cols = c;
                menu.Items.Add(NotesView.Item(Ic.TableAdd, $"{cols} × {rows} table", () => { Insert(box, rows, cols); changed(); }));
            }
            menu.Items.Add(NotesView.Item(Ic.Table, "Other size…", () =>
            {
                if (Prompts.AskText("Insert table", "Columns × rows, like 5 x 3.", "Insert", "5 x 3", "Size") is not string size) return;
                var parts = size.ToLowerInvariant().Replace("×", "x").Split('x', StringSplitOptions.TrimEntries);
                if (parts.Length == 2 && int.TryParse(parts[0], out int c2) && int.TryParse(parts[1], out int r2) && c2 is > 0 and <= 20 && r2 is > 0 and <= 200)
                { Insert(box, r2, c2); changed(); }
                else Toaster.Show("Type columns and rows like 5 x 3 (up to 20 columns).");
            }));
            return menu;
        }
        foreach (var mi in Items(box, changed)) menu.Items.Add(mi);
        return menu;
    }

    /// <summary>Row, column and table commands for the caret's table (toolbar and right-click).</summary>
    public static List<Control> Items(RichTextBox box, Action changed)
    {
        Action Do(Action<RichTextBox> a) => () => { a(box); changed(); };
        return
        [
            NotesView.Item(Ic.RowAdd, "Insert row above", Do(b => AddRow(b, true))),
            NotesView.Item(Ic.RowAdd, "Insert row below", Do(b => AddRow(b, false))),
            NotesView.Item(Ic.ColumnAdd, "Insert column left", Do(b => AddColumn(b, true))),
            NotesView.Item(Ic.ColumnAdd, "Insert column right", Do(b => AddColumn(b, false))),
            new Separator(),
            NotesView.Item(Ic.TableResize, "Wider column", Do(b => Resize(b, 1.3))),
            NotesView.Item(Ic.TableResize, "Narrower column", Do(b => Resize(b, 1 / 1.3))),
            NotesView.Item(Ic.Table, "Even column widths", Do(EvenColumns)),
            NotesView.Item(Ic.Bold, "Header row on/off", Do(ToggleHeader)),
            new Separator(),
            NotesView.Item(Ic.RowDelete, "Delete row", Do(DeleteRow)),
            NotesView.Item(Ic.ColumnDelete, "Delete column", Do(DeleteColumn)),
            NotesView.Item(Ic.TableDelete, "Delete table", Do(DeleteTable), danger: true),
        ];
    }
}

/// <summary>Find and replace in the open page (Ctrl+H).</summary>
public sealed class FindBar : Border
{
    private readonly RichTextBox _body;
    private readonly Action _changed;
    public TextBox FindBox { get; } = new() { MinWidth = 200, FontSize = 13.5 };
    public TextBox ReplaceBox { get; } = new() { MinWidth = 160, FontSize = 13.5 };
    private readonly CheckBox _case = new() { Content = "Match case", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    private readonly TextBlock _count = Ui.Text("", muted: true, size: 12);
    private int _current = -1;

    public FindBar(RichTextBox body, Action changed)
    {
        _body = body;
        _changed = changed;
        CornerRadius = new CornerRadius(12);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(10, 6, 8, 6);
        Margin = new Thickness(20, 0, 20, 6);
        Visibility = Visibility.Collapsed;
        SetResourceReference(BackgroundProperty, "Brush.Surface");
        SetResourceReference(BorderBrushProperty, "Brush.Border");
        var row = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(Ui.HintBox(FindBox, "Find in this page").Also(h => h.Width = 230));
        row.Children.Add(_count.Also(t => { t.Margin = new Thickness(8, 0, 4, 0); t.VerticalAlignment = VerticalAlignment.Center; t.MinWidth = 56; }));
        row.Children.Add(Ui.IconButton(Ic.ArrowUp, "Previous (Shift+Enter)", () => Step(-1)));
        row.Children.Add(Ui.IconButton(Ic.ArrowDown, "Next (Enter)", () => Step(1)));
        row.Children.Add(Ui.HintBox(ReplaceBox, "Replace with", Ic.Replace).Also(h => { h.Width = 200; h.Margin = new Thickness(12, 0, 0, 0); }));
        row.Children.Add(Ui.Btn("", "Replace", () => ReplaceOne()).Also(b => { b.Margin = new Thickness(6, 0, 0, 0); b.Padding = new Thickness(10, 5, 10, 5); }));
        row.Children.Add(Ui.Btn("", "Replace all", () => ReplaceAll()).Also(b => { b.Margin = new Thickness(6, 0, 0, 0); b.Padding = new Thickness(10, 5, 10, 5); }));
        row.Children.Add(_case);
        row.Children.Add(Ui.IconButton(Ic.Dismiss, "Close (Esc)", Close).Also(b => b.Margin = new Thickness(8, 0, 0, 0)));
        Child = row;
        FindBox.TextChanged += (_, _) => { _current = -1; Step(1, fromStart: true); };
        _case.Checked += (_, _) => Step(1, fromStart: true);
        _case.Unchecked += (_, _) => Step(1, fromStart: true);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            else if (e.Key == Key.Enter && FindBox.IsKeyboardFocusWithin) { e.Handled = true; Step(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1); }
            else if (e.Key == Key.Enter && ReplaceBox.IsKeyboardFocusWithin) { e.Handled = true; ReplaceOne(); }
        };
    }

    public void Open(bool replace = true)
    {
        Visibility = Visibility.Visible;
        if (!_body.Selection.IsEmpty && !_body.Selection.Text.Contains('\n')) FindBox.Text = _body.Selection.Text;
        FindBox.Focus();
        FindBox.SelectAll();
        Step(0, fromStart: true);
    }

    public void Close()
    {
        Visibility = Visibility.Collapsed;
        _count.Text = "";
        _body.Focus();
    }

    private StringComparison Comparison => _case.IsChecked == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>Every match in the page, in order (within single runs of text).</summary>
    public List<TextRange> Matches()
    {
        var list = new List<TextRange>();
        string term = FindBox.Text;
        if (term.Length == 0) return list;
        var pos = _body.Document.ContentStart;
        while (pos != null)
        {
            if (pos.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
            {
                string run = pos.GetTextInRun(LogicalDirection.Forward);
                int i = 0;
                while ((i = run.IndexOf(term, i, Comparison)) >= 0)
                {
                    var start = pos.GetPositionAtOffset(i);
                    var end = start?.GetPositionAtOffset(term.Length);
                    if (start != null && end != null) list.Add(new TextRange(start, end));
                    i += term.Length;
                }
                pos = pos.GetPositionAtOffset(run.Length);
                if (pos == null) break;
            }
            pos = pos.GetNextContextPosition(LogicalDirection.Forward);
        }
        return list;
    }

    public int Step(int dir, bool fromStart = false)
    {
        var all = Matches();
        if (FindBox.Text.Length == 0) { _count.Text = ""; return 0; }
        if (all.Count == 0) { _count.Text = "No matches"; _current = -1; return 0; }
        if (fromStart)
        {
            // The first match after the caret
            _current = all.FindIndex(r => r.Start.CompareTo(_body.CaretPosition) >= 0);
            if (_current < 0) _current = 0;
        }
        else _current = ((_current < 0 ? (dir > 0 ? -1 : 0) : _current) + dir + all.Count) % all.Count;
        var m = all[_current];
        _body.Selection.Select(m.Start, m.End);
        m.Start.Paragraph?.BringIntoView();
        _count.Text = $"{_current + 1} of {all.Count}";
        return all.Count;
    }

    public void ReplaceOne()
    {
        if (FindBox.Text.Length == 0 || _body.IsReadOnly) return;
        if (_body.Selection.Text.Equals(FindBox.Text, Comparison))
        {
            _body.Selection.Text = ReplaceBox.Text;
            _changed();
        }
        Step(1, fromStart: true);
    }

    public int ReplaceAll()
    {
        if (FindBox.Text.Length == 0 || _body.IsReadOnly) return 0;
        var all = Matches();
        _body.BeginChange();
        try { for (int i = all.Count - 1; i >= 0; i--) all[i].Text = ReplaceBox.Text; }
        finally { _body.EndChange(); }
        if (all.Count > 0) _changed();
        _count.Text = all.Count == 0 ? "No matches" : $"Replaced {all.Count}";
        Toaster.Show(all.Count == 0 ? "Nothing to replace" : $"Replaced {Ui.Count(all.Count, "match")}");
        return all.Count;
    }
}

/// <summary>Type an equation; see it as you type.</summary>
public sealed class MathDialog : DialogShell
{
    private readonly TextBox _source = new() { FontFamily = new FontFamily("Consolas"), FontSize = 15, MinHeight = 38 };
    private readonly ContentControl _preview = new() { MinHeight = 70, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly bool _editing;
    public string Source => _source.Text.Trim();
    public bool Remove { get; private set; }

    private MathDialog(string source, bool editing)
        : base(editing ? "Edit equation" : "Insert equation", "Type it like x^2 + y^2 = r^2. Use the buttons for fractions, roots and symbols.", allowDelete: false, editing ? "Update" : "Insert", width: 600)
    {
        HeaderGlyph = Ic.Math;
        _editing = editing;
        _source.Text = source;
        AddField("Equation", _source, required: true);
        var palette = new WrapPanel();
        foreach (var (label, insert, tip) in new[]
        {
            ("x²", "^2", "Squared (^)"), ("xₙ", "_n", "Subscript (_)"), ("a⁄b", @"\frac{a}{b}", @"Fraction: \frac{top}{bottom}"), ("√", @"\sqrt{x}", @"Square root: \sqrt{x}"),
            ("π", @"\pi", ""), ("θ", @"\theta", ""), ("α", @"\alpha", ""), ("β", @"\beta", ""), ("Δ", @"\Delta", ""), ("∑", @"\sum_{i=1}^{n}", "Sum"),
            ("∫", @"\int_{a}^{b}", "Integral"), ("±", @"\pm", ""), ("×", @"\times", ""), ("÷", @"\div", ""), ("≤", @"\le", ""), ("≥", @"\ge", ""),
            ("≠", @"\ne", ""), ("≈", @"\approx", ""), ("∞", @"\infty", ""), ("→", @"\to", ""), ("°", @"\deg", ""),
        })
        {
            var b = new Button { Style = Ui.S("GhostButton"), Content = label, MinWidth = 38, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 6, 6), FontFamily = new FontFamily("Cambria Math"), FontSize = 15, ToolTip = tip.Length > 0 ? tip : insert, Focusable = false };
            string text = insert;
            b.Click += (_, _) =>
            {
                int at = _source.CaretIndex;
                _source.Text = _source.Text.Insert(at, text);
                _source.CaretIndex = at + text.Length;
                _source.Focus();
            };
            System.Windows.Automation.AutomationProperties.SetName(b, tip.Length > 0 ? tip : label);
            palette.Children.Add(b);
        }
        AddField("Symbols", palette);
        var frame = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(16, 12, 16, 12), Child = _preview };
        frame.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
        frame.SetResourceReference(Border.BackgroundProperty, "Brush.Paper");
        AddField("Preview", frame);
        _source.TextChanged += (_, _) => _preview.Content = Source.Length == 0 ? Ui.Text("Your equation shows here", muted: true) : MathRender.Render(Source, 24).Also(e => e.Cursor = null);
        _preview.Content = Source.Length == 0 ? Ui.Text("Your equation shows here", muted: true) : MathRender.Render(Source, 24);
        if (editing)
        {
            var remove = new Button { Style = Ui.S("LinkButton"), Content = "Remove equation", HorizontalAlignment = HorizontalAlignment.Left };
            remove.SetResourceReference(ForegroundProperty, "Brush.Danger");
            remove.Click += (_, _) => { Remove = true; DialogResult = true; };
            Body.Children.Add(remove);
        }
        Loaded += (_, _) => { _source.Focus(); _source.CaretIndex = _source.Text.Length; };
    }

    protected override string? TrySave() => Source.Length == 0 ? "Type an equation." : null;

    /// <summary>The new source, "" to remove it (when editing), or null if cancelled.</summary>
    public static string? Ask(string source = "", bool editing = false)
    {
        var d = new MathDialog(source, editing);
        if (d.ShowDialog() != true) return null;
        return d.Remove ? "" : d.Source;
    }
}

/// <summary>Printing pages, sections and notebooks, with a preview and page numbers.</summary>
public static class PrintUi
{
    /// <summary>Ctrl+P: the open page (on the Notes screen).</summary>
    public static void Print(NotesView? notes)
    {
        if (notes?.Current is not Note note) { Toaster.Show("Open a page to print it. To print a section or notebook, right-click it."); return; }
        notes.Editor.Flush();
        Preview([note], note.DisplayTitle);
    }

    public static void Preview(IReadOnlyList<Note> pages, string title)
    {
        MainWindow.Instance?.FlushEditor();
        if (pages.Count == 0) { Toaster.Show("Nothing to print."); return; }
        new PrintPreviewWindow(pages, title).ShowDialog();
    }

    /// <summary>The pages as one document for printing: each page starts with its title; black text on white.</summary>
    public static FlowDocument Build(IReadOnlyList<Note> pages, Size paper, bool newPagePerNote = true)
    {
        var doc = new FlowDocument
        {
            PageWidth = paper.Width, PageHeight = paper.Height, PagePadding = new Thickness(72, 64, 72, 80),
            ColumnWidth = double.PositiveInfinity, FontFamily = new FontFamily(App.Settings.EditorFont), FontSize = Math.Min(App.Settings.EditorFontSize, 14),
            Foreground = Brushes.Black, Background = Brushes.White, LineHeight = Math.Round(Math.Min(App.Settings.EditorFontSize, 14) * 1.5),
        };
        bool first = true;
        foreach (var note in pages)
        {
            var title = new Paragraph(new Run(note.DisplayTitle)) { FontSize = 24, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 2), BreakPageBefore = !first && newPagePerNote };
            doc.Blocks.Add(title);
            string where = NoteStore.Locate(note) is { } w ? $"{w.Book.Name} › {w.Section.Name} · " : "";
            doc.Blocks.Add(new Paragraph(new Run($"{where}{note.Edited.ToString("MMMM d, yyyy h:mm tt", CultureInfo.GetCultureInfo("en-US"))}")) { FontSize = 10, Foreground = Brushes.Gray, Margin = new Thickness(0, 0, 0, 14) });
            var page = NoteEditor.LoadDocument(note.Xaml);
            foreach (var block in page.Blocks.ToList())
            {
                page.Blocks.Remove(block);
                doc.Blocks.Add(block);
            }
            first = false;
        }
        // Code headers (Copy buttons) and attachment cards don't print well: show the file name instead.
        foreach (var head in Embeds.CodeSections(doc.Blocks).SelectMany(s => s.Blocks.OfType<BlockUIContainer>().Where(b => b.Tag as string == Embeds.CodeHeadTag)).ToList())
            head.SiblingBlocks?.Remove(head);
        foreach (var holder in Embeds.Holders(doc).ToList())
        {
            if (Attachments.Parse(holder.Tag as string) is { } a)
                holder.Child = new TextBlock { Text = $"📎 {a.Name} ({Attachments.Size(a.Size)})", Foreground = Brushes.Black, FontSize = 12 };
            else if (AudioClips.Parse(holder.Tag as string) is { } rec)
                holder.Child = new TextBlock { Text = $"🎙 {rec.Name} ({AudioClips.Clock(rec.Seconds)})", Foreground = Brushes.Black, FontSize = 12 };
            else if (InkBlocks.Parse(holder.Tag as string) is { } ink)
            {
                var bmp = InkBlocks.Render(ink.Stored, out double w, out _);
                double max = paper.Width - 144;
                holder.Child = bmp == null ? null : new Image { Source = bmp, Width = Math.Min(w, max), HorizontalAlignment = HorizontalAlignment.Left, Stretch = Stretch.Uniform };
            }
        }
        return doc;
    }

    /// <summary>Adds "Page N of M" at the bottom of every page.</summary>
    public sealed class NumberedPaginator : DocumentPaginator
    {
        private readonly DocumentPaginator _inner;
        private readonly string _title;

        public NumberedPaginator(DocumentPaginator inner, string title)
        {
            _inner = inner;
            _title = title;
            _inner.ComputePageCount();
        }

        public override DocumentPage GetPage(int pageNumber)
        {
            var page = _inner.GetPage(pageNumber);
            var visual = new ContainerVisual();
            visual.Children.Add(page.Visual);
            var footer = new DrawingVisual();
            using (var dc = footer.RenderOpen())
            {
                var typeface = new Typeface("Segoe UI");
                double dpi = 96;
                var left = new FormattedText(_title, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 9.5, Brushes.Gray, dpi);
                var right = new FormattedText($"Page {pageNumber + 1} of {PageCount}", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 9.5, Brushes.Gray, dpi);
                double y = page.Size.Height - 48;
                left.MaxTextWidth = Math.Max(50, page.Size.Width - 260);
                left.MaxLineCount = 1;
                left.Trimming = TextTrimming.CharacterEllipsis;
                dc.DrawText(left, new Point(72, y));
                dc.DrawText(right, new Point(page.Size.Width - 72 - right.Width, y));
            }
            visual.Children.Add(footer);
            return new DocumentPage(visual, page.Size, page.BleedBox, page.ContentBox);
        }

        public override bool IsPageCountValid => _inner.IsPageCountValid;
        public override int PageCount => _inner.PageCount;
        public override Size PageSize { get => _inner.PageSize; set => _inner.PageSize = value; }
        public override IDocumentPaginatorSource Source => _inner.Source;
    }

    public static DocumentPaginator Paginator(IReadOnlyList<Note> pages, string title, Size paper) =>
        new NumberedPaginator(((IDocumentPaginatorSource)Build(pages, paper)).DocumentPaginator, title);

    /// <summary>The printed pages as a fixed document (for the preview).</summary>
    public static (FixedDocumentSequence Doc, XpsDocument Xps, Stream Stream) Render(IReadOnlyList<Note> pages, string title, Size paper)
    {
        var stream = new MemoryStream();
        var package = Package.Open(stream, FileMode.Create, FileAccess.ReadWrite);
        var uri = new Uri($"memorystream://notehawk-print-{Guid.NewGuid():N}.xps");
        PackageStore.RemovePackage(uri);
        PackageStore.AddPackage(uri, package);
        var xps = new XpsDocument(package, CompressionOption.Fast, uri.AbsoluteUri);
        var writer = XpsDocument.CreateXpsDocumentWriter(xps);
        writer.Write(Paginator(pages, title, paper));
        return (xps.GetFixedDocumentSequence(), xps, stream);
    }

    public static Size Letter => new(8.5 * 96, 11 * 96);
}

/// <summary>Print preview: the pages as they'll print, with Print and the printer's options.</summary>
public sealed class PrintPreviewWindow : Window
{
    private readonly IReadOnlyList<Note> _pages;
    private readonly string _title;
    private readonly DocumentViewer _viewer = new();
    public int PageCount { get; private set; }

    public PrintPreviewWindow(IReadOnlyList<Note> pages, string title)
    {
        _pages = pages;
        _title = title;
        Title = $"Print preview · {title}";
        Width = 900;
        Height = 1000;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (MainWindow.Instance is { IsLoaded: true } owner) Owner = owner;
        SetResourceReference(BackgroundProperty, "Brush.Bg");
        var dock = new DockPanel();
        var bar = new DockPanel { Margin = new Thickness(16, 12, 16, 12) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Ui.Btn(Ic.Print, "Print…", PrintNow, "PrimaryButton"));
        buttons.Children.Add(Ui.Btn(Ic.Dismiss, "Close", Close).Also(b => b.Margin = new Thickness(8, 0, 0, 0)));
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        var info = Ui.Text("", muted: true);
        bar.Children.Add(info.Also(t => t.VerticalAlignment = VerticalAlignment.Center));
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);
        dock.Children.Add(_viewer);
        Content = dock;
        try
        {
            var (doc, _, _) = PrintUi.Render(pages, title, PrintUi.Letter);
            _viewer.Document = doc;
            PageCount = doc.DocumentPaginator.PageCount;
            info.Text = $"{title} · {Ui.Count(pages.Count, "note")} · {Ui.Count(PageCount, "printed page")} (Letter)";
        }
        catch (Exception e) { info.Text = "Couldn't make the preview: " + e.Message; }
    }

    private void PrintNow()
    {
        var dlg = new PrintDialog { UserPageRangeEnabled = false };
        if (dlg.ShowDialog() != true) return;
        var size = new Size(dlg.PrintableAreaWidth, dlg.PrintableAreaHeight);
        dlg.PrintDocument(PrintUi.Paginator(_pages, _title, size), "NoteHawk · " + _title);
        Toaster.Show($"Sent {_title} to the printer");
        Close();
    }
}

/// <summary>Shown under the toolbar while recording: a red dot, the time, Stop and Cancel.</summary>
public sealed class RecordBar : Border
{
    private readonly TextBlock _time = Ui.Text("0:00", size: 14, weight: FontWeights.SemiBold);
    private readonly System.Windows.Shapes.Ellipse _dot = new() { Width = 12, Height = 12, Margin = new Thickness(2, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
    private Action? _stop, _cancel;

    public RecordBar()
    {
        CornerRadius = new CornerRadius(12);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(14, 6, 8, 6);
        Margin = new Thickness(20, 0, 20, 6);
        Visibility = Visibility.Collapsed;
        SetResourceReference(BackgroundProperty, "Brush.Surface");
        SetResourceReference(BorderBrushProperty, "Brush.Danger");
        _dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Brush.Danger");
        var row = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Ui.Btn(Ic.Stop, "Stop and add to page", () => _stop?.Invoke(), "PrimaryButton").Also(b => b.Padding = new Thickness(12, 6, 12, 6)));
        buttons.Children.Add(Ui.Btn("", "Cancel", () => _cancel?.Invoke()).Also(b => { b.Margin = new Thickness(6, 0, 0, 0); b.Padding = new Thickness(10, 6, 10, 6); }));
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        row.Children.Add(_dot);
        row.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Children = { Ui.Text("Recording", size: 14).Also(t => t.Margin = new Thickness(0, 0, 8, 0)), _time },
        });
        Child = row;
        System.Windows.Automation.AutomationProperties.SetName(this, "Recording audio");
    }

    public void Show(Action stop, Action cancel)
    {
        _stop = stop;
        _cancel = cancel;
        _time.Text = "0:00";
        Visibility = Visibility.Visible;
    }

    public void Hide() => Visibility = Visibility.Collapsed;

    public void Update(TimeSpan elapsed)
    {
        _time.Text = AudioClips.Clock(elapsed.TotalSeconds);
        _dot.Opacity = elapsed.Milliseconds < 500 ? 1 : 0.35; // blinks
    }
}
