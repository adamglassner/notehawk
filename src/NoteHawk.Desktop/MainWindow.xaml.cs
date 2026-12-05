using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NoteHawk.Models;
using NoteHawk.Services;
using NoteHawk.Views;

namespace NoteHawk;

public partial class MainWindow : Window
{
    public static MainWindow? Instance { get; private set; }

    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(2.6) };
    private Notebook? _pendingBook;
    private Note? _pendingNote;
    private string _pendingSearch = "";

    public MainWindow()
    {
        InitializeComponent();
        Instance = this;
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); HideToast(); };

        NavList.ItemsSource = ModuleCatalog.Sidebar;
        BuildNotebookList();
        NoteStore.Changed += (_, _) => BuildNotebookList();

        App.ThemeChanged += OnThemeChanged;
        SyncService.StatusChanged += UpdateSyncCard;
        NoteStore.Changed += (_, _) => UpdateSyncCard();
        SyncService.Load();
        UpdateSyncCard();

        // Drop Evernote, Word or web-page files anywhere on the window to import them.
        AllowDrop = true;
        DragOver += (_, e) =>
        {
            if (e.Handled) return;
            e.Effects = e.Data.GetData(DataFormats.FileDrop) is string[] f && f.Any(Importer.IsSupported) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            if (e.Handled || e.Data.GetData(DataFormats.FileDrop) is not string[] f || !f.Any(Importer.IsSupported)) return;
            e.Handled = true;
            Dispatcher.BeginInvoke(() => ImportDialog.Run(f, (PageHost.Content as NotesView)?.Book));
        };
        SourceInitialized += (_, _) => SystemTheme.ApplyTitleBar(this, App.IsDark);
        UpdateThemeButton();
        RestorePlacement();

        Loaded += async (_, _) =>
        {
            if (SelfTest.IsRunning) { Application.Current.Shutdown(await SelfTest.RunAsync(this)); return; }
            if (Screenshots.IsRunning) { Application.Current.Shutdown(await Screenshots.RunAsync(this)); return; }
            Reminders.Due += note => ReminderPopup.Pop(note);
            Reminders.Start();
            SyncService.Start();
            SectionLocks.Start();
            TextScan.Start();
            // Daily backup: shortly after starting, then checked every hour.
            _backupTimer = new DispatcherTimer(TimeSpan.FromHours(1), DispatcherPriority.ApplicationIdle, (_, _) => Backups.BackUpIfDue(), Dispatcher);
            _backupTimer.Start();
            Dispatcher.BeginInvoke(Backups.BackUpIfDue, DispatcherPriority.ApplicationIdle);
        };

        GoTo(App.StartPage ?? "home");
    }

    // ----- Navigation -----

    private string? _currentKey;
    private bool _selecting;

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (_selecting) return; // GoTo is choosing the page itself
        if (sender is FrameworkElement { DataContext: ModuleInfo module } && module.Key != _currentKey)
            Show(module);
    }

    /// <summary>Selects a sidebar section (or Settings) by key. <paramref name="force"/> rebuilds the page even if it's showing.</summary>
    public void GoTo(string key, bool force = false)
    {
        var module = ModuleCatalog.Find(key) ?? ModuleCatalog.Home;
        // Selecting the sidebar item raises Nav_Checked; don't let that build the page a second time
        // (it would use up a pending notebook/note and then show the default one).
        _selecting = true;
        try
        {
            if (module == ModuleCatalog.Settings)
                foreach (var m in ModuleCatalog.Sidebar) m.IsSelected = false;
            else
                module.IsSelected = true;
        }
        finally { _selecting = false; }
        if (force || _currentKey != module.Key) Show(module);
    }

    private void Show(ModuleInfo module)
    {
        _currentKey = module.Key;
        FrameworkElement page = module.Key switch
        {
            "home" => new HomeView(),
            "notes" => NotesPage(),
            "notebooks" => new NotebooksView(),
            "tasks" => new TasksView(),
            "tags" => new TagsView(),
            "settings" => new SettingsView(),
            "search" => new SearchView(_pendingSearch),
            "calendar" => NewCalendar(),
            "templates" => new TemplatesView(),
            "trash" => new TrashView(),
            "shared" => new SharedView(),
            _ => new HomeView(),
        };
        SetPage(page);
    }

    private DateTime? _pendingDay;
    private DispatcherTimer? _backupTimer;


    private CalendarView NewCalendar()
    {
        var view = new CalendarView();
        if (_pendingDay is DateTime d) view.GoToDay(d);
        _pendingDay = null;
        return view;
    }

    /// <summary>Opens the Calendar on a day.</summary>
    public void OpenCalendar(DateTime day)
    {
        if (CurrentPage is CalendarView view) { view.GoToDay(day); return; }
        _pendingDay = day;
        GoTo("calendar", force: true);
    }

    /// <summary>Opens (or starts) today's journal page.</summary>
    public void OpenJournal() => OpenNote(CalendarData.OpenJournal(DateTime.Today));

    /// <summary>New page from a template: in the open section on the Notes screen, otherwise where you last worked.</summary>
    public void NewFromTemplate()
    {
        if (TemplatePicker.Pick("New page from a template", "Use template") is not { } t) return;
        if (PageHost.Content is NotesView view) view.NewPageFromTemplate(t);
        else TemplatesView.Use(t);
    }

    private NotesView NotesPage()
    {
        var view = new NotesView(_pendingBook, _pendingSection, _pendingNote);
        _pendingBook = null;
        _pendingSection = null;
        _pendingNote = null;
        return view;
    }

    /// <summary>Opens the Notes screen on a notebook (sidebar notebook list, Home, Notebooks page).</summary>
    public void OpenNotebook(Notebook book)
    {
        if (PageHost.Content is NotesView view) { view.ShowBook(book); return; }
        _pendingBook = book;
        GoTo("notes", force: true);
    }

    /// <summary>Opens the Notes screen on one note (Home, search results, tasks).</summary>
    public void OpenNote(Note note)
    {
        if (PageHost.Content is NotesView view) { view.ShowNote(note); return; }
        _pendingNote = note;
        GoTo("notes", force: true);
    }

    /// <summary>Opens the Search page, optionally with words already typed.</summary>
    public void OpenSearch(string query = "")
    {
        _pendingSearch = query;
        GoTo("search", force: true);
        _pendingSearch = "";
    }

    /// <summary>New note: on the Notes screen it goes in the open section, otherwise in the first notebook.</summary>
    public Note NewNote()
    {
        if (PageHost.Content is not NotesView)
        {
            var (book, _) = NoteStore.DefaultSection();
            _pendingBook = book;
            GoTo("notes", force: true);
        }
        return ((NotesView)PageHost.Content).NewPage();
    }

    public void NewNotebook()
    {
        var color = NoteStore.NextColor(NoteStore.Notebooks.Select(b => b.Color));
        if (Prompts.AskName("New notebook", "Notebooks hold sections, and sections hold pages.", "Create notebook", "", color, "Notebook") is { } r)
            OpenNotebook(NoteStore.AddNotebook(r.Name, r.Color));
    }

    public void EditNotebook(Notebook book)
    {
        if (Prompts.AskName("Rename notebook", "Change the notebook's name or color.", "Save", book.Name, book.Color, "Notebook") is { } r)
            NoteStore.UpdateNotebook(book, r.Name, r.Color);
    }

    public void DeleteNotebook(Notebook book)
    {
        int pages = book.NoteCount;
        if (book.IsShared && book.Role != "owner")
        {
            if (Prompts.Confirm("Leave shared notebook?", $"\"{book.Name}\" was shared with you by {book.SharedBy}. It will be removed from your notebooks; {book.SharedBy} keeps it. They can share it with you again.", "Leave notebook"))
                SharingUi.Leave(book);
            return;
        }
        if (Prompts.Confirm("Delete notebook?", $"\"{book.Name}\" with its {book.Sections.Count} section{(book.Sections.Count == 1 ? "" : "s")} and {pages} page{(pages == 1 ? "" : "s")} will move to the Trash. You can restore it from there." + (book.IsShared ? " People you shared it with lose access." : ""), "Move to Trash"))
        {
            if (book.IsShared) SharingUi.StopSharing(book, quiet: true);
            NoteStore.DeleteNotebook(book);
            UndoDelete(book.Name, NoteStore.Trash.FirstOrDefault(t => t.Notebook == book));
        }
    }

    /// <summary>"Moved X to the Trash · Undo".</summary>
    public static void UndoDelete(string name, TrashItem? item)
    {
        if (item == null) return;
        Toaster.Show($"Moved \"{name}\" to the Trash", "Undo", () =>
        {
            if (!NoteStore.Trash.Contains(item)) return;
            NoteStore.Restore(item);
            if (item.Note != null) Instance?.OpenNote(item.Note);
            else if (item.Notebook != null) Instance?.OpenNotebook(item.Notebook);
            Toaster.Show($"Restored \"{name}\"");
        });
    }

    /// <summary>"Moved 4 pages to the Trash · Undo" (one Undo puts them all back).</summary>
    public static void UndoDeleteMany(IReadOnlyList<TrashItem> items)
    {
        if (items.Count == 0) return;
        if (items.Count == 1) { UndoDelete(items[0].Note?.DisplayTitle ?? "page", items[0]); return; }
        Toaster.Show($"Moved {items.Count} pages to the Trash", "Undo", () =>
        {
            NoteStore.RestoreAll(items);
            Toaster.Show($"Restored {items.Count} pages");
        });
    }

    public object? CurrentPage => PageHost.Content is ScrollViewer { Content: ContentControl { Content: var inner } } ? inner : PageHost.Content;

    private void SetPage(FrameworkElement page)
    {
        // The notes screen fills the window; every other page scrolls with the usual Hawkline margins.
        FrameworkElement host = page is NotesView
            ? page
            : new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(40, 32, 40, 36),
                Focusable = false,
                Content = new ContentControl { MaxWidth = 1240, Content = page, Focusable = false },
            };
        if (PageHost.Content is NotesView old) old.Editor.Flush();
        PageHost.Content = host;
        if (SelfTest.IsRunning || Screenshots.IsRunning) return;

        // A short fade-and-rise so page changes feel smooth.
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        host.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        PageShift.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
            new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
    }

    private void BuildNotebookList()
    {
        BuildExtraLists();
        NotebookList.Children.Clear();
        var active = NoteStore.ActiveNotebooks.ToList();
        // Notebooks in stacks first (each stack folds up), then notebooks without a stack.
        foreach (var stack in active.Where(b => b.Stack.Length > 0).GroupBy(b => b.Stack, StringComparer.CurrentCultureIgnoreCase).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            string key = "stack:" + stack.Key;
            bool folded = App.Settings.IsCollapsed(key);
            NotebookList.Children.Add(StackHeader(stack.Key, stack.Count(), folded, key));
            if (!folded)
                foreach (var book in stack) NotebookList.Children.Add(NotebookButton(book, indent: 14));
        }
        foreach (var book in active.Where(b => b.Stack.Length == 0)) NotebookList.Children.Add(NotebookButton(book, indent: 0));
        if (active.Count == 0)
        {
            var empty = new TextBlock { Text = "No notebooks yet", FontSize = 12.5, Margin = new Thickness(14, 4, 0, 0) };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Brush.SidebarMuted");
            NotebookList.Children.Add(empty);
        }
        int archived = NoteStore.Notebooks.Count(b => b.Archived);
        if (archived > 0)
            NotebookList.Children.Add(SidebarRow(Ic.Folder, $"Archive ({archived})", null, 0, () => GoTo("notebooks", force: true), "Archived notebooks", muted: true));
    }

    private Button NotebookButton(Notebook book, double indent)
    {
        var row = new DockPanel();
        var count = new TextBlock { Text = book.NoteCount.ToString(), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        count.SetResourceReference(TextBlock.ForegroundProperty, "Brush.SidebarMuted");
        DockPanel.SetDock(count, Dock.Right);
        row.Children.Add(count);
        row.Children.Add(new Border { Width = 18, Margin = new Thickness(0, 0, 12, 0), Child = Ui.Dot(book.Color, 10).Also(d => d.HorizontalAlignment = HorizontalAlignment.Center) });
        row.Children.Add(new TextBlock { Text = book.Name, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var b = new Button { Style = (Style)FindResource("SidebarButton"), Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(14 + indent, 8, 14, 8), ToolTip = $"{book.Sections.Count} sections · right-click for options" };
        System.Windows.Automation.AutomationProperties.SetName(b, book.Name);
        b.Click += (_, _) => OpenNotebook(book);
        var menu = new ContextMenu();
        menu.Items.Add(NotesView.Item(Ic.Compose, "Rename or recolor…", () => EditNotebook(book)));
        menu.Items.Add(NotesView.Item(Ic.Star, book.Favorite ? "Remove from favorites" : "Add to favorites", () => NoteStore.SetFavorite(book, !book.Favorite)));
        menu.Items.Add(NotesView.Item(Ic.Notebook, "Move to stack…", () => ChooseStack(book)));
        menu.Items.Add(NotesView.Item(Ic.Import, "Import notes into it…", () => ImportDialog.Run(into: book)));
        foreach (var mi in ExportUi.Items(() => book.Sections.SelectMany(s => NoteStore.Sorted(s.Notes, App.Settings.NoteSort)).ToList(), "notebook", book.Name)) menu.Items.Add(mi);
        menu.Items.Add(NotesView.Item(Ic.Folder, "Archive notebook", () => ToggleArchive(book)));
        menu.Items.Add(NotesView.Item(Ic.Delete, "Delete notebook…", () => DeleteNotebook(book), danger: true));
        b.ContextMenu = menu;
        return b;
    }

    private UIElement StackHeader(string name, int count, bool folded, string key)
    {
        var b = SidebarRow(folded ? Ic.ChevronRight : Ic.ChevronDown, name, count.ToString(), 0, () => { App.Settings.ToggleCollapsed(key); BuildNotebookList(); }, folded ? "Show this stack" : "Fold this stack");
        var menu = new ContextMenu();
        menu.Items.Add(NotesView.Item(Ic.Compose, "Rename stack…", () =>
        {
            if (Prompts.AskText("Rename stack", "", "Save", name, "Stack name") is string renamed) NoteStore.RenameStack(name, renamed);
        }));
        menu.Items.Add(NotesView.Item(Ic.ChevronLeft, "Unstack (keep the notebooks)", () => NoteStore.RenameStack(name, "")));
        b.ContextMenu = menu;
        return b;
    }

    /// <summary>A compact sidebar row: icon, label, optional count on the right.</summary>
    private Button SidebarRow(string glyph, string label, string? right, double indent, Action click, string? tooltip = null, bool muted = false, string? glyphBrush = null)
    {
        var row = new DockPanel();
        if (right != null)
        {
            var r = new TextBlock { Text = right, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
            r.SetResourceReference(TextBlock.ForegroundProperty, "Brush.SidebarMuted");
            DockPanel.SetDock(r, Dock.Right);
            row.Children.Add(r);
        }
        var icon = Ui.Icon(glyph, 13, glyphBrush ?? "Brush.SidebarMuted").Also(i => { i.Width = 18; i.Margin = new Thickness(0, 0, 12, 0); });
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        var text = new TextBlock { Text = label, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        if (muted) text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.SidebarMuted");
        row.Children.Add(text);
        var b = new Button { Style = (Style)FindResource("SidebarButton"), Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(14 + indent, 7, 14, 7), ToolTip = tooltip };
        System.Windows.Automation.AutomationProperties.SetName(b, label);
        b.Click += (_, _) => click();
        return b;
    }

    private UIElement GroupHeader(string title, string key, Action? add = null, string? addTip = null)
    {
        bool folded = App.Settings.IsCollapsed(key);
        var dock = new DockPanel { Margin = new Thickness(14, 18, 4, 6), Background = System.Windows.Media.Brushes.Transparent, Cursor = Cursors.Hand };
        Button? plus = null;
        if (add != null)
        {
            plus = new Button { Style = (Style)FindResource("BaseButton"), Padding = new Thickness(4), MinHeight = 24, ToolTip = addTip };
            plus.SetResourceReference(ForegroundProperty, "Brush.SidebarMuted");
            plus.Content = Ui.Icon(Ic.Add, 13);
            plus.Click += (_, _) => add();
            System.Windows.Automation.AutomationProperties.SetName(plus, addTip ?? "Add");
            DockPanel.SetDock(plus, Dock.Right);
            dock.Children.Add(plus);
        }
        var label = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var t = new TextBlock { Text = title, FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Brush.SidebarMuted");
        label.Children.Add(t);
        label.Children.Add(Ui.Icon(folded ? Ic.ChevronRight : Ic.ChevronDown, 8, "Brush.SidebarMuted").Also(i => i.Margin = new Thickness(6, 1, 0, 0)));
        dock.Children.Add(label);
        dock.ToolTip = folded ? "Show" : "Fold";
        dock.MouseLeftButtonUp += (_, _) => { if (plus?.IsMouseOver != true) { App.Settings.ToggleCollapsed(key); BuildExtraLists(); } };
        return dock;
    }

    /// <summary>Favorites (starred notebooks, sections, pages) and searches (smart views + saved searches).</summary>
    private void BuildExtraLists()
    {
        ExtraLists.Children.Clear();
        var favorites = NoteStore.Favorites.ToList();
        if (favorites.Count > 0)
        {
            ExtraLists.Children.Add(GroupHeader("FAVORITES", "favorites"));
            if (!App.Settings.IsCollapsed("favorites"))
                foreach (var item in favorites)
                {
                    var (glyph, name, open) = item switch
                    {
                        Notebook b => (Ic.Notebook, b.Name, (Action)(() => OpenNotebook(b))),
                        Section sec => (Ic.Section, sec.Name, (Action)(() => OpenSection(sec))),
                        Note n => (Ic.Note, n.DisplayTitle, (Action)(() => OpenNote(n))),
                        _ => (Ic.Star, "", (Action)(() => { })),
                    };
                    var row = SidebarRow(glyph, name, null, 0, open, "Right-click to remove from favorites", glyphBrush: "Brush.Amber");
                    var fav = item;
                    var menu = new ContextMenu();
                    menu.Items.Add(NotesView.Item(Ic.Star, "Remove from favorites", () => NoteStore.SetFavorite(fav, false)));
                    row.ContextMenu = menu;
                    ExtraLists.Children.Add(row);
                }
        }

        ExtraLists.Children.Add(GroupHeader("SEARCHES", "searches", () => OpenSearch(), "New search"));
        if (App.Settings.IsCollapsed("searches")) return;
        foreach (var view in NoteStore.SmartViews)
            ExtraLists.Children.Add(SidebarRow(view.Glyph, view.Name, NoteStore.Search(view.Query).Count.ToString(), 0, () => OpenSearch(view.Query), view.Query));
        foreach (var saved in NoteStore.SavedSearches)
        {
            var row = SidebarRow(Ic.Search, saved.Name, null, 0, () => OpenSearch(saved.Query), saved.Query + " · right-click for options");
            var menu = new ContextMenu();
            menu.Items.Add(NotesView.Item(Ic.Compose, "Rename…", () =>
            {
                if (Prompts.AskText("Rename saved search", saved.Query, "Save", saved.Name, "Name") is string n) NoteStore.RenameSearch(saved, n);
            }));
            menu.Items.Add(NotesView.Item(Ic.Delete, "Delete saved search", () => NoteStore.DeleteSearch(saved), danger: true));
            row.ContextMenu = menu;
            ExtraLists.Children.Add(row);
        }
    }

    /// <summary>Opens the Notes screen on a section (favorites).</summary>
    public void OpenSection(Section section)
    {
        if (PageHost.Content is NotesView view) { view.ShowSection(section); return; }
        _pendingSection = section;
        GoTo("notes", force: true);
    }

    private Section? _pendingSection;

    /// <summary>Puts a notebook in a stack (asks which; offers existing stacks).</summary>
    public void ChooseStack(Notebook book)
    {
        var stacks = NoteStore.Stacks.Where(s => !s.Equals(book.Stack, StringComparison.CurrentCultureIgnoreCase)).ToList();
        string hint = book.Stack.Length > 0 ? $"\"{book.Name}\" is in the {book.Stack} stack. Type a new name or pick one; to take it out, use (No stack)." : $"Stacks group notebooks in the sidebar. Type a new stack name or pick one.";
        var options = stacks.Append(book.Stack.Length > 0 ? "(No stack)" : "").Where(o => o.Length > 0);
        if (Prompts.AskText("Move to stack", hint, "Move", book.Stack, "Stack", options) is string stack)
            NoteStore.SetStack(book, stack == "(No stack)" ? "" : stack);
    }

    public void ToggleArchive(Notebook book)
    {
        NoteStore.SetArchived(book, !book.Archived);
        Toaster.Show(book.Archived ? $"Archived {book.Name}. Find it on the Notebooks page." : $"{book.Name} is back in the sidebar.");
    }

    private System.Windows.Shapes.Rectangle? _dim;
    private int _dimCount;

    /// <summary>Darkens the window behind an open dialog.</summary>
    public void SetDimmed(bool on)
    {
        _dimCount = Math.Max(0, _dimCount + (on ? 1 : -1));
        if (_dim == null)
        {
            _dim = new System.Windows.Shapes.Rectangle { Fill = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(10, 8, 20)), Opacity = 0, IsHitTestVisible = false };
            Grid.SetColumnSpan(_dim, 2);
            ((Grid)Content).Children.Add(_dim);
        }
        double target = _dimCount > 0 ? (App.IsDark ? 0.55 : 0.38) : 0;
        _dim.BeginAnimation(OpacityProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(170)));
    }

    // ----- Sidebar buttons -----

    private void NewNote_Click(object sender, RoutedEventArgs e)
    {
        // The arrow on the right side of the button opens more choices.
        if (sender is Button b && Mouse.GetPosition(b).X > b.ActualWidth - 36)
        {
            var menu = new ContextMenu { PlacementTarget = b, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            menu.Items.Add(NotesView.Item(Ic.NoteAdd, "New note", () => NewNote()));
            menu.Items.Add(NotesView.Item(Ic.Template, "New page from a template…", NewFromTemplate));
            menu.Items.Add(NotesView.Item(Ic.WebClip, $"Clip a web page… ({Shortcuts.Display(Shortcuts.KeysFor("clip"))})", () => ClipDialog.Run()));
            menu.Items.Add(NotesView.Item(Ic.Journal, "Today's journal", OpenJournal));
            menu.Items.Add(NotesView.Item(Ic.BookAdd, "New notebook…", NewNotebook));
            menu.Items.Add(NotesView.Item(Ic.Import, "Import notes…", () => ImportDialog.Run()));
            menu.IsOpen = true;
            return;
        }
        NewNote();
    }

    /// <summary>Saves whatever is being typed right now (before exporting, closing…).</summary>
    public void FlushEditor()
    {
        if (PageHost.Content is NotesView notes) notes.Editor.Flush();
    }
    private void NewNotebook_Click(object sender, RoutedEventArgs e) => NewNotebook();

    private void SyncCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (SyncService.Invitations.Any()) GoTo("shared", force: true);
        else if (SyncService.IsConnected) _ = SyncService.SyncNowAsync();
        else GoTo("settings", force: true);
    }

    /// <summary>The card at the bottom of the sidebar: saved on this PC, or the sync status and invitations.</summary>
    private void UpdateSyncCard()
    {
        if (!SyncService.IsConnected)
        {
            SyncTitle.Text = SyncService.State == SyncState.SignedOut ? "Signed out of sync" : "On this PC";
            SyncDetail.Text = SyncService.State == SyncState.SignedOut ? "Click to sign in again." : "Notes save automatically. Click to set up sync & sharing.";
            return;
        }
        int invites = SyncService.Invitations.Count();
        SyncTitle.Text = SyncService.State switch { SyncState.Syncing => "Syncing…", SyncState.Idle => "Synced", _ => SyncService.StatusText };
        SyncDetail.Text = invites > 0
            ? $"{invites} shared notebook invitation{(invites == 1 ? "" : "s")} waiting. Click to see."
            : $"{SyncService.Settings.Username} · {SyncService.StatusText.ToLowerInvariant().Replace("synced ", "")} · click to sync now";
        SyncCardBorder.ToolTip = SyncService.LastError ?? $"Signed in to {SyncService.Settings.Server}";
    }
    private void Search_Click(object sender, MouseButtonEventArgs e) => OpenSearch();
    private void Settings_Click(object sender, RoutedEventArgs e) => GoTo("settings");
    private void Theme_Click(object sender, RoutedEventArgs e) => App.SetThemePreference(App.IsDark ? AppTheme.Light : AppTheme.Dark);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!e.Handled && Shortcuts.Match(e) is string id && RunShortcut(id)) e.Handled = true;
        base.OnPreviewKeyDown(e);
    }

    /// <summary>Does what an app-wide shortcut is for. Returns false when it doesn't apply here.</summary>
    public bool RunShortcut(string id)
    {
        var notes = PageHost.Content as NotesView;
        switch (id)
        {
            case "new-note": NewNote(); return true;
            case "new-from-template": NewFromTemplate(); return true;
            case "clip": ClipDialog.Run(); return true;
            case "search": OpenSearch(); return true;
            case "journal": OpenJournal(); return true;
            case "calendar": GoTo("calendar", force: true); return true;
            case "settings": GoTo("settings"); return true;
            case "shortcuts": ShortcutsDialog.Open(); return true;
            case "sync": if (SyncService.IsConnected) { _ = SyncService.SyncNowAsync(); Toaster.Show("Syncing…"); } else Toaster.Show("Sync isn't set up. Settings › Sync & sharing."); return true;
            case "lock": SectionLocks.LockAll(announce: true); return true;
            case "find": if (notes?.Current == null) return false; notes.Editor.ShowFind(); return true;
            case "print": PrintUi.Print(notes); return true;
            case "history": if (notes?.Current == null) return false; notes.ShowHistory(); return true;
            case "remind": if (notes?.Current == null) return false; notes.SetReminder(); return true;
            case "comment": if (notes?.Current == null) return false; notes.Editor.CommentOnSelection(); return true;
        }
        return false;
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        UpdateThemeButton();
        SystemTheme.ApplyTitleBar(this, App.IsDark);
    }

    private void UpdateThemeButton()
    {
        // Sun when dark (click for light), moon when light (click for dark).
        ThemeGlyph.Text = App.IsDark ? Ic.Sun : Ic.Moon;
        ThemeLabel.Text = App.IsDark ? "Light mode" : "Dark mode";
        ThemeButton.ToolTip = App.IsDark ? "Switch to light mode" : "Switch to dark mode";
    }

    // ----- Toast -----

    private Action? _toastAction;

    /// <summary>Shows a short message; with an action ("Undo", "Open"), shows a button for it too.</summary>
    public void ShowToast(string message, string? actionLabel = null, Action? action = null)
    {
        ToastText.Text = message;
        _toastAction = action;
        ToastAction.Content = actionLabel;
        ToastAction.Visibility = action != null ? Visibility.Visible : Visibility.Collapsed;
        _toastTimer.Interval = TimeSpan.FromSeconds(action != null ? 5 : 2.6);
        Toast.Visibility = Visibility.Visible;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
        ToastShift.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void ToastAction_Click(object sender, RoutedEventArgs e)
    {
        var a = _toastAction;
        _toastAction = null;
        _toastTimer.Stop();
        HideToast();
        a?.Invoke();
    }

    private void HideToast()
    {
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220));
        fade.Completed += (_, _) => { if (Toast.Opacity == 0) Toast.Visibility = Visibility.Collapsed; };
        Toast.BeginAnimation(OpacityProperty, fade);
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
    }

    // ----- Window placement -----

    private void RestorePlacement()
    {
        var s = App.Settings;
        if (s.WindowWidth is double w && s.WindowHeight is double h && s.WindowLeft is double l && s.WindowTop is double t)
        {
            // Only restore if it's still on screen
            if (l + 100 < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth && t >= SystemParameters.VirtualScreenTop - 10 &&
                l + w > SystemParameters.VirtualScreenLeft + 100 && t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = l; Top = t; Width = Math.Max(w, MinWidth); Height = Math.Max(h, MinHeight);
            }
        }
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (PageHost.Content is NotesView notes) notes.Editor.Flush();
        NoteStore.SaveNow();
        var s = App.Settings;
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        s.WindowLeft = r.Left; s.WindowTop = r.Top; s.WindowWidth = r.Width; s.WindowHeight = r.Height;
        s.WindowMaximized = WindowState == WindowState.Maximized;
        s.Save();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        App.ThemeChanged -= OnThemeChanged;
        base.OnClosed(e);
        Application.Current.Shutdown();
    }
}
