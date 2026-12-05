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
public sealed partial class NotesView : UserControl
{
    public Notebook? Book { get; private set; }
    public Section? Section { get; private set; }
    /// <summary>The section group whose tabs are showing ("" = the notebook's top level).</summary>
    public string GroupPath { get; private set; } = "";
    public Note? Current => Editor.Note;
    public NoteEditor Editor { get; } = new();
    /// <summary>The password box shown for a locked section.</summary>
    public LockedSectionPanel LockedPanel => _locked;

    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _list = new();
    private readonly TextBlock _listTitle = new() { Style = Ui.S("CardTitle"), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _listCount = Ui.Text("", muted: true, size: 12.5);
    private readonly TextBox _filter = new() { Padding = new Thickness(30, 6, 8, 6), MinHeight = 34 };
    private readonly TextBlock _crumbs = Ui.Text("", muted: true, size: 12.5);
    private readonly Button _pin = new() { Style = Ui.S("BaseButton"), Padding = new Thickness(7), MinHeight = 32, MinWidth = 32 };
    private readonly Button _star = new() { Style = Ui.S("BaseButton"), Padding = new Thickness(7), MinHeight = 32, MinWidth = 32 };
    private readonly Button _bell = new() { Style = Ui.S("BaseButton"), Padding = new Thickness(7), MinHeight = 32, MinWidth = 32 };
    private readonly Button _history = new() { Style = Ui.S("BaseButton"), Padding = new Thickness(7), MinHeight = 32, MinWidth = 32, ToolTip = "Page history" };
    private readonly Button _share = new() { Style = Ui.S("PrimaryButton"), Margin = new Thickness(8, 0, 6, 0), Padding = new Thickness(14, 7, 14, 7) };
    private readonly Button _notebookButton = new() { Style = Ui.S("BaseButton"), Padding = new Thickness(8, 6, 10, 6), Margin = new Thickness(0, 0, 14, 8), ToolTip = "Switch notebook" };
    private readonly Dictionary<Note, Border> _cards = [];
    private readonly Button _newPage = new();
    private readonly LockedSectionPanel _locked = new();
    private readonly Border _viewOnly = new() { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(14, 0, 14, 10), Visibility = Visibility.Collapsed };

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
        PreviewKeyDown += OnPickKeys;
        Loaded += (_, _) => NoteStore.Changed += OnStoreChanged;
        Unloaded += (_, _) => { NoteStore.Changed -= OnStoreChanged; Editor.Flush(); };

        if (note != null && NoteStore.Locate(note) is { } where) Open(where.Book, where.Section, note);
        else if (section != null && NoteStore.BookOf(section) is { } b) Open(b, section, null);
        else ShowBook(book ?? NoteStore.Notebooks.FirstOrDefault());
    }

    // ===== Navigation =====

    public void ShowBook(Notebook? book)
    {
        var first = book == null ? null : NoteStore.SectionsIn(book, "").FirstOrDefault() ?? book.Sections.FirstOrDefault();
        Open(book, first, null, first?.Group ?? "");
    }

    public void ShowSection(Section section) => Open(NoteStore.BookOf(section) ?? Book, section, null);

    /// <summary>Shows the tabs inside a section group (and opens its first section).</summary>
    public void OpenGroup(string path)
    {
        if (Book == null) return;
        Open(Book, NoteStore.SectionsIn(Book, path).FirstOrDefault(), null, path);
    }

    public void ShowNote(Note note)
    {
        if (NoteStore.Locate(note) is { } where && where.Section != Section) { Open(where.Book, where.Section, note); return; }
        Editor.Show(note);
        HighlightSelected();
        UpdateHeader();
    }

    private void Open(Notebook? book, Section? section, Note? note, string? group = null)
    {
        Editor.Flush();
        Book = book;
        Section = section;
        GroupPath = group ?? section?.Group ?? "";
        _filter.Text = "";
        ResetPicks();
        Editor.ReadOnly = book?.ReadOnly == true;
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
        if (Book != null && GroupPath.Length > 0 && !Book.Groups.Contains(GroupPath, StringComparer.CurrentCultureIgnoreCase))
            GroupPath = Section?.Group ?? "";
        bool wasLocked = _locked.IsVisible || _locked.Visibility == Visibility.Visible;
        BuildTabs();
        BuildList();
        if (Editor.Note != null && NoteStore.Locate(Editor.Note) == null) Editor.Show(Visible().FirstOrDefault());
        else if (Editor.Note == null && wasLocked && !SectionLocks.IsLocked(Section)) Editor.Show(Visible().FirstOrDefault()); // just unlocked
        else Editor.UpdateMeta();
        HighlightSelected();
        UpdateHeader();
    }

    // ===== Creating and deleting =====

    /// <summary>Adds an untitled page to the open section (making a notebook/section if there are none) and opens it.</summary>
    public Note NewPage(Note? parent = null)
    {
        if (Book == null || Section == null)
        {
            var (b, s) = Book is { } existing && existing.Sections.Count == 0
                ? (existing, NoteStore.AddSection(existing, "Quick notes", existing.Color))
                : NoteStore.DefaultSection();
            Open(b, s, null);
        }
        if (SectionLocks.IsLocked(Section)) { Toaster.Show($"Unlock {Section!.Name} first to add pages to it."); return Editor.Note ?? new Note(); }
        if (Book?.ReadOnly == true) { Toaster.Show($"{Book.Name} is view-only. Ask {Book.SharedBy} for edit access to add pages."); return Editor.Note ?? Section!.Notes.FirstOrDefault() ?? new Note(); }
        var template = Section!.DefaultTemplate is Guid tid ? TemplateStore.Find(tid) : null;
        var note = template != null ? TemplateStore.NewPage(Section!, template) : NoteStore.AddNote(Section!);
        if (parent != null && Section!.Notes.Contains(parent))
        {
            if (parent.Collapsed) parent.Collapsed = false;
            if (!NoteStore.SetParent(note, parent)) Toaster.Show("Subpages can only go two levels deep, so this one was added as a regular page.");
            BuildList();
        }
        ShowNote(note);
        if (!SelfTest.IsRunning) Dispatcher.BeginInvoke(() => Editor.TitleBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        return note;
    }

    /// <summary>A new page in the open section, filled in from a template.</summary>
    public Note NewPageFromTemplate(NoteTemplate template, DateTime? day = null)
    {
        if (Book == null || Section == null || Book.ReadOnly || SectionLocks.IsLocked(Section))
        {
            var (b, s) = NoteStore.DefaultSection();
            Open(b, s, null);
        }
        var note = TemplateStore.NewPage(Section!, template, day);
        ShowNote(note);
        return note;
    }

    /// <summary>Lets the user pick a template, then makes a page from it.</summary>
    public void NewPageFromTemplatePicker()
    {
        if (TemplatePicker.Pick("New page from a template", "Use template") is { } t) NewPageFromTemplate(t);
    }

    private void ChooseDefaultTemplate(Section section)
    {
        var current = section.DefaultTemplate is Guid id ? TemplateStore.Find(id) : null;
        var picked = TemplatePicker.Pick($"Default template for {section.Name}", "Use for new pages", allowBlank: true, selected: current);
        if (picked == null) return;
        NoteStore.SetDefaultTemplate(section, picked == TemplatePicker.Blank ? null : picked.Id);
        Toaster.Show(picked == TemplatePicker.Blank ? $"New pages in {section.Name} start blank" : $"New pages in {section.Name} start from {picked.Name}");
    }

    public void ShowHistory()
    {
        if (Current is not Note note) return;
        if (SectionLocks.IsProtected(Section)) { Toaster.Show("Pages in password-protected sections don't keep a history."); return; }
        if (PageHistoryDialog.Run(note)) Editor.Show(note);
    }

    public void SetReminder()
    {
        if (Current is not Note note) return;
        Editor.Flush();
        ReminderDialog.Run(note);
        UpdateHeader();
    }

    private void SaveAsTemplate()
    {
        if (Current is not Note note) return;
        Editor.Flush();
        TemplateUi.SaveFromPage(note);
    }

    private void AddSection()
    {
        if (Book == null) { MainWindow.Instance?.NewNotebook(); return; }
        var color = NoteStore.NextColor(Book.Sections.Select(s => s.Color));
        string where = GroupPath.Length > 0 ? $"the {NoteStore.GroupName(GroupPath)} group" : Book.Name;
        if (Prompts.AskName("New section", $"Add a tabbed section to {where}.", "Add section", "", color, "Section") is { } r)
        {
            var section = NoteStore.AddSection(Book, r.Name, r.Color);
            if (GroupPath.Length > 0) NoteStore.MoveSection(Book, section, GroupPath);
            Open(Book, section, null);
        }
    }

    private void AddGroup()
    {
        if (Book == null) return;
        if (Prompts.AskText("New section group", "Section groups hold sections (and other groups), like folders of tabs.", "Create group", "", "Group name") is string name)
        {
            string path = NoteStore.AddGroup(Book, GroupPath, name);
            OpenGroup(path);
        }
    }

    private void RenameGroup(string path)
    {
        if (Book == null) return;
        if (Prompts.AskText("Rename section group", "", "Save", NoteStore.GroupName(path), "Group name") is string name)
        {
            string renamed = NoteStore.RenameGroup(Book, path, name);
            if (NoteStore.InGroup(GroupPath, path)) GroupPath = renamed + GroupPath[path.Length..];
            BuildTabs();
        }
    }

    private void UngroupGroup(string path)
    {
        if (Book == null) return;
        if (NoteStore.InGroup(GroupPath, path)) GroupPath = NoteStore.GroupParent(path);
        NoteStore.Ungroup(Book, path);
    }

    private void DeleteGroup(string path)
    {
        if (Book == null) return;
        var sections = Book.Sections.Where(s => NoteStore.InGroup(s.Group, path)).ToList();
        int pages = sections.Sum(s => s.Notes.Count);
        if (!Prompts.Confirm("Delete section group?", $"\"{NoteStore.GroupName(path)}\" with {sections.Count} section{(sections.Count == 1 ? "" : "s")} and {pages} page{(pages == 1 ? "" : "s")} will move to the Trash. To keep them here, choose Ungroup instead.", "Move to Trash")) return;
        if (NoteStore.InGroup(GroupPath, path)) GroupPath = NoteStore.GroupParent(path);
        NoteStore.DeleteGroup(Book, path);
    }

    /// <summary>Lists where a section can move: the top level, every group, or a new group.</summary>
    private void MoveSectionMenu(Section section, FrameworkElement anchor)
    {
        if (Book == null) return;
        var book = Book;
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = "Move section to…", IsEnabled = false });
        if (section.Group.Length > 0) menu.Items.Add(Item(Ic.Notebook, $"{book.Name} (top level)", () => NoteStore.MoveSection(book, section, "")));
        foreach (var g in book.Groups.OrderBy(g => g, StringComparer.CurrentCultureIgnoreCase))
        {
            if (g.Equals(section.Group, StringComparison.CurrentCultureIgnoreCase)) continue;
            string path = g;
            menu.Items.Add(Item(Ic.Folder, new string(' ', 3 * path.Count(c => c == '/')) + NoteStore.GroupName(path), () => NoteStore.MoveSection(book, section, path)));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Ic.Add, "New group…", () =>
        {
            if (Prompts.AskText("New section group", $"Create a group and move \"{section.Name}\" into it.", "Create and move", "", "Group name") is string name)
                NoteStore.MoveSection(book, section, NoteStore.AddGroup(book, section.Group, name));
        }));
        menu.IsOpen = true;
    }

    // ===== Subpages =====

    /// <summary>Makes a page a subpage of the page above it in the list (like pressing Tab in OneNote).</summary>
    public bool MakeSubpage(Note note)
    {
        if (Section == null) return false;
        var tree = NoteStore.Tree(Section, App.Settings.NoteSort);
        int i = tree.FindIndex(t => t.Note == note);
        if (i <= 0) { Toaster.Show("There's no page above this one to put it under."); return false; }
        int depth = tree[i].Depth;
        var above = tree.Take(i).LastOrDefault(t => t.Depth == depth);
        if (above.Note == null) { Toaster.Show("There's no page at the same level above this one."); return false; }
        if (!NoteStore.SetParent(note, above.Note)) { Toaster.Show("Subpages can only go two levels deep."); return false; }
        if (above.Note.Collapsed) NoteStore.SetCollapsed(above.Note, false);
        return true;
    }

    /// <summary>Moves a subpage up one level.</summary>
    public void Promote(Note note)
    {
        if (Section == null || note.ParentId is not Guid pid) return;
        var parent = Section.Notes.FirstOrDefault(n => n.Id == pid);
        var grand = parent?.ParentId is Guid gid ? Section.Notes.FirstOrDefault(n => n.Id == gid) : null;
        NoteStore.SetParent(note, grand);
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
        if (Prompts.Confirm("Delete section?", $"\"{section.Name}\" and its {n} page{(n == 1 ? "" : "s")} will move to the Trash. You can restore them from there.", "Move to Trash"))
        {
            NoteStore.DeleteSection(Book, section);
            MainWindow.UndoDelete(section.Name, NoteStore.Trash.FirstOrDefault(t => t.Section == section));
        }
    }

    private void TogglePin(Note note) => NoteStore.SetPinned(note, !note.Pinned);

    private void DeleteNote(Note note)
    {
        if (!ConfirmForGood([note])) return;
        int linked = TaskHawkLink.SentLinks(note);
        if (linked > 0)
        {
            var d = new DeletePageDialog(note, linked);
            if (d.ShowDialog() != true) return;
            TaskHawkLink.DeleteTasksWithNextPage = d.DeleteTasks;
            if (note == Editor.Note) Editor.Show(null);
            NoteStore.DeleteNote(note);
            MainWindow.UndoDelete(note.DisplayTitle, NoteStore.Trash.FirstOrDefault(t => t.Note == note));
            return;
        }
        // Pages go to the Trash right away; the message has Undo.
        if (note == Editor.Note) Editor.Show(null);
        NoteStore.DeleteNote(note);
        MainWindow.UndoDelete(note.DisplayTitle, NoteStore.Trash.FirstOrDefault(t => t.Note == note));
    }

    /// <summary>Pages in a password-protected section skip the Trash (it isn't encrypted), so ask first.</summary>
    internal bool ConfirmForGood(IReadOnlyList<Note> notes)
    {
        if (!notes.Any(n => NoteStore.Locate(n)?.Section.Lock != null)) return true;
        string what = notes.Count == 1 ? $"\"{notes[0].DisplayTitle}\"" : $"These {notes.Count} pages";
        return Prompts.Confirm(notes.Count == 1 ? "Delete page for good?" : $"Delete {notes.Count} pages for good?",
            $"{what} {(notes.Count == 1 ? "is" : "are")} in a password-protected section, so {(notes.Count == 1 ? "it" : "they")} won't go to the Trash. This can't be undone.", "Delete for good");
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
        foreach (var stack in NoteStore.ActiveNotebooks.GroupBy(b => b.Stack).OrderBy(g => g.Key.Length == 0 ? 1 : 0).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            if (stack.Key.Length > 0) menu.Items.Add(new MenuItem { Header = stack.Key.ToUpperInvariant(), IsEnabled = false, FontSize = 11 });
            foreach (var book in stack)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(stack.Key.Length > 0 ? 10 : 0, 0, 0, 0) };
                row.Children.Add(Ui.Dot(book.Color, 10).Also(d => d.Margin = new Thickness(0, 0, 10, 0)));
                row.Children.Add(new TextBlock { Text = book.Name, FontWeight = book == Book ? FontWeights.SemiBold : FontWeights.Normal });
                var mi = new MenuItem { Header = row };
                mi.Click += (_, _) => ShowBook(book);
                menu.Items.Add(mi);
            }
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
            menu.Items.Add(Item(Ic.Star, book.Favorite ? "Remove from favorites" : "Add to favorites", () => NoteStore.SetFavorite(book, !book.Favorite)));
            menu.Items.Add(Item(Ic.Notebook, "Move to stack…", () => MainWindow.Instance?.ChooseStack(book)));
            menu.Items.Add(Item(Ic.Folder, book.Archived ? "Unarchive" : "Archive notebook", () => MainWindow.Instance?.ToggleArchive(book)));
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
        {
            if (GroupPath.Length > 0) _tabs.Children.Add(UpTab());
            foreach (var group in NoteStore.ChildGroups(Book, GroupPath))
                _tabs.Children.Add(GroupTab(group));
            foreach (var section in NoteStore.SectionsIn(Book, GroupPath))
                _tabs.Children.Add(SectionTab(section));
        }

        var add = new Button { Style = Ui.S("BaseButton"), Padding = new Thickness(12, 8, 12, 8), ToolTip = "Add a section or section group", VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2) };
        add.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Icon(Ic.Add, 13, "Brush.TextMuted"), Ui.Text("Add", muted: true, size: 13).Also(t => t.Margin = new Thickness(6, 0, 0, 0)), Ui.Icon(Ic.ChevronDown, 9, "Brush.TextMuted").Also(i => i.Margin = new Thickness(6, 2, 0, 0)) } };
        add.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = add, Placement = PlacementMode.Bottom };
            menu.Items.Add(Item(Ic.Section, "New section…", AddSection));
            menu.Items.Add(Item(Ic.Folder, "New section group…", AddGroup));
            menu.IsOpen = true;
        };
        System.Windows.Automation.AutomationProperties.SetName(add, "Add section");
        if (Book?.ReadOnly != true) _tabs.Children.Add(add);
        // View-only shared notebooks: no new pages; say why.
        bool ro = Book?.ReadOnly == true;
        _newPage.Visibility = ro ? Visibility.Collapsed : Visibility.Visible;
        _viewOnly.Visibility = ro ? Visibility.Visible : Visibility.Collapsed;
        if (ro)
        {
            var note = new DockPanel();
            note.Children.Add(Ui.Icon(Ic.Eye, 14, "Brush.Accent").Also(i => { i.Margin = new Thickness(0, 0, 8, 0); DockPanel.SetDock(i, Dock.Left); }));
            note.Children.Add(Ui.Wrap($"View only. {Book!.SharedBy} shared this notebook with you; you can read and copy its pages.", size: 12.5));
            _viewOnly.Child = note;
        }
    }

    /// <summary>"‹ Up" tab shown inside a section group, with the group's name.</summary>
    private UIElement UpTab()
    {
        string parent = NoteStore.GroupParent(GroupPath);
        var tab = new Border { CornerRadius = new CornerRadius(10, 10, 0, 0), Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand, Padding = new Thickness(10, 9, 12, 10), ToolTip = parent.Length > 0 ? $"Back to {NoteStore.GroupName(parent)}" : $"Back to {Book?.Name}" };
        tab.SetResourceReference(Border.BackgroundProperty, "Brush.AccentSoft");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Ui.Icon(Ic.ChevronLeft, 12, "Brush.Accent").Also(i => i.Margin = new Thickness(0, 1, 6, 0)));
        row.Children.Add(Ui.Icon(Ic.Folder, 14, "Brush.Accent", filled: true).Also(i => i.Margin = new Thickness(0, 0, 6, 0)));
        row.Children.Add(Ui.Text(NoteStore.GroupName(GroupPath), size: 13.5, weight: FontWeights.SemiBold));
        tab.Child = row;
        tab.MouseLeftButtonUp += (_, _) => OpenGroup(parent);
        System.Windows.Automation.AutomationProperties.SetName(tab, "Back up");
        return tab;
    }

    private UIElement GroupTab(string path)
    {
        var tab = new Border { CornerRadius = new CornerRadius(10, 10, 0, 0), BorderThickness = new Thickness(1, 1, 1, 0), Margin = new Thickness(0, 0, 4, -1), Cursor = Cursors.Hand, Padding = new Thickness(12, 11, 14, 10) };
        tab.SetResourceReference(Border.BorderBrushProperty, "Brush.Bg");
        tab.SetResourceReference(Border.BackgroundProperty, "Brush.Bg");
        int count = Book == null ? 0 : Book.Sections.Count(s => NoteStore.InGroup(s.Group, path));
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Ui.Icon(Ic.Folder, 14, "Brush.TextMuted", filled: true).Also(i => i.Margin = new Thickness(0, 0, 7, 0)));
        row.Children.Add(Ui.Text(NoteStore.GroupName(path), muted: true, size: 13.5).Also(t => t.MaxWidth = 180));
        tab.Child = row;
        tab.ToolTip = $"Section group · {count} section{(count == 1 ? "" : "s")} · right-click for options";
        tab.MouseEnter += (_, _) => tab.SetResourceReference(Border.BackgroundProperty, "Brush.SurfaceAlt");
        tab.MouseLeave += (_, _) => tab.SetResourceReference(Border.BackgroundProperty, "Brush.Bg");
        tab.MouseLeftButtonUp += (_, _) => OpenGroup(path);
        var menu = new ContextMenu();
        menu.Items.Add(Item(Ic.Folder, "Open group", () => OpenGroup(path)));
        menu.Items.Add(Item(Ic.Compose, "Rename group…", () => RenameGroup(path)));
        menu.Items.Add(Item(Ic.ChevronLeft, "Ungroup (keep its sections)", () => UngroupGroup(path)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Ic.Delete, "Delete group and its sections…", () => DeleteGroup(path), danger: true));
        tab.ContextMenu = menu;
        System.Windows.Automation.AutomationProperties.SetName(tab, "Group " + NoteStore.GroupName(path));
        return tab;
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
        label.MaxWidth = 200;
        var labelRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 8, 16, 10) };
        if (section.Lock != null)
        {
            bool open = SectionLocks.IsOpen(section);
            labelRow.Children.Add(Ui.Icon(open ? Ic.ShieldLock : Ic.Lock, 12, open ? "Brush.Accent" : "Brush.TextMuted").Also(i => { i.Margin = new Thickness(0, 0, 6, 0); i.VerticalAlignment = VerticalAlignment.Center; }));
        }
        labelRow.Children.Add(label);
        stack.Children.Add(labelRow);
        tab.Child = stack;
        tab.ToolTip = SectionLocks.IsLocked(section) ? "Password protected · locked · right-click for options"
            : (section.Lock != null ? "Password protected · open · " : "") + $"{section.Notes.Count} page{(section.Notes.Count == 1 ? "" : "s")} · right-click for options";
        tab.MouseEnter += (_, _) => { if (section != Section) tab.SetResourceReference(Border.BackgroundProperty, "Brush.SurfaceAlt"); };
        tab.MouseLeave += (_, _) => { if (section != Section) tab.SetResourceReference(Border.BackgroundProperty, "Brush.Bg"); };
        tab.MouseLeftButtonUp += (_, _) => { if (section != Section) ShowSection(section); };
        var menu = new ContextMenu();
        menu.Items.Add(Item(Ic.NoteAdd, "New page here", () => { ShowSection(section); NewPage(); }));
        menu.Items.Add(Item(Ic.Template, "New page from a template…", () => { ShowSection(section); NewPageFromTemplatePicker(); }));
        menu.Items.Add(Item(Ic.Compose, "Rename or recolor…", () => EditSection(section)));
        menu.Items.Add(Item(Ic.Folder, "Move to group…", () => MoveSectionMenu(section, tab)));
        menu.Items.Add(Item(Ic.Star, section.Favorite ? "Remove from favorites" : "Add to favorites", () => NoteStore.SetFavorite(section, !section.Favorite)));
        menu.Items.Add(Item(Ic.Template, "Default template for new pages…", () => ChooseDefaultTemplate(section)));
        menu.Items.Add(new Separator());
        if (section.Lock == null)
        {
            if (Book?.ReadOnly != true) menu.Items.Add(Item(Ic.ShieldLock, "Password protect this section…", () => new ProtectSectionDialog(section).ShowDialog()));
        }
        else
        {
            if (SectionLocks.IsOpen(section)) menu.Items.Add(Item(Ic.Lock, "Lock section", () => SectionLocks.Lock(section)));
            else menu.Items.Add(Item(Ic.ShieldLock, "Unlock…", () => ShowSection(section)));
            menu.Items.Add(Item(Ic.Lock, "Lock all protected sections (Ctrl+Alt+L)", () => SectionLocks.LockAll(announce: true)));
            if (Book?.ReadOnly != true)
            {
                menu.Items.Add(Item(Ic.Key, "Change password…", () => new ChangeSectionPasswordDialog(section).ShowDialog()));
                menu.Items.Add(Item(Ic.ShieldLock, "Remove password…", () => new RemoveSectionPasswordDialog(section).ShowDialog()));
            }
        }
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
        var pick = BuildPickButton();
        DockPanel.SetDock(pick, Dock.Right);
        head.Children.Add(pick);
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

        var add = _newPage;
        add.Style = Ui.S("GhostButton"); add.HorizontalAlignment = HorizontalAlignment.Stretch; add.Margin = new Thickness(14, 0, 14, 10); add.ToolTip = "New page (Ctrl+N)";
        add.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Icon(Ic.NoteAdd, 15).Also(i => i.Margin = new Thickness(0, 0, 7, 0)), new TextBlock { Text = "New page" } } };
        add.Click += (_, _) => NewPage();
        System.Windows.Automation.AutomationProperties.SetName(add, "New page");
        DockPanel.SetDock(add, Dock.Top);
        dock.Children.Add(add);
        var bar = BuildPickBar();
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);
        _viewOnly.SetResourceReference(Border.BackgroundProperty, "Brush.AccentSoft");
        DockPanel.SetDock(_viewOnly, Dock.Top);
        dock.Children.Add(_viewOnly);

        _list.Focusable = true;
        _list.FocusVisualStyle = null;
        System.Windows.Automation.AutomationProperties.SetName(_list, "Pages");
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

    /// <summary>The open section's pages in list order: a tree of pages and subpages, or a flat list while filtering.</summary>
    public List<Note> Visible() => Rows().Select(r => r.Note).ToList();

    private List<(Note Note, int Depth, bool HasChildren)> Rows()
    {
        if (Section == null) return [];
        var words = _filter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return NoteStore.Tree(Section, App.Settings.NoteSort);
        var notes = Section.Notes.Where(n => words.All(w => (n.Title + "\n" + n.Text + "\n" + string.Join(' ', n.Tags)).Contains(w, StringComparison.CurrentCultureIgnoreCase)));
        return NoteStore.Sorted(notes, App.Settings.NoteSort).Select(n => (n, 0, false)).ToList();
    }

    private void BuildList()
    {
        _listTitle.Text = Section?.Name ?? (GroupPath.Length > 0 ? "No sections in this group" : "No sections");
        int total = Section?.Notes.Count ?? 0;
        var rows = Rows();
        var visible = rows.Select(r => r.Note).ToList();
        bool locked = SectionLocks.IsLocked(Section);
        _listCount.Text = locked ? "Password protected · locked" : _filter.Text.Length > 0 ? $"{visible.Count} of {total} pages" : total == 1 ? "1 page" : $"{total} pages";
        _newPage.IsEnabled = !locked;
        _filter.IsEnabled = !locked;
        _list.Children.Clear();
        _cards.Clear();
        _checks.Clear();
        _picked.IntersectWith(visible);
        foreach (var (note, depth, hasChildren) in rows)
        {
            var card = NoteCard(note, depth, hasChildren);
            _cards[note] = card;
            _list.Children.Add(card);
        }
        if (visible.Count == 0)
        {
            string msg = Section == null ? "Add a section to start writing." : locked ? "This section is locked. Type its password on the right to see its pages." : _filter.Text.Length > 0 ? "No pages match." : "No pages yet. Click New page to start.";
            _list.Children.Add(Ui.Wrap(msg, muted: true).Also(t => { t.Margin = new Thickness(12, 20, 12, 0); t.TextAlignment = TextAlignment.Center; }));
        }
        UpdatePickBar();
    }

    private Border NoteCard(Note note, int depth = 0, bool hasChildren = false)
    {
        var card = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(20 * depth, 0, 0, 4), Cursor = Cursors.Hand, BorderThickness = new Thickness(1) };
        FillCard(card, note, hasChildren);
        card.MouseEnter += (_, _) => { if (!IsLit(note)) card.SetResourceReference(Border.BackgroundProperty, "Brush.SurfaceAlt"); };
        card.MouseLeave += (_, _) => { if (!IsLit(note)) card.SetResourceReference(Border.BackgroundProperty, "Brush.Surface"); };
        card.MouseLeftButtonUp += (_, e) => CardClicked(note, e);
        var menu = new ContextMenu();
        menu.Opened += (_, _) =>
        {
            menu.Items.Clear();
            if (FillPickMenu(menu, note)) return;
            menu.Items.Add(Item(Ic.NoteAdd, "New subpage", () => NewPage(note)));
            menu.Items.Add(Item(Ic.Indent, "Make subpage (of the page above)", () => MakeSubpage(note)));
            if (note.ParentId != null) menu.Items.Add(Item(Ic.ChevronLeft, "Promote (move up a level)", () => Promote(note)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(Ic.Pin, note.Pinned ? "Unpin" : "Pin to top", () => TogglePin(note)));
            menu.Items.Add(Item(Ic.Star, note.Favorite ? "Remove from favorites" : "Add to favorites", () => NoteStore.SetFavorite(note, !note.Favorite)));
            menu.Items.Add(Item(Ic.Alert, note.Reminder != null && !note.ReminderDone ? "Change reminder…" : "Remind me…", () => { ShowNote(note); SetReminder(); }));
            menu.Items.Add(Item(Ic.History, "Page history…", () => { ShowNote(note); ShowHistory(); }));
            foreach (var mi in ExportUi.Items(() => [note], "page", note.DisplayTitle)) menu.Items.Add(mi);
            menu.Items.Add(Item(Ic.MultiSelect, "Select pages…", () => StartPicking(note)));
            menu.Items.Add(Item(Ic.Delete, "Move page to Trash", () => DeleteNote(note), danger: true));
        };
        menu.Items.Add(new MenuItem()); // filled when opened
        card.ContextMenu = menu;
        System.Windows.Automation.AutomationProperties.SetName(card, note.DisplayTitle);
        return card;
    }

    private void FillCard(Border card, Note note, bool hasChildren)
    {
        var text = new StackPanel();
        var titleRow = new DockPanel();
        if (hasChildren)
        {
            // Show/hide this page's subpages
            var toggle = new Border { Width = 18, Height = 18, Margin = new Thickness(-6, 0, 4, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = note.Collapsed ? "Show subpages" : "Hide subpages" };
            toggle.Child = Ui.Icon(note.Collapsed ? Ic.ChevronRight : Ic.ChevronDown, 10, "Brush.TextMuted").Also(i => i.HorizontalAlignment = HorizontalAlignment.Center);
            toggle.MouseLeftButtonUp += (_, e) => { e.Handled = true; NoteStore.SetCollapsed(note, !note.Collapsed); };
            System.Windows.Automation.AutomationProperties.SetName(toggle, note.Collapsed ? "Show subpages" : "Hide subpages");
            DockPanel.SetDock(toggle, Dock.Left);
            titleRow.Children.Add(toggle);
        }
        if (note.Favorite) titleRow.Children.Add(Ui.Icon(Ic.Star, 12, "Brush.Amber", filled: true).Also(i => { i.Margin = new Thickness(0, 0, 6, 0); DockPanel.SetDock(i, Dock.Left); }));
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
        int talk = NoteStore.OpenComments(note);
        if (talk > 0) foot.Children.Add(Ui.Chip(talk.ToString(), Ic.Comment).Also(c => { c.Margin = new Thickness(6, 0, 0, 0); c.ToolTip = talk == 1 ? "1 open comment" : $"{talk} open comments"; }));
        else if (note.Tags.Count > 0) foot.Children.Add(Ui.Chip(note.Tags[0], Ic.Tag).Also(c => c.Margin = new Thickness(10, 0, 0, 0)));
        text.Children.Add(foot);
        // While selecting, a tick box sits at the left of each card.
        var row = new DockPanel();
        var check = new Border { Width = 26, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-4, 1, 4, 0), Background = Brushes.Transparent };
        DockPanel.SetDock(check, Dock.Left);
        row.Children.Add(check);
        row.Children.Add(text);
        _checks[note] = check;
        FillCheck(note);
        card.Child = row;
    }

    private void RefreshCard(Note? note)
    {
        if (note != null && _cards.TryGetValue(note, out var card) && Section != null)
            FillCard(card, note, NoteStore.Children(Section, note).Any());
        UpdateHeader();
    }

    private void HighlightSelected()
    {
        foreach (var (note, card) in _cards)
        {
            bool lit = IsLit(note);
            bool picked = _picked.Contains(note);
            card.SetResourceReference(Border.BackgroundProperty, lit ? "Brush.AccentSoft" : "Brush.Surface");
            card.SetResourceReference(Border.BorderBrushProperty, picked ? "Brush.Accent" : lit ? "Brush.AccentSoft" : "Brush.Surface");
            FillCheck(note);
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
        _star.SetResourceReference(ForegroundProperty, "Brush.Text");
        _star.Click += (_, _) => { if (Current != null) NoteStore.SetFavorite(Current, !Current.Favorite); };
        System.Windows.Automation.AutomationProperties.SetName(_star, "Favorite");
        _pin.Click += (_, _) => { if (Current != null) TogglePin(Current); };
        System.Windows.Automation.AutomationProperties.SetName(_pin, "Pin");
        foreach (var b in new[] { _history, _bell }) b.SetResourceReference(ForegroundProperty, "Brush.Text");
        _history.Content = Ui.Icon(Ic.History, 15);
        _history.Click += (_, _) => ShowHistory();
        System.Windows.Automation.AutomationProperties.SetName(_history, "Page history");
        _bell.Click += (_, _) => SetReminder();
        System.Windows.Automation.AutomationProperties.SetName(_bell, "Reminder");
        _share.Click += (_, _) => { if (Book != null) SharingUi.Share(Book); };
        System.Windows.Automation.AutomationProperties.SetName(_share, "Share");
        actions.Children.Add(_history);
        actions.Children.Add(_bell);
        actions.Children.Add(_star);
        actions.Children.Add(_pin);
        actions.Children.Add(_share);
        var more = new Button { Style = Ui.S("BaseButton"), Padding = new Thickness(7), MinHeight = 32, MinWidth = 32, ToolTip = "More" };
        more.SetResourceReference(ForegroundProperty, "Brush.Text");
        more.Content = Ui.Icon(Ic.More, 15);
        more.Click += (_, _) =>
        {
            if (Current is not Note note) return;
            var menu = new ContextMenu { PlacementTarget = more, Placement = PlacementMode.Bottom };
            menu.Items.Add(Item(Ic.Pin, note.Pinned ? "Unpin" : "Pin to top", () => TogglePin(note)));
            menu.Items.Add(Item(Ic.Alert, note.Reminder != null && !note.ReminderDone ? "Change reminder…" : "Remind me…", SetReminder));
            menu.Items.Add(Item(Ic.History, "Page history…", ShowHistory));
            menu.Items.Add(Item(Ic.Template, "Save as template…", SaveAsTemplate));
            menu.Items.Add(Item(Ic.CalendarDay, note.Day is DateTime d ? $"On the calendar: {d:MMM d}" : "Put on the calendar…", () => CalendarUi.PickDay(note)));
            menu.Items.Add(new Separator());
            foreach (var mi in ExportUi.Items(() => [note], "page", note.DisplayTitle)) menu.Items.Add(mi);
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(Ic.Delete, "Move page to Trash", () => DeleteNote(note), danger: true));
            menu.IsOpen = true;
        };
        System.Windows.Automation.AutomationProperties.SetName(more, "More");
        actions.Children.Add(more);
        DockPanel.SetDock(actions, Dock.Right);
        top.Children.Add(actions);
        top.Children.Add(_crumbs);
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);
        var host = new Grid();
        host.Children.Add(Editor);
        host.Children.Add(_locked);
        dock.Children.Add(host);
        return dock;
    }

    private void UpdateHeader()
    {
        _locked.Show(Section);
        string group = GroupPath.Length > 0 ? "  ›  " + string.Join("  ›  ", GroupPath.Split('/')) : "";
        _crumbs.Text = Book == null ? "" : Section == null ? Book.Name + group : $"{Book.Name}{group}  ›  {Section.Name}";
        bool pinned = Current?.Pinned == true;
        _pin.Content = Ui.Icon(Ic.Pin, 15, pinned ? "Brush.Accent" : null, filled: pinned);
        _pin.ToolTip = pinned ? "Unpin" : "Pin to top";
        _pin.IsEnabled = Current != null;
        bool fav = Current?.Favorite == true;
        _star.Content = Ui.Icon(Ic.Star, 15, fav ? "Brush.Amber" : null, filled: fav);
        _star.ToolTip = fav ? "Remove from favorites" : "Add to favorites";
        _star.IsEnabled = Current != null;
        bool ringing = Current?.Reminder != null && Current.ReminderDone == false;
        _bell.Content = Ui.Icon(ringing ? Ic.AlertOn : Ic.Alert, 15, ringing ? "Brush.Accent" : null, filled: ringing);
        _bell.ToolTip = ringing ? $"Reminder: {Current!.Reminder:ddd, MMM d, h:mm tt}" : "Remind me about this page";
        _bell.IsEnabled = Current != null;
        _history.IsEnabled = Current != null;
        var shareRow = new StackPanel { Orientation = Orientation.Horizontal };
        shareRow.Children.Add(Ui.Icon(Book?.IsShared == true ? Ic.Shared : Ic.Share, 14).Also(i => i.Margin = new Thickness(0, 0, 7, 0)));
        shareRow.Children.Add(new TextBlock { Text = Book?.IsShared == true ? (Book.ReadOnly ? "View only" : "Shared") : "Share", VerticalAlignment = VerticalAlignment.Center });
        _share.Content = shareRow;
        _share.ToolTip = Book == null ? null : Book.IsShared ? (Book.Role == "owner" ? $"{Book.Name} is shared · manage people" : $"Shared with you by {Book.SharedBy}") : $"Share {Book.Name} with other people";
        _share.IsEnabled = Book != null;
    }
}
