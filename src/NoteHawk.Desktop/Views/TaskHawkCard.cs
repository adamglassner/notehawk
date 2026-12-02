using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>Settings › TaskHawk: link checklist items with TaskHawk tasks (off, only the items I pick, or every item).</summary>
public sealed class TaskHawkCard : UserControl
{
    private readonly StackPanel _root = new();

    public TaskHawkCard()
    {
        Content = Ui.Card(_root).Also(c => c.Margin = new Thickness(0, 0, 0, 16));
        Action rebuild = () => Dispatcher.BeginInvoke(Build);
        Loaded += (_, _) => { TaskHawkLink.StatusChanged += rebuild; Build(); };
        Unloaded += (_, _) => TaskHawkLink.StatusChanged -= rebuild;
        Build();
    }

    private void Build()
    {
        var s = App.Settings;
        _root.Children.Clear();
        _root.Children.Add(Ui.CardHeader(Ic.Task, "TaskHawk"));
        _root.Children.Add(Ui.Wrap("Link checklist items to tasks in TaskHawk, the Bytehawk to-do app. Ticking one off ticks off the other, " +
                                   "changing the wording changes both, and the task's due date shows next to the line.", lineHeight: 21));

        if (!TaskHawkLink.Installed)
        {
            var box = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            box.Children.Add(Ui.Text("TaskHawk isn't installed on this PC (or hasn't been opened yet).", weight: FontWeights.SemiBold));
            box.Children.Add(Ui.Wrap("Install TaskHawk 1.3 or newer from the Bytehawk Studio Launcher, open it once, and this turns on.", muted: true, size: 12.5).Also(t => t.Margin = new Thickness(0, 4, 0, 10)));
            var get = new Button { Style = Ui.S("GhostButton"), HorizontalAlignment = HorizontalAlignment.Left, Content = "Get TaskHawk" };
            get.Click += (_, _) => Open("https://github.com/adamglassner/taskflare/releases/latest");
            box.Children.Add(get);
            _root.Children.Add(box);
            return;
        }

        _root.Children.Add(Ui.Text("Link", weight: FontWeights.SemiBold).Also(t => t.Margin = new Thickness(0, 16, 0, 8)));
        var modes = new StackPanel();
        foreach (var (mode, title, hint) in new[]
        {
            (TaskHawkModes.Off, "Off", "Nothing goes to TaskHawk. Items you already linked stay linked and catch up when you turn this back on."),
            (TaskHawkModes.Picked, "Only the items I pick", "Right-click a checklist item and choose Add to TaskHawk. To link a whole page, use the TaskHawk button at the top of the page."),
            (TaskHawkModes.Every, "Every checklist item", "Every checklist item on every page becomes a task, including new ones."),
        })
        {
            var content = new StackPanel();
            content.Children.Add(Ui.Text(title, weight: FontWeights.SemiBold));
            content.Children.Add(Ui.Wrap(hint, muted: true, size: 12.5).Also(t => t.Margin = new Thickness(0, 2, 0, 0)));
            var rb = new RadioButton { Style = Ui.S("CardRadio"), GroupName = "taskhawk-mode", Content = content, IsChecked = s.TaskHawkMode == mode, Margin = new Thickness(0, 0, 0, 8), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            System.Windows.Automation.AutomationProperties.SetName(rb, title);
            rb.Checked += async (_, _) =>
            {
                if (s.TaskHawkMode == mode) return;
                if (mode == TaskHawkModes.Every && !SelfTest.IsRunning &&
                    !Prompts.Confirm("Link every checklist item?", $"All {NoteStore.Tasks.Count()} checklist items on your pages become TaskHawk tasks, and so will new ones. You can turn this off again; the tasks stay in TaskHawk.", "Link every item"))
                {
                    Build();
                    return;
                }
                s.TaskHawkMode = mode;
                s.Save();
                TaskHawkLink.ModeChanged();
                if (mode != TaskHawkModes.Off && string.IsNullOrEmpty(s.TaskHawkToken)) await TaskHawkLink.LinkAsync();
                Build();
            };
            modes.Children.Add(rb);
        }
        _root.Children.Add(modes);

        if (!TaskHawkLink.On) return;

        // Status
        var state = TaskHawkLink.Status;
        bool ok = state == TaskHawkLink.State.Connected;
        var status = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        string? action = state switch
        {
            TaskHawkLink.State.NotLinked or TaskHawkLink.State.Refused or TaskHawkLink.State.Error => "Link with TaskHawk",
            TaskHawkLink.State.NotRunning => "Start TaskHawk",
            _ => null,
        };
        if (action != null)
        {
            var b = new Button { Style = Ui.S("PrimaryButton"), Content = action, Padding = new Thickness(14, 6, 14, 6) };
            b.Click += async (_, _) =>
            {
                if (state == TaskHawkLink.State.NotRunning) { TaskHawkLink.StartTaskHawk(); await Task.Delay(3000); await TaskHawkLink.SyncNowAsync(); }
                else await TaskHawkLink.LinkAsync();
            };
            DockPanel.SetDock(b, Dock.Right);
            status.Children.Add(b);
        }
        var dotBrush = ok ? "Brush.Positive" : state is TaskHawkLink.State.Asking or TaskHawkLink.State.Starting or TaskHawkLink.State.Off ? "Brush.Accent" : "Brush.Warn";
        status.Children.Add(Ui.Icon(ok ? Ic.CloudDone : Ic.Info, 15, dotBrush).Also(i => { i.Margin = new Thickness(0, 1, 10, 0); i.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(i, Dock.Left); }));
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Ui.Text(TaskHawkLink.StatusText, weight: FontWeights.SemiBold));
        string? detail = TaskHawkLink.Problem ?? state switch
        {
            TaskHawkLink.State.NotLinked => "TaskHawk asks you to allow NoteHawk the first time.",
            TaskHawkLink.State.Refused => "Try again and choose Allow in TaskHawk.",
            TaskHawkLink.State.LinkingOff => "Turn on Settings › Linked apps in TaskHawk.",
            TaskHawkLink.State.NotRunning => "Changes wait here and go across when TaskHawk is running.",
            _ => null,
        };
        if (detail != null) words.Children.Add(Ui.Wrap(detail, muted: true, size: 12.5));
        status.Children.Add(words);
        _root.Children.Add(new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 12, 14, 12), Child = status, Margin = new Thickness(0, 4, 0, 0) }
            .Also(b => b.SetResourceReference(Border.BackgroundProperty, "Brush.SurfaceAlt")));

        // Where new pages' tasks go (every-item mode)
        if (TaskHawkLink.EveryItem)
        {
            _root.Children.Add(Ui.Text("New pages' tasks go to", weight: FontWeights.SemiBold).Also(t => t.Margin = new Thickness(0, 16, 0, 8)));
            var chips = new WrapPanel();
            var options = new List<(string Id, string Name)> { ("", "Tasks") };
            options.AddRange(TaskHawkLink.Lists.Select(l => (l.Id, l.Name)));
            if (!options.Any(o => o.Id == s.TaskHawkListId)) options.Add((s.TaskHawkListId, s.TaskHawkListName));
            foreach (var (id, name) in options)
            {
                var chip = new RadioButton { Style = Ui.S("ChipRadio"), GroupName = "taskhawk-list", Content = name, IsChecked = s.TaskHawkListId == id };
                chip.Checked += (_, _) => { s.TaskHawkListId = id; s.TaskHawkListName = name; s.Save(); };
                chips.Children.Add(chip);
            }
            _root.Children.Add(chips);
            _root.Children.Add(Ui.Wrap("Each page can pick its own list with the TaskHawk button at the top of the page.", muted: true, size: 12.5).Also(t => t.Margin = new Thickness(0, 6, 0, 0)));
        }

        // Options
        var auto = new CheckBox { Content = "Start TaskHawk in the background when there's something to send", IsChecked = s.TaskHawkAutoStart, Margin = new Thickness(0, 16, 0, 0) };
        auto.Click += (_, _) => { s.TaskHawkAutoStart = auto.IsChecked == true; s.Save(); };
        _root.Children.Add(auto);

        if (TaskHawkLink.LinkedCount > 0)
        {
            var unlink = new Button { Style = Ui.S("GhostButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0), Content = "Unlink everything…" };
            unlink.Click += (_, _) =>
            {
                if (!Prompts.Confirm("Unlink everything?", $"All {TaskHawkLink.LinkedCount} linked items stop matching their tasks. The items stay on your pages and the tasks stay in TaskHawk.", "Unlink everything")) return;
                TaskHawkLink.UnlinkEverything();
                Toaster.Show("Unlinked. Your tasks stay in TaskHawk.");
            };
            _root.Children.Add(unlink);
        }
    }

    private static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}
