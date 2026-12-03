using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>Settings: appearance (working), where notes are saved, and what's coming.</summary>
public sealed class SettingsView : UserControl
{
    public SettingsView()
    {
        var root = new StackPanel { MaxWidth = 880, HorizontalAlignment = HorizontalAlignment.Left };
        root.Children.Add(new TextBlock { Text = "Settings", Style = Ui.S("PageTitle") });
        root.Children.Add(new TextBlock { Text = "Appearance, sync and sharing, reminders, the Trash, TaskHawk and your notes.", Style = Ui.S("Muted"), FontSize = 14, Margin = new Thickness(0, 4, 0, 22) });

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

        // Sync & sharing
        root.Children.Add(new SyncCard());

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
        var import = new Button { Style = Ui.S("GhostButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(10, 0, 0, 0) };
        import.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Icon(Ic.Import, 14).Also(i => i.Margin = new Thickness(0, 0, 8, 0)), new TextBlock { Text = "Import from Evernote, OneNote or Word…" } } };
        import.Click += (_, _) => ImportDialog.Run();
        data.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { open, import } });
        data.Children.Add(Ui.Wrap("notes.json holds every notebook; notes.json.bak is the version before the last save. Pictures are kept in the images folder. To export, right-click a notebook, section or page and choose Word or PDF.", muted: true, size: 12.5).Also(t => t.Margin = new Thickness(0, 10, 0, 0)));
        root.Children.Add(Ui.Card(data).Also(c => c.Margin = new Thickness(0, 0, 0, 16)));

        // Coming soon
        var soon = new StackPanel();
        soon.Children.Add(Ui.CardHeader(Ic.Sparkle, "Coming soon", "COMING SOON"));
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        foreach (var f in ModuleCatalog.Settings.Features.Skip(2))
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 14, 4) };
            row.Children.Add(Ui.Icon(Ic.Check, 11, "Brush.Accent").Also(i => { i.Margin = new Thickness(0, 3, 9, 0); i.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(i, Dock.Left); }));
            row.Children.Add(Ui.Wrap(f));
            grid.Children.Add(row);
        }
        soon.Children.Add(grid);
        root.Children.Add(Ui.Card(soon).Also(c => c.Margin = new Thickness(0, 0, 0, 16)));

        root.Children.Add(Ui.Text($"NoteHawk {App.VersionText}  ·  © 2026 Bytehawk Studio", muted: true, size: 12));
        Content = root;
    }
}
