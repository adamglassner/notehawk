using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using NoteHawk.Models;

namespace NoteHawk.Services;

/// <summary>
/// OneNote-style password-protected sections. A protected section's pages are stored encrypted (in notes.json, in
/// backups and on your NoteHawk Server); while it's locked they aren't in memory at all, so they don't show up in
/// search, tags, tasks or the calendar. Typing the password opens it until it locks again: after a few minutes
/// without use, when you leave NoteHawk (if you choose), or with Lock all (Ctrl+Alt+L).
/// </summary>
public static class SectionLocks
{
    private const int KeySize = 32, NonceSize = 12, TagSize = 16;

    /// <summary>Section keys of the sections that are open now (forgotten when they lock).</summary>
    private static readonly Dictionary<Guid, byte[]> Keys = [];
    /// <summary>Hash of each open section's pages when they were last sealed (so unchanged pages aren't re-encrypted).</summary>
    private static readonly Dictionary<Guid, string> Sealed = [];
    private static DateTime _lastUse = DateTime.Now;
    private static DispatcherTimer? _timer;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static bool IsProtected(Section? section) => section?.Lock != null;
    public static bool IsOpen(Section? section) => section?.Lock != null && Keys.ContainsKey(section.Id);
    public static bool IsLocked(Section? section) => section?.Lock != null && !Keys.ContainsKey(section.Id);
    public static bool AnyOpen => Keys.Count > 0;

    /// <summary>Raised after a section is protected, opened, locked or loses its password.</summary>
    public static event EventHandler? Changed;

    // ===== Turning it on and off =====

    /// <summary>Password-protects a section. It stays open until it locks.</summary>
    public static async Task ProtectAsync(Section section, string password, string hint = "")
    {
        if (section.Lock != null) throw new InvalidOperationException("That section already has a password.");
        if (password.Length == 0) throw new ArgumentException("Please type a password.");
        byte[] key = RandomNumberGenerator.GetBytes(KeySize);
        var lk = new SectionLock { Salt = RandomNumberGenerator.GetBytes(16), Hint = hint.Trim() };
        var keyAd = KeyAd(section);
        lk.WrappedKey = await Task.Run(() => Encrypt(Stretch(password, lk.Salt, lk.Iterations), key, keyAd));
        if (section.Lock != null) return;
        MainWindow.Instance?.FlushEditor();
        section.Lock = lk;
        Keys[section.Id] = key;
        Sealed.Remove(section.Id);
        Seal(section);
        // Older versions in page history were plain text; they go.
        foreach (var n in section.Notes) PageHistory.Forget(n.Id);
        section.Changed = DateTime.Now;
        _lastUse = DateTime.Now;
        NoteStore.Commit();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Opens a locked section. False when the password is wrong.</summary>
    public static bool Unlock(Section section, string password)
    {
        if (section.Lock == null || Keys.ContainsKey(section.Id)) return true;
        return Use(section, KeyFor(section, password));
    }

    /// <summary>Like <see cref="Unlock"/>, but works out the password's key off the UI thread (it takes a moment on purpose).</summary>
    public static async Task<bool> UnlockAsync(Section section, string password)
    {
        if (section.Lock == null || Keys.ContainsKey(section.Id)) return true;
        var lk = section.Lock;
        var key = await Task.Run(() => KeyFor(section, lk, password));
        return section.Lock == lk && Use(section, key);
    }

    /// <summary>True when the password is the section's password (the section isn't opened).</summary>
    public static Task<bool> CheckAsync(Section section, string password)
    {
        var lk = section.Lock;
        return lk == null ? Task.FromResult(true) : Task.Run(() => KeyFor(section, lk, password) != null);
    }

    private static byte[]? KeyFor(Section section, string password) => section.Lock is { } lk ? KeyFor(section, lk, password) : null;

    private static byte[]? KeyFor(Section section, SectionLock lk, string password)
    {
        try { return Decrypt(Stretch(password, lk.Salt, lk.Iterations), lk.WrappedKey, KeyAd(section)); }
        catch (CryptographicException) { return null; }
    }

    private static bool Use(Section section, byte[]? key)
    {
        if (key == null) return false;
        List<Note> notes;
        try { notes = Open(section, key); }
        catch (CryptographicException) { return false; }
        Keys[section.Id] = key;
        section.Notes = notes;
        Sealed[section.Id] = Hash(notes);
        _lastUse = DateTime.Now;
        NoteStore.Commit();
        Changed?.Invoke(null, EventArgs.Empty);
        return true;
    }

    /// <summary>Locks one section: its pages are sealed and taken out of memory.</summary>
    public static void Lock(Section section)
    {
        if (!Keys.ContainsKey(section.Id)) return;
        MainWindow.Instance?.FlushEditor();
        Seal(section);
        Forget(section);
        NoteStore.Commit();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Locks a section without saving (before it goes to the Trash, so it's in there encrypted).</summary>
    public static void Close(Section section)
    {
        if (!Keys.ContainsKey(section.Id)) return;
        Seal(section);
        Forget(section);
    }

    /// <summary>Locks every open protected section (Ctrl+Alt+L, the timer, leaving NoteHawk).</summary>
    public static void LockAll(bool announce)
    {
        if (Keys.Count == 0) { if (announce) Toaster.Show("No password-protected sections are open."); return; }
        MainWindow.Instance?.FlushEditor();
        int n = 0;
        foreach (var s in ProtectedSections().Where(s => Keys.ContainsKey(s.Id)).ToList()) { Seal(s); Forget(s); n++; }
        Keys.Clear();
        Sealed.Clear();
        NoteStore.Commit();
        Changed?.Invoke(null, EventArgs.Empty);
        if (announce) Toaster.Show(n == 1 ? "Locked the password-protected section." : $"Locked {n} password-protected sections.");
    }

    /// <summary>Changes the password (the pages aren't re-encrypted, only the key). False when the old one is wrong.</summary>
    public static async Task<bool> ChangePasswordAsync(Section section, string oldPassword, string newPassword, string? hint = null)
    {
        if (section.Lock is not { } lk) return false;
        if (newPassword.Length == 0) throw new ArgumentException("Please type a new password.");
        var keyAd = KeyAd(section);
        var salt = RandomNumberGenerator.GetBytes(16);
        const int iterations = 600_000;
        var wrapped = await Task.Run(() => KeyFor(section, lk, oldPassword) is { } key ? Encrypt(Stretch(newPassword, salt, iterations), key, keyAd) : null);
        if (wrapped == null || section.Lock != lk) return false;
        lk.Salt = salt;
        lk.Iterations = iterations;
        lk.WrappedKey = wrapped;
        if (hint != null) lk.Hint = hint.Trim();
        section.Changed = DateTime.Now;
        NoteStore.Commit();
        Changed?.Invoke(null, EventArgs.Empty);
        return true;
    }

    /// <summary>Takes the password off: the pages are stored normally again. False when the password is wrong.</summary>
    public static async Task<bool> RemovePasswordAsync(Section section, string password)
    {
        if (section.Lock == null) return true;
        if (!Keys.ContainsKey(section.Id) ? !await UnlockAsync(section, password) : !await CheckAsync(section, password)) return false;
        MainWindow.Instance?.FlushEditor();
        section.Lock = null;
        Keys.Remove(section.Id);
        Sealed.Remove(section.Id);
        foreach (var n in section.Notes) n.Changed = DateTime.Now; // so they sync again as ordinary pages
        section.Changed = DateTime.Now;
        NoteStore.Commit();
        Changed?.Invoke(null, EventArgs.Empty);
        return true;
    }

    // ===== Saving =====

    /// <summary>Re-encrypts an open section's pages if they changed since the last time.</summary>
    public static void Seal(Section section)
    {
        if (section.Lock is not { } lk || !Keys.TryGetValue(section.Id, out var key)) return;
        string json = JsonSerializer.Serialize(section.Notes, Json);
        string hash = HashText(json);
        if (Sealed.TryGetValue(section.Id, out var last) && last == hash && lk.Blob.Length > 0) return;
        lk.Blob = Encrypt(key, Encoding.UTF8.GetBytes(json), BlobAd(section));
        lk.Files = FilesIn(section.Notes);
        Sealed[section.Id] = hash;
        section.Changed = DateTime.Now;
    }

    public static void SealAll()
    {
        foreach (var s in ProtectedSections()) Seal(s);
    }

    /// <summary>
    /// For saving notes.json: seals open sections and empties every protected section's page list while
    /// <paramref name="write"/> runs, so pages are only ever written encrypted.
    /// </summary>
    public static void WithPagesHidden(Action write)
    {
        var hidden = new List<(Section Section, List<Note> Notes)>();
        foreach (var s in ProtectedSections().Concat(TrashedSections()))
        {
            Seal(s);
            if (s.Notes.Count == 0) continue;
            hidden.Add((s, s.Notes));
            s.Notes = [];
        }
        try { write(); }
        finally { foreach (var (s, notes) in hidden) s.Notes = notes; }
    }

    /// <summary>After loading notes.json or a backup: every protected section starts locked.</summary>
    public static void AfterLoad()
    {
        Keys.Clear();
        Sealed.Clear();
        foreach (var s in ProtectedSections().Concat(TrashedSections())) s.Notes = [];
    }

    /// <summary>A protected section's lock came from another PC (sync).</summary>
    public static void ApplyRemote(Section section, SectionLock? remote)
    {
        if (remote == null)
        {
            if (section.Lock == null) return;
            // The password was taken off elsewhere; the pages arrive as ordinary pages.
            section.Lock = null;
            if (!Keys.Remove(section.Id)) section.Notes = [];
            Sealed.Remove(section.Id);
            return;
        }
        section.Lock = remote;
        if (Keys.TryGetValue(section.Id, out var key))
        {
            // Open here: show the other PC's pages. If the password (and key) changed there, lock it here.
            try { section.Notes = Open(section, key); Sealed[section.Id] = Hash(section.Notes); }
            catch (CryptographicException) { Forget(section); }
            return;
        }
        section.Notes = [];
    }

    // ===== Locking on its own =====

    /// <summary>Starts the idle timer and watches for leaving NoteHawk.</summary>
    public static void Start()
    {
        if (_timer != null) return;
        InputManager.Current.PostProcessInput += (_, e) =>
        {
            if (e.StagingItem.Input is KeyboardEventArgs or MouseButtonEventArgs or MouseWheelEventArgs) _lastUse = DateTime.Now;
        };
        Application.Current.Deactivated += (_, _) => { if (App.Settings.LockOnLeave && Keys.Count > 0 && !SelfTest.IsRunning) LockAll(announce: false); };
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _timer.Tick += (_, _) =>
        {
            int minutes = App.Settings.SectionLockMinutes;
            if (Keys.Count > 0 && minutes > 0 && DateTime.Now - _lastUse > TimeSpan.FromMinutes(minutes)) LockAll(announce: false);
        };
        _timer.Start();
    }

    public static void Touch() => _lastUse = DateTime.Now;

    // ===== Lookups =====

    public static IEnumerable<Section> ProtectedSections() =>
        NoteStore.Notebooks.SelectMany(b => b.Sections).Where(s => s.Lock != null);

    private static IEnumerable<Section> TrashedSections() =>
        NoteStore.Trash.SelectMany(t => t.Section != null ? [t.Section] : t.Notebook?.Sections ?? []).Where(s => s.Lock != null);

    /// <summary>Pictures and attachments ("images/…", "attachments/…") used by pages in locked sections.</summary>
    public static IEnumerable<string> LockedFiles() =>
        ProtectedSections().Concat(TrashedSections()).SelectMany(s => s.Lock!.Files);

    private static List<string> FilesIn(IEnumerable<Note> notes)
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in notes)
        {
            foreach (var i in ImageStore.NamesIn(n.Xaml)) names.Add("images/" + i);
            foreach (var a in Attachments.NamesIn(n.Xaml)) names.Add("attachments/" + a);
        }
        return [.. names];
    }

    private static void Forget(Section section)
    {
        if (Keys.Remove(section.Id, out var key)) CryptographicOperations.ZeroMemory(key);
        Sealed.Remove(section.Id);
        section.Notes = [];
    }

    // ===== Crypto =====

    private static byte[] KeyAd(Section s) => Encoding.UTF8.GetBytes("nh-section-key-v1:" + s.Id.ToString("N"));
    private static byte[] BlobAd(Section s) => Encoding.UTF8.GetBytes("nh-section-v1:" + s.Id.ToString("N"));

    private static byte[] Stretch(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC)), salt, iterations, HashAlgorithmName.SHA256, KeySize);

    private static List<Note> Open(Section section, byte[] key)
    {
        if (section.Lock!.Blob.Length == 0) return [];
        var json = Decrypt(key, section.Lock.Blob, BlobAd(section));
        return JsonSerializer.Deserialize<List<Note>>(json) ?? [];
    }

    /// <summary>nonce | tag | ciphertext.</summary>
    private static byte[] Encrypt(byte[] key, byte[] plain, byte[] ad)
    {
        var output = new byte[NonceSize + TagSize + plain.Length];
        var nonce = output.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plain, output.AsSpan(NonceSize + TagSize), output.AsSpan(NonceSize, TagSize), ad);
        return output;
    }

    private static byte[] Decrypt(byte[] key, byte[] data, byte[] ad)
    {
        if (data.Length < NonceSize + TagSize) throw new CryptographicException("Too short.");
        var plain = new byte[data.Length - NonceSize - TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(data.AsSpan(0, NonceSize), data.AsSpan(NonceSize + TagSize), data.AsSpan(NonceSize, TagSize), plain, ad);
        return plain;
    }

    private static string Hash(List<Note> notes) => HashText(JsonSerializer.Serialize(notes, Json));
    private static string HashText(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
