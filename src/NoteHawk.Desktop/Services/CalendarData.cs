using System.Globalization;
using System.Windows.Threading;
using NoteHawk.Models;

namespace NoteHawk.Services;

/// <summary>One thing on the calendar.</summary>
public sealed record CalendarEntry(DateTime Day, DateTime? Time, string Kind, string Title, Note Note, string Detail)
{
    /// <summary>reminder, day (a page about this day: journal, meeting), task (a TaskHawk due date), created.</summary>
    public string Glyph => Kind switch
    {
        "reminder" => Ic.Alert,
        "task" => Ic.Task,
        "created" => Ic.NoteAdd,
        _ => Ic.Note,
    };

    public string BrushKey => Kind switch
    {
        "reminder" => "Brush.Amber",
        "task" => "Brush.Positive",
        "created" => "Brush.TextMuted",
        _ => "Brush.Accent",
    };

    public string TimeLabel => Time is DateTime t ? t.ToString("h:mm tt", CultureInfo.GetCultureInfo("en-US")) : "";
}

/// <summary>What the calendar shows: pages for a day (journals, meeting notes, pages you put on a day), reminders,
/// TaskHawk due dates of linked checklist items, and pages made that day.</summary>
public static class CalendarData
{
    public static List<CalendarEntry> Between(DateTime from, DateTime to, bool includeCreated = true)
    {
        from = from.Date;
        to = to.Date;
        var list = new List<CalendarEntry>();
        foreach (var (book, section, note) in NoteStore.ActiveNotes)
        {
            string where = $"{book.Name} › {section.Name}";
            if (note.Day is DateTime d && d.Date >= from && d.Date <= to)
                list.Add(new CalendarEntry(d.Date, null, "day", note.DisplayTitle, note, where));
            if (note.Reminder is DateTime r && r.Date >= from && r.Date <= to)
                list.Add(new CalendarEntry(r.Date, r, "reminder", note.DisplayTitle, note, note.ReminderDone ? "Reminder (done)" : "Reminder"));
            foreach (var link in note.TaskLinks)
                if (link.Due != null && DateTime.TryParse(link.Due, CultureInfo.InvariantCulture, DateTimeStyles.None, out var due) && due.Date >= from && due.Date <= to)
                {
                    DateTime? time = link.DueTime != null && TimeSpan.TryParse(link.DueTime, CultureInfo.InvariantCulture, out var ts) ? due.Date + ts : null;
                    list.Add(new CalendarEntry(due.Date, time, "task", link.Text.Length > 0 ? link.Text : "Task", note, $"Due in TaskHawk · {note.DisplayTitle}"));
                }
            if (includeCreated && note.Day == null && note.Created.Date >= from && note.Created.Date <= to)
                list.Add(new CalendarEntry(note.Created.Date, note.Created, "created", note.DisplayTitle, note, $"Made in {where}"));
        }
        // Reminders and timed things first (by time), then pages for the day, then pages made that day.
        int Rank(CalendarEntry e) => e.Kind switch { "reminder" => 0, "task" => 1, "day" => 2, _ => 3 };
        return list.OrderBy(e => e.Day).ThenBy(Rank).ThenBy(e => e.Time ?? DateTime.MaxValue).ThenBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static List<CalendarEntry> On(DateTime day) => Between(day, day);

    /// <summary>Reminders still to come (and ones that went off but weren't dealt with), soonest first.</summary>
    public static List<(Note Note, DateTime When)> UpcomingReminders(int max = 8) =>
        NoteStore.ActiveNotes.Where(x => x.Note.Reminder != null && !x.Note.ReminderDone)
            .Select(x => (x.Note, When: x.Note.Reminder!.Value)).OrderBy(x => x.When).Take(max).ToList();

    // ===== Daily journal and meeting notes =====

    /// <summary>The section journal pages go in: a section named Journal (made in your first notebook if there isn't one).</summary>
    public static Section JournalSection(bool create = true)
    {
        var existing = NoteStore.ActiveNotebooks.Where(b => !b.ReadOnly).SelectMany(b => b.Sections)
            .FirstOrDefault(s => s.Name.Equals("Journal", StringComparison.CurrentCultureIgnoreCase));
        if (existing != null || !create) return existing!;
        var (book, _) = NoteStore.DefaultSection();
        return NoteStore.AddSection(book, "Journal", "#E86FA9");
    }

    /// <summary>The journal page for a day, if there is one.</summary>
    public static Note? JournalFor(DateTime day) =>
        NoteStore.ActiveNotes.Select(x => x.Note).FirstOrDefault(n => n.Day?.Date == day.Date && n.Tags.Contains("journal", StringComparer.OrdinalIgnoreCase));

    /// <summary>Opens (making it if needed) the journal page for a day.</summary>
    public static Note OpenJournal(DateTime day)
    {
        if (JournalFor(day) is { } existing) return existing;
        return TemplateStore.NewPage(JournalSection(), TemplateStore.Journal, day.Date);
    }

    /// <summary>New meeting notes for a day: in a section called Meetings or Meeting notes, or where you were last working.</summary>
    public static Note NewMeeting(DateTime day, Section? fallback = null)
    {
        var section = NoteStore.ActiveNotebooks.Where(b => !b.ReadOnly).SelectMany(b => b.Sections)
            .FirstOrDefault(s => s.Name.Equals("Meeting notes", StringComparison.CurrentCultureIgnoreCase) || s.Name.Equals("Meetings", StringComparison.CurrentCultureIgnoreCase))
            ?? fallback ?? NoteStore.DefaultSection().Section;
        return TemplateStore.NewPage(section, TemplateStore.Meeting, day.Date);
    }

    public static void SetDay(Note note, DateTime? day)
    {
        note.Day = day?.Date;
        note.Changed = DateTime.Now;
        NoteStore.Commit();
    }
}

/// <summary>Page reminders: checks every little while and pops up the ones that are due.</summary>
public static class Reminders
{
    private static DispatcherTimer? _timer;
    private static readonly HashSet<Guid> Showing = [];

    /// <summary>Raised for each reminder that comes due (the app shows a pop-up).</summary>
    public static event Action<Note>? Due;

    public static void Start()
    {
        _timer ??= new DispatcherTimer(TimeSpan.FromSeconds(20), DispatcherPriority.Background, (_, _) => Check(), Dispatcher.CurrentDispatcher);
        _timer.Start();
        Check();
    }

    /// <summary>Reminders that are due now and not dealt with yet.</summary>
    public static List<Note> DueNow() =>
        NoteStore.ActiveNotes.Select(x => x.Note).Where(n => n.Reminder is DateTime r && r <= DateTime.Now && !n.ReminderDone).ToList();

    public static void Check()
    {
        if (!App.Settings.Reminders) return;
        foreach (var note in DueNow())
            if (Showing.Add(note.Id)) Due?.Invoke(note);
    }

    /// <summary>The pop-up for a reminder closed.</summary>
    public static void Closed(Note note) => Showing.Remove(note.Id);

    public static void Set(Note note, DateTime? when)
    {
        note.Reminder = when;
        note.ReminderDone = false;
        note.Changed = DateTime.Now;
        Showing.Remove(note.Id);
        NoteStore.Commit();
    }

    public static void Done(Note note)
    {
        note.ReminderDone = true;
        note.Changed = DateTime.Now;
        Showing.Remove(note.Id);
        NoteStore.Commit();
    }

    public static void Snooze(Note note, TimeSpan by) => Set(note, DateTime.Now + by);

    /// <summary>Quick choices for "Remind me": label and time.</summary>
    public static List<(string Label, DateTime When)> QuickTimes(DateTime now)
    {
        var list = new List<(string, DateTime)>();
        var inHours = RoundUp(now.AddHours(3));
        if (inHours.Date == now.Date && inHours.Hour < 21) list.Add(("Later today", inHours));
        var evening = now.Date.AddHours(18);
        if (now < evening.AddHours(-1)) list.Add(("This evening", evening));
        list.Add(("Tomorrow morning", now.Date.AddDays(1).AddHours(9)));
        int toMonday = ((int)DayOfWeek.Monday - (int)now.DayOfWeek + 7) % 7;
        if (toMonday == 0) toMonday = 7;
        list.Add(("Next week", now.Date.AddDays(toMonday).AddHours(9)));
        return list;
    }

    private static DateTime RoundUp(DateTime t)
    {
        var r = new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0);
        return t.Minute == 0 ? r : r.AddHours(1);
    }
}
