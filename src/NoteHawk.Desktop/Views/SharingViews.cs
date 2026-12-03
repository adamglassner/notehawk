using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NoteHawk.Models;
using NoteHawk.Services;
using NoteHawk.Sync;

namespace NoteHawk.Views;

/// <summary>Sharing actions used from menus and dialogs (they talk to the server and report back with a toast).</summary>
public static class SharingUi
{
    public static void Share(Notebook book)
    {
        if (!SyncService.IsConnected)
        {
            if (!SyncSetupDialog.Run(forSharing: true)) return;
        }
        new ShareDialog(book).ShowDialog();
    }

    public static async void Leave(Notebook book)
    {
        try
        {
            await SyncService.LeaveAsync(book);
            Toaster.Show($"You left {book.Name}");
        }
        catch (Exception e) { Toaster.Show("Couldn't leave the notebook: " + e.Message); }
    }

    public static async void StopSharing(Notebook book, bool quiet = false)
    {
        try
        {
            await SyncService.StopSharingAsync(book);
            if (!quiet) Toaster.Show($"{book.Name} isn't shared any more");
        }
        catch (Exception e) { Toaster.Show("Couldn't stop sharing: " + e.Message); }
    }

    public static string RoleLabel(string role) => role switch
    {
        Roles.Owner => "Owner",
        Roles.Edit => "Can edit",
        _ => "Can view",
    };

    /// <summary>A round initial badge for a username.</summary>
    public static Border Avatar(string name, double size = 30)
    {
        string[] colors = ["#7C5CFF", "#3FA7D6", "#2BB673", "#F5A524", "#E5484D", "#E86FA9"];
        int h = 0;
        foreach (char c in name.ToLowerInvariant()) h = h * 31 + c;
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Ui.Hex(colors[Math.Abs(h) % colors.Length]),
            Child = new TextBlock { Text = name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "?", Foreground = System.Windows.Media.Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = size * 0.42, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
    }
}

/// <summary>Share a notebook: invite people by username as editors or viewers, change or remove them, or stop sharing.</summary>
public sealed class ShareDialog : DialogShell
{
    private readonly Notebook _book;
    private readonly TextBox _names = new() { FontSize = 14, MinHeight = 36 };
    private readonly WrapPanel _role;
    private readonly StackPanel _people = new();
    private readonly bool _owner;

    public ShareDialog(Notebook book)
        : base(book.IsShared && book.Role != Roles.Owner ? book.Name : $"Share {book.Name}",
               book.IsShared && book.Role != Roles.Owner
                   ? $"Shared with you by {book.SharedBy} · {SharingUi.RoleLabel(book.Role)}"
                   : "People you share with see this notebook in their NoteHawk and can work in it. It's end-to-end encrypted: not even the server can read it.",
               allowDelete: false, book.IsShared && book.Role != Roles.Owner ? "Done" : "Share", width: 540)
    {
        HeaderGlyph = Ic.Shared;
        _book = book;
        _owner = !book.IsShared || book.Role == Roles.Owner;
        _role = Chips([Roles.Edit, Roles.View], Roles.Edit);
        foreach (var r in _role.Children.OfType<RadioButton>()) r.Content = SharingUi.RoleLabel((string)r.Tag);
        if (_owner)
        {
            var names = Ui.HintBox(_names, "Usernames on your NoteHawk Server, like sarah or mom", Ic.PersonAdd);
            AddField("Invite people", names, "Separate several with commas. They need NoteHawk 0.6 or later, signed in to the same server.");
            AddField("They", _role);
        }
        AddField("People with access", _people);
        Build();
        SyncService.StatusChanged += Build;
        Closed += (_, _) => SyncService.StatusChanged -= Build;
        Loaded += (_, _) => { if (_owner) _names.Focus(); };
    }

    private void Build()
    {
        _people.Children.Clear();
        var space = SyncService.SpaceOf(_book);
        var members = space?.Members ?? [new SpaceMember(SyncService.Settings.Username ?? "you", Roles.Owner, true)];
        foreach (var m in members)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            bool me = m.Username.Equals(SyncService.Settings.Username, StringComparison.OrdinalIgnoreCase);
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (_owner && m.Role != Roles.Owner)
            {
                var role = new ComboBox { Width = 120, MinHeight = 30, VerticalAlignment = VerticalAlignment.Center };
                role.Items.Add(SharingUi.RoleLabel(Roles.Edit));
                role.Items.Add(SharingUi.RoleLabel(Roles.View));
                role.SelectedIndex = m.Role == Roles.Edit ? 0 : 1;
                string user = m.Username;
                role.SelectionChanged += async (_, _) =>
                {
                    string next = role.SelectedIndex == 0 ? Roles.Edit : Roles.View;
                    try { await SyncService.SetRoleAsync(_book, user, next); Toaster.Show($"{user}: {SharingUi.RoleLabel(next).ToLowerInvariant()}"); }
                    catch (Exception e) { ShowError(e.Message); }
                };
                System.Windows.Automation.AutomationProperties.SetName(role, $"What {user} can do");
                right.Children.Add(role);
                right.Children.Add(Ui.IconButton(Ic.PersonRemove, $"Remove {user}", async () =>
                {
                    try { await SyncService.RemovePersonAsync(_book, user); Toaster.Show($"{user} no longer has access"); }
                    catch (Exception e) { ShowError(e.Message); }
                }, "Brush.Danger").Also(b => b.Margin = new Thickness(6, 0, 0, 0)));
            }
            else right.Children.Add(Ui.Text(SharingUi.RoleLabel(m.Role), muted: true, size: 12.5));
            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(right);
            row.Children.Add(SharingUi.Avatar(m.Username).Also(a => { a.Margin = new Thickness(0, 0, 10, 0); DockPanel.SetDock(a, Dock.Left); }));
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            names.Children.Add(Ui.Text(m.Username + (me ? " (you)" : ""), size: 13.5, weight: FontWeights.SemiBold));
            if (!m.Accepted) names.Children.Add(Ui.Text("Invited · hasn't accepted yet", muted: true, size: 11.5));
            row.Children.Add(names);
            _people.Children.Add(row);
        }
        if (members.Count <= 1 && _owner)
            _people.Children.Add(Ui.Wrap("Only you, so far.", muted: true, size: 12.5));
        if (_book.IsShared)
        {
            var leave = new Button
            {
                Style = Ui.S("LinkButton"), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
                Content = _owner ? "Stop sharing this notebook…" : "Leave this notebook…",
            };
            leave.SetResourceReference(ForegroundProperty, "Brush.Danger");
            leave.Click += (_, _) =>
            {
                if (_owner)
                {
                    if (!Prompts.Confirm("Stop sharing?", $"Everyone else loses access to {_book.Name}. It stays on your PCs as an ordinary notebook.", "Stop sharing")) return;
                    SharingUi.StopSharing(_book);
                }
                else
                {
                    if (!Prompts.Confirm("Leave notebook?", $"{_book.Name} will be removed from your notebooks. {_book.SharedBy} keeps it and can share it with you again.", "Leave")) return;
                    SharingUi.Leave(_book);
                }
                Close();
            };
            _people.Children.Add(leave);
        }
    }

    private List<string> Names => _names.Text.Split([',', ';', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(n => n.TrimStart('@')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    protected override string? TrySave()
    {
        if (!_owner) return null;
        if (Names.Count == 0) return _book.IsShared ? null : "Type the username of someone to share with.";
        return Names.FirstOrDefault(n => Protocol.NormalizeUsername(n) == null) is { } bad ? $"\"{bad}\" isn't a username (letters, numbers, dots, dashes and underscores)." : null;
    }

    protected override Task<string?>? SaveAsync() => SubmitAsync();

    private async Task<string?> SubmitAsync()
    {
        if (!_owner || Names.Count == 0) return null;
        string role = Selected(_role) ?? Roles.Edit;
        try
        {
            await SyncService.ShareAsync(_book, Names.Select(n => (n, role)));
            Toaster.Show($"Shared {_book.Name} with {string.Join(", ", Names)}");
            return null;
        }
        catch (SyncApiException e) { return e.Message; }
    }
}

/// <summary>Connect to NoteHawk Server: create an account, sign in, or use the recovery key.</summary>
public sealed class SyncSetupDialog : DialogShell
{
    private readonly TextBox _server = new() { FontSize = 14 };
    private readonly TextBox _user = new() { FontSize = 14, MaxLength = 32 };
    private readonly PasswordBox _password = new() { FontSize = 14 };
    private readonly PasswordBox _confirm = new() { FontSize = 14 };
    private readonly TextBox _invite = new() { FontSize = 14 };
    private readonly TextBox _recovery = new() { FontSize = 14 };
    private readonly WrapPanel _mode;
    private readonly TextBlock _check = Ui.Text("", muted: true, size: 12);
    public string? RecoveryKey { get; private set; }

    public SyncSetupDialog(bool forSharing = false)
        : base("Sync & sharing", forSharing
            ? "Sharing works through NoteHawk Server, which you (or someone in your family) run. Connect to it first."
            : "Keep your notes the same on every PC and share notebooks, through your own NoteHawk Server. Notes are encrypted on this PC before they're sent.",
            allowDelete: false, "Sign in", width: 520)
    {
        HeaderGlyph = Ic.Cloud;
        _server.Text = SyncService.Settings.Server ?? "";
        _user.Text = SyncService.Settings.Username ?? "";
        AddField("Server address", _server, "Shown on the server's web panel, like http://192.168.1.20:8686", required: true);
        var check = new Button { Style = Ui.S("LinkButton"), Content = "Check the address", HorizontalAlignment = HorizontalAlignment.Left };
        check.Click += async (_, _) => await CheckAsync();
        var checkRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, -8, 0, 12) };
        checkRow.Children.Add(check);
        checkRow.Children.Add(_check.Also(t => t.Margin = new Thickness(10, 0, 0, 0)));
        Body.Children.Add(checkRow);
        _mode = Chips(["signin", "create", "recover"], SyncService.Settings.Username != null ? "signin" : "create");
        var labels = new Dictionary<string, string> { ["signin"] = "Sign in", ["create"] = "Create an account", ["recover"] = "Forgot password" };
        foreach (var r in _mode.Children.OfType<RadioButton>())
        {
            r.Content = labels[(string)r.Tag];
            r.Checked += (_, _) => Mode();
        }
        AddField("I want to", _mode);
        AddField("Username", _user, "3 to 32 letters, numbers, dots, dashes or underscores. People share with you by this name.", required: true);
        AddField("Recovery key", _recovery, "The key NoteHawk showed when you made the account, like ABCD-EFGH-…", required: true);
        AddField("Password", _password, null, required: true);
        AddField("Type the password again", _confirm, null, required: true);
        AddField("Invite code", _invite, "From the person who runs the server (not needed if sign-up is open).");
        System.Windows.Automation.AutomationProperties.SetName(_password, "Password");
        System.Windows.Automation.AutomationProperties.SetName(_confirm, "Confirm password");
        Mode();
        Loaded += (_, _) => (_server.Text.Length == 0 ? _server : _user.Text.Length == 0 ? _user : (Control)_password).Focus();
    }

    private string ModeKey => Selected(_mode) ?? "signin";

    private void Mode()
    {
        string m = ModeKey;
        ShowField(_recovery, m == "recover");
        ShowField(_confirm, m != "signin");
        ShowField(_invite, m == "create");
        SetSaveText(m switch { "create" => "Create account", "recover" => "Set new password", _ => "Sign in" });
        ShowError(null);
    }

    private async Task CheckAsync()
    {
        _check.Text = "Checking…";
        try
        {
            var info = await SyncService.CheckServerAsync(_server.Text);
            _check.Text = $"✓ {info.Name} (version {info.Version}){(info.OpenSignup ? " · open sign-up" : " · invite-only")}";
        }
        catch (SyncApiException e) { _check.Text = e.Message; }
    }

    protected override string? TrySave()
    {
        if (_server.Text.Trim().Length == 0) return "Type the server's address.";
        if (Protocol.NormalizeUsername(_user.Text) == null) return "Usernames are 3 to 32 characters: letters, numbers, dots, dashes and underscores.";
        if (_password.Password.Length < 8) return ModeKey == "signin" ? "Type your password." : "Use at least 8 characters for your password.";
        if (ModeKey != "signin" && _password.Password != _confirm.Password) return "The two passwords don't match.";
        if (ModeKey == "recover" && SyncCrypto.ParseRecoveryKey(_recovery.Text) == null) return "That isn't a recovery key. It looks like ABCD-EFGH-… (32 letters and numbers).";
        return null;
    }

    protected override Task<string?>? SaveAsync() => SubmitAsync();

    private async Task<string?> SubmitAsync()
    {
        try
        {
            switch (ModeKey)
            {
                case "create":
                    RecoveryKey = await SyncService.ConnectAsync(_server.Text, _user.Text, _password.Password, create: true, _invite.Text);
                    break;
                case "recover":
                    await SyncService.RecoverAsync(_server.Text, _user.Text, _recovery.Text, _password.Password);
                    break;
                default:
                    await SyncService.ConnectAsync(_server.Text, _user.Text, _password.Password, create: false, null);
                    break;
            }
            SyncService.Start();
            return null;
        }
        catch (SyncApiException e) { return e.Message; }
    }

    /// <summary>Opens setup; after a new account, shows its recovery key. Returns true when connected.</summary>
    public static bool Run(bool forSharing = false)
    {
        var d = new SyncSetupDialog(forSharing);
        if (d.ShowDialog() != true) return false;
        if (d.RecoveryKey != null) new RecoveryKeyDialog(d.RecoveryKey).ShowDialog();
        Toaster.Show($"Signed in as {SyncService.Settings.Username}. Your notes are syncing.");
        return true;
    }
}

/// <summary>Shown once after creating an account: the recovery key to write down.</summary>
public sealed class RecoveryKeyDialog : DialogShell
{
    private readonly CheckBox _saved = new() { Content = "I saved my recovery key somewhere safe", Margin = new Thickness(0, 6, 0, 6) };

    public RecoveryKeyDialog(string key, string? why = null)
        : base("Save your recovery key", why ?? "If you forget your password, this key is the only way back in. The server can't reset it, because it can't read your notes.", allowDelete: false, "Done", width: 520)
    {
        HeaderGlyph = Ic.Key;
        var box = new TextBox { Text = key, IsReadOnly = true, FontSize = 18, FontFamily = new System.Windows.Media.FontFamily("Consolas"), Padding = new Thickness(12, 10, 12, 10), HorizontalContentAlignment = HorizontalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(box, "Recovery key");
        Body.Children.Add(box);
        var copy = Ui.Btn(Ic.Copy, "Copy", () => { try { Clipboard.SetText(key); Toaster.Show("Copied the recovery key"); } catch { } });
        copy.Margin = new Thickness(0, 10, 0, 10);
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        Body.Children.Add(copy);
        Body.Children.Add(_saved);
        HideCancel();
    }

    protected override string? TrySave() => _saved.IsChecked == true ? null : "Tick the box once you've saved the key (print it, or keep it in a password manager).";
}

/// <summary>The Shared page: invitations to accept, notebooks shared with you and the ones you share.</summary>
public sealed class SharedView : UserControl
{
    private readonly StackPanel _root = new();

    public SharedView()
    {
        Content = _root;
        SyncService.StatusChanged += Build;
        NoteStore.Changed += OnChanged;
        Unloaded += (_, _) => { SyncService.StatusChanged -= Build; NoteStore.Changed -= OnChanged; };
        Build();
        if (SyncService.IsConnected) Loaded += async (_, _) => { try { await SyncService.RefreshSpacesAsync(); } catch { } };
    }

    private void OnChanged(object? sender, EventArgs e) => Build();

    public void Build()
    {
        _root.Children.Clear();
        var share = Ui.Btn(Ic.Share, "Share a notebook", PickAndShare, "PrimaryButton");
        _root.Children.Add(Ui.PageHeader("Shared", "Notebooks you share and the ones shared with you, through your NoteHawk Server. End-to-end encrypted.", share));

        if (!SyncService.IsConnected)
        {
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 520 };
            sp.Children.Add(Ui.Icon(Ic.Shared, 28, "Brush.Accent").Also(i => i.HorizontalAlignment = HorizontalAlignment.Center));
            sp.Children.Add(Ui.Text("Share notebooks with family and coworkers", size: 16, weight: FontWeights.SemiBold).Also(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.Margin = new Thickness(0, 10, 0, 4); }));
            sp.Children.Add(Ui.Wrap("Sharing (and keeping your notes the same on every PC) works through NoteHawk Server, a small program you run at home or on a server. Get it from Bytehawk Servers in the Bytehawk Studio Launcher, then connect here.", muted: true).Also(t => t.TextAlignment = TextAlignment.Center));
            sp.Children.Add(Ui.Btn(Ic.Cloud, "Set up sync & sharing", () => SyncSetupDialog.Run(forSharing: true), "PrimaryButton").Also(b => { b.HorizontalAlignment = HorizontalAlignment.Center; b.Margin = new Thickness(0, 16, 0, 0); }));
            _root.Children.Add(Ui.Card(sp, new Thickness(28, 30, 28, 30)));
            return;
        }

        var invites = SyncService.Invitations.ToList();
        if (invites.Count > 0)
        {
            _root.Children.Add(Heading(Ic.Mail, "Invitations", $"{invites.Count} waiting"));
            var list = new StackPanel();
            foreach (var inv in invites) list.Children.Add(InviteRow(inv));
            _root.Children.Add(Ui.Card(list, new Thickness(10)).Also(c => c.Margin = new Thickness(0, 0, 0, 18)));
        }

        var withMe = NoteStore.Notebooks.Where(b => b.IsShared && b.Role != Roles.Owner).ToList();
        _root.Children.Add(Heading(Ic.People, "Shared with me", withMe.Count == 0 ? "" : Ui.Count(withMe.Count, "notebook")));
        _root.Children.Add(withMe.Count == 0
            ? Ui.Card(Ui.Text(invites.Count > 0 ? "Accept an invitation above and the notebook shows up here." : "Nothing yet. When someone shares a notebook with you, you'll see an invitation here.", muted: true)).Also(c => c.Margin = new Thickness(0, 0, 0, 18))
            : BookGrid(withMe));

        var byMe = NoteStore.Notebooks.Where(b => b.IsShared && b.Role == Roles.Owner).ToList();
        _root.Children.Add(Heading(Ic.Share, "Shared by me", byMe.Count == 0 ? "" : Ui.Count(byMe.Count, "notebook")));
        _root.Children.Add(byMe.Count == 0
            ? Ui.Card(Ui.Text("You haven't shared a notebook yet. Click Share a notebook, or Share on any page.", muted: true)).Also(c => c.Margin = new Thickness(0, 0, 0, 18))
            : BookGrid(byMe));

        var status = new DockPanel();
        status.Children.Add(Ui.Btn(Ic.Sync, "Sync now", () => _ = SyncService.SyncNowAsync()).Also(b => DockPanel.SetDock(b, Dock.Right)));
        status.Children.Add(Ui.Text($"Signed in as {SyncService.Settings.Username} on {SyncService.Settings.Server} · {SyncService.StatusText}" + (SyncService.LastError is string err && SyncService.State is not SyncState.Idle ? $" · {err}" : ""), muted: true, size: 12.5));
        _root.Children.Add(status.Also(s => s.Margin = new Thickness(2, 6, 0, 0)));
    }

    private static FrameworkElement Heading(string glyph, string title, string note)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 6, 0, 12) };
        row.Children.Add(Ui.Icon(glyph, 15, "Brush.Accent").Also(i => i.Margin = new Thickness(0, 0, 10, 0)));
        row.Children.Add(new TextBlock { Text = title, Style = Ui.S("CardTitle"), VerticalAlignment = VerticalAlignment.Center });
        if (note.Length > 0) row.Children.Add(Ui.Text("   " + note, muted: true, size: 12.5));
        return row;
    }

    private UIElement InviteRow(SharedSpace inv)
    {
        var dock = new DockPanel { Margin = new Thickness(8, 6, 8, 6) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(Ui.Btn(Ic.Check, "Accept", async () =>
        {
            try
            {
                var book = await SyncService.AcceptAsync(inv);
                Toaster.Show($"{book.Name} is in your notebooks", "Open", () => MainWindow.Instance?.OpenNotebook(book));
            }
            catch (Exception e) { Toaster.Show("Couldn't accept: " + e.Message); }
        }, "PrimaryButton"));
        buttons.Children.Add(Ui.Btn(Ic.Dismiss, "Decline", async () =>
        {
            try { await SyncService.DeclineAsync(inv); Toaster.Show("Invitation declined"); }
            catch (Exception e) { Toaster.Show("Couldn't decline: " + e.Message); }
        }).Also(b => b.Margin = new Thickness(8, 0, 0, 0)));
        DockPanel.SetDock(buttons, Dock.Right);
        dock.Children.Add(buttons);
        dock.Children.Add(SharingUi.Avatar(inv.Owner, 36).Also(a => { a.Margin = new Thickness(0, 0, 12, 0); DockPanel.SetDock(a, Dock.Left); }));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Ui.Text(inv.Name.Length > 0 ? inv.Name : "A notebook", size: 14.5, weight: FontWeights.SemiBold));
        text.Children.Add(Ui.Text($"{inv.Owner} invited you · {SharingUi.RoleLabel(inv.Role).ToLowerInvariant()} · {Ui.Count(inv.Members.Count(m => m.Accepted), "person")} in it", muted: true, size: 12.5));
        dock.Children.Add(text);
        return dock;
    }

    private static UIElement BookGrid(List<Notebook> books)
    {
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 0, -14, 10) };
        foreach (var book in books)
        {
            var space = SyncService.SpaceOf(book);
            var sp = new StackPanel();
            sp.Children.Add(new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = Ui.Hex(book.Color), Margin = new Thickness(0, 0, 0, 14) });
            sp.Children.Add(Ui.Text(book.Name, size: 17, weight: FontWeights.SemiBold));
            sp.Children.Add(Ui.Text(book.Role == Roles.Owner ? $"{Ui.Count(book.NoteCount, "page")} · you own it" : $"{Ui.Count(book.NoteCount, "page")} · from {book.SharedBy} · {SharingUi.RoleLabel(book.Role).ToLowerInvariant()}", muted: true, size: 12.5).Also(t => t.Margin = new Thickness(0, 4, 0, 12)));
            var people = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var m in (space?.Members ?? []).Take(6))
                people.Children.Add(SharingUi.Avatar(m.Username, 26).Also(a => { a.Margin = new Thickness(0, 0, 4, 0); a.ToolTip = $"{m.Username} · {SharingUi.RoleLabel(m.Role)}{(m.Accepted ? "" : " (invited)")}"; if (!m.Accepted) a.Opacity = 0.45; }));
            sp.Children.Add(people);
            var card = new Button { Style = Ui.S("CardButton"), Margin = new Thickness(0, 0, 14, 14), Content = new Border { Style = Ui.S("Card"), Padding = new Thickness(20, 16, 20, 16), MinHeight = 150, Child = sp } };
            card.Click += (_, _) => MainWindow.Instance?.OpenNotebook(book);
            var menu = new ContextMenu();
            menu.Items.Add(NotesView.Item(Ic.Notebook, "Open", () => MainWindow.Instance?.OpenNotebook(book)));
            menu.Items.Add(NotesView.Item(Ic.People, book.Role == Roles.Owner ? "Manage people…" : "People…", () => SharingUi.Share(book)));
            menu.Items.Add(book.Role == Roles.Owner
                ? NotesView.Item(Ic.Dismiss, "Stop sharing…", () => { if (Prompts.Confirm("Stop sharing?", $"Everyone else loses access to {book.Name}. It stays on your PCs as an ordinary notebook.", "Stop sharing")) SharingUi.StopSharing(book); }, danger: true)
                : NotesView.Item(Ic.SignOut, "Leave notebook…", () => { if (Prompts.Confirm("Leave notebook?", $"{book.Name} will be removed from your notebooks. {book.SharedBy} keeps it.", "Leave")) SharingUi.Leave(book); }, danger: true));
            card.ContextMenu = menu;
            System.Windows.Automation.AutomationProperties.SetName(card, book.Name);
            grid.Children.Add(card);
        }
        return grid;
    }

    private static void PickAndShare()
    {
        var mine = NoteStore.ActiveNotebooks.Where(b => !b.IsShared || b.Role == Roles.Owner).ToList();
        if (mine.Count == 0) { Toaster.Show("Make a notebook first."); return; }
        var current = (MainWindow.Instance?.CurrentPage as NotesView)?.Book;
        if (Prompts.AskText("Share a notebook", "Which notebook do you want to share?", "Next", current?.Name ?? mine[0].Name, "Notebook", mine.Select(b => b.Name)) is not string name) return;
        var book = mine.FirstOrDefault(b => b.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
        if (book == null) { Toaster.Show($"There's no notebook called {name}."); return; }
        SharingUi.Share(book);
    }
}

/// <summary>The Sync & sharing card on the Settings page.</summary>
public sealed class SyncCard : Border
{
    private readonly StackPanel _body = new();

    public SyncCard()
    {
        Style = Ui.S("Card");
        Margin = new Thickness(0, 0, 0, 16);
        Child = _body;
        SyncService.StatusChanged += Build;
        Unloaded += (_, _) => SyncService.StatusChanged -= Build;
        Build();
    }

    private void Build()
    {
        _body.Children.Clear();
        _body.Children.Add(Ui.CardHeader(Ic.Cloud, "Sync & sharing"));
        if (!SyncService.IsConnected)
        {
            _body.Children.Add(Ui.Wrap(SyncService.State == SyncState.SignedOut
                ? $"This PC was signed out of {SyncService.Settings.Server}. Sign in again to keep syncing."
                : "Keep your notes the same on every PC and share notebooks with other people, through your own NoteHawk Server (from Bytehawk Servers in the Bytehawk Studio Launcher). Everything is encrypted on this PC first.", muted: true));
            _body.Children.Add(Ui.Btn(Ic.Cloud, SyncService.State == SyncState.SignedOut ? "Sign in again" : "Set up sync", () => SyncSetupDialog.Run(), "PrimaryButton").Also(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 12, 0, 0); }));
            return;
        }
        var s = SyncService.Settings;
        var kv = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        kv.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        kv.ColumnDefinitions.Add(new ColumnDefinition());
        int row = 0;
        void Row(string k, string v)
        {
            kv.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            kv.Children.Add(Ui.Text(k, muted: true).Also(t => t.Margin = new Thickness(0, 3, 0, 3)).At(0, row));
            kv.Children.Add(Ui.Text(v).Also(t => t.Margin = new Thickness(0, 3, 0, 3)).At(1, row));
            row++;
        }
        Row("Server", s.Server ?? "");
        Row("Signed in as", s.Username ?? "");
        Row("Status", SyncService.StatusText + (SyncService.LastError is string e && SyncService.State is not SyncState.Idle ? " · " + e : ""));
        Row("Shared notebooks", $"{s.Spaces.Count(x => x.Accepted)}" + (SyncService.Invitations.Any() ? $" · {Ui.Count(SyncService.Invitations.Count(), "invitation")} waiting" : ""));
        _body.Children.Add(kv);
        var buttons = new WrapPanel();
        buttons.Children.Add(Ui.Btn(Ic.Sync, "Sync now", () => _ = SyncService.SyncNowAsync(), "PrimaryButton").Also(b => b.Margin = new Thickness(0, 0, 8, 8)));
        buttons.Children.Add(Ui.Btn(Ic.Key, "Change password…", ChangePassword).Also(b => b.Margin = new Thickness(0, 0, 8, 8)));
        buttons.Children.Add(Ui.Btn(Ic.SignOut, "Sign out of sync…", async () =>
        {
            if (!Prompts.Confirm("Sign out of sync?", "Your notes stay on this PC but stop syncing. Notebooks other people shared with you are removed from this PC (they keep them).", "Sign out")) return;
            await SyncService.SignOutAsync();
            Toaster.Show("Signed out of sync");
        }).Also(b => b.Margin = new Thickness(0, 0, 8, 8)));
        _body.Children.Add(buttons);
    }

    private static void ChangePassword() => new ChangePasswordDialog().ShowDialog();
}

public sealed class ChangePasswordDialog : DialogShell
{
    private readonly PasswordBox _current = new() { FontSize = 14 };
    private readonly PasswordBox _next = new() { FontSize = 14 };
    private readonly PasswordBox _again = new() { FontSize = 14 };

    public ChangePasswordDialog() : base("Change sync password", "Your other PCs will need to sign in again with the new password. Your recovery key keeps working.", allowDelete: false, "Change password", width: 460)
    {
        HeaderGlyph = Ic.Key;
        AddField("Current password", _current, required: true);
        AddField("New password", _next, "At least 8 characters.", required: true);
        AddField("New password again", _again, required: true);
    }

    protected override string? TrySave()
    {
        if (_current.Password.Length == 0) return "Type your current password.";
        if (_next.Password.Length < 8) return "Use at least 8 characters for the new password.";
        return _next.Password != _again.Password ? "The new passwords don't match." : null;
    }

    protected override Task<string?>? SaveAsync() => SubmitAsync();

    private async Task<string?> SubmitAsync()
    {
        try
        {
            await SyncService.ChangePasswordAsync(_current.Password, _next.Password);
            Toaster.Show("Password changed");
            return null;
        }
        catch (SyncApiException e) { return e.Message; }
    }
}
