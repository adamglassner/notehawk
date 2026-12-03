using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>The template gallery: built-in templates and your own, with a preview, "Use template" and section defaults.</summary>
public sealed class TemplatesView : UserControl
{
    private readonly WrapPanel _filters = new() { Margin = new Thickness(0, 0, 0, 16) };
    private readonly UniformGrid _cards = new() { Columns = 2, Margin = new Thickness(0, 0, -12, 0) };
    private readonly ContentControl _detail = new();
    private string _category = "All";
    public NoteTemplate? Selected { get; private set; }

    public TemplatesView()
    {
        var root = new StackPanel();
        var fromPage = Ui.Btn(Ic.Save, "Save a page as a template", () =>
        {
            if (NoteStore.ActiveNotes.OrderByDescending(x => x.Note.Edited).FirstOrDefault().Note is { } recent)
                Toaster.Show("Open the page, then choose Save as template from its ··· menu.", "Open " + Short(recent.DisplayTitle), () => MainWindow.Instance?.OpenNote(recent));
            else Toaster.Show("Make a page first, then choose Save as template from its ··· menu.");
        });
        root.Children.Add(Ui.PageHeader("Templates", "Start pages from a template: meeting notes, journals, plans and more. Save any page as your own template.", fromPage));
        root.Children.Add(_filters);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 340 });
        grid.Children.Add(_cards);
        grid.Children.Add(_detail.At(1).Also(d => d.Margin = new Thickness(24, 0, 0, 0)));
        root.Children.Add(grid);
        Content = root;
        NoteStore.Changed += OnChanged;
        Unloaded += (_, _) => NoteStore.Changed -= OnChanged;
        Refresh();
    }

    private static string Short(string s) => s.Length > 24 ? s[..24] + "…" : s;

    private void OnChanged(object? sender, EventArgs e) => Refresh();

    public void Refresh()
    {
        _filters.Children.Clear();
        foreach (var cat in TemplateStore.Categories.Prepend("All"))
        {
            int n = cat == "All" ? TemplateStore.All.Count() : TemplateStore.All.Count(t => t.Category == cat);
            if (n == 0 && cat == "Mine") n = 0;
            var chip = new RadioButton { Content = cat == "Mine" ? $"My templates ({n})" : cat, GroupName = "tcat", Style = Ui.S("ChipRadio"), IsChecked = cat == _category, Margin = new Thickness(0, 0, 8, 0) };
            string c = cat;
            chip.Checked += (_, _) => { _category = c; Refresh(); };
            _filters.Children.Add(chip);
        }
        var list = TemplateStore.All.Where(t => _category == "All" || t.Category == _category).ToList();
        if (Selected != null && !TemplateStore.All.Contains(Selected)) Selected = null;
        Selected ??= list.FirstOrDefault();
        _cards.Children.Clear();
        foreach (var t in list) _cards.Children.Add(Card(t));
        if (list.Count == 0)
            _cards.Children.Add(Ui.EmptyState(Ic.Template, "No templates of your own yet", "Open any page and choose Save as template from its ··· menu. It shows up here."));
        ShowDetail();
    }

    private UIElement Card(NoteTemplate t)
    {
        var sp = new StackPanel();
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var badge = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(10), Background = Ui.Hex(t.Color), Child = Ui.Icon(t.Glyph.Length > 0 ? t.Glyph : Ic.Template, 17).Also(i => { i.Foreground = System.Windows.Media.Brushes.White; i.HorizontalAlignment = HorizontalAlignment.Center; }) };
        DockPanel.SetDock(badge, Dock.Left);
        top.Children.Add(badge);
        if (!t.BuiltIn) top.Children.Add(Ui.Pill("MINE").Also(p => { DockPanel.SetDock(p, Dock.Right); p.VerticalAlignment = VerticalAlignment.Top; }));
        var names = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(Ui.Wrap(t.Name, size: 15).Also(w => w.FontWeight = FontWeights.SemiBold));
        names.Children.Add(Ui.Text(t.Category == "Mine" ? "My template" : t.Category, muted: true, size: 12));
        top.Children.Add(names);
        sp.Children.Add(top);
        sp.Children.Add(Ui.Wrap(t.Description.Length > 0 ? t.Description : "Your saved page.", muted: true, size: 12.5).Also(w => { w.MaxHeight = 38; w.TextTrimming = TextTrimming.CharacterEllipsis; }));
        int sections = TemplateStore.UsedBy(t).Count;
        if (sections > 0) sp.Children.Add(Ui.Chip($"Default in {Ui.Count(sections, "section")}", Ic.Section).Also(c => c.Margin = new Thickness(0, 8, 0, 0)));
        var frame = new Border { Style = Ui.S("Card"), Padding = new Thickness(18, 16, 18, 16), MinHeight = 138, Child = sp, BorderThickness = new Thickness(t == Selected ? 2 : 1) };
        if (t == Selected) frame.SetResourceReference(Border.BorderBrushProperty, "Brush.Accent");
        var b = new Button { Style = Ui.S("CardButton"), Margin = new Thickness(0, 0, 12, 12), Content = frame };
        b.Click += (_, _) => { Selected = t; Refresh(); };
        b.MouseDoubleClick += (_, _) => Use(t);
        b.ContextMenu = Menu(t);
        System.Windows.Automation.AutomationProperties.SetName(b, t.Name);
        return b;
    }

    private ContextMenu Menu(NoteTemplate t)
    {
        var menu = new ContextMenu();
        menu.Items.Add(NotesView.Item(Ic.NoteAdd, "Use template", () => Use(t)));
        menu.Items.Add(NotesView.Item(Ic.Copy, t.BuiltIn ? "Copy to My templates" : "Duplicate", () => { Selected = TemplateStore.Duplicate(t); _category = "Mine"; Refresh(); }));
        if (!t.BuiltIn)
        {
            menu.Items.Add(NotesView.Item(Ic.Edit, "Rename or describe…", () => TemplateUi.Edit(t)));
            menu.Items.Add(NotesView.Item(Ic.Delete, "Delete template…", () => DeleteTemplate(t), danger: true));
        }
        return menu;
    }

    private void ShowDetail()
    {
        if (Selected is not NoteTemplate t) { _detail.Content = null; return; }
        var sp = new StackPanel();
        sp.Children.Add(Ui.Text(t.Name, size: 18, weight: FontWeights.SemiBold));
        sp.Children.Add(Ui.Wrap(t.Description, muted: true, size: 12.5).Also(w => w.Margin = new Thickness(0, 2, 0, 12)));
        sp.Children.Add(PagePreview.Create(TemplateStore.Fill(t.Xaml, DateTime.Today, escape: true), 330, TemplateStore.Fill(t.Title, DateTime.Today)));
        if (t.Tags.Count > 0)
        {
            var tags = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            foreach (var tag in t.Tags) tags.Children.Add(Ui.Chip(tag, Ic.Tag).Also(c => c.Margin = new Thickness(0, 0, 6, 0)));
            sp.Children.Add(tags);
        }

        // Where the page goes
        var targets = SectionChoices();
        var where = new ComboBox { Margin = new Thickness(0, 14, 0, 0), MinHeight = 34 };
        foreach (var (label, _, _) in targets) where.Items.Add(label);
        where.SelectedIndex = Math.Max(0, targets.FindIndex(x => x.Section == LastSection()));
        System.Windows.Automation.AutomationProperties.SetName(where, "Section for the new page");
        sp.Children.Add(Ui.Text("New page goes in", muted: true, size: 12.5).Also(x => x.Margin = new Thickness(0, 14, 0, -8)));
        sp.Children.Add(where);

        var buttons = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(Ui.Btn(Ic.NoteAdd, "Use template", () =>
        {
            if (where.SelectedIndex >= 0 && where.SelectedIndex < targets.Count) Use(t, targets[where.SelectedIndex].Section);
            else Use(t);
        }, "PrimaryButton").Also(b => b.Margin = new Thickness(0, 0, 8, 8)));
        buttons.Children.Add(Ui.Btn(Ic.Section, "Default for this section", () =>
        {
            if (where.SelectedIndex < 0 || where.SelectedIndex >= targets.Count) return;
            var s = targets[where.SelectedIndex].Section;
            NoteStore.SetDefaultTemplate(s, t.Id);
            Toaster.Show($"New pages in {s.Name} now start from {t.Name}");
        }, tooltip: "New pages in the chosen section start from this template").Also(b => b.Margin = new Thickness(0, 0, 8, 8)));
        var more = Ui.IconButton(Ic.More, "More", () => { });
        more.Click += (_, _) => { var m = Menu(t); m.PlacementTarget = more; m.Placement = PlacementMode.Bottom; m.IsOpen = true; };
        buttons.Children.Add(more);
        sp.Children.Add(buttons);

        var used = TemplateStore.UsedBy(t);
        if (used.Count > 0)
        {
            sp.Children.Add(Ui.Text("Default template in", muted: true, size: 12.5).Also(x => x.Margin = new Thickness(0, 8, 0, 4)));
            foreach (var (b, s) in used)
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var sec = s;
                row.Children.Add(new Button { Style = Ui.S("LinkButton"), Content = "Stop", ToolTip = "New pages start blank again" }.Also(x => { DockPanel.SetDock(x, Dock.Right); x.Click += (_, _) => NoteStore.SetDefaultTemplate(sec, null); }));
                row.Children.Add(Ui.Text($"{b.Name} › {s.Name}", size: 12.5));
                sp.Children.Add(row);
            }
        }
        _detail.Content = Ui.Card(sp, new Thickness(20, 18, 20, 18));
    }

    private static Section? LastSection() =>
        (MainWindow.Instance?.CurrentPage as NotesView)?.Section ?? NoteStore.ActiveNotes.OrderByDescending(x => x.Note.Edited).FirstOrDefault().Section;

    /// <summary>"Personal › Journal" for every section you can add pages to.</summary>
    public static List<(string Label, Notebook Book, Section Section)> SectionChoices() =>
        (from b in NoteStore.ActiveNotebooks where !b.ReadOnly from s in b.Sections select ($"{b.Name} › {(s.Group.Length > 0 ? s.Group.Replace("/", " › ") + " › " : "")}{s.Name}", b, s)).ToList();

    public static void Use(NoteTemplate t, Section? section = null)
    {
        section ??= LastSection();
        if (section == null || NoteStore.BookOf(section)?.ReadOnly == true) section = NoteStore.DefaultSection().Section;
        var note = TemplateStore.NewPage(section, t);
        MainWindow.Instance?.OpenNote(note);
        Toaster.Show($"New page from {t.Name}");
    }

    private void DeleteTemplate(NoteTemplate t)
    {
        var used = TemplateStore.UsedBy(t).Count;
        if (!Prompts.Confirm("Delete template?", $"\"{t.Name}\" will be deleted. Pages made from it stay as they are." + (used > 0 ? $" {Ui.Count(used, "section")} using it for new pages will start blank." : ""), "Delete template")) return;
        TemplateStore.Delete(t);
        Selected = null;
        Toaster.Show("Template deleted");
    }
}

/// <summary>Pick a template (for a new page, or a section's default).</summary>
public sealed class TemplatePicker : DialogShell
{
    /// <summary>Stands for "a blank page" when the picker allows it.</summary>
    public static readonly NoteTemplate Blank = new() { Name = "Blank page", Description = "Start with an empty page.", Glyph = Ic.Note, Color = "#8A8798" };

    private readonly StackPanel _list = new();
    private readonly ContentControl _preview = new();
    private readonly bool _allowBlank;
    public NoteTemplate? Picked { get; private set; }

    private TemplatePicker(string title, string saveText, bool allowBlank, NoteTemplate? selected)
        : base(title, "Pick a template on the left to see it.", allowDelete: false, saveText, width: 860)
    {
        HeaderGlyph = Ic.Template;
        _allowBlank = allowBlank;
        Picked = selected ?? (allowBlank ? Blank : TemplateStore.All.FirstOrDefault());
        var grid = new Grid { MinHeight = 380 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(new ScrollViewer { Content = _list, MaxHeight = 440, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 14, 0) });
        grid.Children.Add(_preview.At(1));
        Body.Children.Add(grid);
        Build();
    }

    private void Build()
    {
        _list.Children.Clear();
        if (_allowBlank) _list.Children.Add(Row(Blank));
        foreach (var cat in TemplateStore.Categories)
        {
            var items = TemplateStore.All.Where(t => t.Category == cat).ToList();
            if (items.Count == 0) continue;
            _list.Children.Add(new TextBlock { Text = (cat == "Mine" ? "My templates" : cat).ToUpperInvariant(), Style = Ui.S("SectionLabel"), Margin = new Thickness(8, 12, 0, 4) });
            foreach (var t in items) _list.Children.Add(Row(t));
        }
        _preview.Content = Picked == null ? null : PagePreview.Create(TemplateStore.Fill(Picked.Xaml, DateTime.Today, escape: true), 440, TemplateStore.Fill(Picked.Title, DateTime.Today));
    }

    private UIElement Row(NoteTemplate t)
    {
        var dock = new DockPanel();
        dock.Children.Add(new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(7), Background = Ui.Hex(t.Color), Margin = new Thickness(0, 0, 10, 0), Child = Ui.Icon(t.Glyph.Length > 0 ? t.Glyph : Ic.Template, 13).Also(i => { i.Foreground = System.Windows.Media.Brushes.White; i.HorizontalAlignment = HorizontalAlignment.Center; }) }.Also(x => DockPanel.SetDock(x, Dock.Left)));
        dock.Children.Add(Ui.Text(t.Name, size: 13.5, weight: t == Picked ? FontWeights.SemiBold : FontWeights.Normal));
        var pad = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 6, 8, 6), Child = dock };
        if (t == Picked) pad.SetResourceReference(Border.BackgroundProperty, "Brush.AccentSoft");
        var b = new Button { Style = Ui.S("RowButton"), Content = pad, BorderThickness = new Thickness(0) };
        b.Click += (_, _) => { Picked = t; Build(); };
        b.MouseDoubleClick += (_, _) => { Picked = t; DialogResult = true; };
        System.Windows.Automation.AutomationProperties.SetName(b, t.Name);
        return b;
    }

    protected override string? TrySave() => Picked == null ? "Pick a template." : null;

    public static NoteTemplate? Pick(string title, string saveText, bool allowBlank = false, NoteTemplate? selected = null)
    {
        var d = new TemplatePicker(title, saveText, allowBlank, selected);
        return d.ShowDialog() == true ? d.Picked : null;
    }
}

/// <summary>Save a page as a template, or rename one of yours.</summary>
public sealed class TemplateDialog : DialogShell
{
    private readonly TextBox _name;
    private readonly TextBox _description;
    private readonly WrapPanel _category;

    public string NameText => _name.Text.Trim();
    public string DescriptionText => _description.Text.Trim();
    public string Category => Selected(_category) ?? "Mine";

    public TemplateDialog(string title, string subtitle, string saveText, string name, string description, string category, bool showTips)
        : base(title, subtitle, allowDelete: false, saveText, width: 520)
    {
        HeaderGlyph = Ic.Template;
        _name = AddField("Template name", new TextBox { Text = name, FontSize = 15, MaxLength = 80 }, required: true);
        _description = AddField("Description", new TextBox { Text = description, MaxLength = 160 }, "Shown on the template's card.");
        _category = AddField("Category", Chips(TemplateStore.Categories, category));
        foreach (var r in _category.Children.OfType<RadioButton>()) if ((string)r.Tag == "Mine") r.Content = "My templates";
        if (showTips)
        {
            var tips = new StackPanel();
            tips.Children.Add(Ui.Wrap("Type these in the page (or its title) and they fill in when you use the template:", muted: true, size: 12.5).Also(t => t.Margin = new Thickness(0, 0, 0, 6)));
            foreach (var (token, meaning) in TemplateStore.Placeholders)
            {
                var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
                row.Children.Add(Ui.Text(token, size: 12.5).Also(t => { t.FontFamily = new System.Windows.Media.FontFamily("Consolas"); t.Width = 110; DockPanel.SetDock(t, Dock.Left); }));
                row.Children.Add(Ui.Text(meaning, muted: true, size: 12.5));
                tips.Children.Add(row);
            }
            AddField("Placeholders", tips);
        }
        Loaded += (_, _) => { _name.Focus(); _name.SelectAll(); };
    }

    protected override string? TrySave() => NameText.Length == 0 ? "Please name the template." : null;
}

public static class TemplateUi
{
    public static NoteTemplate? SaveFromPage(Note note)
    {
        var d = new TemplateDialog("Save as template", $"New pages made from it start as a copy of \"{note.DisplayTitle}\". Today's date in the title becomes {{date}}.", "Save template",
            note.DisplayTitle == "Untitled" ? "" : TemplateStore.Fill(TemplateStore.Generalize(note.Title).Replace("{date}", "").Replace("{shortdate}", "").Replace("{weekday}", "").Trim(' ', '-', '–', ','), DateTime.Today),
            "", "Mine", showTips: true);
        if (d.ShowDialog() != true) return null;
        var existing = NoteStore.MyTemplates.FirstOrDefault(t => t.Name.Equals(d.NameText, StringComparison.CurrentCultureIgnoreCase));
        if (existing != null && !Prompts.Confirm("Replace template?", $"You already have a template called \"{existing.Name}\". Replace it with this page?", "Replace"))
            return null;
        var t = TemplateStore.SaveFromPage(note, d.NameText, d.Category, d.DescriptionText, existing);
        Toaster.Show($"Saved \"{t.Name}\" as a template", "Show", () => MainWindow.Instance?.GoTo("templates", force: true));
        return t;
    }

    public static void Edit(NoteTemplate t)
    {
        var d = new TemplateDialog("Rename template", "", "Save", t.Name, t.Description, t.Category, showTips: false);
        if (d.ShowDialog() == true) TemplateStore.Update(t, d.NameText, d.Category, d.DescriptionText);
    }
}
