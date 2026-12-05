namespace NoteHawk.Models;

/// <summary>A notebook: a colored binder of sections (OneNote style).</summary>
public sealed class Notebook
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Notebook";
    public string Color { get; set; } = "#7C5CFF";
    public DateTime Created { get; set; } = DateTime.Now;
    public List<Section> Sections { get; set; } = [];

    /// <summary>Stack this notebook belongs to ("" = none). Stacks group notebooks in the sidebar.</summary>
    public string Stack { get; set; } = "";
    /// <summary>Archived notebooks are hidden from the sidebar, Home, Tasks and search (unless asked for).</summary>
    public bool Archived { get; set; }
    public bool Favorite { get; set; }
    /// <summary>Section groups as paths ("2026", "2026/Q1"). Sections name their group in <see cref="Section.Group"/>.</summary>
    public List<string> Groups { get; set; } = [];

    // ----- Sharing (0.6) -----
    /// <summary>Set when this notebook is shared through NoteHawk Server: the shared space it lives in.</summary>
    public string? SpaceId { get; set; }
    /// <summary>owner, edit or view (what this user may do in a shared notebook).</summary>
    public string Role { get; set; } = "";
    /// <summary>Who shared it with this user ("" for notebooks this user owns).</summary>
    public string SharedBy { get; set; } = "";
    /// <summary>When the notebook (name, color, stack…) last changed, for sync.</summary>
    public DateTime Changed { get; set; } = DateTime.Now;

    [System.Text.Json.Serialization.JsonIgnore] public bool IsShared => SpaceId != null;
    [System.Text.Json.Serialization.JsonIgnore] public bool ReadOnly => SpaceId != null && Role == "view";

    public int NoteCount => Sections.Sum(s => s.Notes.Count);
    public DateTime LastEdited => Sections.SelectMany(s => s.Notes).Select(n => n.Edited).DefaultIfEmpty(Created).Max();
}

/// <summary>A tabbed section inside a notebook; holds pages.</summary>
public sealed class Section
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Section";
    public string Color { get; set; } = "#7C5CFF";
    public List<Note> Notes { get; set; } = [];
    /// <summary>The section group this section is in ("" = top level of the notebook).</summary>
    public string Group { get; set; } = "";
    public bool Favorite { get; set; }
    /// <summary>New pages in this section start from this template (null = blank page).</summary>
    public Guid? DefaultTemplate { get; set; }
    public DateTime Changed { get; set; } = DateTime.Now;
    /// <summary>Set when the section is password protected (0.7): its pages live encrypted in here, and
    /// <see cref="Notes"/> is empty until the password is typed.</summary>
    public SectionLock? Lock { get; set; }
}

/// <summary>
/// A password-protected section. A random section key encrypts the pages (AES-256-GCM); the password, stretched with
/// PBKDF2-SHA256, encrypts that key. Changing the password only re-wraps the key.
/// </summary>
public sealed class SectionLock
{
    public byte[] Salt { get; set; } = [];
    public int Iterations { get; set; } = 600_000;
    /// <summary>The section key, encrypted with the password's key.</summary>
    public byte[] WrappedKey { get; set; } = [];
    /// <summary>The section's pages (JSON), encrypted with the section key.</summary>
    public byte[] Blob { get; set; } = [];
    /// <summary>Pictures ("images/…") and attached files ("attachments/…") the pages use, so they're kept and synced
    /// while the section is locked. These files themselves aren't encrypted.</summary>
    public List<string> Files { get; set; } = [];
    /// <summary>Optional reminder shown on the locked section.</summary>
    public string Hint { get; set; } = "";
}

/// <summary>One page/note. The body is a WPF FlowDocument saved as XAML, plus its plain text for search,
/// snippets and tasks.</summary>
public sealed class Note
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Xaml { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
    public DateTime Edited { get; set; } = DateTime.Now;
    public List<string> Tags { get; set; } = [];
    public bool Pinned { get; set; }
    public bool Favorite { get; set; }
    /// <summary>Set for subpages: the page this one sits under (same section).</summary>
    public Guid? ParentId { get; set; }
    /// <summary>For pages with subpages: whether the subpages are hidden in the list.</summary>
    public bool Collapsed { get; set; }

    // ----- TaskHawk (0.4) -----
    /// <summary>Checklist items on this page that are linked to TaskHawk tasks (the item's paragraph carries the same id).</summary>
    public List<TaskLink> TaskLinks { get; set; } = [];
    /// <summary>The TaskHawk list this page's tasks go to ("" = TaskHawk's Tasks, null = not picked yet).</summary>
    public string? TaskListId { get; set; }
    public string? TaskListName { get; set; }
    /// <summary>Link every checklist item on this page, including new ones.</summary>
    public bool LinkAll { get; set; }

    // ----- Comments (0.8) -----
    /// <summary>Comments and replies on this page. Each syncs as its own record, so people commenting at the same time
    /// don't overwrite each other (and people who can only view a shared notebook can still comment).</summary>
    public List<Comment> Comments { get; set; } = [];

    // ----- Calendar (0.6) -----
    /// <summary>When to remind about this page (local time), or null.</summary>
    public DateTime? Reminder { get; set; }
    /// <summary>The reminder already went off (or was marked done).</summary>
    public bool ReminderDone { get; set; }
    /// <summary>The day this page is about (daily journal, meeting notes), shown on the calendar.</summary>
    public DateTime? Day { get; set; }
    /// <summary>Last change to anything about the page (content, tags, moves), for sync.</summary>
    public DateTime Changed { get; set; } = DateTime.Now;

    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? "Untitled" : Title.Trim();

    /// <summary>The first couple of lines of the body, for note cards.</summary>
    public string Snippet
    {
        get
        {
            var words = string.Join(" ", Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (words.Length == 0) return "No text yet";
            return words.Length > 160 ? words[..160].TrimEnd() + "…" : words;
        }
    }

    public int WordCount => (Title + " " + Text).Split([' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries).Count(w => w is not ("☐" or "☑"));
}

/// <summary>Something in the Trash: a page, a whole section or a whole notebook, plus where it came from.</summary>
public sealed class TrashItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>page, section or notebook.</summary>
    public string Kind { get; set; } = "page";
    public DateTime Deleted { get; set; } = DateTime.Now;
    public Guid BookId { get; set; }
    public string BookName { get; set; } = "";
    public string BookColor { get; set; } = "#7C5CFF";
    public Guid SectionId { get; set; }
    public string SectionName { get; set; } = "";
    public string SectionGroup { get; set; } = "";
    public Note? Note { get; set; }
    public Section? Section { get; set; }
    public Notebook? Notebook { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string Title => Kind switch
    {
        "notebook" => Notebook?.Name ?? BookName,
        "section" => Section?.Name ?? SectionName,
        _ => Note?.DisplayTitle ?? "Untitled",
    };

    /// <summary>"Personal › Recipes": where the item lived.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string From => Kind switch
    {
        "notebook" => "Notebook",
        "section" => BookName,
        _ => $"{BookName} › {SectionName}",
    };

    /// <summary>Every page in the item (one page, a section's pages or a notebook's pages).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<Note> Pages => Kind switch
    {
        "notebook" => Notebook?.Sections.SelectMany(s => s.Notes) ?? [],
        "section" => Section?.Notes ?? [],
        _ => Note != null ? [Note] : [],
    };
}

/// <summary>A page template: built in, or saved by the user from one of their pages.</summary>
public sealed class NoteTemplate
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Meetings, Planning, Personal, School, Mine…</summary>
    public string Category { get; set; } = "Mine";
    public string Glyph { get; set; } = "";
    public string Color { get; set; } = "#7C5CFF";
    /// <summary>The new page's title; may use {date}, {weekday}, {time}, {month} and {year}.</summary>
    public string Title { get; set; } = "";
    public string Xaml { get; set; } = "";
    public string Text { get; set; } = "";
    public List<string> Tags { get; set; } = [];
    public bool BuiltIn { get; set; }
    public DateTime Changed { get; set; } = DateTime.Now;
}

/// <summary>A search you saved (or a built-in smart view). Query uses the search box's syntax, e.g. "tag:work has:tasks".</summary>
public sealed class SavedSearch
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Query { get; set; } = "";
    public string Glyph { get; set; } = "";
}

/// <summary>A checklist item linked to a TaskHawk task: what both sides agreed on at the last sync, plus the task's dates.</summary>
public sealed class TaskLink
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>The item's text and checkmark at the last sync (to tell which side changed since).</summary>
    public string Text { get; set; } = "";
    public bool Done { get; set; }
    /// <summary>TaskHawk's last-changed time for the task at the last sync ("" = not sent yet).</summary>
    public string TaskUpdated { get; set; } = "";
    public string? Due { get; set; }
    public string? DueTime { get; set; }
    public string? Reminder { get; set; }
    public string? ListName { get; set; }
    /// <summary>Position among the page's checkboxes at the last check (for the Tasks page).</summary>
    public int Index { get; set; } = -1;
    /// <summary>The item was removed from the page and NoteHawk is asking what to do with the task.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Orphan { get; set; }

    public bool Sent => TaskUpdated.Length > 0;
}

/// <summary>A checklist line inside a note ("☐ Buy milk" / "☑ Buy milk").</summary>
public sealed record NoteTask(Notebook Book, Section Section, Note Note, int Index, string Text, bool Done);

public static class NoteFormat
{
    public const char Open = '☐';
    public const char Done = '☑';

    /// <summary>Tags nest with "/": "Projects/NoteHawk" shows as "Projects › NoteHawk".</summary>
    public static string TagLabel(string tag) => string.Join(" › ", tag.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>Cleans up a typed tag: trims spaces around "/" and drops empty parts.</summary>
    public static string CleanTag(string tag) => string.Join("/", tag.Replace('›', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>True for the tag itself and its nested tags ("Projects" matches "Projects/NoteHawk").</summary>
    public static bool TagMatches(string tag, string wanted) =>
        tag.Equals(wanted, StringComparison.OrdinalIgnoreCase) || tag.StartsWith(wanted + "/", StringComparison.OrdinalIgnoreCase);

    public static string Friendly(DateTime when)
    {
        var span = DateTime.Now - when;
        if (span.TotalMinutes < 1) return "Just now";
        if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes} min ago";
        if (when.Date == DateTime.Today) return when.ToString("h:mm tt");
        if (when.Date == DateTime.Today.AddDays(-1)) return "Yesterday";
        if (span.TotalDays < 7) return when.ToString("dddd");
        return when.Year == DateTime.Today.Year ? when.ToString("MMM d") : when.ToString("MMM d, yyyy");
    }

    /// <summary>The note's checklist lines, in order (Index counts every box, checked or not).</summary>
    public static IEnumerable<(int Index, string Text, bool Done)> Tasks(string text)
    {
        int index = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            // Lines can hold more than one box in theory; count each so indexes match the XAML.
            int boxes = line.Count(c => c is Open or Done);
            if (boxes == 0) continue;
            if (line[0] is Open or Done)
            {
                yield return (index, line[1..].Trim(), line[0] == Done);
                index += boxes;
            }
            else index += boxes;
        }
    }

    /// <summary>Flips the n-th checkbox character in a string (counting both kinds).</summary>
    public static string ToggleNth(string s, int n)
    {
        int seen = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] is not (Open or Done)) continue;
            if (seen++ == n)
                return string.Concat(s.AsSpan(0, i), (s[i] == Open ? Done : Open).ToString(), s.AsSpan(i + 1));
        }
        return s;
    }
}

/// <summary>A comment on a page, or a reply to one.</summary>
public sealed class Comment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>The comment this replies to (null for a new thread).</summary>
    public Guid? ReplyTo { get; set; }
    /// <summary>The NoteHawk Server username of whoever wrote it ("" = this PC, not signed in).</summary>
    public string Author { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>The words in the page it's about ("" = the whole page).</summary>
    public string Quote { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
    public DateTime Edited { get; set; } = DateTime.Now;
    public bool Resolved { get; set; }
}
