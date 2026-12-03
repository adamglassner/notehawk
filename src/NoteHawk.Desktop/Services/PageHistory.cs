using System.IO;
using System.Text.Json;
using NoteHawk.Models;

namespace NoteHawk.Services;

/// <summary>One saved version of a page.</summary>
public sealed class PageVersion
{
    public DateTime At { get; set; } = DateTime.Now;
    public string Title { get; set; } = "";
    public string Xaml { get; set; } = "";
    public string Text { get; set; } = "";

    public int WordCount => (Title + " " + Text).Split([' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
}

/// <summary>
/// Earlier versions of each page, kept in the data folder's history\ folder (one file per page). While you type,
/// the page as it was before is saved once every <see cref="Gap"/>, so you can go back to how a page looked
/// earlier in the day or last week. Up to <see cref="MaxVersions"/> versions are kept per page.
/// </summary>
public static class PageHistory
{
    public static TimeSpan Gap { get; set; } = TimeSpan.FromMinutes(10);
    public const int MaxVersions = 60;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private static readonly Dictionary<Guid, DateTime> LastSaved = [];

    public static string Folder => Path.Combine(AppSettings.Root, "history");
    private static string FileOf(Guid id) => Path.Combine(Folder, id.ToString("N") + ".json");

    /// <summary>All saved versions of a page, newest first.</summary>
    public static List<PageVersion> Versions(Guid noteId)
    {
        try
        {
            string f = FileOf(noteId);
            if (!File.Exists(f)) return [];
            return (JsonSerializer.Deserialize<List<PageVersion>>(File.ReadAllText(f)) ?? []).OrderByDescending(v => v.At).ToList();
        }
        catch { return []; }
    }

    /// <summary>Called just before a page's text changes: keeps the old text if the last version is old enough.</summary>
    public static void BeforeChange(Note note)
    {
        if (!LastSaved.TryGetValue(note.Id, out var last))
        {
            var newest = Versions(note.Id).FirstOrDefault();
            last = newest?.At ?? DateTime.MinValue;
            LastSaved[note.Id] = last;
        }
        if (DateTime.Now - last >= Gap) Snapshot(note);
    }

    /// <summary>Saves the page as it is now. Skipped when nothing changed since the newest version (unless empty pages
    /// are fine: <paramref name="force"/> keeps even a page with no text).</summary>
    public static void Snapshot(Note note, bool force = false)
    {
        if (InProtectedSection(note)) return; // history is plain text; protected pages keep none
        if (!force && note.Text.Trim().Length == 0 && note.Title.Trim().Length == 0) return;
        try
        {
            var list = Versions(note.Id);
            if (list.FirstOrDefault() is { } newest && newest.Xaml == note.Xaml && newest.Title == note.Title)
            {
                LastSaved[note.Id] = DateTime.Now;
                return;
            }
            list.Insert(0, new PageVersion { At = note.Edited > DateTime.MinValue ? Min(note.Edited, DateTime.Now) : DateTime.Now, Title = note.Title, Xaml = note.Xaml, Text = note.Text });
            // Newest first; when there are too many, thin out the oldest.
            if (list.Count > MaxVersions) list.RemoveRange(MaxVersions, list.Count - MaxVersions);
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FileOf(note.Id), JsonSerializer.Serialize(list, Json));
            LastSaved[note.Id] = DateTime.Now;
        }
        catch
        {
            // History is a safety net; never get in the way of typing.
        }
    }

    private static bool InProtectedSection(Note note) => NoteStore.Locate(note)?.Section.Lock != null;

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    /// <summary>Puts an old version back (the current text is saved as a version first, so this can be undone).</summary>
    public static void Restore(Note note, PageVersion version)
    {
        Snapshot(note, force: true);
        note.Title = version.Title;
        note.Xaml = version.Xaml;
        note.Text = version.Text;
        note.Edited = DateTime.Now;
        note.Changed = DateTime.Now;
        LastSaved[note.Id] = DateTime.Now;
        NoteStore.Commit();
    }

    public static void Forget(Guid noteId)
    {
        LastSaved.Remove(noteId);
        try { File.Delete(FileOf(noteId)); } catch { }
    }

    /// <summary>Picture names used by any saved version (so cleaning up pictures keeps them).</summary>
    public static IEnumerable<string> AllImageNames() => AllXaml().SelectMany(ImageStore.NamesIn);

    /// <summary>The text of every history file (for finding the pictures and attachments versions use).</summary>
    public static IEnumerable<string> AllXaml()
    {
        if (!Directory.Exists(Folder)) yield break;
        foreach (var f in Directory.GetFiles(Folder, "*.json"))
        {
            string text;
            try { text = File.ReadAllText(f); } catch { continue; }
            yield return text;
        }
    }
}
