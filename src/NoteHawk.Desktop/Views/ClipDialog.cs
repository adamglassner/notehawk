using System.Windows;
using System.Windows.Controls;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>Clip a web page: paste its address, pick Article, Full page or Bookmark, and the section it goes in.</summary>
public sealed class ClipDialog : DialogShell
{
    private readonly TextBox _url = new() { FontSize = 14 };
    private readonly ComboBox _where = new() { MinWidth = 300 };
    private ClipMode _mode = ClipMode.Article;

    public Note? Clipped { get; private set; }

    public ClipDialog(string? url = null)
        : base("Clip a web page", "Save a web page into your notes, with its pictures and a link back to it.", allowDelete: false, "Clip page", width: 540)
    {
        HeaderGlyph = Ic.WebClip;
        if (url == null && Clipboard.ContainsText() && WebClipper.Normalize(Clipboard.GetText()) is { } fromClipboard) url = fromClipboard.AbsoluteUri;
        _url.Text = url ?? "";
        AddField("Web address", _url, "Copy it from your browser's address bar. It's filled in for you when you've just copied one.", required: true);

        var modes = new WrapPanel();
        foreach (var (mode, label, tip) in new[]
        {
            (ClipMode.Article, "Article", "Just the story: no menus, ads or comments"),
            (ClipMode.FullPage, "Full page", "Everything readable on the page"),
            (ClipMode.Bookmark, "Bookmark", "Title, link, summary and main picture"),
        })
        {
            var chip = new RadioButton { Content = label, GroupName = "clipmode", Style = Ui.S("ChipRadio"), IsChecked = mode == _mode, ToolTip = tip };
            var m = mode;
            chip.Checked += (_, _) => _mode = m;
            System.Windows.Automation.AutomationProperties.SetName(chip, label);
            modes.Children.Add(chip);
        }
        AddField("Keep", modes);

        var current = (MainWindow.Instance?.CurrentPage as NotesView)?.Section;
        foreach (var (book, section) in NoteStore.ActiveNotebooks.Where(b => !b.ReadOnly).SelectMany(b => b.Sections.Where(s => !SectionLocks.IsLocked(s)).Select(s => (b, s))))
        {
            var item = new ComboBoxItem { Content = $"{book.Name} › {section.Name}", Tag = section };
            _where.Items.Add(item);
            if (section == current) _where.SelectedItem = item;
        }
        if (_where.SelectedItem == null)
        {
            var def = NoteStore.DefaultSection().Section;
            _where.SelectedItem = _where.Items.Cast<ComboBoxItem>().FirstOrDefault(i => i.Tag == def) ?? _where.Items.Cast<ComboBoxItem>().FirstOrDefault();
        }
        System.Windows.Automation.AutomationProperties.SetName(_where, "Section");
        AddField("Save to", _where);
        Loaded += (_, _) => { _url.Focus(); _url.SelectAll(); };
    }

    public ClipMode Mode { get => _mode; set => _mode = value; }

    protected override string? TrySave() => WebClipper.Normalize(_url.Text) == null ? "That doesn't look like a web address." : null;

    protected override Task<string?>? SaveAsync() => Run();

    private async Task<string?> Run()
    {
        var section = (_where.SelectedItem as ComboBoxItem)?.Tag as Section ?? NoteStore.DefaultSection().Section;
        try { Clipped = await WebClipper.ClipAsync(WebClipper.Normalize(_url.Text)!, _mode, section); }
        catch (InvalidOperationException e) { return e.Message; }
        catch (Exception e) { return "Couldn't clip that page: " + e.Message; }
        return null;
    }

    /// <summary>Asks for a page and opens the clip.</summary>
    public static void Run(string? url = null)
    {
        var d = new ClipDialog(url);
        if (d.ShowDialog() == true && d.Clipped != null)
        {
            MainWindow.Instance?.OpenNote(d.Clipped);
            Toaster.Show($"Clipped \"{d.Clipped.DisplayTitle}\"");
        }
    }
}
