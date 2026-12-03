using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>
/// Month, week and day views of your notes: journal and meeting pages for each day, reminders, TaskHawk due dates
/// and the pages you made. The panel on the right shows the picked day with buttons for its journal and meeting notes.
/// </summary>
public sealed class CalendarView : UserControl
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    private readonly ContentControl _main = new();
    private readonly ContentControl _side = new();
    private readonly TextBlock _title = new() { Style = Ui.S("PageTitle") };
    private readonly WrapPanel _views = new() { VerticalAlignment = VerticalAlignment.Center };

    public string Mode { get; private set; }
    public DateTime Day { get; private set; } = DateTime.Today;

    public CalendarView()
    {
        Mode = App.Settings.CalendarView is "week" or "day" ? App.Settings.CalendarView : "month";
        var root = new StackPanel();

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var journal = Ui.Btn(Ic.Journal, "Today's journal", () => Open(CalendarData.OpenJournal(DateTime.Today)), "PrimaryButton", "Open or start today's journal page (Ctrl+Shift+J)");
        journal.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(journal, Dock.Right);
        header.Children.Add(journal);
        header.Children.Add(_title);
        root.Children.Add(header);
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
        DockPanel.SetDock(_views, Dock.Right);
        bar.Children.Add(_views);
        var nav = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        nav.Children.Add(Ui.IconButton(Ic.ChevronLeft, "Back", () => Move(-1)));
        nav.Children.Add(Ui.IconButton(Ic.ChevronRight, "Forward", () => Move(1)).Also(b => b.Margin = new Thickness(2, 0, 10, 0)));
        nav.Children.Add(Ui.Btn(Ic.Today, "Today", () => GoToDay(DateTime.Today)));
        bar.Children.Add(nav);
        root.Children.Add(bar);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(290) });
        grid.Children.Add(_main);
        grid.Children.Add(_side.At(1).Also(s => s.Margin = new Thickness(20, 0, 0, 0)));
        root.Children.Add(grid);
        Content = root;

        NoteStore.Changed += OnChanged;
        Unloaded += (_, _) => NoteStore.Changed -= OnChanged;
        Refresh();
    }

    private void OnChanged(object? sender, EventArgs e) => Refresh();

    public void SetMode(string mode)
    {
        Mode = mode;
        App.Settings.CalendarView = mode;
        App.Settings.Save();
        Refresh();
    }

    public void GoToDay(DateTime day)
    {
        Day = day.Date;
        Refresh();
    }

    private void Move(int dir)
    {
        Day = Mode switch
        {
            "month" => Day.AddMonths(dir),
            "week" => Day.AddDays(7 * dir),
            _ => Day.AddDays(dir),
        };
        Refresh();
    }

    public void Refresh()
    {
        _views.Children.Clear();
        foreach (var (key, label) in new[] { ("month", "Month"), ("week", "Week"), ("day", "Day") })
        {
            var chip = new RadioButton { Content = label, GroupName = "calview", Style = Ui.S("ChipRadio"), IsChecked = Mode == key, Margin = new Thickness(0, 0, 6, 0) };
            string k = key;
            chip.Checked += (_, _) => SetMode(k);
            _views.Children.Add(chip);
        }
        switch (Mode)
        {
            case "week":
                var start = WeekStart(Day);
                _title.Text = start.Month == start.AddDays(6).Month
                    ? $"{start.ToString("MMMM d", Us)} – {start.AddDays(6).Day}, {start.Year}"
                    : $"{start.ToString("MMM d", Us)} – {start.AddDays(6).ToString("MMM d, yyyy", Us)}";
                _main.Content = Week(start);
                break;
            case "day":
                _title.Text = Day.ToString("dddd, MMMM d", Us);
                _main.Content = DayDetail(Day, big: true);
                break;
            default:
                _title.Text = Day.ToString("MMMM yyyy", Us);
                _main.Content = Month(Day);
                break;
        }
        _side.Content = Mode == "day" ? Upcoming() : Side();
    }

    private static DateTime WeekStart(DateTime d) => d.Date.AddDays(-(int)d.DayOfWeek);

    // ===== Month =====

    private UIElement Month(DateTime day)
    {
        var first = new DateTime(day.Year, day.Month, 1);
        var start = WeekStart(first);
        var entries = CalendarData.Between(start, start.AddDays(41)).GroupBy(e => e.Day).ToDictionary(g => g.Key, g => g.ToList());
        var grid = new Grid();
        for (int c = 0; c < 7; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int r = 0; r < 6; r++) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 104 });
        for (int c = 0; c < 7; c++)
            grid.Children.Add(Ui.Text(start.AddDays(c).ToString("ddd", Us).ToUpperInvariant(), muted: true, size: 11).Also(t => { t.FontWeight = FontWeights.SemiBold; t.Margin = new Thickness(10, 0, 0, 8); }).At(c, 0));
        for (int i = 0; i < 42; i++)
        {
            var d = start.AddDays(i);
            grid.Children.Add(MonthCell(d, d.Month == day.Month, entries.GetValueOrDefault(d) ?? []).At(i % 7, 1 + i / 7));
        }
        return Ui.Card(grid, new Thickness(10));
    }

    private UIElement MonthCell(DateTime d, bool inMonth, List<CalendarEntry> items)
    {
        bool today = d == DateTime.Today, picked = d == Day;
        var cell = new Border { BorderThickness = new Thickness(picked ? 2 : 1), CornerRadius = new CornerRadius(10), Margin = new Thickness(2), Padding = new Thickness(6, 5, 4, 5), Cursor = Cursors.Hand, ClipToBounds = true };
        cell.SetResourceReference(Border.BorderBrushProperty, picked ? "Brush.Accent" : "Brush.Border");
        cell.SetResourceReference(Border.BackgroundProperty, today ? "Brush.AccentSoft" : "Brush.Surface");
        if (!inMonth) cell.Opacity = 0.5;
        var sp = new StackPanel();
        var num = Ui.Text(d.Day.ToString(), size: 13, weight: today ? FontWeights.Bold : FontWeights.SemiBold, brushKey: today ? "Brush.Accent" : null);
        sp.Children.Add(num.Also(t => t.Margin = new Thickness(0, 0, 0, 4)));
        var visible = items.Where(e => e.Kind != "created").ToList();
        int made = items.Count - visible.Count;
        foreach (var e in visible.Take(3)) sp.Children.Add(MiniChip(e));
        int extra = Math.Max(0, visible.Count - 3);
        if (extra > 0 || made > 0)
        {
            string text = (extra > 0 ? $"+{extra}" : "") + (extra > 0 && made > 0 ? " · " : "") + (made > 0 ? $"{made} new" : "");
            sp.Children.Add(Ui.Text(text, muted: true, size: 11).Also(t => t.Margin = new Thickness(2, 2, 0, 0)));
        }
        cell.Child = sp;
        cell.ToolTip = d.ToString("dddd, MMMM d", Us) + (items.Count > 0 ? $" · {Ui.Count(items.Count, "item")}" : "") + " · double-click for the day";
        cell.MouseLeftButtonUp += (_, _) => { Day = d; Refresh(); };
        cell.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) { Day = d; SetMode("day"); e.Handled = true; } };
        System.Windows.Automation.AutomationProperties.SetName(cell, d.ToString("MMMM d", Us));
        return cell;
    }

    private UIElement MiniChip(CalendarEntry e)
    {
        var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
        var bar = new Border { Width = 3, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 1, 5, 1) };
        bar.SetResourceReference(Border.BackgroundProperty, e.BrushKey);
        DockPanel.SetDock(bar, Dock.Left);
        row.Children.Add(bar);
        row.Children.Add(Ui.Text((e.Time != null ? e.TimeLabel.Replace(":00", "").ToLowerInvariant().Replace(" ", "") + " " : "") + e.Title, size: 11.5));
        row.ToolTip = $"{e.Title} · {e.Detail}";
        return row;
    }

    // ===== Week =====

    private UIElement Week(DateTime start)
    {
        var entries = CalendarData.Between(start, start.AddDays(6)).GroupBy(e => e.Day).ToDictionary(g => g.Key, g => g.ToList());
        var grid = new Grid();
        for (int c = 0; c < 7; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int c = 0; c < 7; c++)
        {
            var d = start.AddDays(c);
            bool today = d == DateTime.Today, picked = d == Day;
            var col = new StackPanel();
            var head = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            head.Children.Add(Ui.Text(d.ToString("ddd", Us).ToUpperInvariant(), muted: true, size: 11).Also(t => t.FontWeight = FontWeights.SemiBold));
            head.Children.Add(Ui.Text(d.Day.ToString(), size: 22, weight: FontWeights.Bold, brushKey: today ? "Brush.Accent" : null));
            col.Children.Add(head);
            foreach (var e in entries.GetValueOrDefault(d) ?? []) col.Children.Add(EntryCard(e, compact: true));
            var add = new Button { Style = Ui.S("LinkButton"), Content = "+ Page", Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, ToolTip = "New page for this day (from a template)" };
            var day = d;
            add.Click += (_, _) => NewForDay(day);
            col.Children.Add(add);
            var frame = new Border { BorderThickness = new Thickness(picked ? 2 : 1), CornerRadius = new CornerRadius(12), Margin = new Thickness(3), Padding = new Thickness(10), MinHeight = 420, Child = col, Cursor = Cursors.Hand };
            frame.SetResourceReference(Border.BorderBrushProperty, picked ? "Brush.Accent" : "Brush.Border");
            frame.SetResourceReference(Border.BackgroundProperty, today ? "Brush.AccentSoft" : "Brush.Surface");
            frame.MouseLeftButtonUp += (_, ev) => { if (ev.OriginalSource is not Button) { Day = day; Refresh(); } };
            grid.Children.Add(frame.At(c));
        }
        return grid;
    }

    // ===== Day =====

    private UIElement DayDetail(DateTime day, bool big)
    {
        var sp = new StackPanel();
        var items = CalendarData.On(day);
        if (!big)
        {
            sp.Children.Add(Ui.Text(day.ToString("dddd", Us), muted: true, size: 12.5));
            sp.Children.Add(Ui.Text(day.ToString("MMMM d, yyyy", Us), size: 18, weight: FontWeights.SemiBold).Also(t => t.Margin = new Thickness(0, 0, 0, 12)));
        }
        var buttons = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        var journal = CalendarData.JournalFor(day);
        buttons.Children.Add(Ui.Btn(Ic.Journal, journal != null ? "Open journal" : "Journal", () => Open(CalendarData.OpenJournal(day)), journal != null ? "GhostButton" : "PrimaryButton").Also(b => b.Margin = new Thickness(0, 0, 8, 8)));
        buttons.Children.Add(Ui.Btn(Ic.Meeting, "Meeting notes", () => Open(CalendarData.NewMeeting(day, LastSection()))).Also(b => b.Margin = new Thickness(0, 0, 8, 8)));
        buttons.Children.Add(Ui.Btn(Ic.Template, "Page…", () => NewForDay(day), tooltip: "New page for this day from any template").Also(b => b.Margin = new Thickness(0, 0, 8, 8)));
        sp.Children.Add(buttons);

        void Group(string title, IEnumerable<CalendarEntry> list)
        {
            var l = list.ToList();
            if (l.Count == 0) return;
            sp.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), Style = Ui.S("SectionLabel"), Margin = new Thickness(2, 8, 0, 6) });
            foreach (var e in l) sp.Children.Add(EntryCard(e, compact: !big));
        }
        Group("Reminders", items.Where(e => e.Kind == "reminder"));
        Group("Due in TaskHawk", items.Where(e => e.Kind == "task"));
        Group("Pages for this day", items.Where(e => e.Kind == "day"));
        Group("Made this day", items.Where(e => e.Kind == "created"));
        var edited = NoteStore.ActiveNotes.Where(x => x.Note.Edited.Date == day && x.Note.Created.Date != day).Select(x => x.Note).Take(12).ToList();
        if (edited.Count > 0)
            Group("Edited this day", edited.Select(n => new CalendarEntry(day, n.Edited, "created", n.DisplayTitle, n, "Edited")));
        if (items.Count == 0 && edited.Count == 0)
            sp.Children.Add(Ui.Wrap(day == DateTime.Today ? "Nothing here yet today. Start your journal or take meeting notes." : "Nothing on this day.", muted: true).Also(t => t.Margin = new Thickness(2, 4, 0, 0)));
        return big ? Ui.Card(sp, new Thickness(22, 18, 22, 18)) : sp;
    }

    private UIElement EntryCard(CalendarEntry e, bool compact)
    {
        var dock = new DockPanel();
        var bar = new Border { Width = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 10, 0) };
        bar.SetResourceReference(Border.BackgroundProperty, e.BrushKey);
        DockPanel.SetDock(bar, Dock.Left);
        dock.Children.Add(bar);
        if (e.Kind == "reminder" && !e.Note.ReminderDone && !compact)
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            actions.Children.Add(Ui.IconButton(Ic.Check, "Mark done", () => Reminders.Done(e.Note)));
            actions.Children.Add(Ui.IconButton(Ic.Edit, "Change reminder", () => ReminderDialog.Run(e.Note)));
            DockPanel.SetDock(actions, Dock.Right);
            dock.Children.Add(actions);
        }
        var text = new StackPanel();
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(Ui.Icon(e.Glyph, 12, e.BrushKey).Also(i => i.Margin = new Thickness(0, 0, 6, 0)));
        if (e.Time != null && e.Kind != "created") titleRow.Children.Add(Ui.Text(e.TimeLabel + "  ", size: 12.5, weight: FontWeights.SemiBold));
        var title = Ui.Text(e.Title, size: compact ? 12.5 : 14, weight: FontWeights.SemiBold);
        if (e.Kind == "reminder" && e.Note.ReminderDone) { title.TextDecorations = TextDecorations.Strikethrough; title.Opacity = 0.6; }
        titleRow.Children.Add(title);
        text.Children.Add(titleRow);
        if (!compact) text.Children.Add(Ui.Text(e.Detail, muted: true, size: 12));
        dock.Children.Add(text);
        var b = new Button { Style = Ui.S("RowButton"), BorderThickness = new Thickness(0), Content = new Border { Padding = new Thickness(4, 6, 4, 6), Child = dock }, ToolTip = $"{e.Title} · {e.Detail}" };
        b.Click += (_, _) => Open(e.Note);
        System.Windows.Automation.AutomationProperties.SetName(b, e.Title);
        return b;
    }

    // ===== Side panel =====

    private UIElement Side()
    {
        var sp = new StackPanel();
        sp.Children.Add(Ui.Card(DayDetail(Day, big: false), new Thickness(18, 16, 18, 14)).Also(c => c.Margin = new Thickness(0, 0, 0, 14)));
        sp.Children.Add(Upcoming());
        return sp;
    }

    private UIElement Upcoming()
    {
        var sp = new StackPanel();
        sp.Children.Add(Ui.CardHeader(Ic.Alert, "Reminders"));
        var list = CalendarData.UpcomingReminders();
        if (list.Count == 0)
            sp.Children.Add(Ui.Wrap("No reminders. Click the bell on a page to get reminded about it.", muted: true, size: 12.5));
        foreach (var (note, when) in list)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            bool late = when <= DateTime.Now;
            row.Children.Add(Ui.Text(Friendly(when), muted: !late, size: 12, brushKey: late ? "Brush.Danger" : null).Also(t => DockPanel.SetDock(t, Dock.Right)));
            row.Children.Add(Ui.Text(note.DisplayTitle, size: 13));
            var b = new Button { Style = Ui.S("RowButton"), BorderThickness = new Thickness(0), Content = new Border { Padding = new Thickness(2, 6, 2, 6), Child = row } };
            var n = note;
            b.Click += (_, _) => Open(n);
            sp.Children.Add(b);
        }
        return Ui.Card(sp, new Thickness(18, 16, 18, 14));
    }

    public static string Friendly(DateTime when)
    {
        string time = when.ToString("h:mm tt", Us);
        if (when.Date == DateTime.Today) return "Today " + time;
        if (when.Date == DateTime.Today.AddDays(1)) return "Tomorrow " + time;
        if (when.Date == DateTime.Today.AddDays(-1)) return "Yesterday " + time;
        if (Math.Abs((when.Date - DateTime.Today).TotalDays) < 7) return when.ToString("ddd ", Us) + time;
        return when.ToString(when.Year == DateTime.Today.Year ? "MMM d, " : "MMM d, yyyy, ", Us) + time;
    }

    private static Section? LastSection() => NoteStore.ActiveNotes.Where(x => !x.Book.ReadOnly).OrderByDescending(x => x.Note.Edited).FirstOrDefault().Section;

    private void NewForDay(DateTime day)
    {
        if (TemplatePicker.Pick($"New page for {day.ToString("MMMM d", Us)}", "Make page", allowBlank: true) is not { } t) return;
        var section = LastSection() ?? NoteStore.DefaultSection().Section;
        Note note;
        if (t == TemplatePicker.Blank)
        {
            note = NoteStore.AddNote(section, day.ToString("MMMM d, yyyy", Us));
            CalendarData.SetDay(note, day);
        }
        else note = TemplateStore.NewPage(section, t, day);
        Open(note);
    }

    private static void Open(Note note) => MainWindow.Instance?.OpenNote(note);
}

/// <summary>"Remind me": quick choices or a date and time.</summary>
public sealed class ReminderDialog : DialogShell
{
    private readonly DatePicker _date = new() { MinHeight = 36 };
    private readonly ComboBox _time = new() { MinHeight = 36, IsEditable = true };
    private readonly CheckBox _none = new() { Content = "No reminder", Margin = new Thickness(0, 4, 0, 6) };
    public DateTime? When { get; private set; }
    public bool Remove => _none.IsChecked == true;

    public ReminderDialog(Note note)
        : base(note.Reminder != null && !note.ReminderDone ? "Change reminder" : "Remind me", $"NoteHawk pops up a reminder about \"{note.DisplayTitle}\" at the time you pick (while it's running).", allowDelete: false, "Set reminder", width: 480)
    {
        HeaderGlyph = Ic.Alert;
        var us = CultureInfo.GetCultureInfo("en-US");
        var quick = new WrapPanel();
        foreach (var (label, when) in Reminders.QuickTimes(DateTime.Now))
        {
            var b = new Button { Style = Ui.S("GhostButton"), Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(12, 6, 12, 6) };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold });
            sp.Children.Add(Ui.Text(CalendarView.Friendly(when), muted: true, size: 11.5));
            b.Content = sp;
            var w = when;
            b.Click += (_, _) => { _none.IsChecked = false; Fill(w); };
            quick.Children.Add(b);
        }
        AddField("Quick picks", quick);
        for (int m = 0; m < 24 * 60; m += 15) _time.Items.Add(DateTime.Today.AddMinutes(m).ToString("h:mm tt", us));
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        row.Children.Add(_date);
        row.Children.Add(_time.At(2));
        System.Windows.Automation.AutomationProperties.SetName(_date, "Reminder date");
        System.Windows.Automation.AutomationProperties.SetName(_time, "Reminder time");
        AddField("Date and time", row);
        if (note.Reminder != null) Body.Children.Add(_none);
        Fill(note.Reminder != null && !note.ReminderDone ? note.Reminder.Value : Reminders.QuickTimes(DateTime.Now)[0].When);
    }

    private void Fill(DateTime when)
    {
        _date.SelectedDate = when.Date;
        _time.Text = when.ToString("h:mm tt", CultureInfo.GetCultureInfo("en-US"));
    }

    protected override string? TrySave()
    {
        if (Remove) return null;
        if (_date.SelectedDate is not DateTime d) return "Pick a date.";
        if (!DateTime.TryParse(_time.Text.Trim(), CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.NoCurrentDateDefault, out var t))
            return "Type a time like 9:30 AM.";
        When = d.Date + t.TimeOfDay;
        if (When < DateTime.Now.AddMinutes(-1)) return "That time has already passed. Pick a later one.";
        return null;
    }

    public static void Run(Note note)
    {
        var d = new ReminderDialog(note);
        if (d.ShowDialog() != true) return;
        if (d.Remove) { Reminders.Set(note, null); Toaster.Show("Reminder removed"); return; }
        Reminders.Set(note, d.When);
        Toaster.Show($"I'll remind you {CalendarView.Friendly(d.When!.Value).Replace("Today", "today").Replace("Tomorrow", "tomorrow")}");
    }
}

/// <summary>Small helpers used from page menus.</summary>
public static class CalendarUi
{
    /// <summary>Puts a page on a day of the calendar (or takes it off).</summary>
    public static void PickDay(Note note)
    {
        var d = new DayDialog(note);
        if (d.ShowDialog() != true) return;
        CalendarData.SetDay(note, d.Remove ? null : d.Picked);
        Toaster.Show(d.Remove ? "Taken off the calendar" : $"On the calendar for {d.Picked:MMMM d}", "Show", () => MainWindow.Instance?.OpenCalendar(d.Picked ?? DateTime.Today));
    }

    private sealed class DayDialog : DialogShell
    {
        private readonly System.Windows.Controls.Calendar _cal = new();
        private readonly CheckBox _none = new() { Content = "Not on the calendar", Margin = new Thickness(0, 4, 0, 6) };
        public DateTime? Picked => _cal.SelectedDate;
        public bool Remove => _none.IsChecked == true;

        public DayDialog(Note note) : base("Put on the calendar", $"Show \"{note.DisplayTitle}\" on a day of the calendar (like meeting notes or a journal page).", allowDelete: false, "Save", width: 420)
        {
            HeaderGlyph = Ic.CalendarDay;
            if (Application.Current.TryFindResource("ModernCalendar") is Style st) _cal.Style = st;
            _cal.SelectedDate = note.Day ?? DateTime.Today;
            _cal.DisplayDate = note.Day ?? DateTime.Today;
            _cal.HorizontalAlignment = HorizontalAlignment.Left;
            AddField("Day", _cal);
            if (note.Day != null) Body.Children.Add(_none);
        }

        protected override string? TrySave() => !Remove && Picked == null ? "Pick a day." : null;
    }
}

/// <summary>The pop-up in the corner when a reminder is due: open the page, snooze it or mark it done.</summary>
public sealed class ReminderPopup : Window
{
    private static readonly List<ReminderPopup> Showing = [];
    private readonly Note _note;
    private bool _handled;

    public ReminderPopup(Note note)
    {
        _note = note;
        Title = "NoteHawk reminder";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = true;
        Topmost = true;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        ShowActivated = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13.5;
        SetResourceReference(ForegroundProperty, "Brush.Text");
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/notehawk.ico"));

        var card = new Border { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Margin = new Thickness(14), Padding = new Thickness(18, 16, 18, 14) };
        card.SetResourceReference(Border.BackgroundProperty, "Brush.Surface");
        card.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
        card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.3 };
        var sp = new StackPanel();
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        top.Children.Add(Ui.IconButton(Ic.Dismiss, "Close", () => Finish(done: true)).Also(b => DockPanel.SetDock(b, Dock.Right)));
        top.Children.Add(Ui.Icon(Ic.AlertOn, 16, "Brush.Accent", filled: true).Also(i => { i.Margin = new Thickness(0, 0, 8, 0); DockPanel.SetDock(i, Dock.Left); }));
        top.Children.Add(Ui.Text("Reminder · " + (note.Reminder is DateTime r ? CalendarView.Friendly(r) : ""), muted: true, size: 12));
        sp.Children.Add(top);
        sp.Children.Add(Ui.Text(note.DisplayTitle, size: 16, weight: FontWeights.SemiBold).Also(t => t.TextWrapping = TextWrapping.Wrap));
        if (NoteStore.Locate(note) is { } where) sp.Children.Add(Ui.Text($"{where.Book.Name} › {where.Section.Name}", muted: true, size: 12));
        sp.Children.Add(Ui.Wrap(note.Snippet, muted: true, size: 12.5).Also(t => { t.MaxHeight = 38; t.TextTrimming = TextTrimming.CharacterEllipsis; t.Margin = new Thickness(0, 8, 0, 12); }));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Ui.Btn(Ic.Note, "Open", () => { Finish(done: true); MainWindow.Instance?.BringToFront(); MainWindow.Instance?.OpenNote(_note); }, "PrimaryButton"));
        var snooze = Ui.Btn(Ic.Snooze, "Snooze", () => { }).Also(b => b.Margin = new Thickness(8, 0, 0, 0));
        snooze.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = snooze, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            menu.Items.Add(NotesView.Item(Ic.Clock, "10 minutes", () => Snooze(TimeSpan.FromMinutes(10))));
            menu.Items.Add(NotesView.Item(Ic.Clock, "1 hour", () => Snooze(TimeSpan.FromHours(1))));
            menu.Items.Add(NotesView.Item(Ic.CalendarDay, "Tomorrow morning", () => Snooze(DateTime.Today.AddDays(1).AddHours(9) - DateTime.Now)));
            menu.IsOpen = true;
        };
        buttons.Children.Add(snooze);
        buttons.Children.Add(Ui.Btn(Ic.Check, "Done", () => Finish(done: true)).Also(b => b.Margin = new Thickness(8, 0, 0, 0)));
        sp.Children.Add(buttons);
        card.Child = sp;
        Content = card;

        Loaded += (_, _) => Place();
        Closed += (_, _) => { Showing.Remove(this); if (!_handled) Reminders.Closed(_note); Restack(); };
    }

    private void Snooze(TimeSpan by)
    {
        _handled = true;
        Reminders.Snooze(_note, by);
        Close();
    }

    private void Finish(bool done)
    {
        _handled = true;
        if (done) Reminders.Done(_note);
        Close();
    }

    private void Place()
    {
        var area = SystemParameters.WorkArea;
        int index = Showing.IndexOf(this);
        double y = area.Bottom - ActualHeight;
        for (int i = 0; i < index; i++) y -= Showing[i].ActualHeight - 8;
        Left = area.Right - Width;
        Top = Math.Max(area.Top, y);
    }

    private static void Restack()
    {
        foreach (var p in Showing) p.Place();
    }

    public static void Pop(Note note)
    {
        var p = new ReminderPopup(note);
        Showing.Add(p);
        p.Show();
        System.Media.SystemSounds.Asterisk.Play();
    }
}
