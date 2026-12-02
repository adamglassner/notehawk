using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Documents;
using System.Windows.Threading;
using NoteHawk.Models;
using NoteHawk.Views;

namespace NoteHawk.Services;

/// <summary>
/// Links checklist items to TaskHawk tasks, when TaskHawk is installed on the same PC and you turn it on in Settings.
///
/// A linked item's paragraph carries the id "th:&lt;id&gt;" (saved with the page), and the page keeps a
/// <see cref="TaskLink"/> per item with what both sides agreed on at the last sync. Every few seconds NoteHawk compares:
/// whichever side changed since (wording or checkmark) is copied to the other, and if both did, the newest edit wins.
/// TaskHawk's due date and reminder come back to show next to the line.
///
/// TaskHawk runs a small private server on this PC for linked apps (see TaskHawk's LinkServer). Its address is in
/// %APPDATA%\TaskHawk\linking.json. The first time, TaskHawk asks "Allow NoteHawk to link tasks?" and gives NoteHawk a
/// token. When TaskHawk isn't running, changes wait (and NoteHawk can start it in the background).
/// </summary>
public static class TaskHawkLink
{
    public enum State { Off, NotInstalled, NotRunning, Starting, NotLinked, Asking, Refused, LinkingOff, Connected, Error }

    public sealed record RemoteList(string Id, string Name, string Color);

    private sealed record RemoteTask(string LinkId, string Title, bool Completed, string? ListId, string? ListName,
                                     string? Due, string? DueTime, string? Reminder, string Updated, bool Deleted);

    public static State Status { get; private set; } = State.Off;
    public static string? Problem { get; private set; }
    public static string? TaskHawkVersion { get; private set; }
    public static DateTime? LastSync { get; private set; }
    public static IReadOnlyList<RemoteList> Lists { get; private set; } = [];

    /// <summary>Raised when the status or the lists change (Settings, the page's TaskHawk button).</summary>
    public static event Action? StatusChanged;

    /// <summary>Raised when a page's links change (checkmarks or dates from TaskHawk, a removed item): the editor redraws.</summary>
    public static event Action<Note>? NoteUpdated;

    public const string TagPrefix = "th:";
    public const string OptOutTag = "th-off";

    private static AppSettings S => App.Settings;
    public static bool On => S.TaskHawkMode != TaskHawkModes.Off;
    public static bool EveryItem => S.TaskHawkMode == TaskHawkModes.Every;

    // ===================================================================
    // Finding TaskHawk
    // ===================================================================

    /// <summary>For tests: where TaskHawk's linking.json is.</summary>
    public static string TaskHawkFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TaskHawk");

    private static string InfoFile => Path.Combine(TaskHawkFolder, "linking.json");

    /// <summary>TaskHawk 1.3 or newer has run on this PC.</summary>
    public static bool Installed => File.Exists(InfoFile);

    private static (int Port, string? Exe) ReadInfo()
    {
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(InfoFile));
            return (node?["port"]?.GetValue<int>() ?? 0, node?["exe"]?.GetValue<string>());
        }
        catch { return (0, null); }
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    private sealed class OfflineException(string message) : Exception(message);

    private static async Task<(int Status, JsonNode? Body)> Send(string method, string path, object? body = null, TimeSpan? timeout = null, bool auth = true)
    {
        var (port, _) = ReadInfo();
        if (port <= 0) throw new OfflineException("TaskHawk isn't running.");
        using var req = new HttpRequestMessage(new HttpMethod(method), $"http://localhost:{port}/link/{path}");
        if (auth && !string.IsNullOrEmpty(S.TaskHawkToken)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", S.TaskHawkToken);
        if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(8));
        try
        {
            using var res = await Http.SendAsync(req, cts.Token);
            var text = await res.Content.ReadAsStringAsync(cts.Token);
            JsonNode? json = null;
            try { json = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text); } catch { }
            return ((int)res.StatusCode, json);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            throw new OfflineException("TaskHawk isn't running.");
        }
    }

    private static DateTime _lastStart = DateTime.MinValue;

    /// <summary>Starts TaskHawk quietly in the notification area (it was installed and has run before).</summary>
    public static bool StartTaskHawk()
    {
        var (_, exe) = ReadInfo();
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return false;
        _lastStart = DateTime.Now;
        try
        {
            Process.Start(new ProcessStartInfo(exe, "--background") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! });
            return true;
        }
        catch { return false; }
    }

    private static async Task<JsonNode?> Hello()
    {
        try
        {
            var (code, body) = await Send("GET", "hello", timeout: TimeSpan.FromSeconds(3));
            return code == 200 ? body : null;
        }
        catch (OfflineException) { return null; }
    }

    /// <summary>Waits for TaskHawk to answer, starting it if needed.</summary>
    private static async Task<JsonNode?> ReachAsync(bool start)
    {
        var hello = await Hello();
        if (hello != null || !start) return hello;
        if (!StartTaskHawk()) return null;
        SetStatus(State.Starting);
        for (int i = 0; i < 40 && hello == null; i++)
        {
            await Task.Delay(500);
            hello = await Hello();
        }
        return hello;
    }

    // ===================================================================
    // Linking with TaskHawk (the first time)
    // ===================================================================

    private static bool _asking;

    /// <summary>Asks TaskHawk to let NoteHawk link tasks (TaskHawk shows "Allow NoteHawk?"). True when linked.</summary>
    public static async Task<bool> LinkAsync()
    {
        if (_asking) return false;
        if (!Installed) { SetStatus(State.NotInstalled); return false; }
        _asking = true;
        try
        {
            var hello = await ReachAsync(start: true);
            if (hello == null) { SetStatus(State.NotRunning, "Couldn't start TaskHawk. Open it, then try again."); return false; }
            if (hello["paired"]?.GetValue<bool>() == true) { SetStatus(State.Connected); return true; }
            if (hello["linking"]?.GetValue<bool>() == false) { SetStatus(State.LinkingOff); return false; }
            SetStatus(State.Asking);
            var (code, body) = await Send("POST", "pair", new { app = "NoteHawk" }, TimeSpan.FromMinutes(3), auth: false);
            if (code == 200 && body?["token"]?.GetValue<string>() is { Length: > 0 } token)
            {
                S.TaskHawkToken = token;
                S.Save();
                SetStatus(State.Connected);
                await SyncNowAsync();
                return true;
            }
            if (code == 403) SetStatus(State.Refused, body?["error"]?.GetValue<string>());
            else SetStatus(State.Error, body?["error"]?.GetValue<string>() ?? $"TaskHawk answered {code}.");
            return false;
        }
        catch (OfflineException)
        {
            SetStatus(State.NotRunning);
            return false;
        }
        finally
        {
            _asking = false;
        }
    }

    // ===================================================================
    // Running
    // ===================================================================

    private static DispatcherTimer? _timer, _soon;

    public static void Start()
    {
        NoteStore.Deleting += OnDeleting;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(4), DispatcherPriority.Background, (_, _) => _ = SyncNowAsync(), Dispatcher.CurrentDispatcher);
        _soon = new DispatcherTimer(TimeSpan.FromSeconds(1.2), DispatcherPriority.Background, (_, _) => { _soon!.Stop(); _ = SyncNowAsync(); }, Dispatcher.CurrentDispatcher);
        ModeChanged();
    }

    /// <summary>After the mode changes in Settings.</summary>
    public static void ModeChanged()
    {
        LocalChecked.Clear();
        RemoteChecked.Clear();
        if (On) { _timer?.Start(); SyncSoon(); }
        else { _timer?.Stop(); SetStatus(State.Off); }
        foreach (var (_, _, note) in NoteStore.AllNotes) if (note.TaskLinks.Count > 0) NoteUpdated?.Invoke(note);
    }

    /// <summary>Looks at a page again on the next pass (after its settings change).</summary>
    public static void Recheck(Note note)
    {
        LocalChecked.Remove(note.Id);
        RemoteChecked.Remove(note.Id);
        SyncSoon();
    }

    /// <summary>Syncs in a moment (after typing pauses).</summary>
    public static void SyncSoon()
    {
        if (!On || _soon == null) return;
        _soon.Stop();
        _soon.Start();
    }

    private static bool _busy, _again;
    // The saved page each pass last looked at, so unchanged pages aren't re-read every few seconds.
    private static readonly Dictionary<Guid, string> LocalChecked = [], RemoteChecked = [];
    private static string _remoteStamp = "";

    /// <summary>One pass: tag new items, send what changed here, take what changed in TaskHawk.</summary>
    public static async Task SyncNowAsync()
    {
        if (_busy) { _again = true; return; }
        _busy = true;
        try
        {
            if (!On) { SetStatus(State.Off); return; }

            // 1. On this PC: give new items ids, tidy copies, notice removed items. No TaskHawk needed.
            bool work = LocalPass();
            if (!Installed) { SetStatus(State.NotInstalled); return; }

            // 2. Reach TaskHawk
            var hello = await Hello();
            if (hello == null)
            {
                if (work && S.TaskHawkAutoStart && DateTime.Now - _lastStart > TimeSpan.FromMinutes(3) && !SelfTest.IsRunning && StartTaskHawk())
                    SetStatus(State.Starting);
                else SetStatus(State.NotRunning);
                return;
            }
            TaskHawkVersion = hello["version"]?.GetValue<string>();
            if (hello["linking"]?.GetValue<bool>() == false) { SetStatus(State.LinkingOff); return; }
            if (string.IsNullOrEmpty(S.TaskHawkToken) || hello["paired"]?.GetValue<bool>() != true)
            {
                SetStatus(State.NotLinked, string.IsNullOrEmpty(S.TaskHawkToken) ? null : "TaskHawk doesn't know NoteHawk any more. Link again.");
                return;
            }

            // 3. Waiting deletes and unlinks
            foreach (var (id, delete) in S.TaskHawkPending.ToList())
            {
                var (code, _) = await Send("DELETE", "tasks/" + Uri.EscapeDataString(id) + (delete ? "" : "?keep=true"));
                if (code is 200 or 404) S.TaskHawkPending.Remove(id);
            }
            S.Save();

            // 4. Lists and linked tasks
            var (lc, lb) = await Send("GET", "lists");
            if (lc == 200 && lb is JsonArray la)
            {
                var lists = la.OfType<JsonObject>().Select(o => new RemoteList(Str(o, "id")!, Str(o, "name") ?? "", Str(o, "color") ?? "#3B82F6")).ToList();
                if (!lists.SequenceEqual(Lists)) { Lists = lists; StatusChanged?.Invoke(); }
            }
            var (tc, tb) = await Send("GET", "tasks");
            if (tc == 401) { SetStatus(State.NotLinked, "TaskHawk doesn't know NoteHawk any more. Link again."); return; }
            if (tc != 200 || tb is not JsonArray ta) { SetStatus(State.Error, tb?["error"]?.GetValue<string>() ?? $"TaskHawk answered {tc}."); return; }
            var remote = new Dictionary<string, RemoteTask>();
            foreach (var o in ta.OfType<JsonObject>()) if (ToTask(o) is { } t) remote[t.LinkId] = t;
            var stamp = string.Join("|", remote.Values.Select(t => t.LinkId + "@" + t.Updated));
            bool remoteChanged = stamp != _remoteStamp;
            _remoteStamp = stamp;

            // 5. Page by page
            await RemotePass(remote, remoteChanged);
            LastSync = DateTime.Now;
            SetStatus(State.Connected);
        }
        catch (OfflineException)
        {
            SetStatus(State.NotRunning);
        }
        catch (Exception ex)
        {
            SetStatus(State.Error, ex.Message);
        }
        finally
        {
            _busy = false;
            if (_again) { _again = false; SyncSoon(); }
        }
    }

    private static RemoteTask? ToTask(JsonObject o)
    {
        var id = Str(o, "link_id");
        if (string.IsNullOrEmpty(id)) return null;
        return new RemoteTask(id, Str(o, "title") ?? "", o["completed"]?.GetValue<bool>() == true, Str(o, "list_id"), Str(o, "list"),
            Str(o, "due_date"), Str(o, "due_time"), Str(o, "reminder"), Str(o, "updated") ?? "", o["deleted"]?.GetValue<bool>() == true);
    }

    private static string? Str(JsonObject? o, string key) => o?[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    private static void SetStatus(State s, string? problem = null)
    {
        bool changed = Status != s || Problem != problem;
        Status = s;
        Problem = problem;
        if (changed) StatusChanged?.Invoke();
    }

    public static string StatusText => Status switch
    {
        State.Off => "Off",
        State.NotInstalled => "TaskHawk isn't installed on this PC",
        State.NotRunning => "TaskHawk isn't running" + (Waiting > 0 ? $" · {Waiting} change{(Waiting == 1 ? "" : "s")} waiting" : ""),
        State.Starting => "Starting TaskHawk…",
        State.NotLinked => "Not linked with TaskHawk yet",
        State.Asking => "Waiting for you to allow it in TaskHawk…",
        State.Refused => "TaskHawk didn't allow it",
        State.LinkingOff => "Linking is turned off in TaskHawk",
        State.Connected => $"Linked with TaskHawk{(TaskHawkVersion != null ? " " + TaskHawkVersion : "")} · {LinkedCount} linked item{(LinkedCount == 1 ? "" : "s")}" +
                           (LastSync is DateTime t ? $" · checked {t:h:mm tt}" : ""),
        _ => "Problem: " + Problem,
    };

    public static int LinkedCount => NoteStore.AllNotes.Sum(x => x.Note.TaskLinks.Count(l => !l.Orphan));

    /// <summary>Changes made here that TaskHawk hasn't got yet.</summary>
    public static int Waiting => S.TaskHawkPending.Count + NoteStore.AllNotes.Sum(x => x.Note.TaskLinks.Count(l => !l.Sent));

    // ===================================================================
    // Checklist items in a page
    // ===================================================================

    public sealed record Item(Paragraph Paragraph, int Index, string Text, bool Done, string? LinkId, bool OptedOut);

    /// <summary>The page's checklist items in order, with their link ids. Index counts every box like <see cref="NoteFormat.Tasks"/>.</summary>
    public static List<Item> Items(FlowDocument doc) => Items(NoteEditor.AllParagraphs(doc.Blocks));

    public static List<Item> Items(IEnumerable<Paragraph> paragraphs)
    {
        var items = new List<Item>();
        int index = 0;
        foreach (var p in paragraphs)
        {
            var raw = new TextRange(p.ContentStart, p.ContentEnd).Text;
            int boxes = raw.Count(c => c is NoteFormat.Open or NoteFormat.Done);
            if (boxes == 0) continue;
            var line = raw.Trim();
            if (line.Length > 0 && line[0] is NoteFormat.Open or NoteFormat.Done)
            {
                var tag = p.Tag as string;
                string? id = tag != null && tag.StartsWith(TagPrefix, StringComparison.Ordinal) ? tag[TagPrefix.Length..] : null;
                var text = line[1..].Trim().Replace("\r", " ").Replace("\n", " ");
                items.Add(new Item(p, index, text, line[0] == NoteFormat.Done, id, tag == OptOutTag));
            }
            index += boxes;
        }
        return items;
    }

    public static void SetTag(Paragraph p, string? id) { if (id == null) p.ClearValue(System.Windows.FrameworkContentElement.TagProperty); else p.Tag = TagPrefix + id; }

    private static TextRange? Box(Paragraph p)
    {
        var start = p.ContentStart.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Forward);
        // Skip leading spaces
        for (int i = 0; i < 8; i++)
        {
            var run = start.GetTextInRun(System.Windows.Documents.LogicalDirection.Forward);
            if (run.Length > 0 && run[0] is NoteFormat.Open or NoteFormat.Done)
            {
                var end = start.GetPositionAtOffset(1);
                return end == null ? null : new TextRange(start, end);
            }
            var next = start.GetNextInsertionPosition(System.Windows.Documents.LogicalDirection.Forward);
            if (next == null || next.CompareTo(p.ContentEnd) >= 0) return null;
            start = next;
        }
        return null;
    }

    private static void SetDone(Paragraph p, bool done)
    {
        if (Box(p) is { } box) box.Text = (done ? NoteFormat.Done : NoteFormat.Open).ToString();
    }

    private static void SetText(Paragraph p, string text)
    {
        if (Box(p) is not { } box) return;
        var after = box.End;
        // Keep the space after the box
        if (after.GetTextInRun(System.Windows.Documents.LogicalDirection.Forward).StartsWith(' ')) after = after.GetPositionAtOffset(1) ?? after;
        new TextRange(after, p.ContentEnd).Text = text;
    }

    /// <summary>A page's document: the open editor's live one, or one loaded from the saved page.</summary>
    private sealed class Page
    {
        public required Note Note { get; init; }
        public required FlowDocument Doc { get; init; }
        public NoteEditor? Editor { get; init; }
        public bool Dirty, Touch;

        /// <summary>Every paragraph, including ones under folded headings in the open editor.</summary>
        public IEnumerable<Paragraph> Paragraphs => Editor?.ParagraphsWithFolded() ?? NoteEditor.AllParagraphs(Doc.Blocks);

        public static Page Open(Note n)
        {
            var ed = OpenEditor(n);
            return ed != null ? new Page { Note = n, Doc = ed.Body.Document, Editor = ed } : new Page { Note = n, Doc = NoteEditor.LoadDocument(n.Xaml) };
        }

        public void Save()
        {
            if (!Dirty) return;
            if (Editor != null) Editor.SaveFromLink(Touch);
            else NoteStore.UpdateContent(Note, Note.Title, NoteEditor.SaveDocument(Doc), NoteEditor.PlainText(Doc), Touch);
        }
    }

    public static NoteEditor? OpenEditor(Note n) =>
        MainWindow.Instance?.CurrentPage is NotesView v && v.Editor.Note == n ? v.Editor : null;

    /// <summary>Pages worth looking at: ones with checkboxes or links that changed since the last look (the open page always).</summary>
    private static List<Note> PagesToCheck(Dictionary<Guid, string> seen, bool all) =>
        NoteStore.AllNotes.Select(x => x.Note).Where(n =>
            (n.TaskLinks.Count > 0 || n.Text.Contains(NoteFormat.Open) || n.Text.Contains(NoteFormat.Done)) &&
            (all || OpenEditor(n) != null || n.TaskLinks.Any(l => !l.Sent) || !seen.TryGetValue(n.Id, out var x) || x != n.Xaml)).ToList();

    /// <summary>Ids, copies and removed items. Returns true when there's something TaskHawk needs to hear.</summary>
    private static bool LocalPass()
    {
        bool work = S.TaskHawkPending.Count > 0 || NoteStore.AllNotes.Any(x => x.Note.TaskLinks.Any(l => !l.Sent));
        var seen = new Dictionary<string, Note>();
        foreach (var x in NoteStore.AllNotes) foreach (var l in x.Note.TaskLinks) seen.TryAdd(l.Id, x.Note);
        foreach (var note in PagesToCheck(LocalChecked, all: false))
        {
            var page = Page.Open(note);
            Tidy(page, seen);
            page.Save();
            LocalChecked[note.Id] = note.Xaml;
            var items = Items(page.Paragraphs);
            foreach (var i in items.Where(i => i.LinkId != null))
            {
                var l = note.TaskLinks.FirstOrDefault(x => x.Id == i.LinkId);
                if (l == null || !l.Sent || l.Text != i.Text || l.Done != i.Done) work = true;
            }
        }
        return work;
    }

    /// <summary>Gives new items ids (every-item mode or a linked page), drops ids copied from elsewhere, and notices removed items.</summary>
    private static void Tidy(Page page, Dictionary<string, Note> owners)
    {
        var note = page.Note;
        var items = Items(page.Paragraphs);
        var here = new Dictionary<string, Item>();
        foreach (var item in items.Where(i => i.LinkId != null))
        {
            var id = item.LinkId!;
            if (owners.TryGetValue(id, out var owner) && owner != note)
            {
                // Copied from another page: that's a new item, not the same task.
                SetTag(item.Paragraph, null);
                page.Dirty = true;
            }
            else if (here.TryGetValue(id, out var first))
            {
                // Split or copied within the page: the one that still matches keeps the link.
                var link = note.TaskLinks.FirstOrDefault(l => l.Id == id);
                bool laterMatches = link != null && item.Text == link.Text && first.Text != link.Text;
                SetTag(laterMatches ? first.Paragraph : item.Paragraph, null);
                if (laterMatches) here[id] = item;
                page.Dirty = true;
            }
            else
            {
                here[id] = item;
                owners[id] = note;
            }
        }
        if (EveryItem || note.LinkAll)
        {
            foreach (var item in Items(page.Paragraphs).Where(i => i.LinkId == null && !i.OptedOut))
            {
                var link = new TaskLink();
                SetTag(item.Paragraph, link.Id);
                note.TaskLinks.Add(link);
                owners[link.Id] = note;
                page.Dirty = true;
            }
        }
        // Links for items that are there; removed ones are asked about (open page) or let go
        var present = Items(page.Paragraphs).Where(i => i.LinkId != null).ToDictionary(i => i.LinkId!, i => i);
        foreach (var (id, item) in present)
        {
            var link = note.TaskLinks.FirstOrDefault(l => l.Id == id);
            if (link == null) { link = new TaskLink { Id = id }; note.TaskLinks.Add(link); }
            link.Index = item.Index;
            if (link.Orphan) { link.Orphan = false; NoteUpdated?.Invoke(note); }
        }
        bool orphaned = false;
        foreach (var link in note.TaskLinks.Where(l => !present.ContainsKey(l.Id)).ToList())
        {
            if (!link.Sent) { note.TaskLinks.Remove(link); continue; }
            if (page.Editor != null)
            {
                if (!link.Orphan) { link.Orphan = true; orphaned = true; }
            }
            else
            {
                S.TaskHawkPending[link.Id] = false; // keep the task, just let go
                note.TaskLinks.Remove(link);
                S.Save();
            }
        }
        if (orphaned) NoteUpdated?.Invoke(note);
    }

    private static async Task RemotePass(Dictionary<string, RemoteTask> remote, bool remoteChanged)
    {
        var owners = new Dictionary<string, Note>();
        foreach (var x in NoteStore.AllNotes) foreach (var l in x.Note.TaskLinks) owners.TryAdd(l.Id, x.Note);
        foreach (var note in PagesToCheck(RemoteChecked, all: remoteChanged).Where(n => n.TaskLinks.Count > 0 || EveryItem || n.LinkAll))
        {
            var page = Page.Open(note);
            Tidy(page, owners);
            bool redraw = false;
            foreach (var item in Items(page.Paragraphs).Where(i => i.LinkId != null))
            {
                var link = note.TaskLinks.First(l => l.Id == item.LinkId);
                if (!link.Sent)
                {
                    var listId = await ListFor(note);
                    var (code, body) = await Send("PUT", "tasks/" + link.Id, new { title = item.Text, completed = item.Done, list_id = listId, label = note.DisplayTitle, url = Url(note, link), create = true });
                    if (code is 200 or 201 && body is JsonObject o && ToTask(o) is { } made) { Adopt(link, made, item.Text, item.Done); redraw = true; }
                    continue;
                }
                if (!remote.TryGetValue(link.Id, out var t) || t.Deleted)
                {
                    // Deleted in TaskHawk: the line stays, without the link.
                    SetTag(item.Paragraph, null);
                    note.TaskLinks.Remove(link);
                    page.Dirty = true;
                    redraw = true;
                    continue;
                }
                bool hereChanged = item.Text != link.Text || item.Done != link.Done;
                bool thereChanged = t.Updated != link.TaskUpdated;
                DateTime.TryParse(t.Updated, null, System.Globalization.DateTimeStyles.RoundtripKind, out var thereTime);
                if (hereChanged && (!thereChanged || note.Edited.ToUniversalTime() >= thereTime.ToUniversalTime()))
                {
                    var (code, body) = await Send("PUT", "tasks/" + link.Id, new { title = item.Text, completed = item.Done, label = note.DisplayTitle, url = Url(note, link) });
                    if (code == 410) { SetTag(item.Paragraph, null); note.TaskLinks.Remove(link); page.Dirty = true; }
                    else if (code == 200 && body is JsonObject o && ToTask(o) is { } upd) Adopt(link, upd, item.Text, item.Done);
                    redraw = true;
                }
                else if (thereChanged)
                {
                    if (t.Title != item.Text && t.Title.Length > 0) { SetText(item.Paragraph, t.Title); page.Dirty = page.Touch = true; }
                    if (t.Completed != item.Done) { SetDone(item.Paragraph, t.Completed); page.Dirty = page.Touch = true; }
                    Adopt(link, t, t.Title.Length > 0 ? t.Title : item.Text, t.Completed);
                    redraw = true;
                }
                if (link.ListName != t.ListName) { link.ListName = t.ListName; redraw = true; }
            }
            // The page's title changed: TaskHawk shows it next to the task.
            page.Save();
            if (!page.Dirty && redraw) NoteStore.SaveSoon();
            if (note.TaskLinks.All(l => l.Sent)) RemoteChecked[note.Id] = note.Xaml;
            if (redraw) NoteUpdated?.Invoke(note);
        }
    }

    private static void Adopt(TaskLink link, RemoteTask t, string text, bool done)
    {
        link.Text = text;
        link.Done = done;
        link.TaskUpdated = t.Updated;
        link.Due = t.Due;
        link.DueTime = t.DueTime;
        link.Reminder = t.Reminder;
        link.ListName = t.ListName;
    }

    public static string Url(Note note, TaskLink link) => $"notehawk://open?note={note.Id:N}&item={link.Id}";

    /// <summary>The TaskHawk list for a page's new tasks; makes "new:Name" lists on first use.</summary>
    private static async Task<string> ListFor(Note note)
    {
        var id = note.TaskListId ?? (EveryItem ? S.TaskHawkListId : "");
        if (id.StartsWith("new:", StringComparison.Ordinal))
        {
            var (code, body) = await Send("POST", "lists", new { name = id[4..] });
            if (code == 200 && Str(body as JsonObject, "id") is { } made)
            {
                note.TaskListId = made;
                note.TaskListName = Str(body as JsonObject, "name");
                NoteStore.SaveSoon();
                return made;
            }
            return "";
        }
        return id;
    }

    /// <summary>The name of the list a page's tasks go to.</summary>
    public static string ListName(Note note)
    {
        var id = note.TaskListId ?? (EveryItem ? S.TaskHawkListId : "");
        if (id.Length == 0) return "Tasks";
        if (id.StartsWith("new:", StringComparison.Ordinal)) return id[4..];
        return Lists.FirstOrDefault(l => l.Id == id)?.Name ?? note.TaskListName ?? S.TaskHawkListName;
    }

    // ===================================================================
    // Actions from the editor and other pages
    // ===================================================================

    /// <summary>Moves a page's tasks to another list (also where its new tasks go).</summary>
    public static async Task SetListAsync(Note note, string listId, string listName)
    {
        note.TaskListId = listId;
        note.TaskListName = listName;
        NoteStore.SaveSoon();
        RemoteChecked.Remove(note.Id);
        try
        {
            var target = await ListFor(note);
            foreach (var link in note.TaskLinks.Where(l => l.Sent && !l.Orphan))
                await Send("PUT", "tasks/" + link.Id, new { list_id = target });
        }
        catch (OfflineException) { }
        StatusChanged?.Invoke();
        NoteUpdated?.Invoke(note);
        SyncSoon();
    }

    /// <summary>The removed items on a page: delete their tasks too, or keep them in TaskHawk.</summary>
    public static void ResolveOrphans(Note note, bool deleteTasks)
    {
        foreach (var link in note.TaskLinks.Where(l => l.Orphan).ToList())
        {
            S.TaskHawkPending[link.Id] = deleteTasks;
            note.TaskLinks.Remove(link);
        }
        S.Save();
        NoteStore.SaveSoon();
        NoteUpdated?.Invoke(note);
        SyncSoon();
    }

    /// <summary>Stops matching one item with its task (the task stays in TaskHawk).</summary>
    public static void Unlink(Note note, string linkId)
    {
        if (note.TaskLinks.FirstOrDefault(l => l.Id == linkId) is { } link)
        {
            if (link.Sent) S.TaskHawkPending[link.Id] = false;
            note.TaskLinks.Remove(link);
            S.Save();
        }
        NoteUpdated?.Invoke(note);
        SyncSoon();
    }

    /// <summary>Unlinks every item on every page (the tasks stay in TaskHawk).</summary>
    public static void UnlinkEverything()
    {
        foreach (var (_, _, note) in NoteStore.AllNotes.ToList())
        {
            if (note.TaskLinks.Count == 0 && !note.LinkAll) continue;
            var page = Page.Open(note);
            foreach (var item in Items(page.Paragraphs).Where(i => i.LinkId != null || i.OptedOut)) { SetTag(item.Paragraph, null); page.Dirty = true; }
            foreach (var l in note.TaskLinks.Where(l => l.Sent)) S.TaskHawkPending[l.Id] = false;
            note.TaskLinks.Clear();
            note.LinkAll = false;
            page.Save();
            NoteUpdated?.Invoke(note);
        }
        S.Save();
        NoteStore.SaveSoon();
        StatusChanged?.Invoke();
        SyncSoon();
    }

    /// <summary>Shows a linked task in TaskHawk.</summary>
    public static async Task ShowInTaskHawkAsync(string linkId)
    {
        try
        {
            if (await ReachAsync(start: true) == null) { Toaster.Show("Couldn't reach TaskHawk."); return; }
            var (code, body) = await Send("POST", "show/" + linkId);
            if (code != 200) Toaster.Show(body?["error"]?.GetValue<string>() ?? "TaskHawk couldn't show that task.");
        }
        catch (OfflineException) { Toaster.Show("Couldn't reach TaskHawk."); }
    }

    /// <summary>Set by the delete-page question: also delete the page's tasks in TaskHawk.</summary>
    public static bool DeleteTasksWithNextPage { get; set; }

    private static void OnDeleting(IReadOnlyList<Note> notes)
    {
        bool delete = DeleteTasksWithNextPage;
        DeleteTasksWithNextPage = false;
        foreach (var n in notes)
            foreach (var l in n.TaskLinks.Where(l => l.Sent)) S.TaskHawkPending[l.Id] = delete;
        S.Save();
        SyncSoon();
    }

    public static int SentLinks(Note note) => note.TaskLinks.Count(l => l.Sent);

    /// <summary>"Fri, Dec 5", "Today", "Overdue · Dec 1" (and a time) for a linked item's due date or reminder.</summary>
    public static (string Text, bool Overdue)? DateText(TaskLink link)
    {
        if (DateTime.TryParse(link.Due, out var due))
        {
            string day = due.Date == DateTime.Today ? "Today" : due.Date == DateTime.Today.AddDays(1) ? "Tomorrow"
                : due.Year == DateTime.Today.Year ? due.ToString("ddd, MMM d") : due.ToString("MMM d, yyyy");
            if (TimeSpan.TryParse(link.DueTime, out var time)) day += ", " + DateTime.Today.Add(time).ToString("h:mm tt");
            bool overdue = !link.Done && (due.Date < DateTime.Today || due.Date == DateTime.Today && TimeSpan.TryParse(link.DueTime, out var t2) && DateTime.Today.Add(t2) < DateTime.Now);
            return (overdue && due.Date < DateTime.Today ? "Overdue · " + due.ToString("MMM d") : day, overdue);
        }
        if (DateTime.TryParse(link.Reminder, out var r))
            return ((r.Date == DateTime.Today ? "Today" : r.ToString("MMM d")) + ", " + r.ToString("h:mm tt"), false);
        return null;
    }
}
