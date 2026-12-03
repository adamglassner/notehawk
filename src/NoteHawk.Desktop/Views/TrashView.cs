using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>Deleted pages, sections and notebooks: search them, preview them, put them back or delete them for good.</summary>
public sealed class TrashView : UserControl
{
    private readonly TextBox _box = new() { FontSize = 14, Padding = new Thickness(12, 8, 12, 8), MinHeight = 38 };
    private readonly StackPanel _list = new();
    private readonly ContentControl _preview = new();
    private readonly TextBlock _summary = Ui.Text("", muted: true, size: 12.5);
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private TrashItem? _selected;

    /// <summary>The rows showing now (for tests).</summary>
    public List<TrashItem> Shown { get; private set; } = [];

    public TrashView()
    {
        var root = new StackPanel();
        var empty = Ui.Btn(Ic.DeleteForever, "Empty Trash", EmptyAll, "GhostButton", "Delete everything in the Trash for good");
        root.Children.Add(Ui.PageHeader("Trash",
            "Deleted pages, sections and notebooks wait here. Put them back where they were, or delete them for good.", empty));

        // Settings row: how long things stay
        var keep = new WrapPanel { Margin = new Thickness(0, 0, 0, 14), VerticalAlignment = VerticalAlignment.Center };
        keep.Children.Add(Ui.Icon(Ic.Clock, 14, "Brush.TextMuted").Also(i => i.Margin = new Thickness(0, 0, 8, 0)));
        keep.Children.Add(Ui.Text("Empty automatically after", muted: true).Also(t => t.Margin = new Thickness(0, 0, 10, 0)));
        foreach (var (days, label) in new[] { (7, "7 days"), (30, "30 days"), (90, "90 days"), (0, "Never") })
        {
            var chip = new RadioButton { Content = label, GroupName = "trashdays", Style = Ui.S("ChipRadio"), IsChecked = App.Settings.TrashDays == days, Margin = new Thickness(0, 0, 8, 0) };
            int d = days;
            chip.Checked += (_, _) =>
            {
                App.Settings.TrashDays = d;
                App.Settings.Save();
                int removed = NoteStore.PurgeTrash();
                if (removed > 0) Toaster.Show($"Emptied {Ui.Count(removed, "old item")} from the Trash");
                Refresh();
            };
            keep.Children.Add(chip);
        }
        root.Children.Add(keep);

        var search = Ui.HintBox(_box, "Search the Trash");
        search.Margin = new Thickness(0, 0, 0, 12);
        search.MaxWidth = 520;
        search.HorizontalAlignment = HorizontalAlignment.Left;
        _box.TextChanged += (_, _) => { _debounce.Stop(); _debounce.Start(); };
        _debounce.Tick += (_, _) => { _debounce.Stop(); Refresh(); };
        root.Children.Add(search);
        root.Children.Add(_summary.Also(t => t.Margin = new Thickness(2, 0, 0, 12)));

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star) });
        grid.Children.Add(_list);
        grid.Children.Add(_preview.At(1).Also(p => p.Margin = new Thickness(16, 0, 0, 0)));
        root.Children.Add(grid);
        Content = root;

        NoteStore.Changed += OnStoreChanged;
        Unloaded += (_, _) => NoteStore.Changed -= OnStoreChanged;
        Refresh();
    }

    private void OnStoreChanged(object? sender, EventArgs e) => Refresh();

    public void Refresh()
    {
        Shown = NoteStore.SearchTrash(_box.Text);
        _list.Children.Clear();
        if (NoteStore.Trash.Count == 0)
        {
            _summary.Text = "";
            _list.Children.Add(Ui.EmptyState(Ic.Delete, "The Trash is empty", "When you delete a page, section or notebook it comes here first, so you can change your mind."));
            _selected = null;
            ShowPreview();
            return;
        }
        int pages = NoteStore.Trash.Sum(t => t.Pages.Count());
        _summary.Text = _box.Text.Trim().Length > 0
            ? $"{Ui.Count(Shown.Count, "match")} for \"{_box.Text.Trim()}\""
            : $"{Ui.Count(NoteStore.Trash.Count, "item")} · {Ui.Count(pages, "page")} in all";
        if (Shown.Count == 0)
            _list.Children.Add(Ui.Card(Ui.Text("Nothing in the Trash matches.", muted: true)));

        // Grouped by when they were deleted
        foreach (var group in Shown.GroupBy(t => When(t.Deleted)))
        {
            _list.Children.Add(new TextBlock { Text = group.Key.ToUpperInvariant(), Style = Ui.S("SectionLabel"), Margin = new Thickness(4, 6, 0, 8) });
            var card = new StackPanel();
            foreach (var item in group) card.Children.Add(Row(item));
            _list.Children.Add(Ui.Card(card, new Thickness(6)).Also(c => c.Margin = new Thickness(0, 0, 0, 14)));
        }
        if (_selected != null && !NoteStore.Trash.Contains(_selected)) _selected = null;
        _selected ??= Shown.FirstOrDefault();
        ShowPreview();
    }

    private static string When(DateTime d)
    {
        if (d.Date == DateTime.Today) return "Today";
        if (d.Date == DateTime.Today.AddDays(-1)) return "Yesterday";
        if ((DateTime.Today - d.Date).TotalDays < 7) return "This week";
        if ((DateTime.Today - d.Date).TotalDays < 31) return "This month";
        return "Older";
    }

    private UIElement Row(TrashItem item)
    {
        var dock = new DockPanel();
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(Ui.IconButton(Ic.Restore, "Restore", () => RestoreItem(item)));
        actions.Children.Add(Ui.IconButton(Ic.DeleteForever, "Delete forever", () => DeleteItem(item), "Brush.Danger"));
        DockPanel.SetDock(actions, Dock.Right);
        dock.Children.Add(actions);
        var glyph = item.Kind switch { "notebook" => Ic.Notebook, "section" => Ic.Section, _ => Ic.Note };
        dock.Children.Add(new Border { Width = 30, Child = Ui.Icon(glyph, 15, "Brush.TextMuted"), Margin = new Thickness(0, 0, 8, 0) }.Also(b => DockPanel.SetDock(b, Dock.Left)));
        var text = new StackPanel();
        text.Children.Add(Ui.Text(item.Title, size: 14, weight: FontWeights.SemiBold));
        string detail = item.Kind switch
        {
            "notebook" => $"Notebook · {Ui.Count(item.Notebook?.Sections.Count ?? 0, "section")}, {Ui.Count(item.Pages.Count(), "page")}",
            "section" => $"Section in {item.BookName} · {Ui.Count(item.Pages.Count(), "page")}",
            _ => item.From,
        };
        string left = NoteStore.DaysLeft(item) is int d ? (d == 0 ? " · goes today" : $" · {d} day{(d == 1 ? "" : "s")} left") : "";
        text.Children.Add(Ui.Text($"{detail} · deleted {NoteFormat.Friendly(item.Deleted).ToLowerInvariant()}{left}", muted: true, size: 12));
        dock.Children.Add(text);
        var pad = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 6, 8), Child = dock };
        if (item == _selected) pad.SetResourceReference(Border.BackgroundProperty, "Brush.SurfaceAlt");
        var row = new Button { Style = Ui.S("RowButton"), Content = pad, HorizontalContentAlignment = HorizontalAlignment.Stretch, BorderThickness = new Thickness(0) };
        row.Click += (_, _) => { _selected = item; Refresh(); };
        var menu = new ContextMenu();
        menu.Items.Add(NotesView.Item(Ic.Restore, "Restore", () => RestoreItem(item)));
        menu.Items.Add(NotesView.Item(Ic.DeleteForever, "Delete forever…", () => DeleteItem(item), danger: true));
        row.ContextMenu = menu;
        System.Windows.Automation.AutomationProperties.SetName(row, item.Title);
        return row;
    }

    private void ShowPreview()
    {
        if (_selected == null) { _preview.Content = null; return; }
        var item = _selected;
        var sp = new StackPanel();
        sp.Children.Add(Ui.Text(item.Title, size: 18, weight: FontWeights.SemiBold).Also(t => t.TextWrapping = TextWrapping.Wrap));
        sp.Children.Add(Ui.Text(item.Kind == "notebook" ? "Notebook" : "From " + item.From, muted: true, size: 12.5).Also(t => t.Margin = new Thickness(0, 2, 0, 12)));
        if (item.Kind == "page" && item.Note != null)
        {
            sp.Children.Add(PagePreview.Create(item.Note.Xaml, 380));
        }
        else
        {
            var pages = item.Pages.Take(30).ToList();
            foreach (var p in pages)
            {
                var r = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                r.Children.Add(Ui.Icon(Ic.Note, 13, "Brush.TextMuted").Also(i => { i.Margin = new Thickness(0, 0, 8, 0); DockPanel.SetDock(i, Dock.Left); }));
                r.Children.Add(Ui.Text(p.DisplayTitle));
                sp.Children.Add(r);
            }
            if (item.Pages.Count() > pages.Count) sp.Children.Add(Ui.Text($"…and {item.Pages.Count() - pages.Count} more", muted: true, size: 12));
            if (pages.Count == 0) sp.Children.Add(Ui.Text("No pages", muted: true));
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(Ui.Btn(Ic.Restore, "Restore", () => RestoreItem(item), "PrimaryButton"));
        buttons.Children.Add(Ui.Btn(Ic.DeleteForever, "Delete forever", () => DeleteItem(item)).Also(b => b.Margin = new Thickness(10, 0, 0, 0)));
        sp.Children.Add(buttons);
        _preview.Content = Ui.Card(sp, new Thickness(20, 18, 20, 18));
    }

    public void RestoreItem(TrashItem item)
    {
        var book = NoteStore.Restore(item);
        Toaster.Show(item.Kind switch
        {
            "notebook" => $"Restored {item.Title}",
            _ => $"Restored {item.Title} to {book.Name}",
        });
        if (item.Kind == "page" && item.Note != null) MainWindow.Instance?.OpenNote(item.Note);
        else Refresh();
    }

    private void DeleteItem(TrashItem item)
    {
        int pages = item.Pages.Count();
        string what = item.Kind == "page" ? $"\"{item.Title}\"" : $"\"{item.Title}\" and its {Ui.Count(pages, "page")}";
        if (!Prompts.Confirm("Delete forever?", $"{what} will be deleted for good, with its page history. This can't be undone.", "Delete forever")) return;
        NoteStore.DeleteForever(item);
        Toaster.Show("Deleted for good");
    }

    private void EmptyAll()
    {
        if (NoteStore.Trash.Count == 0) { Toaster.Show("The Trash is already empty"); return; }
        int pages = NoteStore.Trash.Sum(t => t.Pages.Count());
        if (!Prompts.Confirm("Empty the Trash?", $"{Ui.Count(NoteStore.Trash.Count, "item")} ({Ui.Count(pages, "page")}) will be deleted for good. This can't be undone.", "Empty Trash")) return;
        NoteStore.EmptyTrash();
        Toaster.Show("Trash emptied");
    }
}

/// <summary>A read-only view of a saved page (Trash, page history, templates).</summary>
public static class PagePreview
{
    public static FrameworkElement Create(string xaml, double maxHeight = 420, string title = "")
    {
        var doc = NoteEditor.LoadDocument(xaml);
        doc.FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        doc.FontSize = 13.5;
        doc.LineHeight = 21;
        if (title.Length > 0)
            doc.Blocks.InsertBefore(doc.Blocks.FirstBlock, new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run(title)) { FontSize = 20, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 10) });
        var viewer = new FlowDocumentScrollViewer
        {
            Document = doc,
            IsToolBarVisible = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = maxHeight,
            Focusable = false,
        };
        viewer.SetResourceReference(Control.ForegroundProperty, "Brush.Text");
        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 8, 10), Child = viewer };
        frame.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
        frame.SetResourceReference(Border.BackgroundProperty, "Brush.Paper");
        return frame;
    }

}
