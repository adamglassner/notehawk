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
        var hint = Ui.Text("Search titles, notes and tags…  (try tag:, has:tasks, edited:7d)", muted: true, size: 17).Also(t => { t.IsHitTestVisible = false; t.Margin = new Thickness(46, 0, 0, 0); });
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

        // Smart views and filters you can click instead of typing
        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var view in NoteStore.SmartViews)
        {
            var chip = new Button { Style = Ui.S("GhostButton"), Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(10, 5, 12, 5), ToolTip = view.Query };
            chip.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Icon(view.Glyph, 13).Also(i => i.Margin = new Thickness(0, 0, 7, 0)), new TextBlock { Text = view.Name } } };
            string q = view.Query;
            chip.Click += (_, _) => { Box.Text = q; Box.CaretIndex = q.Length; Refresh(); };
            chips.Children.Add(chip);
        }
        var save = new Button { Style = Ui.S("PrimaryButton"), Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(12, 5, 14, 5), ToolTip = "Keep this search in the sidebar" };
        save.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Icon(Ic.Star, 13).Also(i => i.Margin = new Thickness(0, 0, 7, 0)), new TextBlock { Text = "Save search" } } };
        save.Click += (_, _) => SaveCurrent();
        chips.Children.Add(save);
        var help = new Button { Style = Ui.S("LinkButton"), Content = "Search filters…", Margin = new Thickness(4, 0, 0, 8), VerticalAlignment = VerticalAlignment.Center };
        var helpText = new StackPanel();
        foreach (var (token, meaning) in SearchQuery.Help)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            row.Children.Add(Ui.Text(token, size: 12.5).Also(t => { t.FontFamily = new System.Windows.Media.FontFamily("Consolas"); t.Width = 230; DockPanel.SetDock(t, Dock.Left); }));
            row.Children.Add(Ui.Text(meaning, muted: true, size: 12.5));
            helpText.Children.Add(row);
        }
        helpText.Children.Add(Ui.Text("Mix them with words: budget tag:work edited:30d", muted: true, size: 12.5).Also(t => t.Margin = new Thickness(0, 6, 0, 0)));
        var helpCard = Ui.Card(helpText, new Thickness(16, 12, 16, 12));
        helpCard.Margin = new Thickness(0, 0, 0, 12);
        helpCard.Visibility = Visibility.Collapsed;
        help.Click += (_, _) => helpCard.Visibility = helpCard.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        chips.Children.Add(help);
        root.Children.Add(chips);
        root.Children.Add(helpCard);
        root.Children.Add(_summary.Also(t => t.Margin = new Thickness(2, 0, 0, 14)));
        root.Children.Add(_results);
        Content = root;

        Box.Text = query;
        Box.CaretIndex = query.Length;
        Refresh();
        Loaded += (_, _) => Box.Focus();
    }

    /// <summary>Saves what's in the box as a named search in the sidebar.</summary>
    public SavedSearch? SaveCurrent(string? name = null)
    {
        string q = Box.Text.Trim();
        if (q.Length == 0) { Toaster.Show("Type a search first, then save it."); return null; }
        name ??= Prompts.AskText("Save search", $"It appears under Searches in the sidebar and updates by itself.  ({q})", "Save", q, "Name");
        if (name == null) return null;
        var saved = NoteStore.SaveSearch(name, q);
        Toaster.Show($"Saved \"{saved.Name}\" to the sidebar.");
        return saved;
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
        var words = SearchQuery.Parse(q).Words;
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
        // Found only in a picture or PDF: show those words.
        string scanned = TextScan.TextFor(note);
        bool inText = words.Length == 0 || words.Any(w => note.Text.Contains(w, StringComparison.CurrentCultureIgnoreCase) || note.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase));
        if (!inText && scanned.Length > 0 && words.Any(w => scanned.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
        {
            sp.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2), Children = { Ui.Icon(Ic.ImageSearch, 13, "Brush.Accent").Also(i => i.Margin = new Thickness(0, 0, 6, 0)), Ui.Text("Found in a picture or PDF", size: 11.5, weight: FontWeights.SemiBold).Also(t => t.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Accent")) } });
            sp.Children.Add(Highlighted(Excerpt(scanned, words), words, 13, FontWeights.Normal, muted: true));
        }
        else sp.Children.Add(Highlighted(Excerpt(note.Text, words), words, 13, FontWeights.Normal, muted: true));
        if (note.Tags.Count > 0)
        {
            var tags = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var tag in note.Tags) tags.Children.Add(Ui.Chip(NoteFormat.TagLabel(tag), Ic.Tag).Also(c => c.Margin = new Thickness(0, 0, 6, 0)));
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
