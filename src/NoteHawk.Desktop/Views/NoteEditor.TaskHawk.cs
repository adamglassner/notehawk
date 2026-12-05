using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>The editor's TaskHawk parts: the right-click menu on checklist items, the little task tags at the end of
/// linked lines, the "you removed a linked item" bar and the TaskHawk button above the page.</summary>
public sealed partial class NoteEditor
{
    private readonly Border _orphanBar = new() { CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 12, 10), Margin = new Thickness(0, 0, 0, 12), Visibility = Visibility.Collapsed };
    private LinkBadges? _badges;
    private bool _badgesQueued;

    private void SetUpTaskHawk()
    {
        _orphanBar.SetResourceReference(Border.BackgroundProperty, "Brush.AccentSoft");
        // A menu of our own (Cut, Copy, Paste, and the TaskHawk items on checklist lines), filled each time it opens.
        Body.ContextMenu = new ContextMenu();
        Body.ContextMenuOpening += Body_ContextMenuOpening;
        Body.Loaded += (_, _) =>
        {
            if (_badges != null) return;
            var layer = AdornerLayer.GetAdornerLayer(Body);
            if (layer == null) return;
            _badges = new LinkBadges(Body, this);
            layer.Add(_badges);
            QueueBadges();
        };
        Body.TextChanged += (_, _) => QueueBadges();
        Body.SizeChanged += (_, _) => QueueBadges();
        Body.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => QueueBadges()));
        TaskHawkLink.NoteUpdated += n => { if (n == Note) Dispatcher.BeginInvoke(RefreshTaskHawk, DispatcherPriority.Background); };
        TaskHawkLink.StatusChanged += () => Dispatcher.BeginInvoke(() => { if (Note != null) UpdateMeta(); }, DispatcherPriority.Background);
    }

    /// <summary>Every paragraph of the page in order, including ones hidden under folded headings.</summary>
    internal IEnumerable<Paragraph> ParagraphsWithFolded()
    {
        foreach (var block in Body.Document.Blocks.ToList())
        {
            foreach (var p in AllParagraphs([block])) yield return p;
            if (block is Paragraph heading && _folds.TryGetValue(heading, out var hidden))
                foreach (var p in AllParagraphs(hidden)) yield return p;
        }
    }

    /// <summary>Redraws the tags, the removed-items bar and the TaskHawk button.</summary>
    public void RefreshTaskHawk()
    {
        if (Note == null) { _orphanBar.Visibility = Visibility.Collapsed; QueueBadges(); return; }
        UpdateMeta();
        BuildOrphanBar();
        QueueBadges();
    }

    private void QueueBadges()
    {
        if (_badgesQueued) return;
        _badgesQueued = true;
        Dispatcher.BeginInvoke(() => { _badgesQueued = false; _badges?.Refresh(); }, DispatcherPriority.Background);
    }

    // ----- Right-click menu -----

    private void Body_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = Body.ContextMenu ??= new ContextMenu();
        menu.Items.Clear();
        AddSpellingItems(menu);
        foreach (var (glyph, label, cmd) in new[] { (Ic.Export, "Cut", ApplicationCommands.Cut), (Ic.Document, "Copy", ApplicationCommands.Copy), (Ic.Template, "Paste", ApplicationCommands.Paste) })
        {
            var mi = NotesView.Item(glyph, label, () => cmd.Execute(null, Body));
            mi.IsEnabled = cmd.CanExecute(null, Body);
            menu.Items.Add(mi);
        }
        AddExtraItems(menu);
        menu.Items.Add(NotesView.Item(Ic.CommentAdd, Body.Selection.IsEmpty ? "Comment on this page" : "Comment on this", CommentOnSelection));
        var p = ParagraphAt(Mouse.GetPosition(Body)) ?? Body.CaretPosition.Paragraph;
        if (Note != null && TaskHawkLink.On && p != null && TaskHawkLink.Items(ParagraphsWithFolded()).FirstOrDefault(i => i.Paragraph == p) is { } item)
        {
            menu.Items.Add(new Separator());
            var link = item.LinkId == null ? null : Note.TaskLinks.FirstOrDefault(l => l.Id == item.LinkId);
            if (link == null)
                menu.Items.Add(NotesView.Item(Ic.Task, "Add to TaskHawk", () => _ = LinkItemAsync(p)));
            else
            {
                if (link.Sent) menu.Items.Add(NotesView.Item(Ic.Export, "Open in TaskHawk", () => _ = TaskHawkLink.ShowInTaskHawkAsync(link.Id)));
                menu.Items.Add(NotesView.Item(Ic.Dismiss, "Unlink from TaskHawk", () => UnlinkItem(p, link.Id)));
            }
        }
    }

    private Paragraph? ParagraphAt(Point pt) => Body.GetPositionFromPoint(pt, snapToText: true)?.Paragraph;

    /// <summary>Links a checklist item: TaskHawk gets a task for it. The first time on a page, asks which list.</summary>
    public async Task LinkItemAsync(Paragraph p)
    {
        if (Note is not Note note) return;
        if (!TaskHawkLink.Installed) { Toaster.Show("TaskHawk isn't installed on this PC. Get it from the Bytehawk Studio Launcher."); return; }
        if (note.TaskListId == null && !TaskHawkLink.EveryItem && !SelfTest.IsRunning)
        {
            if (!await PickListAsync(note)) return;
        }
        var link = new TaskLink();
        TaskHawkLink.SetTag(p, link.Id);
        note.TaskLinks.Add(link);
        SaveFromLink(touch: false);
        RefreshTaskHawk();
        if (TaskHawkLink.Status is TaskHawkLink.State.NotLinked or TaskHawkLink.State.Refused || string.IsNullOrEmpty(App.Settings.TaskHawkToken))
            await TaskHawkLink.LinkAsync();
        await TaskHawkLink.SyncNowAsync();
        if (link.Sent) Toaster.Show($"Added to TaskHawk · {TaskHawkLink.ListName(note)}");
        else if (TaskHawkLink.Status != TaskHawkLink.State.Connected) Toaster.Show("Linked. It goes to TaskHawk as soon as TaskHawk is running.");
    }

    private void UnlinkItem(Paragraph p, string linkId)
    {
        if (Note is not Note note) return;
        // On a page that links everything, remember not to link this one again.
        TaskHawkLink.SetTag(p, null);
        if (TaskHawkLink.EveryItem || note.LinkAll) p.Tag = TaskHawkLink.OptOutTag;
        SaveFromLink(touch: false);
        TaskHawkLink.Unlink(note, linkId);
        RefreshTaskHawk();
        Toaster.Show("Unlinked. The task stays in TaskHawk.");
    }

    /// <summary>Puts the caret on a linked item (from a notehawk:// link).</summary>
    public void FocusLink(string linkId)
    {
        var item = TaskHawkLink.Items(ParagraphsWithFolded()).FirstOrDefault(i => i.LinkId == linkId);
        if (item == null) return;
        Body.Focus();
        Body.Selection.Select(item.Paragraph.ContentStart, item.Paragraph.ContentEnd);
        item.Paragraph.BringIntoView();
    }

    // ----- Which list -----

    /// <summary>Asks which TaskHawk list a page's tasks go to. False when cancelled.</summary>
    public static async Task<bool> PickListAsync(Note note)
    {
        if (TaskHawkLink.Lists.Count == 0 && TaskHawkLink.Status == TaskHawkLink.State.Connected) await TaskHawkLink.SyncNowAsync();
        var d = new TaskListDialog(note);
        if (d.ShowDialog() != true) return false;
        await TaskHawkLink.SetListAsync(note, d.ListId, d.ListName);
        return true;
    }

    private Border? TaskHawkChip()
    {
        if (Note is not Note note || !TaskHawkLink.On) return null;
        int linked = note.TaskLinks.Count(l => !l.Orphan);
        if (linked == 0 && !note.LinkAll && !TaskHawkLink.EveryItem) return null;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Ui.Icon(Ic.Task, 11, "Brush.Accent").Also(i => i.Margin = new Thickness(0, 0, 6, 0)));
        row.Children.Add(Ui.Text($"TaskHawk · {TaskHawkLink.ListName(note)}", size: 12, brushKey: "Brush.Accent"));
        row.Children.Add(Ui.Icon(Ic.ChevronDown, 9, "Brush.Accent").Also(i => i.Margin = new Thickness(6, 1, 0, 0)));
        var chip = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 3, 9, 3),
            Margin = new Thickness(0, 0, 6, 6),
            Child = row,
            Cursor = Cursors.Hand,
            ToolTip = linked == 0 ? "Every checklist item on this page goes to TaskHawk" : $"{linked} item{(linked == 1 ? "" : "s")} on this page linked to TaskHawk",
        };
        chip.SetResourceReference(Border.BackgroundProperty, "Brush.AccentSoft");
        chip.MouseLeftButtonUp += (_, _) => PageMenu(chip, note);
        System.Windows.Automation.AutomationProperties.SetName(chip, "TaskHawk");
        return chip;
    }

    private void PageMenu(FrameworkElement anchor, Note note)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = $"Tasks from this page go to “{TaskHawkLink.ListName(note)}”", IsEnabled = false });
        menu.Items.Add(NotesView.Item(Ic.Task, "Change list…", () => _ = PickListAsync(note)));
        if (!TaskHawkLink.EveryItem)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(NotesView.Item(note.LinkAll ? Ic.Checked : Ic.Unchecked, "Link every checklist item on this page", () => _ = ToggleLinkAllAsync(note)));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(NotesView.Item(Ic.Export, "Open TaskHawk", () => { if (!TaskHawkLink.StartTaskHawk()) Toaster.Show("Couldn't start TaskHawk."); }));
        menu.IsOpen = true;
    }

    /// <summary>A whole page: every checklist item, now and later, goes to TaskHawk.</summary>
    public async Task ToggleLinkAllAsync(Note note)
    {
        if (!note.LinkAll && note.TaskListId == null && !SelfTest.IsRunning && !await PickListAsync(note)) return;
        note.LinkAll = !note.LinkAll;
        if (note.LinkAll)
            foreach (var item in TaskHawkLink.Items(ParagraphsWithFolded()).Where(i => i.OptedOut)) TaskHawkLink.SetTag(item.Paragraph, null);
        SaveFromLink(touch: false);
        TaskHawkLink.Recheck(note);
        if (note.LinkAll && string.IsNullOrEmpty(App.Settings.TaskHawkToken)) await TaskHawkLink.LinkAsync();
        await TaskHawkLink.SyncNowAsync();
        RefreshTaskHawk();
        Toaster.Show(note.LinkAll ? "Every checklist item on this page goes to TaskHawk" : "New checklist items on this page won't be linked");
    }

    // ----- Removed linked items -----

    private void BuildOrphanBar()
    {
        var orphans = Note?.TaskLinks.Where(l => l.Orphan).ToList() ?? [];
        if (orphans.Count == 0) { _orphanBar.Visibility = Visibility.Collapsed; return; }
        var note = Note!;
        var dock = new DockPanel();
        dock.Children.Add(Ui.Icon(Ic.Task, 16, "Brush.Accent").Also(i => { i.Margin = new Thickness(0, 2, 12, 0); i.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(i, Dock.Left); }));
        var body = new StackPanel();
        body.Children.Add(new TextBlock
        {
            Text = orphans.Count == 1 ? $"You removed “{Trim(orphans[0].Text)}”, which is a TaskHawk task" : $"You removed {orphans.Count} items that are TaskHawk tasks",
            FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
        }.Also(t => t.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text")));
        body.Children.Add(Ui.Wrap(orphans.Count == 1 ? "Delete it in TaskHawk too, or keep it there? Undo brings the line back, still linked." : "Delete them in TaskHawk too, or keep them there? Undo brings the lines back, still linked.", muted: true, size: 12.5).Also(t => t.Margin = new Thickness(0, 2, 0, 10)));
        var buttons = new WrapPanel();
        var keep = new Button { Style = Ui.S("GhostButton"), Content = "Keep in TaskHawk", Padding = new Thickness(12, 5, 12, 5), MinHeight = 30, Margin = new Thickness(0, 0, 8, 0) };
        var del = new Button { Style = Ui.S("PrimaryButton"), Content = orphans.Count == 1 ? "Delete the task too" : "Delete the tasks too", Padding = new Thickness(12, 5, 12, 5), MinHeight = 30 };
        keep.Click += (_, _) => { TaskHawkLink.ResolveOrphans(note, deleteTasks: false); Toaster.Show("Kept in TaskHawk"); };
        del.Click += (_, _) => { TaskHawkLink.ResolveOrphans(note, deleteTasks: true); Toaster.Show("Deleted in TaskHawk too"); };
        buttons.Children.Add(keep);
        buttons.Children.Add(del);
        body.Children.Add(buttons);
        dock.Children.Add(body);
        _orphanBar.Child = dock;
        _orphanBar.Visibility = Visibility.Visible;
    }

    private static string Trim(string s) => s.Length > 40 ? s[..40] + "…" : s.Length == 0 ? "(empty item)" : s;

    // ----- Tags at the end of linked lines -----

    /// <summary>Draws a small TaskHawk tag (with the task's due date) after each linked checklist line.</summary>
    private sealed class LinkBadges : Adorner
    {
        private readonly Canvas _canvas = new() { IsHitTestVisible = true };
        private readonly NoteEditor _editor;
        private readonly RichTextBox _box;

        public LinkBadges(RichTextBox box, NoteEditor editor) : base(box)
        {
            _box = box;
            _editor = editor;
            AddVisualChild(_canvas);
        }

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => _canvas;
        protected override Size MeasureOverride(Size constraint) { _canvas.Measure(constraint); return _box.RenderSize; }
        protected override Size ArrangeOverride(Size finalSize) { _canvas.Arrange(new Rect(finalSize)); return finalSize; }

        public void Refresh()
        {
            _canvas.Children.Clear();
            Clip = new RectangleGeometry(new Rect(_box.RenderSize));
            var note = _editor.Note;
            if (note == null || !TaskHawkLink.On || note.TaskLinks.Count == 0) return;
            foreach (var item in TaskHawkLink.Items(_box.Document).Where(i => i.LinkId != null))
            {
                var link = note.TaskLinks.FirstOrDefault(l => l.Id == item.LinkId);
                if (link == null || link.Orphan) continue;
                var end = item.Paragraph.ContentEnd.GetInsertionPosition(LogicalDirection.Backward);
                var rect = end.GetCharacterRect(LogicalDirection.Backward);
                if (rect.IsEmpty || double.IsInfinity(rect.Top) || rect.Bottom < 0 || rect.Top > _box.ActualHeight) continue;
                var badge = Badge(link, item.Done);
                badge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double x = Math.Min(rect.Right + 10, Math.Max(0, _box.ActualWidth - badge.DesiredSize.Width - 2));
                Canvas.SetLeft(badge, x);
                Canvas.SetTop(badge, rect.Top + (rect.Height - badge.DesiredSize.Height) / 2);
                var id = link.Id;
                badge.MouseLeftButtonUp += (_, e) => { e.Handled = true; Menu(badge, item.Paragraph, id); };
                _canvas.Children.Add(badge);
            }
        }

        private static Border Badge(TaskLink link, bool done)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var date = TaskHawkLink.DateText(link);
            string brush = date is { Overdue: true } ? "Brush.Danger" : "Brush.Accent";
            row.Children.Add(Ui.Icon(date == null ? Ic.Task : Ic.Calendar, 10.5, brush).Also(i => i.Margin = new Thickness(0, 0, date == null ? 0 : 5, 0)));
            if (date is { } d) row.Children.Add(Ui.Text(d.Text, size: 11, weight: FontWeights.SemiBold, brushKey: brush));
            var b = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(date == null ? 5 : 7, 1, 7, 2),
                Child = row,
                Cursor = Cursors.Hand,
                Opacity = done ? 0.55 : 1,
                ToolTip = !link.Sent ? "Waiting for TaskHawk" : "In TaskHawk" + (link.ListName != null ? $" · {link.ListName}" : "") + (date != null ? $" · due {date.Value.Text.ToLowerInvariant()}" : ""),
            };
            b.SetResourceReference(Border.BackgroundProperty, "Brush.AccentSoft");
            if (!link.Sent) b.Opacity = 0.5;
            System.Windows.Automation.AutomationProperties.SetName(b, "TaskHawk task" + (date != null ? ", " + date.Value.Text : ""));
            return b;
        }

        private void Menu(FrameworkElement anchor, Paragraph p, string id)
        {
            var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
            menu.Items.Add(NotesView.Item(Ic.Export, "Open in TaskHawk", () => _ = TaskHawkLink.ShowInTaskHawkAsync(id)));
            menu.Items.Add(NotesView.Item(Ic.Dismiss, "Unlink from TaskHawk", () => _editor.UnlinkItem(p, id)));
            menu.IsOpen = true;
        }
    }
}

/// <summary>Which TaskHawk list a page's tasks go to.</summary>
public sealed class TaskListDialog : DialogShell
{
    private readonly WrapPanel _chips;
    private readonly Note _note;
    public string ListId { get; private set; } = "";
    public string ListName { get; private set; } = "Tasks";

    public TaskListDialog(Note note)
        : base("Which TaskHawk list?", $"Tasks from “{note.DisplayTitle}” go here. You can change it later with the TaskHawk button at the top of the page.", allowDelete: false, "Use this list", width: 500)
    {
        _note = note;
        HeaderGlyph = Ic.Task;
        var options = new List<(string, string)> { ("", "Tasks") };
        options.AddRange(TaskHawkLink.Lists.Select(l => (l.Id, l.Name)));
        var newName = note.DisplayTitle.Length > 60 ? note.DisplayTitle[..60] : note.DisplayTitle;
        if (!TaskHawkLink.Lists.Any(l => l.Name.Equals(newName, StringComparison.OrdinalIgnoreCase)))
            options.Add(("new:" + newName, $"+ New list “{newName}”"));
        _chips = Chips([], null);
        SetChips(_chips, options, note.TaskListId ?? App.Settings.TaskHawkListId);
        AddField("List", _chips, TaskHawkLink.Lists.Count == 0 ? "Your other TaskHawk lists show here once NoteHawk is linked with TaskHawk." : null);
    }

    protected override string? TrySave()
    {
        var v = Selected(_chips);
        if (v == null) return "Pick a list.";
        ListId = v;
        ListName = v.Length == 0 ? "Tasks" : v.StartsWith("new:", StringComparison.Ordinal) ? v[4..] : TaskHawkLink.Lists.FirstOrDefault(l => l.Id == v)?.Name ?? v;
        return null;
    }
}
