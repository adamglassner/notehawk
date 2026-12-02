using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>
/// The main notes screen: notebook switcher and OneNote-style section tabs across the top, an Evernote-style
/// list of pages on the left and the page editor on the right.
/// </summary>
public sealed class NotesView : UserControl
{
    public Notebook? Book { get; private set; }
    public Section? Section { get; private set; }
    public Note? Current => Editor.Note;
    public NoteEditor Editor { get; } = new();

    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _list = new();
    private readonly TextBlock _listTitle = new() { Style = Ui.S("CardTitle"), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _listCount = Ui.Text("", muted: true, size: 12.5);
    private readonly TextBox _filter = new() { Padding = new Thickness(30, 6, 8, 6), MinHeight = 34 };
    private readonly TextBlock _crumbs = Ui.Text("", muted: true, size: 12.5);
    private readonly Button _pin = new() { Style = Ui.S("BaseButton"), Padding = new Thickness(7), MinHeight = 32, MinWidth = 32 };
    private readonly Button _notebookButton = new() { Style = Ui.S("BaseButton"), Padding = new Thickness(8, 6, 10, 6), Margin = new Thickness(0, 0, 14, 8), ToolTip = "Switch notebook" };
    private readonly Dictionary<Note, Border> _cards = [];

    public NotesView(Notebook? book = null, Section? section = null, Note? note = null)
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.Children.Add(BuildTabBar().At(0, 0));

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340) });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.Children.Add(BuildListPane().At(0));
        body.Children.Add(BuildEditorPane().At(1));
        root.Children.Add(body.At(0, 1));
        Content = root;

        Editor.Edited += (_, _) => RefreshCard(Editor.Note);
        Editor.NewPageRequested += (_, _) => NewPage();
        Loaded += (_, _) => NoteStore.Changed += OnStoreChanged;
        Unloaded += (_, _) => { NoteStore.Changed -= OnStoreChanged; Editor.Flush(); };

        if (note != null && NoteStore.Locate(note) is { } where) Open(where.Book, where.Section, note);
        else if (section != null && NoteStore.BookOf(section) is { } b) Open(b, section, null);
        else ShowBook(book ?? NoteStore.Notebooks.FirstOrDefault());
    }

    // ===== Navigation =====

    public void ShowBook(Notebook? book)
    {
        Open(book, book?.Sections.FirstOrDefault(), null);
    }

    public void ShowSection(Section section) => Open(Book, section, null);

    public void ShowNote(Note note)
    {
        if (NoteStore.Locate(note) is { } where && where.Section != Section) { Open(where.Book, where.Section, note); return; }
        Editor.Show(note);
        HighlightSelected();
        UpdateHeader();
    }

    private void Open(Notebook? book, Section? section, Note? note)
    {
        Editor.Flush();
        Book = book;
        Section = section;
        _filter.Text = "";
        BuildTabs();
        BuildList();
        Editor.Show(note ?? Visible().FirstOrDefault());
        HighlightSelected();
        UpdateHeader();
    }

    private void OnStoreChanged(object? sender, EventArgs e)
    {
        // Something was added, renamed or deleted (maybe elsewhere): keep what's open if it still exists.
        if (Book != null && !NoteStore.Notebooks.Contains(Book)) { ShowBook(NoteStore.Notebooks.FirstOrDefault()); return; }
        if (Section != null && Book != null && !Book.Sections.Contains(Section)) { ShowBook(Book); return; }
        BuildTabs();
        BuildList();
        if (Editor.Note != null && NoteStore.Locate(Editor.Note) == null) Editor.Show(Visible().FirstOrDefault());
        else Editor.UpdateMeta();
        HighlightSelected();
        UpdateHeader();
    }

    // ===== Creating and deleting =====

    /// <summary>Adds an untitled page to the open section (making a notebook/section if there are none) and opens it.</summary>
    public Note NewPage()
    {
        if (Book == null || Section == null)
        {
            var (b, s) = Book is { } existing && existing.Sections.Count == 0
                ? (existing, NoteStore.AddSection(existing, "Quick notes", existing.Color))
                : NoteStore.DefaultSection();
            Open(b, s, null);
        }
        var note = NoteStore.AddNote(Section!);
        ShowNote(note);
        if (!SelfTest.IsRunning) Dispatcher.BeginInvoke(() => Editor.TitleBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        return note;
    }

    private void AddSection()
    {
        if (Book == null) { MainWindow.Instance?.NewNotebook(); return; }
        var color = NoteStore.NextColor(Book.Sections.Select(s => s.Color));
        if (Prompts.AskName("New section", $"Add a tabbed section to {Book.Name}.", "Add section", "", color, "Section") is { } r)
            Open(Book, NoteStore.AddSection(Book, r.Name, r.Color), null);
    }

    private void EditSection(Section section)
    {
        if (Prompts.AskName("Rename section", "Change the section's name or color.", "Save", section.Name, section.Color, "Section") is { } r)
            NoteStore.UpdateSection(section, r.Name, r.Color);
    }

    private void DeleteSection(Section section)
    {
        if (Book == null) return;
        int n = section.Notes.Count;
        if (Prompts.Confirm("Delete section?", $"\"{section.Name}\" and its {n} page{(n == 1 ? "" : "s")} will be deleted for good. This can't be undone.", "Delete section"))
            NoteStore.DeleteSection(Book, section);
    }

    private void TogglePin(Note note) => NoteStore.SetPinned(note, !note.Pinned);

    private void DeleteNote(Note note)
    {
        if (Prompts.Confirm("Delete page?", $"\"{note.DisplayTitle}\" will be deleted for good. This can't be undone.", "Delete page"))
        {
            if (note == Editor.Note) Editor.Show(null);
            NoteStore.DeleteNote(note);
        }
    }

    // ===== Section tabs =====

    private UIElement BuildTabBar()
    {
        var bar = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(20, 12, 20, 0) };
        bar.SetResourceReference(Border.BackgroundProperty, "Brush.Bg");
        bar.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
        var dock = new DockPanel();
        _notebookButton.Click += (_, _) => NotebookMenu();
        System.Windows.Automation.AutomationProperties.SetName(_notebookButton, "Switch notebook");
        DockPanel.SetDock(_notebookButton, Dock.Left);
        dock.Children.Add(_notebookButton);
        dock.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false, Content = _tabs, VerticalAlignment = VerticalAlignment.Bottom,
        });
        bar.Child = dock;
        return bar;
    }

    private void NotebookMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _notebookButton, Placement = PlacementMode.Bottom };
        foreach (var book in NoteStore.Notebooks)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Ui.Dot(book.Color, 10).Also(d => d.Margin = new Thickness(0, 0, 10, 0)));
            row.Children.Add(new TextBlock { Text = book.Name, FontWeight = book == Book ? FontWeights.SemiBold : FontWeights.Normal });
            var mi = new MenuItem { Header = row };
            mi.Click += (_, _) => ShowBook(book);
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Ic.BookAdd, "New notebook…", () => MainWindow.Instance?.NewNotebook()));
        menu.Items.Add(Item(Ic.Import, "Import notes…", () => ImportDialog.Run(into: Book)));
        if (Book != null)
        {
            var book = Book;
            menu.Items.Add(new Separator());
            foreach (var mi in ExportUi.Items(() => book.Sections.SelectMany(s => NoteStore.Sorted(s.Notes, App.Settings.NoteSort)).ToList(), "notebook", book.Name)) menu.Items.Add(mi);
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(Ic.Compose, "Rename notebook…", () => MainWindow.Instance?.EditNotebook(book)));
            menu.Items.Add(Item(Ic.Delete, "Delete notebook…", () => MainWindow.Instance?.DeleteNotebook(book), danger: true));
        }
        menu.IsOpen = true;
    }

    public static MenuItem Item(string glyph, string label, Action run, bool danger = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Ui.Icon(glyph, 14, danger ? "Brush.Danger" : "Brush.TextMuted").Also(i => { i.Width = 20; i.Margin = new Thickness(0, 0, 8, 0); }));
        var text = new TextBlock { Text = label };
        if (danger) text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Danger");
        row.Children.Add(text);
        var mi = new MenuItem { Header = row };
        mi.Click += (_, _) => run();
        return mi;
    }

    private void BuildTabs()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (Book != null)
        {
            row.Children.Add(Ui.Dot(Book.Color, 12).Also(d => d.Margin = new Thickness(0, 0, 9, 0)));
            row.Children.Add(Ui.Text(Book.Name, size: 16, weight: FontWeights.Bold).Also(t => { t.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont"); t.MaxWidth = 260; }));
        }
        else row.Children.Add(Ui.Text("No notebooks", muted: true, size: 16));
        row.Children.Add(Ui.Icon(Ic.ChevronDown, 12, "Brush.TextMuted").Also(i => i.Margin = new Thickness(8, 2, 0, 0)));
        _notebookButton.Content = row;

        _tabs.Children.Clear();
        if (Book != null)
            foreach (var section in Book.Sections)
                _tabs.Children.Add(SectionTab(section));

        var add = new Button { Style = Ui.S("BaseButton"), Padding = new Thickness(12, 8, 12, 8), ToolTip = "Add a section", VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2) };
        add.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Icon(Ic.Add, 13, "Brush.TextMuted"), Ui.Text("Add section", muted: true, size: 13).Also(t => t.Margin = new Thickness(6, 0, 0, 0)) } };
        add.Click += (_, _) => AddSection();
        System.Windows.Automation.AutomationProperties.SetName(add, "Add section");
        _tabs.Children.Add(add);
    }

    private UIElement SectionTab(Section section)
    {
        bool selected = section == Section;
        var tab = new Border { CornerRadius = new CornerRadius(10, 10, 0, 0), BorderThickness = new Thickness(1, 1, 1, 0), Margin = new Thickness(0, 0, 4, -1), Cursor = Cursors.Hand };
        tab.SetResourceReference(Border.BorderBrushProperty, selected ? "Brush.Border" : "Brush.Bg");
        tab.SetResourceReference(Border.BackgroundProperty, selected ? "Brush.Surface" : "Brush.Bg");
        var stack = new StackPanel();
        stack.Children.Add(new Border { Height = 3, CornerRadius = new CornerRadius(2), Margin = new Thickness(10, 0, 10, 0), Background = Ui.Hex(section.Color), Opacity = selected ? 1 : 0.55 });
        var label = Ui.Text(section.Name, muted: !selected, size: 13.5, weight: selected ? FontWeights.SemiBold : FontWeights.Normal);
        label.Margin = new Thickness(16, 8, 16, 10);
        label.MaxWidth = 200;
        stack.Children.Add(label);
        tab.Child = stack;
        tab.ToolTip = $"{section.Notes.Count} page{(section.Notes.Count == 1 ? "" : "s")} · right-click for options";
        tab.MouseEnter += (_, _) => { if (section != Section) tab.SetResourceReference(Border.BackgroundProperty, "Brush.SurfaceAlt"); };
        tab.MouseLeave += (_, _) => { if (section != Section) tab.SetResourceReference(Border.BackgroundProperty, "Brush.Bg"); };
        tab.MouseLeftButtonUp += (_, _) => { if (section != Section) ShowSection(section); };
        var menu = new ContextMenu();
        menu.Items.Add(Item(Ic.NoteAdd, "New page here", () => { ShowSection(section); NewPage(); }));
        menu.Items.Add(Item(Ic.Compose, "Rename or recolor…", () => EditSection(section)));
        menu.Items.Add(new Separator());
        foreach (var mi in ExportUi.Items(() => NoteStore.Sorted(section.Notes, App.Settings.NoteSort).ToList(), "section", section.Name)) menu.Items.Add(mi);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Ic.Delete, "Delete section…", () => DeleteSection(section), danger: true));
        tab.ContextMenu = menu;
        System.Windows.Automation.AutomationProperties.SetName(tab, section.Name);
        return tab;
    }

    // ===== Page list =====

    private UIElement BuildListPane()
    {
        var pane = new Border { BorderThickness = new Thickness(0, 0, 1, 0) };
        pane.SetResourceReference(Border.BackgroundProperty, "Brush.Surface");
        pane.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
        var dock = new DockPanel();

        var head = new DockPanel { Margin = new Thickness(20, 18, 14, 10) };
        var sort = new Button { Style = Ui.S("BaseButton"), Padding = new Thickness(7), MinHeight = 32, MinWidth = 32, ToolTip = "Sort pages", VerticalAlignment = VerticalAlignment.Top };
        sort.SetResourceReference(ForegroundProperty, "Brush.Text");
        sort.Content = Ui.Icon(Ic.Sort, 15);
        sort.Click += (_, _) => SortMenu(sort);
        System.Windows.Automation.AutomationProperties.SetName(sort, "Sort pages");
        DockPanel.SetDock(sort, Dock.Right);
        head.Children.Add(sort);
        var titles = new StackPanel();
        titles.Children.Add(_listTitle);
        titles.Children.Add(_listCount.Also(t => t.Margin = new Thickness(0, 2, 0, 0)));
        head.Children.Add(titles);
        DockPanel.SetDock(head, Dock.Top);
        dock.Children.Add(head);

        var filterHost = new Grid { Margin = new Thickness(14, 0, 14, 8) };
        _filter.TextChanged += (_, _) => { BuildList(); HighlightSelected(); };
        _filter.ToolTip = "Show only pages that contain these words";
        System.Windows.Automation.AutomationProperties.SetName(_filter, "Filter pages");
        var hint = Ui.Text("Filter this section…", muted: true).Also(t => { t.IsHitTestVisible = false; t.Margin = new Thickness(32, 0, 0, 0); });
        _filter.TextChanged += (_, _) => hint.Visibility = _filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        filterHost.Children.Add(_filter);
        filterHost.Children.Add(hint);
        filterHost.Children.Add(Ui.Icon(Ic.Filter, 13, "Brush.TextMuted").Also(i => { i.HorizontalAlignment = HorizontalAlignment.Left; i.Margin = new Thickness(11, 0, 0, 0); i.IsHitTestVisible = false; }));
        DockPanel.SetDock(filterHost, Dock.Top);
        dock.Children.Add(filterHost);

        var add = new Button { Style = Ui.S("GhostButton"), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(14, 0, 14, 10), ToolTip = "New page (Ctrl+N)" };
        add.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Icon(Ic.NoteAdd, 15).Also(i => i.Margin = new Thickness(0, 0, 7, 0)), new TextBlock { Text = "New page" } } };
        add.Click += (_, _) => NewPage();
        System.Windows.Automation.AutomationProperties.SetName(add, "New page");
        DockPanel.SetDock(add, Dock.Top);
        dock.Children.Add(add);

        dock.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = _list, Padding = new Thickness(10, 0, 10, 12) });
        pane.Child = dock;
        return pane;
    }

    private void SortMenu(Button anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        foreach (var (key, label) in NoteStore.SortOptions)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Ui.Icon(Ic.Check, 11, "Brush.Accent").Also(i => { i.Width = 20; i.Opacity = App.Settings.NoteSort == key ? 1 : 0; }));
            row.Children.Add(new TextBlock { Text = label });
            var mi = new MenuItem { Header = row };
            mi.Click += (_, _) => SetSort(key);
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    public void SetSort(string key)
    {
        App.Settings.NoteSort = key;
        App.Settings.Save();
        BuildList();
        HighlightSelected();
    }

    public void Filter(string text) => _filter.Text = text;

    /// <summary>The open section's pages in list order (sorted and filtered).</summary>
    public List<Note> Visible()
    {
        if (Section == null) return [];
        var words = _filter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var notes = Section.Notes.Where(n => words.All(w => (n.Title + "\n" + n.Text + "\n" + string.Join(' ', n.Tags)).Contains(w, StringComparison.CurrentCultureIgnoreCase)));
        return NoteStore.Sorted(notes, App.Settings.NoteSort).ToList();
    }

    private void BuildList()
    {
        _listTitle.Text = Section?.Name ?? "No sections";
        int total = Section?.Notes.Count ?? 0;
        var visible = Visible();
        _listCount.Text = _filter.Text.Length > 0 ? $"{visible.Count} of {total} pages" : total == 1 ? "1 page" : $"{total} pages";
        _list.Children.Clear();
        _cards.Clear();
        foreach (var note in visible)
        {
            var card = NoteCard(note);
            _cards[note] = card;
            _list.Children.Add(card);
        }
        if (visible.Count == 0)
        {
            string msg = Section == null ? "Add a section to start writing." : _filter.Text.Length > 0 ? "No pages match." : "No pages yet. Click New page to start.";
            _list.Children.Add(Ui.Wrap(msg, muted: true).Also(t => { t.Margin = new Thickness(12, 20, 12, 0); t.TextAlignment = TextAlignment.Center; }));
        }
    }

    private Border NoteCard(Note note)
    {
        var card = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 0, 4), Cursor = Cursors.Hand, BorderThickness = new Thickness(1) };
        FillCard(card, note);
        card.MouseEnter += (_, _) => { if (note != Current) card.SetResourceReference(Border.BackgroundProperty, "Brush.SurfaceAlt"); };
        card.MouseLeave += (_, _) => { if (note != Current) card.SetResourceReference(Border.BackgroundProperty, "Brush.Surface"); };
        card.MouseLeftButtonUp += (_, _) => { if (note != Current) ShowNote(note); };
        var menu = new ContextMenu();
        menu.Opened += (_, _) =>
        {
            menu.Items.Clear();
            menu.Items.Add(Item(Ic.Pin, note.Pinned ? "Unpin" : "Pin to top", () => TogglePin(note)));
            foreach (var mi in ExportUi.Items(() => [note], "page", note.DisplayTitle)) menu.Items.Add(mi);
            menu.Items.Add(Item(Ic.Delete, "Delete page…", () => DeleteNote(note), danger: true));
        };
        menu.Items.Add(new MenuItem()); // filled when opened
        card.ContextMenu = menu;
        System.Windows.Automation.AutomationProperties.SetName(card, note.DisplayTitle);
        return card;
    }

    private static void FillCard(Border card, Note note)
    {
        var text = new StackPanel();
        var titleRow = new DockPanel();
        if (note.Pinned) titleRow.Children.Add(Ui.Icon(Ic.Pin, 12, "Brush.Accent", filled: true).Also(i => { i.Margin = new Thickness(0, 0, 6, 0); DockPanel.SetDock(i, Dock.Left); }));
        titleRow.Children.Add(Ui.Text(note.DisplayTitle, muted: string.IsNullOrWhiteSpace(note.Title), size: 14, weight: FontWeights.SemiBold));
        text.Children.Add(titleRow);
        var snippet = Ui.Wrap(note.Snippet, muted: true, size: 12.5, lineHeight: 18);
        snippet.MaxHeight = 36;
        snippet.TextTrimming = TextTrimming.CharacterEllipsis;
        snippet.Margin = new Thickness(0, 4, 0, 8);
        text.Children.Add(snippet);
        var foot = new StackPanel { Orientation = Orientation.Horizontal };
        foot.Children.Add(Ui.Text(NoteFormat.Friendly(note.Edited), muted: true, size: 11.5));
        int open = NoteFormat.Tasks(note.Text).Count(t => !t.Done);
        if (open > 0) foot.Children.Add(Ui.Chip($"{open} to do", Ic.Task).Also(c => c.Margin = new Thickness(10, 0, 0, 0)));
        else if (note.Tags.Count > 0) foot.Children.Add(Ui.Chip(note.Tags[0], Ic.Tag).Also(c => c.Margin = new Thickness(10, 0, 0, 0)));
        text.Children.Add(foot);
        card.Child = text;
    }

    private void RefreshCard(Note? note)
    {
        if (note != null && _cards.TryGetValue(note, out var card)) FillCard(card, note);
        UpdateHeader();
    }

    private void HighlightSelected()
    {
        foreach (var (note, card) in _cards)
        {
            bool selected = note == Current;
            card.SetResourceReference(Border.BackgroundProperty, selected ? "Brush.AccentSoft" : "Brush.Surface");
            card.SetResourceReference(Border.BorderBrushProperty, selected ? "Brush.AccentSoft" : "Brush.Surface");
        }
    }

    // ===== Editor pane =====

    private UIElement BuildEditorPane()
    {
        var dock = new DockPanel();
        dock.SetResourceReference(Panel.BackgroundProperty, "Brush.Paper");
        var top = new DockPanel { Margin = new Thickness(24, 14, 20, 8) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        _pin.SetResourceReference(ForegroundProperty, "Brush.Text");
        _pin.Click += (_, _) => { if (Current != null) TogglePin(Current); };
        System.Windows.Automation.AutomationProperties.SetName(_pin, "Pin");
        actions.Children.Add(Ui.ToolButton("Page history", Ic.History, "Page history (coming soon)"));
        actions.Children.Add(_pin);
        actions.Children.Add(Ui.SoonButton("Sharing", Ic.Share, "Share", "PrimaryButton").Also(b => { b.Margin = new Thickness(8, 0, 6, 0); b.Padding = new Thickness(14, 7, 14, 7); }));
        var more = new Button { Style = Ui.S("BaseButton"), Padding = new Thickness(7), MinHeight = 32, MinWidth = 32, ToolTip = "More" };
        more.SetResourceReference(ForegroundProperty, "Brush.Text");
        more.Content = Ui.Icon(Ic.More, 15);
        more.Click += (_, _) =>
        {
            if (Current is not Note note) return;
            var menu = new ContextMenu { PlacementTarget = more, Placement = PlacementMode.Bottom };
            menu.Items.Add(Item(Ic.Pin, note.Pinned ? "Unpin" : "Pin to top", () => TogglePin(note)));
            menu.Items.Add(new Separator());
            foreach (var mi in ExportUi.Items(() => [note], "page", note.DisplayTitle)) menu.Items.Add(mi);
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(Ic.Delete, "Delete page…", () => DeleteNote(note), danger: true));
            menu.IsOpen = true;
        };
        System.Windows.Automation.AutomationProperties.SetName(more, "More");
        actions.Children.Add(more);
        DockPanel.SetDock(actions, Dock.Right);
        top.Children.Add(actions);
        top.Children.Add(_crumbs);
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);
        dock.Children.Add(Editor);
        return dock;
    }

    private void UpdateHeader()
    {
        _crumbs.Text = Book == null ? "" : Section == null ? Book.Name : $"{Book.Name}  ›  {Section.Name}";
        bool pinned = Current?.Pinned == true;
        _pin.Content = Ui.Icon(Ic.Pin, 15, pinned ? "Brush.Accent" : null, filled: pinned);
        _pin.ToolTip = pinned ? "Unpin" : "Pin to top";
        _pin.IsEnabled = Current != null;
    }
}
