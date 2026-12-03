using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>Settings: appearance, page style, sync, security, backups, shortcuts, reminders, TaskHawk and your notes.</summary>
public sealed class SettingsView : UserControl
{
    public SettingsView()
    {
        var root = new StackPanel { MaxWidth = 880, HorizontalAlignment = HorizontalAlignment.Left };
        root.Children.Add(new TextBlock { Text = "Settings", Style = Ui.S("PageTitle") });
        root.Children.Add(new TextBlock { Text = "Appearance, page style, sync and sharing, security, backups, shortcuts, reminders, TaskHawk and your notes.", Style = Ui.S("Muted"), FontSize = 14, Margin = new Thickness(0, 4, 0, 22) });

        // Appearance
        var look = new StackPanel();
        look.Children.Add(Ui.CardHeader(Ic.Brush, "Appearance"));
        look.Children.Add(Ui.Text("Theme", weight: FontWeights.SemiBold).Also(t => t.Margin = new Thickness(0, 0, 0, 8)));
        var chips = new WrapPanel();
        foreach (var (mode, label) in new[] { (AppTheme.System, "Match Windows"), (AppTheme.Light, "Light"), (AppTheme.Dark, "Dark") })
        {
            var chip = new RadioButton { Content = label, GroupName = "theme", Style = Ui.S("ChipRadio"), IsChecked = App.Settings.Theme == mode };
            System.Windows.Automation.AutomationProperties.SetName(chip, label);
            chip.Checked += (_, _) => { if (App.Settings.Theme != mode) App.SetThemePreference(mode); };
            chips.Children.Add(chip);
        }
        look.Children.Add(chips);
        look.Children.Add(Ui.Wrap("Match Windows follows the light or dark setting in Windows Settings › Personalization › Colors.", muted: true, size: 12.5).Also(t => t.Margin = new Thickness(0, 8, 0, 0)));
        root.Children.Add(Ui.Card(look).Also(c => c.Margin = new Thickness(0, 0, 0, 16)));

        // Page style
        root.Children.Add(new PageStyleCard());

        // Sync & sharing
        root.Children.Add(new SyncCard());

        // Password-protected sections
        root.Children.Add(new SecurityCard());

        // Backups and export
        root.Children.Add(new BackupsCard());

        // Keyboard shortcuts
        var keys = new StackPanel();
        keys.Children.Add(Ui.CardHeader(Ic.Keyboard, "Keyboard shortcuts"));
        keys.Children.Add(Ui.Wrap($"See every shortcut and change the app's own (new page, search, journal, sync and more). Open the list any time with {Shortcuts.Display(Shortcuts.KeysFor("shortcuts"))}.", muted: true));
        var quick = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 12, 0, 4) };
        foreach (var id in new[] { "new-note", "search", "journal", "find", "print", "lock" })
            if (Shortcuts.Find(id) is { } def)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 16, 3) };
                row.Children.Add(Ui.Chip(Shortcuts.Display(Shortcuts.KeysFor(id))).Also(c => DockPanel.SetDock(c, Dock.Right)));
                row.Children.Add(Ui.Text(def.Label, muted: true).Also(t => t.TextTrimming = TextTrimming.CharacterEllipsis));
                quick.Children.Add(row);
            }
        keys.Children.Add(quick);
        keys.Children.Add(Ui.Btn(Ic.Keyboard, "See and change shortcuts…", ShortcutsDialog.Open, "PrimaryButton").Also(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 10, 0, 0); }));
        root.Children.Add(Ui.Card(keys).Also(c => c.Margin = new Thickness(0, 0, 0, 16)));

        // Import
        var imp = new StackPanel();
        imp.Children.Add(Ui.CardHeader(Ic.Import, "Import"));
        imp.Children.Add(Ui.Wrap("Bring in notes from other apps, with their formatting, checklists and pictures. Put them in a new notebook or one you have. You can also drag files onto the NoteHawk window.", muted: true));
        var sources = new StackPanel { Margin = new Thickness(0, 12, 0, 4) };
        foreach (var (glyph, title, what) in new[]
        {
            (Ic.Import, "Evernote (.enex)", "In Evernote, right-click a notebook › Export notebook. Each .enex file becomes a section, with tags and dates."),
            (Ic.Notebook, "OneNote", "In OneNote, choose File › Export and save a page or section as a Word document (.docx) or single-file web page (.mht)."),
            (Ic.Document, "Word and web pages", ".docx, .mht, .html and .htm files become one page each."),
        })
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            row.Children.Add(Ui.Icon(glyph, 15, "Brush.Accent").Also(i => { i.Margin = new Thickness(0, 2, 10, 0); i.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(i, Dock.Left); }));
            var t = new StackPanel();
            t.Children.Add(Ui.Text(title, weight: FontWeights.SemiBold));
            t.Children.Add(Ui.Wrap(what, muted: true, size: 12.5));
            row.Children.Add(t);
            sources.Children.Add(row);
        }
        imp.Children.Add(sources);
        imp.Children.Add(Ui.Btn(Ic.Import, "Import…", () => ImportDialog.Run(), "PrimaryButton").Also(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 10, 0, 0); }));
        root.Children.Add(Ui.Card(imp).Also(c => c.Margin = new Thickness(0, 0, 0, 16)));

        // Reminders and Trash
        var keep = new StackPanel();
        keep.Children.Add(Ui.CardHeader(Ic.Alert, "Reminders and Trash"));
        var remind = new CheckBox { Content = "Pop up reminders for pages (the bell on a page)", IsChecked = App.Settings.Reminders, Margin = new Thickness(0, 0, 0, 14) };
        remind.Checked += (_, _) => { App.Settings.Reminders = true; App.Settings.Save(); Reminders.Check(); };
        remind.Unchecked += (_, _) => { App.Settings.Reminders = false; App.Settings.Save(); };
        keep.Children.Add(remind);
        keep.Children.Add(Ui.Text("Empty the Trash automatically after", weight: FontWeights.SemiBold).Also(t => t.Margin = new Thickness(0, 0, 0, 8)));
        var days = new WrapPanel();
        foreach (var (d, label) in new[] { (7, "7 days"), (30, "30 days"), (90, "90 days"), (0, "Never") })
        {
            var chip = new RadioButton { Content = label, GroupName = "trashdays-settings", Style = Ui.S("ChipRadio"), IsChecked = App.Settings.TrashDays == d };
            int n = d;
            chip.Checked += (_, _) => { App.Settings.TrashDays = n; App.Settings.Save(); NoteStore.PurgeTrash(); };
            days.Children.Add(chip);
        }
        keep.Children.Add(days);
        keep.Children.Add(Ui.Wrap($"A version of each page is kept every {PageHistory.Gap.TotalMinutes:0} minutes while you edit it (up to {PageHistory.MaxVersions}). Open it from the history button above a page.", muted: true, size: 12.5).Also(t => t.Margin = new Thickness(0, 10, 0, 0)));
        root.Children.Add(Ui.Card(keep).Also(c => c.Margin = new Thickness(0, 0, 0, 16)));

        // TaskHawk
        root.Children.Add(new TaskHawkCard());

        // Your notes
        var data = new StackPanel();
        data.Children.Add(Ui.CardHeader(Ic.Folder, "Your notes"));
        int notes = NoteStore.AllNotes.Count();
        data.Children.Add(Ui.Wrap($"{NoteStore.Notebooks.Count} notebooks and {notes} notes, saved automatically on this PC in:", lineHeight: 21));
        var path = new TextBox { Text = AppSettings.Root, IsReadOnly = true, Margin = new Thickness(0, 8, 0, 10), FontFamily = new System.Windows.Media.FontFamily("Consolas") };
        data.Children.Add(path);
        var open = new Button { Style = Ui.S("GhostButton"), HorizontalAlignment = HorizontalAlignment.Left };
        open.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Icon(Ic.Folder, 14).Also(i => i.Margin = new Thickness(0, 0, 8, 0)), new TextBlock { Text = "Open folder" } } };
        open.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppSettings.Root}\"") { UseShellExecute = true }); }
            catch (Exception ex) { Toaster.Show("Couldn't open the folder: " + ex.Message); }
        };
        data.Children.Add(open);
        data.Children.Add(Ui.Wrap("notes.json holds every notebook; notes.json.bak is the version before the last save. Pictures are in the images folder and attached files in the attachments folder. To export, right-click a notebook, section or page and choose Word or PDF.", muted: true, size: 12.5).Also(t => t.Margin = new Thickness(0, 10, 0, 0)));
        root.Children.Add(Ui.Card(data).Also(c => c.Margin = new Thickness(0, 0, 0, 16)));

        root.Children.Add(Ui.Text($"NoteHawk {App.VersionText}  ·  © 2026 Bytehawk Studio", muted: true, size: 12));
        Content = root;
    }
}

/// <summary>Settings › Page style: the font, size, spacing, width and paper new and existing pages use.</summary>
public sealed class PageStyleCard : Border
{
    private static readonly string[] Fonts = ["Segoe UI", "Aptos", "Calibri", "Arial", "Verdana", "Georgia", "Cambria", "Times New Roman", "Consolas"];
    private readonly Border _preview = new() { CornerRadius = new CornerRadius(10), Padding = new Thickness(18, 14, 18, 14), Margin = new Thickness(0, 14, 0, 0), BorderThickness = new Thickness(1) };

    public PageStyleCard()
    {
        Style = Ui.S("Card");
        Margin = new Thickness(0, 0, 0, 16);
        var body = new StackPanel();
        body.Children.Add(Ui.CardHeader(Ic.TextFont, "Page style"));
        body.Children.Add(Ui.Wrap("How every page looks while you write. This changes the default look, not text you've formatted yourself.", muted: true));

        body.Children.Add(Label("Font"));
        var font = new ComboBox { Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
        var installed = System.Windows.Media.Fonts.SystemFontFamilies.Select(f => f.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Fonts.Where(f => installed.Contains(f) || f == "Segoe UI"))
            font.Items.Add(new ComboBoxItem { Content = f, FontFamily = new System.Windows.Media.FontFamily(f), Tag = f });
        if (!Fonts.Contains(App.Settings.EditorFont)) font.Items.Add(new ComboBoxItem { Content = App.Settings.EditorFont, Tag = App.Settings.EditorFont });
        font.SelectedItem = font.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == App.Settings.EditorFont);
        font.SelectionChanged += (_, _) => { if (font.SelectedItem is ComboBoxItem { Tag: string f }) Set(() => App.Settings.EditorFont = f); };
        System.Windows.Automation.AutomationProperties.SetName(font, "Font");
        body.Children.Add(font);

        body.Children.Add(Label("Size"));
        body.Children.Add(Chips("pagesize", new[] { (13.0, "Small"), (15.0, "Medium"), (17.0, "Large"), (20.0, "Extra large") }, App.Settings.EditorFontSize, v => App.Settings.EditorFontSize = v));
        body.Children.Add(Label("Line spacing"));
        body.Children.Add(Chips("linespacing", new[] { ("compact", "Compact"), ("normal", "Normal"), ("relaxed", "Relaxed") }, App.Settings.LineSpacing, v => App.Settings.LineSpacing = v));
        body.Children.Add(Label("Page width"));
        body.Children.Add(Chips("pagewidth", new[] { ("normal", "Normal"), ("wide", "Wide"), ("full", "Full window") }, App.Settings.PageWidth, v => App.Settings.PageWidth = v));
        body.Children.Add(Label("Paper"));
        body.Children.Add(Chips("paper", new[] { ("plain", "Plain"), ("lined", "Lined"), ("grid", "Grid") }, App.Settings.PagePaper, v => App.Settings.PagePaper = v));

        var spell = new CheckBox { Content = "Check spelling as I type (right-click a word for suggestions)", IsChecked = App.Settings.SpellCheck, Margin = new Thickness(0, 16, 0, 0) };
        spell.Checked += (_, _) => Set(() => App.Settings.SpellCheck = true);
        spell.Unchecked += (_, _) => Set(() => App.Settings.SpellCheck = false);
        body.Children.Add(spell);

        _preview.SetResourceReference(BorderBrushProperty, "Brush.Border");
        body.Children.Add(_preview);
        var reset = new Button { Style = Ui.S("LinkButton"), Content = "Back to the standard look", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        reset.Click += (_, _) =>
        {
            App.Settings.EditorFont = "Segoe UI"; App.Settings.EditorFontSize = 15; App.Settings.LineSpacing = "normal";
            App.Settings.PageWidth = "normal"; App.Settings.PagePaper = "plain"; App.Settings.SpellCheck = true;
            App.Settings.Save();
            NoteEditor.RaisePageStyleChanged();
            if (Parent is Panel p) p.Children[p.Children.IndexOf(this)] = new PageStyleCard();
        };
        body.Children.Add(reset);
        Child = body;
        UpdatePreview();
    }

    private static TextBlock Label(string text) => Ui.Text(text, weight: FontWeights.SemiBold).Also(t => t.Margin = new Thickness(0, 14, 0, 8));

    private WrapPanel Chips<T>(string group, IEnumerable<(T Value, string Label)> options, T current, Action<T> set)
    {
        var wrap = new WrapPanel();
        foreach (var (value, label) in options)
        {
            var chip = new RadioButton { Content = label, GroupName = group, Style = Ui.S("ChipRadio"), IsChecked = EqualityComparer<T>.Default.Equals(value, current) };
            var v = value;
            chip.Checked += (_, _) => Set(() => set(v));
            System.Windows.Automation.AutomationProperties.SetName(chip, label);
            wrap.Children.Add(chip);
        }
        return wrap;
    }

    private void Set(Action change)
    {
        change();
        App.Settings.Save();
        NoteEditor.RaisePageStyleChanged();
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        double size = App.Settings.EditorFontSize;
        var text = new TextBlock
        {
            Text = "The quick brown fox jumps over the lazy dog. Meeting notes, recipes and ideas will look like this.",
            FontFamily = new System.Windows.Media.FontFamily(App.Settings.EditorFont),
            FontSize = size,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = NoteEditor.LineHeight,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
        var grid = new Grid();
        grid.SetResourceReference(Panel.BackgroundProperty, "Brush.Paper");
        grid.Children.Add(new Border { Background = NoteEditor.Paper(App.Settings.PagePaper, NoteEditor.LineHeight) });
        grid.Children.Add(text);
        _preview.Child = grid;
        _preview.SetResourceReference(BackgroundProperty, "Brush.Paper");
    }
}
