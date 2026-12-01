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

    /// <summary>Raised after notebooks, sections or notes are added, renamed, moved or deleted (not on every keystroke).</summary>
    public static event EventHandler? Changed;

    public static string FilePath => Path.Combine(AppSettings.Root, "notes.json");

    /// <summary>Loads notes from disk; the very first time, creates the starter notebooks.</summary>
    public static void Load()
    {
        Notebooks = TryRead(FilePath) ?? TryRead(FilePath + ".bak") ?? [];
        if (Notebooks.Count == 0 && !File.Exists(FilePath))
        {
            Notebooks = StarterContent.Create();
            SaveNow();
        }
    }

    private static List<Notebook>? TryRead(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var data = JsonSerializer.Deserialize<StoreFile>(File.ReadAllText(path));
            return data?.Notebooks;
        }
        catch
        {
            return null; // damaged file: fall back to the backup
        }
    }

    private sealed class StoreFile
    {
        public int Version { get; set; } = 1;
        public List<Notebook> Notebooks { get; set; } = [];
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
            string json = JsonSerializer.Serialize(new StoreFile { Notebooks = Notebooks }, Json);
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

    private static void Commit()
    {
        SaveNow();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    // ----- Lookups -----

    public static IEnumerable<(Notebook Book, Section Section, Note Note)> AllNotes =>
        from b in Notebooks from s in b.Sections from n in s.Notes select (b, s, n);

    public static (Notebook Book, Section Section)? Locate(Note note)
    {
        foreach (var b in Notebooks)
            foreach (var s in b.Sections)
                if (s.Notes.Contains(note)) return (b, s);
        return null;
    }

    public static Notebook? BookOf(Section section) => Notebooks.FirstOrDefault(b => b.Sections.Contains(section));

    public static string[] AllTags => AllNotes.SelectMany(x => x.Note.Tags).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t).ToArray();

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
        book.Sections.Remove(section);
        Commit();
    }

    // ----- Notes -----

    /// <summary>Where new notes go when no section is open: the first notebook's first section (created if needed).</summary>
    public static (Notebook Book, Section Section) DefaultSection()
    {
        if (Notebooks.Count == 0) AddNotebook("My notebook", StarterContent.Palette[0]);
        var book = Notebooks[0];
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
    public static void UpdateContent(Note note, string title, string xaml, string text)
    {
        note.Title = title;
        note.Xaml = xaml;
        note.Text = text;
        note.Edited = DateTime.Now;
        SaveSoon();
    }

    public static void SetPinned(Note note, bool pinned)
    {
        note.Pinned = pinned;
        Commit();
    }

    public static void DeleteNote(Note note)
    {
        if (Locate(note) is { } where) where.Section.Notes.Remove(note);
        Commit();
    }

    // ----- Tasks -----

    public static IEnumerable<NoteTask> Tasks =>
        from x in AllNotes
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

    /// <summary>Notes whose title, text, tags, notebook or section contain every word of the query.</summary>
    public static List<(Notebook Book, Section Section, Note Note)> Search(string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [];
        return AllNotes
            .Where(x => words.All(w => Haystack(x).Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .OrderByDescending(x => x.Note.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .ThenByDescending(x => x.Note.Edited)
            .ToList();
    }

    private static string Haystack((Notebook Book, Section Section, Note Note) x) =>
        $"{x.Note.Title}\n{x.Note.Text}\n{string.Join(' ', x.Note.Tags)}\n{x.Book.Name}\n{x.Section.Name}";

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
