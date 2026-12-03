using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>Settings › Security: password-protected sections.</summary>
public sealed class SecurityCard : Border
{
    private readonly StackPanel _body = new();

    public SecurityCard()
    {
        Style = Ui.S("Card");
        Margin = new Thickness(0, 0, 0, 16);
        Child = _body;
        Build();
        EventHandler rebuild = (_, _) => Dispatcher.BeginInvoke(Build);
        Loaded += (_, _) => SectionLocks.Changed += rebuild;
        Unloaded += (_, _) => SectionLocks.Changed -= rebuild;
    }

    private void Build()
    {
        _body.Children.Clear();
        _body.Children.Add(Ui.CardHeader(Ic.ShieldLock, "Password-protected sections"));
        _body.Children.Add(Ui.Wrap("Like OneNote, you can put a password on any section: right-click its tab and choose Password protect this section. "
            + "Its pages are encrypted (AES-256) on this PC, in backups and on your NoteHawk Server, and stay hidden, even from search, until you type the password.", muted: true));
        var sections = SectionLocks.ProtectedSections().ToList();
        if (sections.Count > 0)
        {
            var list = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            foreach (var s in sections)
            {
                var book = NoteStore.BookOf(s);
                bool open = SectionLocks.IsOpen(s);
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var state = Ui.Chip(open ? "Open" : "Locked", open ? Ic.ShieldLock : Ic.Lock);
                DockPanel.SetDock(state, Dock.Right);
                row.Children.Add(state);
                row.Children.Add(Ui.Icon(Ic.Section, 14, "Brush.TextMuted").Also(i => { i.Margin = new Thickness(0, 0, 8, 0); DockPanel.SetDock(i, Dock.Left); }));
                row.Children.Add(Ui.Text($"{book?.Name} › {s.Name}").Also(t => t.TextTrimming = TextTrimming.CharacterEllipsis));
                list.Children.Add(row);
            }
            _body.Children.Add(list);
        }
        _body.Children.Add(Ui.Text("Lock open sections again after", weight: FontWeights.SemiBold).Also(t => t.Margin = new Thickness(0, 14, 0, 8)));
        var chips = new WrapPanel();
        foreach (var (m, label) in new[] { (1, "1 minute"), (5, "5 minutes"), (10, "10 minutes"), (30, "30 minutes"), (0, "Never") })
        {
            var chip = new RadioButton { Content = label, GroupName = "sectionlock", Style = Ui.S("ChipRadio"), IsChecked = App.Settings.SectionLockMinutes == m };
            int minutes = m;
            chip.Checked += (_, _) => { App.Settings.SectionLockMinutes = minutes; App.Settings.Save(); };
            chips.Children.Add(chip);
        }
        _body.Children.Add(chips);
        _body.Children.Add(Ui.Wrap("…without using NoteHawk.", muted: true, size: 12.5).Also(t => t.Margin = new Thickness(0, 2, 0, 0)));
        var leave = new CheckBox { Content = "Also lock them when I switch to another app", IsChecked = App.Settings.LockOnLeave, Margin = new Thickness(0, 12, 0, 0) };
        leave.Checked += (_, _) => { App.Settings.LockOnLeave = true; App.Settings.Save(); };
        leave.Unchecked += (_, _) => { App.Settings.LockOnLeave = false; App.Settings.Save(); };
        _body.Children.Add(leave);
        var buttons = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        var lockAll = Ui.Btn(Ic.Lock, $"Lock all now ({Shortcuts.Display(Shortcuts.KeysFor("lock"))})", () => SectionLocks.LockAll(announce: true), "PrimaryButton");
        lockAll.IsEnabled = SectionLocks.AnyOpen;
        buttons.Children.Add(lockAll);
        _body.Children.Add(buttons);
    }
}

/// <summary>Settings › Backups and export.</summary>
public sealed class BackupsCard : Border
{
    private readonly StackPanel _body = new();

    public BackupsCard()
    {
        Style = Ui.S("Card");
        Margin = new Thickness(0, 0, 0, 16);
        Child = _body;
        Build();
    }

    private void Build()
    {
        _body.Children.Clear();
        _body.Children.Add(Ui.CardHeader(Ic.Archive, "Backups and export"));
        var auto = new CheckBox { Content = "Back up automatically once a day", IsChecked = App.Settings.AutoBackup, Margin = new Thickness(0, 0, 0, 10) };
        auto.Checked += (_, _) => { App.Settings.AutoBackup = true; App.Settings.Save(); Backups.BackUpIfDue(); Build(); };
        auto.Unchecked += (_, _) => { App.Settings.AutoBackup = false; App.Settings.Save(); };
        _body.Children.Add(auto);
        var keep = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        keep.Children.Add(Ui.Text("Keep the newest", muted: true).Also(t => { t.Margin = new Thickness(0, 0, 10, 0); t.VerticalAlignment = VerticalAlignment.Center; }));
        foreach (var n in new[] { 7, 14, 30 })
        {
            var chip = new RadioButton { Content = $"{n} backups", GroupName = "keepbackups", Style = Ui.S("ChipRadio"), IsChecked = App.Settings.BackupsToKeep == n };
            int count = n;
            chip.Checked += (_, _) => { App.Settings.BackupsToKeep = count; App.Settings.Save(); Backups.Prune(); Build(); };
            keep.Children.Add(chip);
        }
        _body.Children.Add(keep);
        var list = Backups.List();
        _body.Children.Add(Ui.Wrap(list.Count == 0
            ? "No backups yet."
            : $"{Ui.Count(list.Count, "backup")} · newest {CalendarView.Friendly(list[0].When)} · {Attachments.Size(list.Sum(b => b.Size))} in all", muted: true, size: 12.5));
        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(Ui.Btn(Ic.Archive, "Back up now", () =>
        {
            try { Mouse.OverrideCursor = Cursors.Wait; Backups.Create("Backed up by hand"); Toaster.Show("Backed up"); }
            catch (Exception e) { Toaster.Show("Couldn't back up: " + e.Message); }
            finally { Mouse.OverrideCursor = null; }
            Build();
        }, "PrimaryButton").Also(b => b.Margin = new Thickness(0, 0, 8, 8)));
        buttons.Children.Add(Ui.Btn(Ic.Restore, "Restore a backup…", () => { if (new RestoreDialog().ShowDialog() == true) Build(); }).Also(b => b.Margin = new Thickness(0, 0, 8, 8)));
        buttons.Children.Add(Ui.Btn(Ic.Zip, "Export everything (.zip)…", ExportZip).Also(b => b.Margin = new Thickness(0, 0, 8, 8)));
        buttons.Children.Add(Ui.Btn(Ic.Folder, "Open backups folder", () =>
        {
            System.IO.Directory.CreateDirectory(Backups.Folder);
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Backups.Folder}\"") { UseShellExecute = true }); } catch { }
        }).Also(b => b.Margin = new Thickness(0, 0, 8, 8)));
        _body.Children.Add(buttons);
        _body.Children.Add(Ui.Text("All notes as one document", weight: FontWeights.SemiBold).Also(t => t.Margin = new Thickness(0, 6, 0, 8)));
        var export = new WrapPanel();
        IReadOnlyList<Note> All() => NoteStore.AllNotes.Select(x => x.Note).ToList();
        export.Children.Add(Ui.Btn(Ic.Document, "Word…", () => ExportUi.Run(All(), "NoteHawk notes", pdf: false)).Also(b => b.Margin = new Thickness(0, 0, 8, 8)));
        export.Children.Add(Ui.Btn(Ic.Pdf, "PDF…", () => ExportUi.Run(All(), "NoteHawk notes", pdf: true)).Also(b => b.Margin = new Thickness(0, 0, 8, 8)));
        export.Children.Add(Ui.Btn(Ic.Print, "Print everything…", () => PrintUi.Preview(All(), "All notes")).Also(b => b.Margin = new Thickness(0, 0, 8, 8)));
        _body.Children.Add(export);
    }

    private static void ExportZip()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = $"NoteHawk-{DateTime.Now:yyyy-MM-dd}.zip", Filter = "Zip file|*.zip", Title = "Export everything" };
        if (dlg.ShowDialog() != true) return;
        try { Mouse.OverrideCursor = Cursors.Wait; Backups.Create("Exported", dlg.FileName); }
        finally { Mouse.OverrideCursor = null; }
        Toaster.Show("Exported to " + System.IO.Path.GetFileName(dlg.FileName));
    }
}

/// <summary>Pick a backup (or a .zip you exported) and put it back.</summary>
public sealed class RestoreDialog : DialogShell
{
    private readonly StackPanel _list = new();
    private string? _picked;

    public RestoreDialog()
        : base("Restore a backup", "Your notebooks, scratch pad and page history are replaced with the backup's. NoteHawk backs up what you have now first, so you can undo this.", allowDelete: false, "Restore", width: 560)
    {
        HeaderGlyph = Ic.Restore;
        var scroller = new ScrollViewer { Content = _list, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AddField("Backups", scroller);
        var other = new Button { Style = Ui.S("LinkButton"), Content = "Choose a .zip file…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, -6, 0, 12) };
        other.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "NoteHawk backup|*.zip", Title = "Choose a backup" };
            if (dlg.ShowDialog() == true) { _picked = dlg.FileName; Build(); }
        };
        Body.Children.Add(other);
        Build();
    }

    private void Build()
    {
        _list.Children.Clear();
        var list = Backups.List();
        if (_picked != null && list.All(b => b.Path != _picked) && Backups.Read(_picked) is { } extra) list.Insert(0, extra);
        _picked ??= list.FirstOrDefault()?.Path;
        if (list.Count == 0) _list.Children.Add(Ui.Text("No backups yet.", muted: true));
        foreach (var b in list)
        {
            var sp = new StackPanel();
            sp.Children.Add(Ui.Text(b.When.ToString("dddd, MMMM d, yyyy · h:mm tt", System.Globalization.CultureInfo.GetCultureInfo("en-US")), size: 13.5, weight: FontWeights.SemiBold));
            sp.Children.Add(Ui.Text($"{(b.Note.Length > 0 ? b.Note + " · " : "")}{Ui.Count(b.Pages, "page")} · {Attachments.Size(b.Size)}", muted: true, size: 12));
            var pad = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 7), Child = sp };
            if (b.Path == _picked) pad.SetResourceReference(Border.BackgroundProperty, "Brush.AccentSoft");
            var row = new Button { Style = Ui.S("RowButton"), Content = pad, BorderThickness = new Thickness(0) };
            string path = b.Path;
            row.Click += (_, _) => { _picked = path; Build(); };
            _list.Children.Add(row);
        }
    }

    protected override string? TrySave() => _picked == null ? "Pick a backup." : null;

    protected override Task<string?>? SaveAsync() => Task.FromResult(DoRestore());

    private string? DoRestore()
    {
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            Backups.Restore(_picked!);
            MainWindow.Instance?.GoTo("home", force: true);
            Toaster.Show("Restored the backup");
            return null;
        }
        catch (Exception e) { return "Couldn't restore it: " + e.Message; }
        finally { Mouse.OverrideCursor = null; }
    }
}

/// <summary>Every keyboard shortcut; click one of the app's to change its keys.</summary>
public sealed class ShortcutsDialog : DialogShell
{
    private readonly TextBox _search = new() { FontSize = 14 };
    private readonly StackPanel _list = new();
    private string? _capturing;

    public ShortcutsDialog()
        : base("Keyboard shortcuts", "Click the keys of an app shortcut to change them. Editing shortcuts can't be changed.", allowDelete: false, "Done", width: 620)
    {
        HeaderGlyph = Ic.Keyboard;
        HideCancel();
        Body.Children.Add(Ui.HintBox(_search, "Search shortcuts").Also(h => h.Margin = new Thickness(0, 0, 0, 12)));
        Body.Children.Add(new ScrollViewer { Content = _list, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var reset = new Button { Style = Ui.S("LinkButton"), Content = "Reset all to the defaults", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        reset.Click += (_, _) => { Shortcuts.ResetAll(); Build(); };
        Body.Children.Add(reset);
        _search.TextChanged += (_, _) => Build();
        PreviewKeyDown += Capture;
        Build();
    }

    public static void Open() => new ShortcutsDialog().ShowDialog();

    private void Build()
    {
        _list.Children.Clear();
        string q = _search.Text.Trim();
        foreach (var group in Shortcuts.All.Where(s => q.Length == 0 || s.Label.Contains(q, StringComparison.CurrentCultureIgnoreCase) || Shortcuts.Display(s.Keys).Contains(q, StringComparison.CurrentCultureIgnoreCase)).GroupBy(s => s.Group))
        {
            _list.Children.Add(new TextBlock { Text = group.Key.ToUpperInvariant(), Style = Ui.S("SectionLabel"), Margin = new Thickness(2, 10, 0, 4) });
            foreach (var s in group) _list.Children.Add(Row(s));
        }
    }

    private UIElement Row(ShortcutDef s)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        string keys = s.Changeable ? Shortcuts.KeysFor(s.Id) : s.Keys;
        bool changed = s.Changeable && App.Settings.Shortcuts.ContainsKey(s.Id);
        FrameworkElement keyView;
        if (s.Changeable)
        {
            var b = new Button { Style = Ui.S("GhostButton"), MinWidth = 150, Padding = new Thickness(10, 4, 10, 4), Content = _capturing == s.Id ? "Press the new keys…" : Shortcuts.Display(keys), ToolTip = "Click, then press the keys you want (Esc to cancel, Backspace for the default)" };
            b.Click += (_, _) => { _capturing = s.Id; Build(); };
            System.Windows.Automation.AutomationProperties.SetName(b, $"{s.Label}: {Shortcuts.Display(keys)}");
            keyView = b;
        }
        else keyView = Ui.Text(Shortcuts.Display(keys), muted: true).Also(t => { t.MinWidth = 150; t.TextAlignment = TextAlignment.Center; t.FontFamily = new System.Windows.Media.FontFamily("Segoe UI Semibold"); });
        DockPanel.SetDock(keyView, Dock.Right);
        row.Children.Add(keyView);
        row.Children.Add(Ui.Text(s.Label + (changed ? "  (changed)" : "")).Also(t => t.VerticalAlignment = VerticalAlignment.Center));
        return row;
    }

    private void Capture(object sender, KeyEventArgs e)
    {
        if (_capturing == null) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        string id = _capturing;
        if (key == Key.Escape) { _capturing = null; ShowError(null); Build(); return; }
        if (key == Key.Back) { Shortcuts.Set(id, null); _capturing = null; ShowError(null); Build(); return; }
        if (Shortcuts.FromPress(key, Keyboard.Modifiers) is not string keys) return; // still waiting for the main key
        if (Shortcuts.UsedBy(keys, id) is { } other) { ShowError($"{Shortcuts.Display(keys)} is already used for {other.Label}."); return; }
        Shortcuts.Set(id, keys);
        _capturing = null;
        ShowError(null);
        Build();
    }

    protected override string? TrySave() => null;
}
