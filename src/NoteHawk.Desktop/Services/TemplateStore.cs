using System.Globalization;
using System.Security;
using NoteHawk.Models;
using Doc = NoteHawk.Models.StarterContent.Doc;

namespace NoteHawk.Services;

/// <summary>Page templates: the built-in ones plus the ones you save from your own pages.</summary>
public static class TemplateStore
{
    public static readonly string[] Categories = ["Meetings", "Planning", "Personal", "School", "Mine"];

    public static readonly Guid MeetingId = new("6e6f7465-0001-4000-8000-000000000001");
    public static readonly Guid JournalId = new("6e6f7465-0001-4000-8000-000000000002");
    public static readonly Guid WeeklyId = new("6e6f7465-0001-4000-8000-000000000003");

    public static IReadOnlyList<NoteTemplate> BuiltIns { get; } = Build();

    public static IEnumerable<NoteTemplate> All => BuiltIns.Concat(NoteStore.MyTemplates);

    public static NoteTemplate? Find(Guid id) => All.FirstOrDefault(t => t.Id == id);

    public static NoteTemplate Meeting => Find(MeetingId)!;
    public static NoteTemplate Journal => Find(JournalId)!;

    /// <summary>Placeholders you can type in a template; they're filled in when a page is made from it.</summary>
    public static readonly (string Token, string Meaning)[] Placeholders =
    [
        ("{date}", "the date, like December 2, 2026"),
        ("{shortdate}", "12/2/2026"),
        ("{weekday}", "Wednesday"),
        ("{time}", "2:08 PM"),
        ("{month}", "December"),
        ("{year}", "2026"),
        ("{weekstart}", "the Sunday the week starts on, like Nov 29"),
    ];

    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    /// <summary>Fills in {date}, {weekday} and the other placeholders for a day (and the current time).</summary>
    public static string Fill(string s, DateTime day, bool escape = false)
    {
        if (!s.Contains('{')) return s;
        var now = DateTime.Now;
        var weekStart = day.Date.AddDays(-(int)day.DayOfWeek);
        var values = new Dictionary<string, string>
        {
            ["{date}"] = day.ToString("MMMM d, yyyy", Us),
            ["{shortdate}"] = day.ToString("M/d/yyyy", Us),
            ["{weekday}"] = day.ToString("dddd", Us),
            ["{time}"] = now.ToString("h:mm tt", Us),
            ["{month}"] = day.ToString("MMMM", Us),
            ["{year}"] = day.ToString("yyyy", Us),
            ["{weekstart}"] = weekStart.ToString("MMM d", Us),
        };
        foreach (var (k, v) in values)
            s = s.Replace(k, escape ? SecurityElement.Escape(v) : v, StringComparison.OrdinalIgnoreCase);
        return s;
    }

    /// <summary>Makes a page from a template in a section. <paramref name="day"/> fills the dates (today if not given)
    /// and puts the page on that day of the calendar.</summary>
    public static Note NewPage(Section section, NoteTemplate template, DateTime? day = null)
    {
        var when = day ?? DateTime.Today;
        section = NoteStore.Writable(section);
        var note = new Note
        {
            Title = Fill(template.Title, when),
            Xaml = Fill(template.Xaml, when, escape: true),
            Text = Fill(template.Text, when),
            Tags = template.Tags.ToList(),
            Day = day?.Date,
        };
        section.Notes.Add(note);
        NoteStore.Commit();
        return note;
    }

    /// <summary>Saves a page as a new template (or replaces <paramref name="replace"/>). Today's date in the title becomes {date}.</summary>
    public static NoteTemplate SaveFromPage(Note note, string name, string category, string description, NoteTemplate? replace = null)
    {
        var t = replace ?? new NoteTemplate();
        t.Name = name.Trim();
        t.Category = category;
        t.Description = description.Trim();
        t.Title = Generalize(note.Title);
        t.Xaml = note.Xaml;
        t.Text = note.Text;
        t.Tags = note.Tags.ToList();
        t.Glyph = Ic.Template;
        t.Color = NoteStore.Locate(note) is { } where ? where.Book.Color : "#7C5CFF";
        t.Changed = DateTime.Now;
        if (replace == null) NoteStore.MyTemplates.Add(t);
        NoteStore.Commit();
        return t;
    }

    /// <summary>"Standup – December 2, 2026" → "Standup – {date}".</summary>
    public static string Generalize(string title)
    {
        var today = DateTime.Today;
        foreach (var (format, token) in new[] { ("MMMM d, yyyy", "{date}"), ("M/d/yyyy", "{shortdate}"), ("dddd", "{weekday}") })
        {
            string v = today.ToString(format, Us);
            title = title.Replace(v, token, StringComparison.OrdinalIgnoreCase);
        }
        return title;
    }

    public static void Update(NoteTemplate t, string name, string category, string description)
    {
        if (t.BuiltIn) return;
        t.Name = name.Trim();
        t.Category = category;
        t.Description = description.Trim();
        t.Changed = DateTime.Now;
        NoteStore.Commit();
    }

    /// <summary>A copy in My templates (built-in templates can't be changed, but copies can).</summary>
    public static NoteTemplate Duplicate(NoteTemplate t)
    {
        var copy = new NoteTemplate
        {
            Name = t.BuiltIn ? t.Name : t.Name + " copy", Category = "Mine", Description = t.Description, Glyph = t.Glyph, Color = t.Color,
            Title = t.Title, Xaml = t.Xaml, Text = t.Text, Tags = t.Tags.ToList(),
        };
        NoteStore.MyTemplates.Add(copy);
        NoteStore.Commit();
        return copy;
    }

    public static void Delete(NoteTemplate t)
    {
        if (t.BuiltIn) return;
        NoteStore.MyTemplates.Remove(t);
        foreach (var s in NoteStore.Notebooks.SelectMany(b => b.Sections).Where(s => s.DefaultTemplate == t.Id)) s.DefaultTemplate = null;
        NoteStore.Commit();
    }

    /// <summary>Sections that use the template for new pages.</summary>
    public static List<(Notebook Book, Section Section)> UsedBy(NoteTemplate t) =>
        (from b in NoteStore.Notebooks from s in b.Sections where s.DefaultTemplate == t.Id select (b, s)).ToList();

    // ===== Built-in templates =====

    private static NoteTemplate T(Guid id, string name, string category, string glyph, string color, string description, string title, Doc doc, params string[] tags) => new()
    {
        Id = id, Name = name, Category = category, Glyph = glyph, Color = color, Description = description,
        Title = title, Xaml = doc.Xaml, Text = doc.Text, Tags = tags.ToList(), BuiltIn = true,
    };

    private static Guid Id(int n) => new($"6e6f7465-0001-4000-8000-{n:D12}");

    private static List<NoteTemplate> Build() =>
    [
        T(MeetingId, "Meeting notes", "Meetings", Ic.Meeting, "#7C5CFF", "Agenda, notes, decisions and action items.", "Meeting – {date}", new Doc()
            .Field("Date", "{weekday}, {date}")
            .Field("Attendees")
            .H("Agenda").Bullet("").H("Notes").P("")
            .H("Decisions").Bullet("")
            .H("Action items").Todo(""), "meetings"),
        T(Id(4), "One-on-one", "Meetings", Ic.People, "#3FA7D6", "Check-in, wins, blockers and follow-ups.", "1:1 – {date}", new Doc()
            .Field("With").Field("Date", "{date}")
            .H("How are things going?").P("")
            .H("Wins since last time").Bullet("")
            .H("Blockers").Bullet("")
            .H("Follow-ups").Todo(""), "meetings"),
        T(Id(5), "Standup", "Meetings", Ic.Clock, "#2BB673", "Yesterday, today and anything in the way.", "Standup – {shortdate}", new Doc()
            .H("Yesterday").Bullet("").H("Today").Todo("").H("Blockers").Bullet(""), "meetings"),
        T(WeeklyId, "Weekly review", "Planning", Ic.CalendarWeek, "#F5A524", "Look back on the week and plan the next one.", "Week of {weekstart}", new Doc()
            .H("Wins this week").Bullet("")
            .H("What didn't get done").Bullet("")
            .H("Top priorities for next week").Todo("").Todo("").Todo("")
            .H("Ideas and notes").P(""), "weekly review"),
        T(Id(6), "Project plan", "Planning", Ic.Board, "#E5484D", "Goal, milestones, risks and links for a project.", "Project: ", new Doc()
            .Field("Goal").Field("Why it matters").Field("Due")
            .H("Milestones").Todo("").Todo("")
            .H("Risks").Bullet("")
            .H("People").Bullet("")
            .H("Links and files").P(""), "projects"),
        T(Id(7), "To-do list", "Planning", Ic.Task, "#2BB673", "Must do, should do, could do.", "To do – {date}", new Doc()
            .H("Must do").Todo("").H("Should do").Todo("").H("Could do").Todo("")),
        T(Id(8), "Brainstorm", "Planning", Ic.Idea, "#F5A524", "Get ideas down fast, then pick the best ones.", "Ideas: ", new Doc()
            .Field("The question")
            .H("Ideas").Bullet("").Bullet("").Bullet("")
            .H("Best ones").Number("")
            .H("Next step").Todo(""), "ideas"),
        T(JournalId, "Daily journal", "Personal", Ic.Journal, "#E86FA9", "A page for today: how you feel, what went well, what's next.", "{weekday}, {date}", new Doc()
            .H("How I'm feeling").P("")
            .H("Three good things").Number("").Number("").Number("")
            .H("Today's focus").Todo("")
            .H("Notes").P(""), "journal"),
        T(Id(9), "Recipe", "Personal", Ic.Sparkle, "#E5484D", "Ingredients, steps and how it turned out.", "", new Doc()
            .Field("Serves").Field("Time")
            .H("Ingredients").Bullet("").Bullet("")
            .H("Steps").Number("").Number("")
            .H("Notes").P(""), "recipes"),
        T(Id(10), "Trip planner", "Personal", Ic.Globe, "#3FA7D6", "Dates, bookings, plans for each day and a packing list.", "Trip to ", new Doc()
            .Field("Dates").Field("Where we're staying")
            .H("Bookings").Bullet("")
            .H("Day by day").Field("Day 1").Field("Day 2")
            .H("Packing list").Todo("").Todo(""), "travel"),
        T(Id(11), "Lecture notes", "School", Ic.BookOpen, "#7C5CFF", "Cornell-style: notes, questions and a summary.", "{shortdate} – ", new Doc()
            .Field("Class").Field("Topic").Field("Date", "{date}")
            .H("Notes").P("")
            .H("Questions").Bullet("")
            .H("Summary").Hint("After class, sum it up in two or three sentences.").P(""), "school"),
        T(Id(12), "Book notes", "School", Ic.Notebook, "#2BB673", "What it's about, favorite quotes and takeaways.", "", new Doc()
            .Field("Author").Field("Started", "{date}").Field("Rating")
            .H("What it's about").P("")
            .H("Favorite quotes").Bullet("")
            .H("Takeaways").Bullet(""), "reading"),
    ];
}
