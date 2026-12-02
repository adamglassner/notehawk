using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>Evernote-style Home: greeting with quick actions, recent notes, scratch pad, tasks, pinned notes,
/// notebooks and tags.</summary>
public sealed class HomeView : UserControl
{
    public TextBox ScratchPad { get; } = new();
    private readonly DispatcherTimer _scratchTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly TextBlock _scratchStatus = Ui.Text("", muted: true, size: 11.5);

    public HomeView()
    {
        var root = new StackPanel();
        root.Children.Add(Hero());

        var recentNotes = NoteStore.ActiveNotes.OrderByDescending(x => x.Note.Edited).Take(4).ToList();
        root.Children.Add(SectionHeader("Recent notes", "All notes", () => MainWindow.Instance?.GoTo("notes")));
        if (recentNotes.Count == 0)
            root.Children.Add(Ui.Card(Ui.Text("No notes yet. Click New note to write your first one.", muted: true)).Also(c => c.Margin = new Thickness(0, 0, 0, 22)));
        else
        {
            var recent = new UniformGrid { Columns = 4, Rows = 1, Margin = new Thickness(0, 0, -14, 22) };
            foreach (var (book, section, note) in recentNotes)
                recent.Children.Add(NoteTile(book, section, note).Also(t => t.Margin = new Thickness(0, 0, 14, 0)));
            root.Children.Add(recent);
        }

        var mid = new Grid { Margin = new Thickness(0, 0, 0, 18) };
        mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        mid.ColumnDefinitions.Add(new ColumnDefinition());
        mid.Children.Add(BuildScratchPad().At(0));
        mid.Children.Add(Tasks().At(2));
        root.Children.Add(mid);

        var lower = new Grid();
        lower.ColumnDefinitions.Add(new ColumnDefinition());
        lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        lower.ColumnDefinitions.Add(new ColumnDefinition());
        lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        lower.ColumnDefinitions.Add(new ColumnDefinition());
        lower.Children.Add(Pinned().At(0));
        lower.Children.Add(Notebooks().At(2));
        lower.Children.Add(Tags().At(4));
        root.Children.Add(lower);

        Content = root;
        Unloaded += (_, _) => FlushScratch();
    }

    private static FrameworkElement Hero()
    {
        var hero = new Border { CornerRadius = new CornerRadius(18), Padding = new Thickness(30, 26, 30, 26), Margin = new Thickness(0, 0, 0, 26) };
        hero.SetResourceReference(Border.BackgroundProperty, "Brush.Hero");
        var dock = new DockPanel();

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(HeroAction(Ic.NoteAdd, "New note", () => MainWindow.Instance?.NewNote()));
        actions.Children.Add(HeroAction(Ic.Task, "My tasks", () => MainWindow.Instance?.GoTo("tasks")));
        actions.Children.Add(HeroAction(Ic.Search, "Search", () => MainWindow.Instance?.OpenSearch()));
        actions.Children.Add(HeroAction(Ic.Globe, "Clip web page", () => Toaster.Soon("The web clipper")));
        DockPanel.SetDock(actions, Dock.Right);
        dock.Children.Add(actions);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        int hour = DateTime.Now.Hour;
        string greeting = hour < 12 ? "Good morning" : hour < 17 ? "Good afternoon" : "Good evening";
        var title = new TextBlock { Text = greeting, FontSize = 30, FontWeight = FontWeights.Bold };
        title.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        title.SetResourceReference(TextBlock.ForegroundProperty, "Brush.HeroText");
        text.Children.Add(title);
        int notes = NoteStore.ActiveNotes.Count(), open = NoteStore.Tasks.Count(t => !t.Done);
        text.Children.Add(Ui.Text($"{DateTime.Now:dddd, MMMM d}  ·  {notes} note{(notes == 1 ? "" : "s")}  ·  {open} task{(open == 1 ? "" : "s")} to do", size: 14, brushKey: "Brush.HeroMuted").Also(t => t.Margin = new Thickness(0, 6, 0, 0)));
        dock.Children.Add(text);
        hero.Child = dock;
        return hero;
    }

    private static Button HeroAction(string glyph, string label, Action run)
    {
        var b = new Button { Style = Ui.S("BaseButton"), Width = 104, Padding = new Thickness(8, 12, 8, 10), Margin = new Thickness(8, 0, 0, 0) };
        b.SetResourceReference(BackgroundProperty, "Brush.SidebarCard");
        var sp = new StackPanel();
        sp.Children.Add(Ui.Icon(glyph, 22, "Brush.Highlight").Also(i => i.HorizontalAlignment = HorizontalAlignment.Center));
        sp.Children.Add(Ui.Text(label, size: 12.5, brushKey: "Brush.HeroText").Also(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.Margin = new Thickness(0, 7, 0, 0); }));
        b.Content = sp;
        b.Click += (_, _) => run();
        System.Windows.Automation.AutomationProperties.SetName(b, label);
        return b;
    }

    private static DockPanel SectionHeader(string title, string? link, Action? onLink)
    {
        var dock = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        if (link != null)
        {
            var b = new Button { Style = Ui.S("LinkButton"), Content = link };
            b.Click += (_, _) => onLink?.Invoke();
            DockPanel.SetDock(b, Dock.Right);
            dock.Children.Add(b);
        }
        dock.Children.Add(new TextBlock { Text = title, Style = Ui.S("CardTitle"), VerticalAlignment = VerticalAlignment.Center });
        return dock;
    }

    private static FrameworkElement NoteTile(Notebook book, Section section, Note note)
    {
        var sp = new StackPanel();
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        top.Children.Add(Ui.Dot(section.Color, 8).Also(d => { d.Margin = new Thickness(0, 0, 7, 0); DockPanel.SetDock(d, Dock.Left); }));
        top.Children.Add(Ui.Text($"{book.Name} › {section.Name}", muted: true, size: 11.5));
        sp.Children.Add(top);
        sp.Children.Add(Ui.Text(note.DisplayTitle, size: 15, weight: FontWeights.SemiBold));
        var snip = Ui.Wrap(note.Snippet, muted: true, size: 12.5, lineHeight: 18);
        snip.Height = 54;
        snip.TextTrimming = TextTrimming.CharacterEllipsis;
        snip.Margin = new Thickness(0, 6, 0, 10);
        sp.Children.Add(snip);
        sp.Children.Add(Ui.Text(NoteFormat.Friendly(note.Edited), muted: true, size: 11.5));

        var button = new Button { Style = Ui.S("CardButton"), Content = new Border { Style = Ui.S("Card"), Padding = new Thickness(18, 16, 18, 16), Child = sp } };
        button.Click += (_, _) => MainWindow.Instance?.OpenNote(note);
        System.Windows.Automation.AutomationProperties.SetName(button, note.DisplayTitle);
        return button;
    }

    // ----- Scratch pad: a box that saves itself; "Save as note" turns it into a note -----

    private FrameworkElement BuildScratchPad()
    {
        var sp = new StackPanel();
        var save = new Button { Style = Ui.S("LinkButton"), Content = "Save as note", ToolTip = "Turn the scratch pad into a note and clear it" };
        save.Click += (_, _) => SaveScratchAsNote();
        sp.Children.Add(Ui.CardHeader(Ic.Compose, "Scratch pad", null, save));

        ScratchPad.Text = NoteStore.LoadScratch();
        ScratchPad.AcceptsReturn = true;
        ScratchPad.AcceptsTab = true;
        ScratchPad.TextWrapping = TextWrapping.Wrap;
        ScratchPad.VerticalContentAlignment = VerticalAlignment.Top;
        ScratchPad.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        ScratchPad.Height = 170;
        ScratchPad.FontSize = 14;
        ScratchPad.Padding = new Thickness(12, 10, 12, 10);
        ScratchPad.SetResourceReference(BackgroundProperty, "Brush.Marker");
        ScratchPad.BorderThickness = new Thickness(0);
        System.Windows.Automation.AutomationProperties.SetName(ScratchPad, "Scratch pad");
        var host = new Grid();
        var hint = Ui.Wrap("Jot something down. It's kept here until you clear it or save it as a note.", muted: true, size: 14).Also(t => { t.IsHitTestVisible = false; t.Margin = new Thickness(14, 11, 14, 0); t.VerticalAlignment = VerticalAlignment.Top; });
        hint.Visibility = ScratchPad.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ScratchPad.TextChanged += (_, _) =>
        {
            hint.Visibility = ScratchPad.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _scratchStatus.Text = "Saving…";
            _scratchTimer.Stop();
            _scratchTimer.Start();
        };
        _scratchTimer.Tick += (_, _) => FlushScratch();
        host.Children.Add(ScratchPad);
        host.Children.Add(hint);
        sp.Children.Add(host);
        sp.Children.Add(_scratchStatus.Also(t => t.Margin = new Thickness(2, 8, 0, 0)));
        return Ui.Card(sp);
    }

    public void FlushScratch()
    {
        if (!_scratchTimer.IsEnabled) return;
        _scratchTimer.Stop();
        NoteStore.SaveScratch(ScratchPad.Text);
        _scratchStatus.Text = "Saved";
    }

    public Note? SaveScratchAsNote()
    {
        string text = ScratchPad.Text.Trim();
        if (text.Length == 0) { Toaster.Show("The scratch pad is empty."); return null; }
        var lines = text.Replace("\r", "").Split('\n');
        string title = lines[0].Length > 60 ? lines[0][..60].TrimEnd() + "…" : lines[0];
        var (book, section) = NoteStore.DefaultSection();
        var note = NoteStore.AddNote(section, title, text);
        ScratchPad.Text = "";
        FlushScratch();
        Toaster.Show($"Saved to {book.Name} › {section.Name}.");
        return note;
    }

    // ----- Cards -----

    private static FrameworkElement Tasks()
    {
        var sp = new StackPanel();
        sp.Children.Add(Ui.CardHeader(Ic.Task, "My tasks", null, new Button { Style = Ui.S("LinkButton"), Content = "View all" }
            .Also(b => b.Click += (_, _) => MainWindow.Instance?.GoTo("tasks"))));
        var open = NoteStore.Tasks.Where(t => !t.Done).OrderByDescending(t => t.Note.Edited).Take(6).ToList();
        if (open.Count == 0)
            sp.Children.Add(Ui.Wrap("Nothing to do. Add a checklist to any note and its items show up here.", muted: true));
        foreach (var task in open)
            sp.Children.Add(TasksView.TaskRow(task, showNote: true, () => MainWindow.Instance?.GoTo("home", force: true)));
        return Ui.Card(sp);
    }

    private static FrameworkElement Pinned()
    {
        var sp = new StackPanel();
        sp.Children.Add(Ui.CardHeader(Ic.Pin, "Pinned"));
        var pinned = NoteStore.ActiveNotes.Where(x => x.Note.Pinned).ToList();
        if (pinned.Count == 0) sp.Children.Add(Ui.Wrap("Right-click a note and choose Pin to top to keep it here.", muted: true));
        foreach (var (_, _, note) in pinned)
            sp.Children.Add(LinkRow(Ic.Note, note.DisplayTitle, NoteFormat.Friendly(note.Edited), () => MainWindow.Instance?.OpenNote(note)));
        return Ui.Card(sp);
    }

    private static FrameworkElement Notebooks()
    {
        var sp = new StackPanel();
        var add = new Button { Style = Ui.S("BaseButton"), Padding = new Thickness(7), MinHeight = 30, MinWidth = 30, ToolTip = "New notebook" };
        add.Content = Ui.Icon(Ic.BookAdd, 15);
        add.Click += (_, _) => MainWindow.Instance?.NewNotebook();
        sp.Children.Add(Ui.CardHeader(Ic.Notebook, "Notebooks", null, add));
        foreach (var book in NoteStore.ActiveNotebooks)
        {
            var b = LinkRow(null, book.Name, $"{book.NoteCount} page{(book.NoteCount == 1 ? "" : "s")}", () => MainWindow.Instance?.OpenNotebook(book));
            ((DockPanel)b.Content).Children.Insert(0, Ui.Dot(book.Color, 10).Also(d => { d.Margin = new Thickness(0, 0, 12, 0); DockPanel.SetDock(d, Dock.Left); }));
            sp.Children.Add(b);
        }
        return Ui.Card(sp);
    }

    private static Button LinkRow(string? glyph, string title, string right, Action click)
    {
        var b = new Button { Style = Ui.S("BaseButton"), HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(-10, 0, -10, 0) };
        var row = new DockPanel();
        if (glyph != null) row.Children.Add(Ui.Icon(glyph, 15, "Brush.Accent").Also(i => { i.Margin = new Thickness(0, 0, 10, 0); DockPanel.SetDock(i, Dock.Left); }));
        row.Children.Add(Ui.Text(right, muted: true, size: 11.5).Also(t => DockPanel.SetDock(t, Dock.Right)));
        row.Children.Add(Ui.Text(title));
        b.Content = row;
        b.Click += (_, _) => click();
        System.Windows.Automation.AutomationProperties.SetName(b, title);
        return b;
    }

    private static FrameworkElement Tags()
    {
        var sp = new StackPanel();
        sp.Children.Add(Ui.CardHeader(Ic.Tag, "Tags", null, new Button { Style = Ui.S("LinkButton"), Content = "All tags" }.Also(b => b.Click += (_, _) => MainWindow.Instance?.GoTo("tags"))));
        var wrap = new WrapPanel();
        foreach (var tag in NoteStore.AllTags)
        {
            var chip = Ui.Chip(NoteFormat.TagLabel(tag), Ic.Tag);
            chip.Margin = new Thickness(0, 0, 6, 6);
            chip.Cursor = Cursors.Hand;
            chip.ToolTip = $"Show notes tagged {NoteFormat.TagLabel(tag)}";
            chip.MouseLeftButtonUp += (_, _) => MainWindow.Instance?.OpenSearch($"tag:\"{tag}\"");
            wrap.Children.Add(chip);
        }
        if (wrap.Children.Count == 0) sp.Children.Add(Ui.Wrap("No tags yet.", muted: true));
        sp.Children.Add(wrap);
        return Ui.Card(sp);
    }
}
