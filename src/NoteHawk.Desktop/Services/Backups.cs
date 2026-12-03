using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace NoteHawk.Services;

/// <summary>A backup .zip in the backups folder (or one you exported).</summary>
public sealed record BackupInfo(string Path, DateTime When, long Size, int Pages, string Note);

/// <summary>
/// Backups of everything in the data folder: notebooks, the scratch pad, page history, pictures, attachments and
/// your dictionary. Made once a day automatically (keeping the newest ones), or when you ask. Password-protected
/// sections stay encrypted inside backups (they still need their passwords).
/// </summary>
public static class Backups
{
    public static string Folder => Path.Combine(AppSettings.Root, "backups");
    private const string Manifest = "backup.json";

    private sealed record ManifestData(string App, DateTime Created, int Notebooks, int Pages, string Note);

    /// <summary>The files that go in a backup: (full path, path inside the zip).</summary>
    private static IEnumerable<(string Full, string Entry)> Sources()
    {
        string root = AppSettings.Root;
        foreach (var name in new[] { "notes.json", "scratch.txt", "dictionary.lex" })
            if (File.Exists(Path.Combine(root, name))) yield return (Path.Combine(root, name), name);
        foreach (var folder in new[] { "history", "images", "attachments" })
        {
            string d = Path.Combine(root, folder);
            if (!Directory.Exists(d)) continue;
            foreach (var f in Directory.GetFiles(d)) yield return (f, folder + "/" + Path.GetFileName(f));
        }
    }

    /// <summary>Makes a backup. Without <paramref name="toPath"/> it goes in the backups folder (and old ones are pruned).</summary>
    public static string Create(string note = "", string? toPath = null)
    {
        MainWindow.Instance?.FlushEditor();
        NoteStore.SaveNow();
        Directory.CreateDirectory(Folder);
        string path = toPath ?? Path.Combine(Folder, $"NoteHawk-backup-{DateTime.Now:yyyy-MM-dd-HHmmss}.zip");
        // Two in the same second (like the safety backup made just before restoring): never overwrite one.
        for (int i = 2; toPath == null && File.Exists(path); i++) path = Path.Combine(Folder, $"NoteHawk-backup-{DateTime.Now:yyyy-MM-dd-HHmmss}-{i}.zip");
        string temp = path + ".tmp";
        var files = Sources().ToList();
        var manifest = new ManifestData(App.VersionText, DateTime.Now, NoteStore.Notebooks.Count, NoteStore.AllNotes.Count(), note);
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            foreach (var (full, entry) in files)
            {
                try { zip.CreateEntryFromFile(full, entry, CompressionLevel.Fastest); }
                catch (IOException) { /* in use; the next backup gets it */ }
            }
            using (var w = new StreamWriter(zip.CreateEntry(Manifest).Open())) w.Write(JsonSerializer.Serialize(manifest));
        }
        File.Move(temp, path, overwrite: true);
        if (toPath == null)
        {
            App.Settings.LastBackup = DateTime.Now;
            App.Settings.Save();
            Prune();
        }
        return path;
    }

    /// <summary>Keeps the newest <see cref="AppSettings.BackupsToKeep"/> backups.</summary>
    public static int Prune()
    {
        int keep = Math.Max(1, App.Settings.BackupsToKeep);
        var old = List().Skip(keep).ToList();
        foreach (var b in old) { try { File.Delete(b.Path); } catch (IOException) { } }
        return old.Count;
    }

    /// <summary>Backups in the backups folder, newest first.</summary>
    public static List<BackupInfo> List()
    {
        if (!Directory.Exists(Folder)) return [];
        return Directory.GetFiles(Folder, "NoteHawk-backup-*.zip").Select(Read).Where(b => b != null).Select(b => b!)
            .OrderByDescending(b => b.When).ToList();
    }

    public static BackupInfo? Read(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var m = zip.GetEntry(Manifest) is { } e ? JsonSerializer.Deserialize<ManifestData>(new StreamReader(e.Open()).ReadToEnd()) : null;
            return new BackupInfo(path, m?.Created ?? File.GetLastWriteTime(path), new FileInfo(path).Length, m?.Pages ?? 0, m?.Note ?? "");
        }
        catch { return null; }
    }

    /// <summary>Daily backup, if it's on and the last one is a day old. Runs in the background.</summary>
    public static void BackUpIfDue()
    {
        if (!App.Settings.AutoBackup || SelfTest.IsRunning || Screenshots.IsRunning) return;
        if (App.Settings.LastBackup is DateTime last && DateTime.Now - last < TimeSpan.FromHours(24)) return;
        try { Create("Daily backup"); } catch { /* try again later */ }
    }

    /// <summary>
    /// Replaces your notebooks, scratch pad and page history with the backup's (pictures and attachments are added).
    /// A backup of the current notes is made first.
    /// </summary>
    public static void Restore(string path)
    {
        using (var check = ZipFile.OpenRead(path))
            if (check.GetEntry("notes.json") == null) throw new InvalidDataException("That isn't a NoteHawk backup.");
        // Work from a copy, so the safety backup below (and pruning old ones) can't touch it.
        string copy = Path.Combine(Path.GetTempPath(), "notehawk-restore-" + Guid.NewGuid().ToString("N") + ".zip");
        File.Copy(path, copy);
        try { RestoreFrom(copy); }
        finally { try { File.Delete(copy); } catch { } }
    }

    private static void RestoreFrom(string path)
    {
        SectionLocks.LockAll(announce: false);
        Create("Before restoring a backup");
        string root = AppSettings.Root;
        using var zip = ZipFile.OpenRead(path);
        string historyDir = Path.Combine(root, "history");
        if (Directory.Exists(historyDir)) Directory.Delete(historyDir, recursive: true);
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName == Manifest || entry.Name.Length == 0) continue;
            string dest = Path.GetFullPath(Path.Combine(root, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!dest.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase)) continue; // stay inside the data folder
            bool replace = entry.FullName is "notes.json" or "scratch.txt" or "dictionary.lex" || entry.FullName.StartsWith("history/");
            if (!replace && File.Exists(dest)) continue; // pictures and attachments: same name = same content
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
        }
        ImageStore.ClearCache();
        NoteStore.Load();
        NoteStore.Commit();
    }
}
