using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using NoteHawk.Models;
using NoteHawk.Sync;

namespace NoteHawk.Services;

/// <summary>What one sync "scope" (your own notes, or one shared notebook) has sent and received.</summary>
public sealed class SyncScopeState
{
    public long LastSeq { get; set; }
    /// <summary>"collection/id" → hash of the JSON the server has for it.</summary>
    public Dictionary<string, string> Hashes { get; set; } = [];
    /// <summary>Pictures already on the server.</summary>
    public HashSet<string> Uploaded { get; set; } = [];
}

/// <summary>A shared notebook this account owns or was invited to.</summary>
public sealed class SharedSpace
{
    public string Id { get; set; } = "";
    public Guid BookId { get; set; }
    public string Owner { get; set; } = "";
    public string Role { get; set; } = "";
    public bool Accepted { get; set; }
    /// <summary>The notebook's name (opened with the space key; "" until it can be opened).</summary>
    public string Name { get; set; } = "";
    public string? ProtectedKey { get; set; }
    public string WrappedKey { get; set; } = "";
    public string WrappedBy { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public List<SpaceMember> Members { get; set; } = [];
    public SyncScopeState State { get; set; } = new();
}

/// <summary>sync.json: the server, account and what's been synced. Secrets are locked to this Windows user (DPAPI).</summary>
public sealed class SyncSettings
{
    public string? Server { get; set; }
    public string? Username { get; set; }
    public string? ProtectedToken { get; set; }
    public string? ProtectedKey { get; set; }
    public string? ProtectedPrivateKey { get; set; }
    public string? PublicKey { get; set; }
    public SyncScopeState Personal { get; set; } = new();
    public List<SharedSpace> Spaces { get; set; } = [];
    public DateTime? LastSync { get; set; }
}

public enum SyncState { Off, Idle, Syncing, Offline, Paused, SignedOut, Error }

/// <summary>
/// Sync with NoteHawk Server, and shared notebooks. Everything is encrypted on this PC before it's sent (see
/// server/PROTOCOL.md). Your own notebooks, sections, pages, templates, saved searches and Trash sync to your account;
/// each shared notebook syncs to its own space, readable only by the people it's shared with.
/// </summary>
public static class SyncService
{
    private static readonly JsonSerializerOptions Json = new();
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NoteHawk sync v1");
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DispatcherTimer? _timer, _debounce;
    private static SyncApiClient? _api;
    private static byte[]? _dataKey, _privateKey;

    public static SyncSettings Settings { get; private set; } = new();
    public static SyncState State { get; private set; } = SyncState.Off;
    public static string? LastError { get; private set; }
    public static bool IsConnected => Settings.ProtectedToken != null && Settings.Server != null;

    /// <summary>Raised (on the UI thread) when the status, the spaces or the account change.</summary>
    public static event Action? StatusChanged;

    private static string FilePath => Path.Combine(AppSettings.Root, "sync.json");

    public static DeviceInfo Device => new(Environment.MachineName, "Windows", typeof(SyncService).Assembly.GetName().Version?.ToString(3) ?? "0.6.0");

    // ===== Starting, settings =====

    public static void Load()
    {
        try
        {
            Settings = File.Exists(FilePath) ? JsonSerializer.Deserialize<SyncSettings>(File.ReadAllText(FilePath)) ?? new() : new();
        }
        catch { Settings = new(); }
        _api?.Dispose();
        _api = null;
        _dataKey = _privateKey = null;
        if (IsConnected)
        {
            try
            {
                _api = new SyncApiClient(Settings.Server!) { Token = Encoding.UTF8.GetString(Unprotect(Settings.ProtectedToken!)) };
                _dataKey = Unprotect(Settings.ProtectedKey!);
                if (Settings.ProtectedPrivateKey != null) _privateKey = Unprotect(Settings.ProtectedPrivateKey);
                State = SyncState.Idle;
            }
            catch
            {
                // Copied from another Windows user or PC: sign in again.
                State = SyncState.SignedOut;
                Settings.ProtectedToken = null;
            }
        }
        else State = Settings.Server != null && Settings.Username != null ? SyncState.SignedOut : SyncState.Off;
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Root);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Settings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* never crash over sync bookkeeping */ }
    }

    /// <summary>Starts syncing in the background (every minute, and a few seconds after each change).</summary>
    public static void Start()
    {
        Load();
        _timer ??= new DispatcherTimer(TimeSpan.FromSeconds(60), DispatcherPriority.Background, (_, _) => _ = SyncNowAsync(), Dispatcher.CurrentDispatcher);
        _debounce ??= new DispatcherTimer(TimeSpan.FromSeconds(4), DispatcherPriority.Background, (_, _) => { _debounce!.Stop(); _ = SyncNowAsync(); }, Dispatcher.CurrentDispatcher);
        NoteStore.Saved -= OnSaved;
        NoteStore.Saved += OnSaved;
        _timer.Start();
        if (IsConnected) _ = SyncNowAsync();
    }

    private static bool _applying;

    private static void OnSaved(object? sender, EventArgs e)
    {
        if (_applying || !IsConnected || _debounce == null) return;
        _debounce.Stop();
        _debounce.Start();
    }

    private static byte[] Protect(byte[] data) => ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);
    private static byte[] Unprotect(string b64) => ProtectedData.Unprotect(Convert.FromBase64String(b64), Entropy, DataProtectionScope.CurrentUser);
    private static string ProtectText(byte[] data) => Convert.ToBase64String(Protect(data));

    private static void SetState(SyncState s, string? error = null)
    {
        State = s;
        LastError = error;
        StatusChanged?.Invoke();
    }

    public static string StatusText => State switch
    {
        SyncState.Off => "Saved on this PC",
        SyncState.Syncing => "Syncing…",
        SyncState.Offline => "Can't reach the server",
        SyncState.Paused => "Sync is stopped on the server",
        SyncState.SignedOut => "Signed out of sync",
        SyncState.Error => "Sync problem",
        _ => Settings.LastSync is DateTime t ? "Synced " + Ago(t) : "Connected",
    };

    public static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalSeconds < 60) return "just now";
        if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalHours < 24) return $"{(int)d.TotalHours} h ago";
        return t.ToString("MMM d");
    }

    // ===== Account =====

    /// <summary>Checks a server address answers; returns its info.</summary>
    public static async Task<ServerInfo> CheckServerAsync(string url)
    {
        using var api = new SyncApiClient(url);
        return await api.InfoAsync();
    }

    /// <summary>Creates an account (returns the recovery key to show once) or signs in (returns null).</summary>
    public static async Task<string?> ConnectAsync(string server, string username, string password, bool create, string? invite)
    {
        var api = new SyncApiClient(server);
        string? recovery = null;
        SignedIn signed;
        if (create)
        {
            var (s, key) = await SyncAccount.RegisterAsync(api, username, password, invite, Device);
            signed = s;
            recovery = key;
        }
        else signed = await SyncAccount.LoginAsync(api, username, password, Device);
        Adopt(api, signed);
        await SyncNowAsync();
        return recovery;
    }

    public static async Task RecoverAsync(string server, string username, string recoveryKey, string newPassword)
    {
        var api = new SyncApiClient(server);
        var signed = await SyncAccount.RecoverAsync(api, username, recoveryKey, newPassword, Device);
        Adopt(api, signed);
        await SyncNowAsync();
    }

    public static async Task ChangePasswordAsync(string current, string next)
    {
        if (_api == null || _dataKey == null || Settings.Username == null) throw new SyncApiException(null, "signed_out", "Sign in first.");
        await SyncAccount.ChangePasswordAsync(_api, Settings.Username, current, next, _dataKey);
    }

    private static void Adopt(SyncApiClient api, SignedIn signed)
    {
        bool sameAccount = Settings.Server != null && api.BaseAddress == SyncApiClient.NormalizeUrl(Settings.Server) &&
                           string.Equals(Settings.Username, signed.Session.Username, StringComparison.OrdinalIgnoreCase);
        if (!sameAccount)
        {
            // A different server or account: everything has to be sent (and fetched) again.
            Settings.Personal = new();
            Settings.Spaces = [];
            Settings.PublicKey = null;
            Settings.ProtectedPrivateKey = null;
        }
        _api?.Dispose();
        _api = api;
        _dataKey = signed.DataKey;
        if (!sameAccount) _privateKey = null;
        Settings.Server = api.BaseAddress.ToString();
        Settings.Username = signed.Session.Username;
        Settings.ProtectedToken = ProtectText(Encoding.UTF8.GetBytes(signed.Session.Token));
        Settings.ProtectedKey = ProtectText(signed.DataKey);
        Save();
        SetState(SyncState.Idle);
    }

    /// <summary>Signs this PC out. Your notes stay here; notebooks other people shared with you are removed from this PC.</summary>
    public static async Task SignOutAsync()
    {
        try { if (_api != null) await _api.LogoutAsync(); } catch { /* offline: forget it here anyway */ }
        foreach (var book in NoteStore.Notebooks.Where(b => b.IsShared).ToList())
        {
            if (book.Role == Roles.Owner) { book.SpaceId = null; book.Role = ""; }
            else NoteStore.Notebooks.Remove(book);
        }
        string? server = Settings.Server, user = Settings.Username;
        Settings = new SyncSettings { Server = server, Username = user };
        _api?.Dispose();
        _api = null;
        _dataKey = _privateKey = null;
        Save();
        NoteStore.Commit();
        SetState(SyncState.Off);
    }

    public static async Task<AccountResponse?> AccountAsync() => _api == null ? null : await _api.AccountAsync();

    // ===== Syncing =====

    /// <summary>Sends and fetches changes now (for your notes and every shared notebook). Safe to call any time.</summary>
    public static async Task SyncNowAsync()
    {
        if (!IsConnected || _api == null || _dataKey == null) return;
        if (!await Gate.WaitAsync(0)) return; // already syncing
        try
        {
            SetState(SyncState.Syncing);
            MainWindow.Instance?.FlushEditor();
            await EnsureKeysAsync();
            await RefreshSpacesAsync();
            foreach (var space in Settings.Spaces.Where(s => s.Accepted && s.ProtectedKey != null).ToList())
                await SyncScopeAsync(new Scope(space, Unprotect(space.ProtectedKey!)));
            await SyncScopeAsync(new Scope(null, _dataKey));
            Settings.LastSync = DateTime.Now;
            Save();
            SetState(SyncState.Idle);
        }
        catch (SyncApiException e) when (e.IsAuthProblem)
        {
            Settings.ProtectedToken = null;
            Save();
            SetState(SyncState.SignedOut, e.Message);
        }
        catch (SyncApiException e) when (e.Error == "offline")
        {
            SetState(SyncState.Offline, e.Message);
        }
        catch (SyncApiException e) when (e.Error == "paused")
        {
            SetState(SyncState.Paused, e.Message);
        }
        catch (Exception e)
        {
            SetState(SyncState.Error, e.Message);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Makes sure this account has its sharing key pair (made once, kept on the server sealed with the data key).</summary>
    private static async Task EnsureKeysAsync()
    {
        if (_privateKey != null && Settings.PublicKey != null) return;
        var mine = await _api!.MyKeyAsync();
        if (mine.PublicKey != null && mine.WrappedPrivateKey != null)
        {
            _privateKey = SyncSharing.OpenPrivateKey(_dataKey!, mine.WrappedPrivateKey);
            Settings.PublicKey = mine.PublicKey;
        }
        else
        {
            var (pub, priv) = SyncSharing.NewKeyPair();
            await _api.SetKeyAsync(new UserKeyRequest(pub, SyncSharing.SealPrivateKey(_dataKey!, priv)));
            _privateKey = priv;
            Settings.PublicKey = pub;
        }
        Settings.ProtectedPrivateKey = ProtectText(_privateKey);
        Save();
    }

    /// <summary>Fetches the shared notebooks this account is in, opens their keys and names, and drops the ones it left.</summary>
    public static async Task RefreshSpacesAsync()
    {
        await EnsureKeysAsync();
        var list = (await _api!.SpacesAsync()).Spaces;
        bool changed = false;
        foreach (var info in list)
        {
            var local = Settings.Spaces.FirstOrDefault(s => s.Id == info.Id);
            if (local == null)
            {
                local = new SharedSpace { Id = info.Id, BookId = Guid.TryParseExact(info.Id, "N", out var g) ? g : Guid.NewGuid() };
                Settings.Spaces.Add(local);
            }
            local.Owner = info.Owner;
            local.Role = info.Role;
            local.Accepted = info.Accepted;
            local.Members = info.Members;
            local.CreatedAt = info.CreatedAt;
            if (local.WrappedKey != info.WrappedKey || local.WrappedBy != info.WrappedBy) local.ProtectedKey = null;
            local.WrappedKey = info.WrappedKey;
            local.WrappedBy = info.WrappedBy;
            byte[]? key = null;
            try
            {
                if (local.ProtectedKey != null) key = Unprotect(local.ProtectedKey);
                else if (info.WrappedBy.Length == 0) key = SyncSharing.UnwrapSelf(_dataKey!, info.WrappedKey, info.Id);
                else if (await _api.UserKeyAsync(info.WrappedBy) is { } owner)
                    key = SyncSharing.UnwrapFromOwner(info.WrappedKey, info.Id, _privateKey!, owner.PublicKey, Settings.Username!);
                if (key != null) local.ProtectedKey ??= ProtectText(key);
            }
            catch (CryptographicException) { key = null; }
            if (key != null)
            {
                try { local.Name = SyncSharing.OpenName(key, info.Id, info.Name); } catch (CryptographicException) { }
            }
            if (NoteStore.Notebooks.FirstOrDefault(b => b.SpaceId == info.Id) is { } book)
            {
                book.Role = info.Role;
                book.SharedBy = info.Role == Roles.Owner ? "" : info.Owner;
            }
        }
        foreach (var gone in Settings.Spaces.Where(s => list.All(i => i.Id != s.Id)).ToList())
        {
            Settings.Spaces.Remove(gone);
            if (NoteStore.Notebooks.FirstOrDefault(b => b.SpaceId == gone.Id) is not { } book) continue;
            changed = true;
            if (book.Role == Roles.Owner)
            {
                // Not shared any more (stopped from another PC or the server panel): it's an ordinary notebook again.
                book.SpaceId = null;
                book.Role = "";
            }
            else
            {
                NoteStore.Notebooks.Remove(book);
                Toaster.Show($"{book.Name} isn't shared with you any more");
            }
        }
        if (changed) Apply(NoteStore.AfterSync);
        Save();
        StatusChanged?.Invoke();
    }

    /// <summary>Your own notes (Space = null) or one shared notebook.</summary>
    private sealed record Scope(SharedSpace? Space, byte[] Key)
    {
        public SyncScopeState State => Space?.State ?? SyncService.Settings.Personal;
        public bool CanWrite => Space == null || Roles.CanWrite(Space.Role);
        public string? SpaceId => Space?.Id;
    }

    private static async Task SyncScopeAsync(Scope scope)
    {
        var api = _api!;
        var state = scope.State;

        // 1. Fetch what changed on the server, applying it unless it was changed here too (then ours is sent instead).
        var before = Snapshot(scope);
        var applied = new HashSet<string>();
        while (true)
        {
            var page = scope.SpaceId == null ? await api.ChangesAsync(state.LastSeq) : await api.SpaceChangesAsync(scope.SpaceId, state.LastSeq);
            var batch = page.Changes.GroupBy(c => c.Collection + "/" + c.Id).Select(g => g.Last())
                .OrderBy(c => Order(c.Collection)).ToList();
            if (batch.Count > 0)
            {
                Apply(() =>
                {
                    foreach (var c in batch)
                    {
                        string key = c.Collection + "/" + c.Id;
                        before.TryGetValue(key, out var local);
                        state.Hashes.TryGetValue(key, out var synced);
                        // (View-only notebooks can't be changed here, so the server's copy always wins.)
                        bool changedHere = (scope.CanWrite || c.Collection == "comments") && (local != null ? Hash(local) != synced : synced != null);
                        if (changedHere) continue;
                        if (c.Deleted)
                        {
                            if (local != null && Remove(scope, c.Collection, c.Id)) applied.Add(key);
                            state.Hashes.Remove(key);
                            continue;
                        }
                        if (c.Payload == null) continue;
                        string json;
                        try { json = SyncAccount.OpenRecord(scope.Key, c.Collection, c.Id, c.Payload); }
                        catch (CryptographicException) { continue; }
                        if (local != null && Hash(json) == Hash(local)) { state.Hashes[key] = Hash(local); continue; } // what we already have
                        if (Upsert(scope, c.Collection, json)) applied.Add(key);
                    }
                });
            }
            state.LastSeq = page.Changes.Count > 0 ? page.Changes[^1].Seq : Math.Max(state.LastSeq, page.Latest);
            if (!page.More) break;
        }
        if (applied.Count > 0)
        {
            var after = Snapshot(scope);
            foreach (var key in applied)
            {
                if (after.TryGetValue(key, out var json)) state.Hashes[key] = Hash(json);
                else state.Hashes.Remove(key);
            }
            Apply(NoteStore.AfterSync);
            await DownloadPicturesAsync(scope);
        }
        Save();

        // 2. Send what changed here. (People who can only view a shared notebook send their comments only.)
        bool commentsOnly = !scope.CanWrite;
        if (scope.Space is { Role: Roles.Owner } owned && NoteStore.Notebooks.FirstOrDefault(b => b.SpaceId == owned.Id) is { } ownBook && ownBook.Name != owned.Name)
        {
            await api.RenameSpaceAsync(owned.Id, SyncSharing.SealName(scope.Key, owned.Id, ownBook.Name));
            owned.Name = ownBook.Name;
        }
        if (!commentsOnly) await UploadPicturesAsync(scope);
        var now = Snapshot(scope);
        if (commentsOnly) now = now.Where(kv => kv.Key.StartsWith("comments/")).ToDictionary(kv => kv.Key, kv => kv.Value);
        var pending = new List<(string Key, string? Json, PushChange Change)>();
        long ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var (key, json) in now)
        {
            if (state.Hashes.TryGetValue(key, out var h) && h == Hash(json)) continue;
            var (col, id) = Split(key);
            pending.Add((key, json, new PushChange(col, id, ms, false, SyncAccount.SealRecord(scope.Key, col, id, json))));
        }
        foreach (var key in state.Hashes.Keys.Where(k => !now.ContainsKey(k) && (!commentsOnly || k.StartsWith("comments/"))).ToList())
        {
            var (col, id) = Split(key);
            pending.Add((key, null, new PushChange(col, id, ms, true, null)));
        }
        foreach (var chunk in pending.Chunk(Protocol.MaxPushBatch))
        {
            var request = new PushRequest(chunk.Select(p => p.Change).ToList());
            var result = scope.SpaceId == null ? await api.PushAsync(request) : await api.SpacePushAsync(scope.SpaceId, request);
            foreach (var (p, r) in chunk.Zip(result.Results))
            {
                if (r.Status == "stale")
                {
                    // The server has a newer copy (clocks disagree): take it on the next pull.
                    state.LastSeq = Math.Min(state.LastSeq, r.Seq - 1);
                    if (p.Json != null) state.Hashes[p.Key] = Hash(p.Json); else state.Hashes.Remove(p.Key);
                    continue;
                }
                if (p.Json != null) state.Hashes[p.Key] = Hash(p.Json);
                else state.Hashes.Remove(p.Key);
            }
            // Our own changes come back on the next pull; they match what we have, so they're skipped.
            Save();
        }
    }

    private static int Order(string collection) => collection switch { "notebooks" or "notebook" => 0, "sections" => 1, "notes" => 2, _ => 3 };

    private static (string Collection, string Id) Split(string key)
    {
        int slash = key.IndexOf('/');
        return (key[..slash], key[(slash + 1)..]);
    }

    private static string Hash(string json) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..32];

    /// <summary>Runs a change to the notes without it triggering another sync.</summary>
    private static void Apply(Action change)
    {
        _applying = true;
        try { change(); }
        finally { _applying = false; }
    }

    /// <summary>Comments on this page changed on another PC (raised on the UI thread).</summary>
    public static event Action<Note>? CommentsArrived;

    // ===== What gets synced =====

    private static readonly string[] Derived = ["Changed", "DisplayTitle", "Snippet", "WordCount", "NoteCount", "LastEdited", "IsShared", "ReadOnly"];

    /// <summary>JSON without the values that are worked out from others (or are only about this PC).</summary>
    private static string Clean(object value, params string[] drop)
    {
        var node = JsonSerializer.SerializeToNode(value, value.GetType(), Json)!.AsObject();
        foreach (var k in Derived.Concat(drop)) node.Remove(k);
        return node.ToJsonString();
    }

    private static string BookJson(Notebook b, bool shared) => shared
        ? Clean(b, "Sections", "Stack", "Archived", "Favorite", "SpaceId", "Role", "SharedBy")
        : Clean(b, "Sections", "SpaceId", "Role", "SharedBy");

    private static string SectionJson(Section s, Notebook b)
    {
        var node = JsonNode.Parse(Clean(s, "Notes"))!.AsObject();
        node["BookId"] = b.Id.ToString();
        node["Order"] = b.Sections.IndexOf(s);
        return node.ToJsonString();
    }

    private static string NoteJson(Note n, Section s)
    {
        var node = JsonNode.Parse(Clean(n, "Comments"))!.AsObject(); // comments are records of their own
        node["SectionId"] = s.Id.ToString();
        return node.ToJsonString();
    }

    private static string CommentJson(Comment c, Note n)
    {
        var node = JsonNode.Parse(Clean(c))!.AsObject();
        node["NoteId"] = n.Id.ToString();
        return node.ToJsonString();
    }

    /// <summary>Every record in a scope as it is now: "collection/id" → JSON.</summary>
    private static Dictionary<string, string> Snapshot(Scope scope)
    {
        var d = new Dictionary<string, string>();
        SectionLocks.SealAll(); // protected sections travel as their encrypted Lock
        if (scope.Space is { } space)
        {
            if (NoteStore.Notebooks.FirstOrDefault(b => b.SpaceId == space.Id) is not { } book) return d;
            d["notebook/" + book.Id.ToString("N")] = BookJson(book, shared: true);
            AddBook(d, book);
            return d;
        }
        foreach (var book in NoteStore.Notebooks.Where(b => !b.IsShared))
        {
            d["notebooks/" + book.Id.ToString("N")] = BookJson(book, shared: false);
            AddBook(d, book);
        }
        foreach (var t in NoteStore.MyTemplates) d["templates/" + t.Id.ToString("N")] = Clean(t);
        foreach (var s in NoteStore.SavedSearches) d["searches/" + s.Id.ToString("N")] = Clean(s);
        foreach (var t in NoteStore.Trash) d["trash/" + t.Id.ToString("N")] = Clean(t);
        return d;
    }

    private static void AddBook(Dictionary<string, string> d, Notebook book)
    {
        foreach (var s in book.Sections)
        {
            d["sections/" + s.Id.ToString("N")] = SectionJson(s, book);
            if (s.Lock != null) continue; // its pages are inside the section's Lock, encrypted
            foreach (var n in s.Notes)
            {
                d["notes/" + n.Id.ToString("N")] = NoteJson(n, s);
                foreach (var c in n.Comments) d["comments/" + c.Id.ToString("N")] = CommentJson(c, n);
            }
        }
    }

    // ===== Applying changes from the server =====

    // (Not Comments: they arrive as records of their own.)
    private static readonly PropertyInfo[] NoteProps = typeof(Note).GetProperties().Where(p => p.CanRead && p.CanWrite && p.Name != nameof(Note.Comments)).ToArray();
    private static readonly PropertyInfo[] TemplateProps = typeof(NoteTemplate).GetProperties().Where(p => p.CanRead && p.CanWrite).ToArray();

    private static IEnumerable<Notebook> BooksIn(Scope scope) =>
        scope.Space is { } sp ? NoteStore.Notebooks.Where(b => b.SpaceId == sp.Id) : NoteStore.Notebooks.Where(b => !b.IsShared);

    /// <summary>The scope's notebook for a shared space, made if it isn't here yet.</summary>
    private static Notebook SpaceBook(SharedSpace space)
    {
        var book = NoteStore.Notebooks.FirstOrDefault(b => b.SpaceId == space.Id);
        if (book != null) return book;
        // The owner's other PCs already have it as an ordinary notebook: it becomes the shared one.
        book = NoteStore.Notebooks.FirstOrDefault(b => b.Id == space.BookId && !b.IsShared);
        if (book != null)
        {
            book.SpaceId = space.Id;
            book.Role = space.Role;
            book.SharedBy = space.Role == Roles.Owner ? "" : space.Owner;
            return book;
        }
        book = new Notebook { Id = space.BookId, Name = space.Name.Length > 0 ? space.Name : "Shared notebook", SpaceId = space.Id, Role = space.Role, SharedBy = space.Role == Roles.Owner ? "" : space.Owner };
        NoteStore.Notebooks.Add(book);
        return book;
    }

    private static Notebook BookFor(Scope scope, Guid bookId)
    {
        if (scope.Space is { } sp) return SpaceBook(sp);
        var book = NoteStore.Notebooks.FirstOrDefault(b => b.Id == bookId);
        if (book != null) return book;
        book = new Notebook { Id = bookId, Name = "Synced notebook" };
        NoteStore.Notebooks.Add(book);
        return book;
    }

    private static bool Upsert(Scope scope, string collection, string json)
    {
        var node = JsonNode.Parse(json)?.AsObject();
        if (node == null) return false;
        switch (collection)
        {
            case "notebooks" or "notebook":
            {
                var dto = JsonSerializer.Deserialize<Notebook>(json, Json);
                if (dto == null) return false;
                Notebook book;
                if (scope.Space is { } sp) book = SpaceBook(sp);
                else
                {
                    var existing = NoteStore.Notebooks.FirstOrDefault(b => b.Id == dto.Id);
                    if (existing?.IsShared == true) return false; // it moved to a shared notebook
                    book = existing ?? BookFor(scope, dto.Id);
                    book.Stack = dto.Stack;
                    book.Archived = dto.Archived;
                    book.Favorite = dto.Favorite;
                }
                book.Name = dto.Name;
                book.Color = dto.Color;
                book.Created = dto.Created;
                book.Groups = dto.Groups;
                return true;
            }
            case "sections":
            {
                var dto = JsonSerializer.Deserialize<Section>(json, Json);
                if (dto == null || !Guid.TryParse((string?)node["BookId"], out var bookId)) return false;
                int order = (int?)node["Order"] ?? int.MaxValue;
                var book = BookFor(scope, bookId);
                if (scope.Space == null && book.IsShared) return false;
                var (owner, section) = FindSection(scope, dto.Id);
                if (section == null)
                {
                    section = new Section { Id = dto.Id };
                }
                else if (owner != book) owner!.Sections.Remove(section);
                else book.Sections.Remove(section);
                section.Name = dto.Name;
                section.Color = dto.Color;
                section.Group = dto.Group;
                section.Favorite = dto.Favorite;
                section.DefaultTemplate = dto.DefaultTemplate;
                SectionLocks.ApplyRemote(section, dto.Lock);
                if (MainWindow.Instance?.CurrentPage is Views.NotesView open && open.Section == section && open.Current != null && !section.Notes.Contains(open.Current)) open.Editor.Show(null);
                book.Sections.Insert(Math.Clamp(order, 0, book.Sections.Count), section);
                return true;
            }
            case "notes":
            {
                var dto = JsonSerializer.Deserialize<Note>(json, Json);
                if (dto == null || !Guid.TryParse((string?)node["SectionId"], out var sectionId)) return false;
                var (book, section) = FindSection(scope, sectionId);
                if (section?.Lock != null) return false; // a protected section's pages only come encrypted
                if (section == null)
                {
                    // Its section hasn't arrived yet: hold it in a placeholder (moved when the section comes).
                    book = scope.Space is { } sp ? SpaceBook(sp) : BookFor(scope, Guid.Empty);
                    section = new Section { Id = sectionId, Name = "Synced pages", Color = book.Color };
                    book.Sections.Add(section);
                }
                var (oldSection, note) = FindNote(scope, dto.Id);
                if (note == null) { note = dto; section.Notes.Add(note); }
                else
                {
                    foreach (var p in NoteProps) p.SetValue(note, p.GetValue(dto));
                    if (oldSection != section) { oldSection!.Notes.Remove(note); section.Notes.Add(note); }
                }
                if (MainWindow.Instance?.CurrentPage is Views.NotesView view && view.Current == note) view.Editor.Show(note);
                return true;
            }
            case "comments":
            {
                var dto = JsonSerializer.Deserialize<Comment>(json, Json);
                if (dto == null || !Guid.TryParse((string?)node["NoteId"], out var noteId)) return false;
                var (home, page) = FindNote(scope, noteId);
                if (page == null || home?.Lock != null) return false;
                int at = page.Comments.FindIndex(c => c.Id == dto.Id);
                if (at >= 0) page.Comments[at] = dto; else page.Comments.Add(dto);
                CommentsArrived?.Invoke(page);
                return true;
            }
            case "templates" when scope.Space == null:
            {
                var dto = JsonSerializer.Deserialize<NoteTemplate>(json, Json);
                if (dto == null || dto.BuiltIn) return false;
                var t = NoteStore.MyTemplates.FirstOrDefault(x => x.Id == dto.Id);
                if (t == null) NoteStore.MyTemplates.Add(dto);
                else foreach (var p in TemplateProps) p.SetValue(t, p.GetValue(dto));
                return true;
            }
            case "searches" when scope.Space == null:
            {
                var dto = JsonSerializer.Deserialize<SavedSearch>(json, Json);
                if (dto == null) return false;
                int i = NoteStore.SavedSearches.FindIndex(x => x.Id == dto.Id);
                if (i >= 0) NoteStore.SavedSearches[i] = dto; else NoteStore.SavedSearches.Add(dto);
                return true;
            }
            case "trash" when scope.Space == null:
            {
                var dto = JsonSerializer.Deserialize<TrashItem>(json, Json);
                if (dto == null) return false;
                NoteStore.Trash.RemoveAll(x => x.Id == dto.Id);
                int at = NoteStore.Trash.FindIndex(x => x.Deleted < dto.Deleted);
                NoteStore.Trash.Insert(at < 0 ? NoteStore.Trash.Count : at, dto);
                return true;
            }
            default:
                return false; // something a newer version syncs
        }
    }

    private static bool Remove(Scope scope, string collection, string id)
    {
        if (!Guid.TryParse(id, out var gid)) return false;
        switch (collection)
        {
            case "notebooks":
                var book = NoteStore.Notebooks.FirstOrDefault(b => b.Id == gid);
                if (book == null || book.IsShared) return false;
                NoteStore.Notebooks.Remove(book);
                return true;
            case "sections":
                var (owner, section) = FindSection(scope, gid);
                if (section == null) return false;
                owner!.Sections.Remove(section);
                return true;
            case "notes":
                var (home, note) = FindNote(scope, gid);
                if (note == null) return false;
                if (MainWindow.Instance?.CurrentPage is Views.NotesView view && view.Current == note) view.Editor.Show(null);
                home!.Notes.Remove(note);
                return true;
            case "comments":
                foreach (var b in BooksIn(scope))
                    foreach (var s in b.Sections)
                        foreach (var n in s.Notes)
                            if (n.Comments.RemoveAll(c => c.Id == gid) > 0) { CommentsArrived?.Invoke(n); return true; }
                return false;
            case "templates": return NoteStore.MyTemplates.RemoveAll(t => t.Id == gid) > 0;
            case "searches": return NoteStore.SavedSearches.RemoveAll(t => t.Id == gid) > 0;
            case "trash": return NoteStore.Trash.RemoveAll(t => t.Id == gid) > 0;
            default: return false;
        }
    }

    private static (Notebook? Book, Section? Section) FindSection(Scope scope, Guid id)
    {
        foreach (var b in BooksIn(scope))
            if (b.Sections.FirstOrDefault(s => s.Id == id) is { } s) return (b, s);
        return (null, null);
    }

    private static (Section? Section, Note? Note) FindNote(Scope scope, Guid id)
    {
        foreach (var b in BooksIn(scope))
            foreach (var s in b.Sections)
                if (s.Notes.FirstOrDefault(n => n.Id == id) is { } n) return (s, n);
        return (null, null);
    }

    // ===== Pictures =====

    /// <summary>Pictures ("images/…") and attachments ("attachments/…") the scope's pages use.</summary>
    private static IEnumerable<string> PicturesIn(Scope scope)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var xamls = BooksIn(scope).SelectMany(b => b.Sections).SelectMany(s => s.Notes).Select(n => n.Xaml).ToList();
        if (scope.Space == null)
        {
            xamls.AddRange(NoteStore.MyTemplates.Select(t => t.Xaml));
            xamls.AddRange(NoteStore.Trash.SelectMany(t => t.Pages).Select(n => n.Xaml));
        }
        foreach (var s in BooksIn(scope).SelectMany(b => b.Sections).Where(s => s.Lock != null)) names.UnionWith(s.Lock!.Files);
        if (scope.Space == null) names.UnionWith(SectionLocks.LockedFiles());
        foreach (var x in xamls)
        {
            foreach (var n in ImageStore.NamesIn(x)) names.Add("images/" + n);
            foreach (var n in Attachments.NamesIn(x)) names.Add("attachments/" + n);
        }
        return names;
    }

    private static string LocalPath(string remote) =>
        remote.StartsWith("attachments/") ? Attachments.PathOf(remote["attachments/".Length..]) : ImageStore.PathOf(remote["images/".Length..]);

    private static async Task UploadPicturesAsync(Scope scope)
    {
        foreach (var remote in PicturesIn(scope).Where(n => !scope.State.Uploaded.Contains(n)).ToList())
        {
            string path = LocalPath(remote);
            if (!File.Exists(path)) continue;
            byte[] plain;
            try { plain = File.ReadAllBytes(path); } catch { continue; }
            if (plain.Length > Protocol.MaxFileBytes - 64) { scope.State.Uploaded.Add(remote); continue; } // too big for the server
            try { await _api!.UploadFileAsync(remote, SyncCrypto.SealBytes(scope.Key, plain, SyncCrypto.FileAad(remote)), spaceId: scope.SpaceId); }
            catch (SyncApiException e) when (e.Status == System.Net.HttpStatusCode.RequestEntityTooLarge) { /* an older server with a smaller limit */ }
            scope.State.Uploaded.Add(remote);
        }
    }

    private static async Task DownloadPicturesAsync(Scope scope)
    {
        foreach (var remote in PicturesIn(scope).Where(n => !File.Exists(LocalPath(n))).ToList())
        {
            var sealedBytes = await _api!.DownloadFileAsync(remote, spaceId: scope.SpaceId);
            if (sealedBytes == null) continue;
            try
            {
                var bytes = SyncCrypto.OpenBytes(scope.Key, sealedBytes, SyncCrypto.FileAad(remote));
                string path = LocalPath(remote);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllBytesAsync(path, bytes);
                scope.State.Uploaded.Add(remote);
            }
            catch (CryptographicException) { }
        }
    }

    // ===== Sharing =====

    public static SharedSpace? SpaceOf(Notebook book) => book.SpaceId == null ? null : Settings.Spaces.FirstOrDefault(s => s.Id == book.SpaceId);

    public static IEnumerable<SharedSpace> Invitations => Settings.Spaces.Where(s => !s.Accepted);

    private static void RequireConnected()
    {
        if (!IsConnected || _api == null || _dataKey == null)
            throw new SyncApiException(null, "signed_out", "Sharing goes through NoteHawk Server. Set up sync in Settings first.");
    }

    /// <summary>Shares a notebook (if it isn't yet) and invites people. Each is (username, "edit" or "view").</summary>
    public static async Task ShareAsync(Notebook book, IEnumerable<(string Username, string Role)> people)
    {
        RequireConnected();
        await EnsureKeysAsync();
        await Gate.WaitAsync();
        try
        {
            var space = SpaceOf(book);
            byte[] key;
            if (space == null)
            {
                MainWindow.Instance?.FlushEditor();
                string id = book.Id.ToString("N");
                key = SyncSharing.NewSpaceKey();
                var info = await _api!.CreateSpaceAsync(new CreateSpaceRequest(id, SyncSharing.SealName(key, id, book.Name), SyncSharing.WrapForSelf(_dataKey!, key, id)));
                space = new SharedSpace
                {
                    Id = id, BookId = book.Id, Owner = Settings.Username!, Role = Roles.Owner, Accepted = true, Name = book.Name,
                    ProtectedKey = ProtectText(key), WrappedKey = info.WrappedKey, WrappedBy = "", CreatedAt = DateTime.UtcNow, Members = info.Members,
                };
                Settings.Spaces.Add(space);
                book.SpaceId = id;
                book.Role = Roles.Owner;
                book.SharedBy = "";
                Save();
                NoteStore.Commit();
            }
            else key = Unprotect(space.ProtectedKey!);

            foreach (var (username, role) in people)
            {
                string name = username.Trim().TrimStart('@');
                var theirs = await _api!.UserKeyAsync(name)
                    ?? throw new SyncApiException(null, "no_user", $"There's no one called \"{name}\" on this server, or they haven't signed in to sync with NoteHawk 0.6 yet.");
                if (theirs.Username.Equals(Settings.Username, StringComparison.OrdinalIgnoreCase)) continue;
                await _api.AddMemberAsync(space.Id, new AddMemberRequest(theirs.Username, role, SyncSharing.WrapForMember(key, space.Id, _privateKey!, theirs.PublicKey, theirs.Username)));
            }
        }
        finally { Gate.Release(); }
        await SyncNowAsync();
    }

    public static async Task SetRoleAsync(Notebook book, string username, string role)
    {
        RequireConnected();
        var space = SpaceOf(book) ?? throw new SyncApiException(null, "not_shared", "This notebook isn't shared.");
        await _api!.SetRoleAsync(space.Id, username, role);
        await RefreshSpacesAsync();
    }

    public static async Task RemovePersonAsync(Notebook book, string username)
    {
        RequireConnected();
        var space = SpaceOf(book) ?? throw new SyncApiException(null, "not_shared", "This notebook isn't shared.");
        await _api!.RemoveMemberAsync(space.Id, username);
        await RefreshSpacesAsync();
    }

    /// <summary>Stops sharing: everyone else loses access; the notebook stays here as an ordinary notebook.</summary>
    public static async Task StopSharingAsync(Notebook book)
    {
        RequireConnected();
        if (SpaceOf(book) is { } space)
        {
            try { await _api!.DeleteSpaceAsync(space.Id); }
            catch (SyncApiException e) when (e.Status == System.Net.HttpStatusCode.NotFound) { }
            Settings.Spaces.Remove(space);
        }
        book.SpaceId = null;
        book.Role = "";
        book.SharedBy = "";
        Save();
        NoteStore.Commit();
        await SyncNowAsync();
    }

    /// <summary>Leaves a notebook someone shared with you (it's removed from this PC).</summary>
    public static async Task LeaveAsync(Notebook book)
    {
        RequireConnected();
        if (SpaceOf(book) is { } space)
        {
            try { await _api!.RemoveMemberAsync(space.Id, Settings.Username!); }
            catch (SyncApiException e) when (e.Status == System.Net.HttpStatusCode.NotFound) { }
            Settings.Spaces.Remove(space);
        }
        NoteStore.Notebooks.Remove(book);
        Save();
        NoteStore.Commit();
    }

    /// <summary>Accepts an invitation: the notebook appears here and syncs.</summary>
    public static async Task<Notebook> AcceptAsync(SharedSpace space)
    {
        RequireConnected();
        if (space.ProtectedKey == null) await RefreshSpacesAsync();
        if (space.ProtectedKey == null) throw new SyncApiException(null, "bad_key", $"This invitation couldn't be opened. Ask {space.Owner} to share it again.");
        var key = Unprotect(space.ProtectedKey);
        await _api!.AcceptSpaceAsync(space.Id, new AcceptSpaceRequest(SyncSharing.WrapForSelf(_dataKey!, key, space.Id)));
        space.Accepted = true;
        space.WrappedBy = "";
        var book = SpaceBook(space);
        Save();
        NoteStore.Commit();
        await SyncNowAsync();
        return book;
    }

    public static async Task DeclineAsync(SharedSpace space)
    {
        RequireConnected();
        try { await _api!.RemoveMemberAsync(space.Id, Settings.Username!); }
        catch (SyncApiException e) when (e.Status == System.Net.HttpStatusCode.NotFound) { }
        Settings.Spaces.Remove(space);
        Save();
        StatusChanged?.Invoke();
    }
}
