using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>Every checklist line from every note, grouped by note. Ticking one here ticks it in the note.</summary>
public sealed class TasksView : UserControl
{
    private readonly StackPanel _groups = new();
    private bool _showDone;

    public TasksView()
    {
        var root = new StackPanel();
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 20) };
        var toggle = new CheckBox { Content = "Show completed", VerticalAlignment = VerticalAlignment.Center };
        toggle.Checked += (_, _) => { _showDone = true; Build(); };
        toggle.Unchecked += (_, _) => { _showDone = false; Build(); };
        DockPanel.SetDock(toggle, Dock.Right);
        header.Children.Add(toggle);
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = "Tasks", Style = Ui.S("PageTitle") });
        titles.Children.Add(new TextBlock { Text = "Checklist items from all your notes. Add one with the checklist button in any note.", Style = Ui.S("Muted"), FontSize = 14, Margin = new Thickness(0, 4, 0, 0) });
        header.Children.Add(titles);
        root.Children.Add(header);
        root.Children.Add(_groups);
        Content = root;
        Build();
    }

    public void Build()
    {
        _groups.Children.Clear();
        var all = NoteStore.Tasks.ToList();
        int open = all.Count(t => !t.Done), done = all.Count - open;

        var tiles = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = 3, Margin = new Thickness(0, 0, -14, 18) };
        tiles.Children.Add(Tile("To do", open.ToString()));
        tiles.Children.Add(Tile("Done", done.ToString()));
        tiles.Children.Add(Tile("Notes with tasks", all.Select(t => t.Note).Distinct().Count().ToString()));
        _groups.Children.Add(tiles);

        var shown = all.Where(t => _showDone || !t.Done).GroupBy(t => t.Note).OrderByDescending(g => g.Key.Edited).ToList();
        if (shown.Count == 0)
        {
            var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            empty.Children.Add(Ui.Icon(Ic.Task, 26, "Brush.Accent").Also(i => i.HorizontalAlignment = HorizontalAlignment.Center));
            empty.Children.Add(Ui.Text(all.Count == 0 ? "No tasks yet" : "All done!", size: 15, weight: FontWeights.SemiBold).Also(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.Margin = new Thickness(0, 8, 0, 2); }));
            empty.Children.Add(Ui.Text(all.Count == 0 ? "Click the checklist button in a note to add one." : "Every task is ticked off.", muted: true).Also(t => t.HorizontalAlignment = HorizontalAlignment.Center));
            _groups.Children.Add(Ui.Card(empty, new Thickness(28, 30, 28, 30)));
            return;
        }
        foreach (var group in shown)
        {
            var first = group.First();
            var sp = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var open2 = new Button { Style = Ui.S("LinkButton"), Content = "Open note" };
            open2.Click += (_, _) => MainWindow.Instance?.OpenNote(first.Note);
            DockPanel.SetDock(open2, Dock.Right);
            head.Children.Add(open2);
            head.Children.Add(Ui.Dot(first.Section.Color, 9).Also(d => { d.Margin = new Thickness(0, 0, 10, 0); DockPanel.SetDock(d, Dock.Left); }));
            var names = new StackPanel { Orientation = Orientation.Horizontal };
            names.Children.Add(Ui.Text(first.Note.DisplayTitle, size: 15, weight: FontWeights.SemiBold));
            names.Children.Add(Ui.Text($"   {first.Book.Name} › {first.Section.Name}", muted: true, size: 12));
            head.Children.Add(names);
            sp.Children.Add(head);
            foreach (var task in group) sp.Children.Add(TaskRow(task, showNote: false, Build));
            _groups.Children.Add(Ui.Card(sp).Also(c => c.Margin = new Thickness(0, 0, 0, 12)));
        }
    }

    private static FrameworkElement Tile(string label, string value)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = label, Style = Ui.S("Muted"), FontSize = 13 });
        sp.Children.Add(new TextBlock { Text = value, Style = Ui.S("BigNumber") });
        return Ui.Card(sp).Also(c => c.Margin = new Thickness(0, 0, 14, 0));
    }

    /// <summary>One task line with a working checkbox (also used on Home).</summary>
    public static FrameworkElement TaskRow(NoteTask task, bool showNote, Action afterToggle)
    {
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3), Background = System.Windows.Media.Brushes.Transparent, Cursor = Cursors.Hand };
        row.Children.Add(Ui.Icon(task.Done ? Ic.Checked : Ic.Unchecked, 18, task.Done ? "Brush.Accent" : "Brush.TextMuted", filled: task.Done)
            .Also(i => { i.Margin = new Thickness(0, 0, 10, 0); DockPanel.SetDock(i, Dock.Left); }));
        if (showNote) row.Children.Add(Ui.Text(task.Note.DisplayTitle, muted: true, size: 11.5).Also(t => { t.Margin = new Thickness(10, 0, 0, 0); t.MaxWidth = 140; DockPanel.SetDock(t, Dock.Right); }));
        // Linked to TaskHawk: a little tag with the task's due date
        if (TaskHawkLink.On && task.Note.TaskLinks.FirstOrDefault(l => l.Index == task.Index && !l.Orphan) is { } link)
        {
            var date = TaskHawkLink.DateText(link);
            string brush = date is { Overdue: true } ? "Brush.Danger" : "Brush.Accent";
            var tag = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "In TaskHawk" + (link.ListName != null ? " · " + link.ListName : "") };
            tag.Children.Add(Ui.Icon(date == null ? Ic.Task : Ic.Calendar, 10.5, brush).Also(i => i.Margin = new Thickness(0, 1, date == null ? 0 : 4, 0)));
            if (date is { } d) tag.Children.Add(Ui.Text(d.Text, size: 11.5, brushKey: brush));
            DockPanel.SetDock(tag, Dock.Right);
            row.Children.Add(tag);
        }
        var text = Ui.Text(task.Text.Length == 0 ? "(empty task)" : task.Text, muted: task.Done);
        if (task.Done) text.TextDecorations = TextDecorations.Strikethrough;
        row.Children.Add(text);
        row.ToolTip = task.Done ? "Mark as not done" : "Mark as done";
        row.MouseLeftButtonUp += (_, _) =>
        {
            NoteStore.ToggleTask(task.Note, task.Index);
            afterToggle();
        };
        System.Windows.Automation.AutomationProperties.SetName(row, task.Text);
        return row;
    }
}
