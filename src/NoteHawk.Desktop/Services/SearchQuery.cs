using System.Text;
using NoteHawk.Models;

namespace NoteHawk.Services;

/// <summary>
/// A parsed search: plain words plus filters (tag:, notebook:, section:, has:, is:, edited:, created:, in:archive).
/// </summary>
public sealed class SearchQuery
{
    public string[] Words { get; private set; } = [];
    public List<string> Tags { get; } = [];
    public List<string> Notebooks { get; } = [];
    public List<string> Sections { get; } = [];
    public HashSet<string> Has { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Is { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int? EditedDays { get; private set; }
    public int? CreatedDays { get; private set; }
    public bool IncludeArchived { get; private set; }

    public bool IsEmpty => Words.Length == 0 && Tags.Count == 0 && Notebooks.Count == 0 && Sections.Count == 0 && Has.Count == 0 && Is.Count == 0 && EditedDays == null && CreatedDays == null && !IncludeArchived;

    /// <summary>Filter words understood by search, for the help text.</summary>
    public static readonly (string Token, string Meaning)[] Help =
    [
        ("tag:recipes", "has the tag (or a tag nested under it)"),
        ("notebook:Work", "in a notebook"),
        ("section:Ideas", "in a section"),
        ("has:tasks", "has unchecked tasks"),
        ("has:pictures", "has pictures"),
        ("has:links", "links to other pages"),
        ("is:pinned / is:favorite", "pinned or starred"),
        ("is:untagged", "has no tags"),
        ("is:subpage", "is a subpage"),
        ("edited:7d / created:30d", "changed or made in the last days"),
        ("in:archive", "also search archived notebooks"),
    ];

    public static SearchQuery Parse(string text)
    {
        var q = new SearchQuery();
        var words = new List<string>();
        foreach (var token in Tokens(text))
        {
            int colon = token.IndexOf(':');
            string key = colon > 0 ? token[..colon].ToLowerInvariant() : "";
            string value = colon > 0 ? token[(colon + 1)..].Trim('"') : token;
            switch (key)
            {
                case "tag" when value.Length > 0: q.Tags.Add(NoteFormat.CleanTag(value)); break;
                case "notebook" when value.Length > 0: q.Notebooks.Add(value); break;
                case "section" when value.Length > 0: q.Sections.Add(value); break;
                case "has" when value.Length > 0: q.Has.Add(value.TrimEnd('s') + "s"); break;
                case "is" when value.Length > 0:
                    if (value.Equals("archived", StringComparison.OrdinalIgnoreCase)) q.IncludeArchived = true;
                    q.Is.Add(value);
                    break;
                case "in" when value.Equals("archive", StringComparison.OrdinalIgnoreCase) || value.Equals("archived", StringComparison.OrdinalIgnoreCase):
                    q.IncludeArchived = true;
                    break;
                case "edited" when Days(value) is int d: q.EditedDays = d; break;
                case "created" when Days(value) is int d2: q.CreatedDays = d2; break;
                default:
                    if (value.Length > 0) words.Add(token.Trim('"'));
                    break;
            }
        }
        q.Words = words.ToArray();
        return q;
    }

    private static int? Days(string v)
    {
        v = v.ToLowerInvariant();
        int mult = v.EndsWith('w') ? 7 : v.EndsWith('m') ? 30 : v.EndsWith('y') ? 365 : 1;
        string n = v.TrimEnd('d', 'w', 'm', 'y');
        return int.TryParse(n, out int x) && x > 0 ? x * mult : v switch { "today" => 1, "week" => 7, "month" => 30, _ => null };
    }

    /// <summary>Splits on spaces but keeps quoted parts together: tag:"road trip".</summary>
    private static IEnumerable<string> Tokens(string text)
    {
        var sb = new StringBuilder();
        bool quoted = false;
        foreach (char c in text)
        {
            if (c == '"') { quoted = !quoted; sb.Append(c); continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
                continue;
            }
            sb.Append(c);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    public bool Matches((Notebook Book, Section Section, Note Note) x)
    {
        var n = x.Note;
        if (Words.Length > 0)
        {
            string hay = $"{n.Title}\n{n.Text}\n{string.Join(' ', n.Tags)}\n{x.Book.Name}\n{x.Section.Name}\n{(x.Section.Lock == null ? TextScan.TextFor(n) : "")}";
            if (!Words.All(w => hay.Contains(w, StringComparison.CurrentCultureIgnoreCase))) return false;
        }
        foreach (var t in Tags)
            if (!n.Tags.Any(nt => NoteFormat.TagMatches(nt, t))) return false;
        foreach (var b in Notebooks)
            if (!x.Book.Name.Contains(b, StringComparison.CurrentCultureIgnoreCase)) return false;
        foreach (var s in Sections)
            if (!x.Section.Name.Contains(s, StringComparison.CurrentCultureIgnoreCase)) return false;
        foreach (var h in Has)
        {
            bool ok = h.ToLowerInvariant() switch
            {
                "tasks" or "todos" => NoteFormat.Tasks(n.Text).Any(t => !t.Done),
                "pictures" or "images" or "photos" => n.Xaml.Contains("<Image", StringComparison.Ordinal),
                "links" => n.Xaml.Contains("NavigateUri", StringComparison.Ordinal),
                _ => true,
            };
            if (!ok) return false;
        }
        foreach (var i in Is)
        {
            bool ok = i.ToLowerInvariant() switch
            {
                "pinned" => n.Pinned,
                "favorite" or "starred" or "favorites" => n.Favorite,
                "untagged" => n.Tags.Count == 0,
                "subpage" => n.ParentId != null,
                "archived" => x.Book.Archived,
                _ => true,
            };
            if (!ok) return false;
        }
        if (EditedDays is int e && n.Edited < DateTime.Now.AddDays(-e)) return false;
        if (CreatedDays is int c && n.Created < DateTime.Now.AddDays(-c)) return false;
        return true;
    }
}
