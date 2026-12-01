using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using NoteHawk.Models;
using NoteHawk.Services;
using Section = NoteHawk.Models.Section;

namespace NoteHawk.Views;

/// <summary>Search across every note: title, text, tags, notebook and section names. Results update as you type.</summary>
public sealed class SearchView : UserControl
{
    public TextBox Box { get; } = new() { FontSize = 17, Padding = new Thickness(44, 10, 12, 10), MinHeight = 48 };
    private readonly StackPanel _results = new();
    private readonly TextBlock _summary = Ui.Text("", muted: true);
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(180) };

    public int ResultCount { get; private set; }

    public SearchView(string query = "")
    {
        var root = new StackPanel();
        root.Children.Add(new TextBlock { Text = "Search", Style = Ui.S("PageTitle"), Margin = new Thickness(0, 0, 0, 14) });

        var host = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        host.Children.Add(Box);
        host.Children.Add(Ui.Icon(Ic.Search, 18, "Brush.TextMuted").Also(i => { i.HorizontalAlignment = HorizontalAlignment.Left; i.Margin = new Thickness(16, 0, 0, 0); i.IsHitTestVisible = false; }));
        var hint = Ui.Text("Search titles, notes and tags…", muted: true, size: 17).Also(t => { t.IsHitTestVisible = false; t.Margin = new Thickness(46, 0, 0, 0); });
        host.Children.Add(hint);
        System.Windows.Automation.AutomationProperties.SetName(Box, "Search notes");
        Box.TextChanged += (_, _) =>
        {
            hint.Visibility = Box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _debounce.Stop();
            _debounce.Start();
        };
        _debounce.Tick += (_, _) => { _debounce.Stop(); Refresh(); };
        root.Children.Add(host);
        root.Children.Add(_summary.Also(t => t.Margin = new Thickness(2, 0, 0, 14)));
        root.Children.Add(_results);
        Content = root;

        Box.Text = query;
        Box.CaretIndex = query.Length;
        Refresh();
        Loaded += (_, _) => Box.Focus();
    }

    /// <summary>Runs the search now (the box also searches by itself as you type).</summary>
    public void Refresh()
    {
        _debounce.Stop();
        _results.Children.Clear();
        string q = Box.Text.Trim();
        if (q.Length == 0)
        {
            ResultCount = 0;
            _summary.Text = "Type to search every note. Tip: Ctrl+F opens search from anywhere.";
            return;
        }
        var hits = NoteStore.Search(q);
        ResultCount = hits.Count;
        _summary.Text = hits.Count switch { 0 => $"No notes match \"{q}\".", 1 => "1 note", _ => $"{hits.Count} notes" };
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var (book, section, note) in hits.Take(200))
            _results.Children.Add(Result(book, section, note, words));
    }

    private static FrameworkElement Result(Notebook book, Section section, Note note, string[] words)
    {
        var sp = new StackPanel();
        var top = new DockPanel();
        top.Children.Add(Ui.Text(NoteFormat.Friendly(note.Edited), muted: true, size: 11.5).Also(t => DockPanel.SetDock(t, Dock.Right)));
        top.Children.Add(Ui.Dot(section.Color, 8).Also(d => { d.Margin = new Thickness(0, 0, 8, 0); DockPanel.SetDock(d, Dock.Left); }));
        top.Children.Add(Ui.Text($"{book.Name} › {section.Name}", muted: true, size: 11.5));
        sp.Children.Add(top);
        sp.Children.Add(Highlighted(note.DisplayTitle, words, 16, FontWeights.SemiBold).Also(t => t.Margin = new Thickness(0, 6, 0, 4)));
        sp.Children.Add(Highlighted(Excerpt(note.Text, words), words, 13, FontWeights.Normal, muted: true));
        if (note.Tags.Count > 0)
        {
            var tags = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var tag in note.Tags) tags.Children.Add(Ui.Chip(tag, Ic.Tag).Also(c => c.Margin = new Thickness(0, 0, 6, 0)));
            sp.Children.Add(tags);
        }
        var button = new Button { Style = Ui.S("CardButton"), Margin = new Thickness(0, 0, 0, 10), Content = new Border { Style = Ui.S("Card"), Padding = new Thickness(20, 14, 20, 14), Child = sp } };
        button.Click += (_, _) => MainWindow.Instance?.OpenNote(note);
        System.Windows.Automation.AutomationProperties.SetName(button, note.DisplayTitle);
        return button;
    }

    /// <summary>About two lines of text around the first match.</summary>
    private static string Excerpt(string text, string[] words)
    {
        string flat = string.Join(" ", text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (flat.Length == 0) return "No text";
        int at = words.Select(w => flat.IndexOf(w, StringComparison.CurrentCultureIgnoreCase)).Where(i => i >= 0).DefaultIfEmpty(0).Min();
        int start = Math.Max(0, at - 60);
        int length = Math.Min(220, flat.Length - start);
        return (start > 0 ? "…" : "") + flat.Substring(start, length) + (start + length < flat.Length ? "…" : "");
    }

    /// <summary>Text with the search words in bold on a soft highlight.</summary>
    private static TextBlock Highlighted(string text, string[] words, double size, FontWeight weight, bool muted = false)
    {
        var tb = new TextBlock { FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.5 };
        tb.SetResourceReference(TextBlock.ForegroundProperty, muted ? "Brush.TextMuted" : "Brush.Text");
        int i = 0;
        while (i < text.Length)
        {
            int best = -1, len = 0;
            foreach (var w in words)
            {
                int at = text.IndexOf(w, i, StringComparison.CurrentCultureIgnoreCase);
                if (at >= 0 && (best < 0 || at < best)) { best = at; len = w.Length; }
            }
            if (best < 0) { tb.Inlines.Add(new Run(text[i..])); break; }
            if (best > i) tb.Inlines.Add(new Run(text[i..best]));
            var hit = new Run(text.Substring(best, len)) { FontWeight = FontWeights.Bold };
            hit.SetResourceReference(TextElement.BackgroundProperty, "Brush.Marker");
            hit.SetResourceReference(TextElement.ForegroundProperty, "Brush.Text");
            tb.Inlines.Add(hit);
            i = best + len;
        }
        return tb;
    }
}
