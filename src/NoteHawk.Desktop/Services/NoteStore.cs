using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using NoteHawk.Models;

namespace NoteHawk.Services;

/// <summary>
/// All notebooks, sections and notes, saved to notes.json in the NoteHawk data folder
/// (%AppData%\NoteHawk). Changes save automatically a moment after they happen, and the previous
/// file is kept as notes.json.bak.
/// </summary>
public static class NoteStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static DispatcherTimer? _saveTimer;

    public static List<Notebook> Notebooks { get; private set; } = [];

    /// <summary>Searches the user saved (shown in the sidebar under the built-in smart views).</summary>
    public static List<SavedSearch> SavedSearches { get; private set; } = [];

    /// <summary>Raised after notebooks, sections or notes are added, renamed, moved or deleted (not on every keystroke).</summary>
    public static event EventHandler? Changed;

    public static string FilePath => Path.Combine(AppSettings.Root, "notes.json");

    /// <summary>Loads notes from disk; the very first time, creates the starter notebooks.</summary>
    public static void Load()
    {
        var data = TryRead(FilePath) ?? TryRead(FilePath + ".bak");
        Notebooks = data?.Notebooks ?? [];
        SavedSearches = data?.SavedSearches ?? [];
        if (Notebooks.Count == 0 && !File.Exists(FilePath))
        {
            Notebooks = StarterContent.Create();
            SaveNow();
        }
        Repair();
    }

    /// <summary>Fixes anything that could confuse the app: subpages whose parent is gone, groups that were never listed.</summary>
    private static void Repair()
    {
        foreach (var b in Notebooks)
        {
            foreach (var s in b.Sections)
            {
                if (s.Group.Length > 0) AddGroupPath(b, s.Group);
                var ids = s.Notes.Select(n => n.Id).ToHashSet();
                foreach (var n in s.Notes)
                    if (n.ParentId is Guid pid && (!ids.Contains(pid) || pid == n.Id)) n.ParentId = null;
            }
        }
    }

    private static StoreFile? TryRead(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<StoreFile>(File.ReadAllText(path));
        }
        catch
        {
            return null; // damaged file: fall back to the backup
        }
    }

    private sealed class StoreFile
    {
        public int Version { get; set; } = 2;
        public List<Notebook> Notebooks { get; set; } = [];
        public List<SavedSearch> SavedSearches { get; set; } = [];
    }

    /// <summary>Saves shortly (after typing pauses). Call <see cref="SaveNow"/> before closing.</summary>
    public static void SaveSoon()
    {
        _saveTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(700), DispatcherPriority.Background, (_, _) => SaveNow(), Dispatcher.CurrentDispatcher);
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public static bool HasPendingSave => _saveTimer?.IsEnabled == true;

    public static void SaveNow()
    {
        _saveTimer?.Stop();
        try
        {
            Directory.CreateDirectory(AppSettings.Root);
            string json = JsonSerializer.Serialize(new StoreFile { Notebooks = Notebooks, SavedSearches = SavedSearches }, Json);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json);
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, FilePath + ".bak", ignoreMetadataErrors: true);
            else File.Move(tmp, FilePath);
        }
        catch (Exception ex)
        {
            Toaster.Show("Couldn't save your notes: " + ex.Message);
        }
    }

    /// <summary>Saves and tells every screen to refresh.</summary>
    public static void Commit()
    {
        SaveNow();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    // ----- Lookups -----

    public static IEnumerable<(Notebook Book, Section Section, Note Note)> AllNotes =>
        from b in Notebooks from s in b.Sections from n in s.Notes select (b, s, n);

    /// <summary>Notes outside archived notebooks (what Home, Tasks, tags and search show by default).</summary>
    public static IEnumerable<(Notebook Book, Section Section, Note Note)> ActiveNotes => AllNotes.Where(x => !x.Book.Archived);

    public static IEnumerable<Notebook> ActiveNotebooks => Notebooks.Where(b => !b.Archived);

    public static Note? FindNote(Guid id) => AllNotes.FirstOrDefault(x => x.Note.Id == id).Note;

    public static Note? FindByTitle(string title) =>
        ActiveNotes.Select(x => x.Note).FirstOrDefault(n => n.DisplayTitle.Equals(title.Trim(), StringComparison.CurrentCultureIgnoreCase));

    public static (Notebook Book, Section Section)? Locate(Note note)
    {
        foreach (var b in Notebooks)
            foreach (var s in b.Sections)
                if (s.Notes.Contains(note)) return (b, s);
        return null;
    }

    public static Notebook? BookOf(Section section) => Notebooks.FirstOrDefault(b => b.Sections.Contains(section));

    public static string[] AllTags => ActiveNotes.SelectMany(x => x.Note.Tags).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.CurrentCultureIgnoreCase).ToArray();

    public static string NextColor(IEnumerable<string> used)
    {
        var taken = used.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return StarterContent.Palette.FirstOrDefault(c => !taken.Contains(c)) ?? StarterContent.Palette[taken.Count % StarterContent.Palette.Length];
    }

    // ----- Notebooks -----

    public static Notebook AddNotebook(string name, string color)
    {
        var book = new Notebook { Name = name.Trim(), Color = color };
        book.Sections.Add(new Section { Name = "Quick notes", Color = color });
        Notebooks.Add(book);
        Commit();
        return book;
    }

    public static void UpdateNotebook(Notebook book, string name, string color)
    {
        book.Name = name.Trim();
        book.Color = color;
        Commit();
    }

    public static void DeleteNotebook(Notebook book)
    {
        Deleting?.Invoke(book.Sections.SelectMany(x => x.Notes).ToList());
        Notebooks.Remove(book);
        Commit();
    }

    // ----- Sections -----

    public static Section AddSection(Notebook book, string name, string color)
    {
        var section = new Section { Name = name.Trim(), Color = color };
        book.Sections.Add(section);
        Commit();
        return section;
    }

    public static void UpdateSection(Section section, string name, string color)
    {
        section.Name = name.Trim();
        section.Color = color;
        Commit();
    }

    public static void DeleteSection(Notebook book, Section section)
    {
        Deleting?.Invoke(section.Notes.ToList());
        book.Sections.Remove(section);
        Commit();
    }

    // ----- Notes -----

    /// <summary>Where new notes go when no section is open: the first notebook's first section (created if needed).</summary>
    public static (Notebook Book, Section Section) DefaultSection()
    {
        var book = ActiveNotebooks.FirstOrDefault() ?? AddNotebook("My notebook", StarterContent.Palette[0]);
        if (book.Sections.Count == 0) AddSection(book, "Quick notes", book.Color);
        return (book, book.Sections[0]);
    }

    public static Note AddNote(Section section, string title = "", string text = "")
    {
        var note = new Note { Title = title };
        if (text.Length > 0)
        {
            var doc = new StarterContent.Doc();
            foreach (var line in text.Replace("\r", "").Split('\n')) doc.P(line);
            note.Xaml = doc.Xaml;
            note.Text = doc.Text;
        }
        section.Notes.Add(note);
        Commit();
        return note;
    }

    /// <summary>Called by the editor as you type: updates the note and saves shortly after.</summary>
    public static void UpdateContent(Note note, string title, string xaml, string text, bool touch = true)
    {
        note.Title = title;
        note.Xaml = xaml;
        note.Text = text;
        if (touch) note.Edited = DateTime.Now;
        SaveSoon();
    }

    /// <summary>Raised before pages are deleted (one page, or every page in a section or notebook).</summary>
    public static event Action<IReadOnlyList<Note>>? Deleting;

    public static void SetPinned(Note note, bool pinned)
    {
        note.Pinned = pinned;
        Commit();
    }

    public static void DeleteNote(Note note)
    {
        Deleting?.Invoke([note]);
        if (Locate(note) is { } where)
        {
            // Subpages move up a level rather than disappearing with their parent.
            foreach (var child in where.Section.Notes.Where(n => n.ParentId == note.Id)) child.ParentId = note.ParentId;
            where.Section.Notes.Remove(note);
        }
        Commit();
    }

    // ----- Tasks -----

    public static IEnumerable<NoteTask> Tasks =>
        from x in ActiveNotes
        from t in NoteFormat.Tasks(x.Note.Text)
        select new NoteTask(x.Book, x.Section, x.Note, t.Index, t.Text, t.Done);

    /// <summary>Ticks or unticks a checklist line without opening the note.</summary>
    public static void ToggleTask(Note note, int index)
    {
        note.Xaml = NoteFormat.ToggleNth(note.Xaml, index);
        note.Text = NoteFormat.ToggleNth(note.Text, index);
        note.Edited = DateTime.Now;
        Commit();
    }

    // ----- Search and sorting -----

    /// <summary>
    /// Search. Plain words must all appear (title, text, tags, notebook or section). Filters narrow it down:
    /// tag:name (includes nested tags), notebook:name, section:name, has:tasks, has:pictures, has:links,
    /// is:pinned, is:favorite, is:untagged, is:subpage, edited:7d, created:30d, in:archive (search archived notebooks too).
    /// Put spaces in values with quotes: tag:"road trip".
    /// </summary>
    public static List<(Notebook Book, Section Section, Note Note)> Search(string query)
    {
        var q = SearchQuery.Parse(query);
        if (q.IsEmpty) return [];
        var source = q.IncludeArchived ? AllNotes : ActiveNotes;
        return source
            .Where(q.Matches)
            .OrderByDescending(x => q.Words.Length > 0 && x.Note.Title.Contains(string.Join(' ', q.Words), StringComparison.CurrentCultureIgnoreCase))
            .ThenByDescending(x => x.Note.Edited)
            .ToList();
    }

    /// <summary>Built-in smart views (always shown above saved searches).</summary>
    public static readonly SavedSearch[] SmartViews =
    [
        new() { Name = "Edited this week", Query = "edited:7d", Glyph = Ic.History },
        new() { Name = "Open tasks", Query = "has:tasks", Glyph = Ic.Task },
        new() { Name = "Pinned", Query = "is:pinned", Glyph = Ic.Pin },
        new() { Name = "Untagged", Query = "is:untagged", Glyph = Ic.Tag },
    ];

    public static SavedSearch SaveSearch(string name, string query)
    {
        var s = new SavedSearch { Name = name.Trim(), Query = query.Trim(), Glyph = Ic.Search };
        SavedSearches.Add(s);
        Commit();
        return s;
    }

    public static void RenameSearch(SavedSearch s, string name)
    {
        s.Name = name.Trim();
        Commit();
    }

    public static void DeleteSearch(SavedSearch s)
    {
        SavedSearches.Remove(s);
        Commit();
    }

    public static readonly (string Key, string Label)[] SortOptions =
    [
        ("edited", "Recently edited"),
        ("created", "Newest first"),
        ("oldest", "Oldest first"),
        ("title", "Title (A to Z)"),
    ];

    /// <summary>Pinned notes first, then by the chosen order.</summary>
    public static IEnumerable<Note> Sorted(IEnumerable<Note> notes, string sort)
    {
        var pinned = notes.OrderByDescending(n => n.Pinned);
        return sort switch
        {
            "created" => pinned.ThenByDescending(n => n.Created),
            "oldest" => pinned.ThenBy(n => n.Created),
            "title" => pinned.ThenBy(n => n.DisplayTitle, StringComparer.CurrentCultureIgnoreCase),
            _ => pinned.ThenByDescending(n => n.Edited),
        };
    }

    // ----- Stacks, archive, favorites -----

    public static string[] Stacks => Notebooks.Select(b => b.Stack).Where(st => st.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(st => st, StringComparer.CurrentCultureIgnoreCase).ToArray();

    public static void SetStack(Notebook book, string stack)
    {
        book.Stack = stack.Trim();
        Commit();
    }

    public static void RenameStack(string oldName, string newName)
    {
        foreach (var b in Notebooks.Where(b => b.Stack.Equals(oldName, StringComparison.CurrentCultureIgnoreCase))) b.Stack = newName.Trim();
        Commit();
    }

    public static void SetArchived(Notebook book, bool archived)
    {
        book.Archived = archived;
        Commit();
    }

    /// <summary>Stars or unstars a notebook, section or note.</summary>
    public static void SetFavorite(object item, bool on)
    {
        switch (item)
        {
            case Notebook b: b.Favorite = on; break;
            case Section s: s.Favorite = on; break;
            case Note n: n.Favorite = on; break;
        }
        Commit();
    }

    public static bool IsFavorite(object item) => item switch { Notebook b => b.Favorite, Section s => s.Favorite, Note n => n.Favorite, _ => false };

    /// <summary>Starred notebooks, sections and pages (not in archived notebooks), in that order.</summary>
    public static IEnumerable<object> Favorites =>
        ActiveNotebooks.Where(b => b.Favorite).Cast<object>()
            .Concat(ActiveNotebooks.SelectMany(b => b.Sections).Where(s => s.Favorite))
            .Concat(ActiveNotes.Where(x => x.Note.Favorite).Select(x => x.Note));

    // ----- Section groups -----

    private static void AddGroupPath(Notebook book, string path)
    {
        // Also make sure every parent group exists: "2026/Q1" needs "2026".
        var parts = path.Split('/');
        for (int i = 1; i <= parts.Length; i++)
        {
            string p = string.Join("/", parts.Take(i));
            if (!book.Groups.Contains(p, StringComparer.CurrentCultureIgnoreCase)) book.Groups.Add(p);
        }
    }

    public static string GroupParent(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : "";

    public static string GroupName(string path) => path.Contains('/') ? path[(path.LastIndexOf('/') + 1)..] : path;

    /// <summary>The groups directly inside <paramref name="path"/> ("" = top level), in order.</summary>
    public static List<string> ChildGroups(Notebook book, string path) =>
        book.Groups.Where(g => GroupParent(g).Equals(path, StringComparison.CurrentCultureIgnoreCase)).ToList();

    public static List<Section> SectionsIn(Notebook book, string path) =>
        book.Sections.Where(s => s.Group.Equals(path, StringComparison.CurrentCultureIgnoreCase)).ToList();

    public static bool InGroup(string path, string group) =>
        path.Equals(group, StringComparison.CurrentCultureIgnoreCase) || path.StartsWith(group + "/", StringComparison.CurrentCultureIgnoreCase);

    public static string AddGroup(Notebook book, string parent, string name)
    {
        string path = (parent.Length > 0 ? parent + "/" : "") + name.Trim().Replace("/", "-");
        AddGroupPath(book, path);
        Commit();
        return path;
    }

    public static string RenameGroup(Notebook book, string path, string newName)
    {
        string parent = GroupParent(path);
        string renamed = (parent.Length > 0 ? parent + "/" : "") + newName.Trim().Replace("/", "-");
        for (int i = 0; i < book.Groups.Count; i++)
            if (InGroup(book.Groups[i], path)) book.Groups[i] = renamed + book.Groups[i][path.Length..];
        foreach (var s in book.Sections.Where(s => InGroup(s.Group, path))) s.Group = renamed + s.Group[path.Length..];
        book.Groups = book.Groups.Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        Commit();
        return renamed;
    }

    /// <summary>Removes a group but keeps what was in it: its sections and groups move up one level.</summary>
    public static void Ungroup(Notebook book, string path)
    {
        string parent = GroupParent(path);
        string Lift(string p) => (parent.Length > 0 ? parent + "/" : "") + p[(path.Length + 1)..];
        book.Groups.RemoveAll(g => g.Equals(path, StringComparison.CurrentCultureIgnoreCase));
        for (int i = 0; i < book.Groups.Count; i++)
            if (InGroup(book.Groups[i], path)) book.Groups[i] = Lift(book.Groups[i]);
        foreach (var s in book.Sections.Where(s => InGroup(s.Group, path)))
            s.Group = s.Group.Equals(path, StringComparison.CurrentCultureIgnoreCase) ? parent : Lift(s.Group);
        Commit();
    }

    /// <summary>Deletes a group with everything inside it.</summary>
    public static void DeleteGroup(Notebook book, string path)
    {
        book.Groups.RemoveAll(g => InGroup(g, path));
        book.Sections.RemoveAll(s => InGroup(s.Group, path));
        Commit();
    }

    public static void MoveSection(Notebook book, Section section, string group)
    {
        if (group.Length > 0) AddGroupPath(book, group);
        section.Group = group;
        Commit();
    }

    // ----- Subpages -----

    public const int MaxSubpageDepth = 2;

    public static int Depth(Section section, Note note)
    {
        int depth = 0;
        var current = note;
        while (current.ParentId is Guid pid && section.Notes.FirstOrDefault(n => n.Id == pid) is Note parent && depth < 10)
        {
            depth++;
            current = parent;
        }
        return depth;
    }

    public static IEnumerable<Note> Children(Section section, Note note) => section.Notes.Where(n => n.ParentId == note.Id);

    private static int SubtreeHeight(Section section, Note note) =>
        Children(section, note).Select(c => 1 + SubtreeHeight(section, c)).DefaultIfEmpty(0).Max();

    /// <summary>Makes <paramref name="note"/> a subpage of <paramref name="parent"/> (or a top-level page if null).
    /// Returns false if that would nest deeper than two levels.</summary>
    public static bool SetParent(Note note, Note? parent)
    {
        if (Locate(note) is not { } where) return false;
        if (parent != null)
        {
            if (parent == note || !where.Section.Notes.Contains(parent)) return false;
            // No loops, and at most two levels of subpages.
            for (var p = parent; p != null; p = p.ParentId is Guid id ? where.Section.Notes.FirstOrDefault(n => n.Id == id) : null)
                if (p == note) return false;
            if (Depth(where.Section, parent) + 1 + SubtreeHeight(where.Section, note) > MaxSubpageDepth) return false;
        }
        note.ParentId = parent?.Id;
        Commit();
        return true;
    }

    public static void SetCollapsed(Note note, bool collapsed)
    {
        note.Collapsed = collapsed;
        Commit();
    }

    /// <summary>The section's pages as a tree in list order: (page, depth, has subpages). Subpages of collapsed pages are left out.</summary>
    public static List<(Note Note, int Depth, bool HasChildren)> Tree(Section section, string sort)
    {
        var result = new List<(Note, int, bool)>();
        var ids = section.Notes.Select(n => n.Id).ToHashSet();
        void Add(IEnumerable<Note> level, int depth)
        {
            foreach (var n in Sorted(level, sort))
            {
                var kids = section.Notes.Where(c => c.ParentId == n.Id).ToList();
                result.Add((n, depth, kids.Count > 0));
                if (kids.Count > 0 && !n.Collapsed) Add(kids, depth + 1);
            }
        }
        Add(section.Notes.Where(n => n.ParentId is not Guid pid || !ids.Contains(pid)), 0);
        return result;
    }

    // ----- Tags -----

    public static void AddTag(Note note, string tag)
    {
        tag = NoteFormat.CleanTag(tag);
        if (tag.Length == 0 || note.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)) return;
        // Reuse the existing spelling if the tag already exists.
        tag = AllTags.FirstOrDefault(t => t.Equals(tag, StringComparison.OrdinalIgnoreCase)) ?? tag;
        note.Tags.Add(tag);
        Commit();
    }

    public static void RemoveTag(Note note, string tag)
    {
        note.Tags.RemoveAll(t => t.Equals(tag, StringComparison.OrdinalIgnoreCase));
        Commit();
    }

    /// <summary>Renames a tag (and its nested tags) everywhere. Renaming to an existing tag merges them.</summary>
    public static int RenameTag(string oldTag, string newTag)
    {
        newTag = NoteFormat.CleanTag(newTag);
        if (newTag.Length == 0) return 0;
        int changed = 0;
        foreach (var (_, _, n) in AllNotes)
        {
            bool touched = false;
            for (int i = 0; i < n.Tags.Count; i++)
                if (NoteFormat.TagMatches(n.Tags[i], oldTag)) { n.Tags[i] = newTag + n.Tags[i][oldTag.Length..]; touched = true; }
            if (touched) { n.Tags = n.Tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList(); changed++; }
        }
        Commit();
        return changed;
    }

    /// <summary>Removes a tag (and its nested tags) from every note. The notes themselves stay.</summary>
    public static int DeleteTag(string tag)
    {
        int changed = 0;
        foreach (var (_, _, n) in AllNotes)
            if (n.Tags.RemoveAll(t => NoteFormat.TagMatches(t, tag)) > 0) changed++;
        Commit();
        return changed;
    }

    /// <summary>Every tag including parent levels that only exist through nesting ("Projects" for "Projects/NoteHawk"), with note counts.</summary>
    public static List<(string Tag, int Depth, int Count)> TagTree()
    {
        var all = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var t in AllTags)
        {
            var parts = t.Split('/');
            for (int i = 1; i <= parts.Length; i++) all.Add(string.Join("/", parts.Take(i)));
        }
        return all.Select(t => (t, t.Count(c => c == '/'), ActiveNotes.Count(x => x.Note.Tags.Any(nt => NoteFormat.TagMatches(nt, t))))).ToList();
    }

    // ----- Links between pages -----

    public const string LinkScheme = "notehawk://note/";

    public static string LinkTo(Note note) => LinkScheme + note.Id.ToString("D");

    public static Guid? LinkTarget(string? uri) =>
        uri != null && uri.StartsWith(LinkScheme, StringComparison.OrdinalIgnoreCase) && Guid.TryParse(uri[LinkScheme.Length..].TrimEnd('/'), out var id) ? id : null;

    /// <summary>Pages that link to <paramref name="note"/>.</summary>
    public static List<(Notebook Book, Section Section, Note Note)> Backlinks(Note note)
    {
        string id = note.Id.ToString("D");
        return ActiveNotes.Where(x => x.Note != note && x.Note.Xaml.Contains(LinkScheme + id, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    // ----- Scratch pad -----

    private static string ScratchPath => Path.Combine(AppSettings.Root, "scratch.txt");

    public static string LoadScratch()
    {
        try { return File.Exists(ScratchPath) ? File.ReadAllText(ScratchPath) : ""; }
        catch { return ""; }
    }

    public static void SaveScratch(string text)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Root);
            File.WriteAllText(ScratchPath, text);
        }
        catch (Exception ex)
        {
            Toaster.Show("Couldn't save the scratch pad: " + ex.Message);
        }
    }
}
