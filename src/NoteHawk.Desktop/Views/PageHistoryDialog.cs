using System.Windows;
using System.Windows.Controls;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>Earlier versions of a page: pick one to see it, then put it back.</summary>
public sealed class PageHistoryDialog : DialogShell
{
    private readonly Note _note;
    private readonly List<PageVersion> _versions;
    private readonly StackPanel _list = new();
    private readonly ContentControl _preview = new();
    public PageVersion? Selected { get; private set; }

    public PageHistoryDialog(Note note)
        : base("Page history", $"Earlier versions of \"{note.DisplayTitle}\". A version is kept every {PageHistory.Gap.TotalMinutes:0} minutes while you type.", allowDelete: false, "Restore this version", width: 900)
    {
        HeaderGlyph = Ic.History;
        _note = note;
        _versions = PageHistory.Versions(note.Id);

        var grid = new Grid { MinHeight = 380 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var scroller = new ScrollViewer { Content = _list, MaxHeight = 440, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 14, 0) };
        grid.Children.Add(scroller);
        grid.Children.Add(_preview.At(1));
        Body.Children.Add(grid);

        if (_versions.Count == 0)
            Body.Children.Add(Ui.Wrap("No earlier versions yet. Versions are saved as you edit, at most every few minutes.", muted: true).Also(t => t.Margin = new Thickness(0, 10, 0, 0)));
        Build();
    }

    private void Build()
    {
        _list.Children.Clear();
        _list.Children.Add(Row(null, "Now", "The page as it is", _note.WordCount));
        foreach (var day in _versions.GroupBy(v => v.At.Date))
        {
            string label = day.Key == DateTime.Today ? "TODAY" : day.Key == DateTime.Today.AddDays(-1) ? "YESTERDAY" : day.Key.ToString(day.Key.Year == DateTime.Today.Year ? "dddd, MMM d" : "MMM d, yyyy").ToUpperInvariant();
            _list.Children.Add(new TextBlock { Text = label, Style = Ui.S("SectionLabel"), Margin = new Thickness(8, 12, 0, 4) });
            foreach (var v in day) _list.Children.Add(Row(v, v.At.ToString("h:mm tt"), v.Title.Trim().Length > 0 ? v.Title : "Untitled", v.WordCount));
        }
        ShowPreview();
    }

    private UIElement Row(PageVersion? v, string time, string title, int words)
    {
        var sp = new StackPanel();
        sp.Children.Add(Ui.Text(time, size: 13.5, weight: FontWeights.SemiBold));
        sp.Children.Add(Ui.Text($"{title} · {Ui.Count(words, "word")}", muted: true, size: 12));
        var pad = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 7), Child = sp };
        if (v == Selected) pad.SetResourceReference(Border.BackgroundProperty, "Brush.AccentSoft");
        var b = new Button { Style = Ui.S("RowButton"), Content = pad, BorderThickness = new Thickness(0) };
        b.Click += (_, _) => { Selected = v; Build(); };
        System.Windows.Automation.AutomationProperties.SetName(b, time);
        return b;
    }

    private void ShowPreview()
    {
        var v = Selected;
        string title = v == null ? _note.DisplayTitle : v.Title.Trim().Length > 0 ? v.Title : "Untitled";
        _preview.Content = PagePreview.Create(v?.Xaml ?? _note.Xaml, 440, title);
    }

    protected override string? TrySave() => Selected == null ? "Pick an earlier version on the left to restore it." : null;

    /// <summary>Opens the history for a page; restores the chosen version. Returns true if the page changed.</summary>
    public static bool Run(Note note)
    {
        MainWindow.Instance?.FlushEditor();
        PageHistory.Snapshot(note); // so the newest edits are in the list as "Now" and as a version
        var d = new PageHistoryDialog(note);
        if (d.ShowDialog() != true || d.Selected == null) return false;
        PageHistory.Restore(note, d.Selected);
        Toaster.Show($"Restored the version from {d.Selected.At:MMM d, h:mm tt}");
        return true;
    }
}
