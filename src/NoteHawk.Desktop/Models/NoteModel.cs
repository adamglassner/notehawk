namespace NoteHawk.Models;

/// <summary>A notebook: a colored binder of sections (OneNote style).</summary>
public sealed class Notebook
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Notebook";
    public string Color { get; set; } = "#7C5CFF";
    public DateTime Created { get; set; } = DateTime.Now;
    public List<Section> Sections { get; set; } = [];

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

/// <summary>A checklist line inside a note ("☐ Buy milk" / "☑ Buy milk").</summary>
public sealed record NoteTask(Notebook Book, Section Section, Note Note, int Index, string Text, bool Done);

public static class NoteFormat
{
    public const char Open = '☐';
    public const char Done = '☑';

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
