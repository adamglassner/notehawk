using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>The editor's organization features: tags, links between pages, backlinks and the outline (with folding).</summary>
public sealed partial class NoteEditor
{
    // ===================== Tags =====================

    private Border TagChip(string tag)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Ui.Icon(Ic.Tag, 11, "Brush.TextMuted").Also(i => i.Margin = new Thickness(0, 0, 5, 0)));
        var label = Ui.Text(NoteFormat.TagLabel(tag), size: 12).Also(t => { t.Cursor = Cursors.Hand; t.ToolTip = $"Show notes tagged {NoteFormat.TagLabel(tag)}"; });
        label.MouseLeftButtonUp += (_, _) => { Flush(); MainWindow.Instance?.OpenSearch($"tag:\"{tag}\""); };
        row.Children.Add(label);
        var remove = new Border { Margin = new Thickness(6, 0, 0, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = "Remove tag", Child = Ui.Icon(Ic.Dismiss, 9, "Brush.TextMuted") };
        remove.MouseLeftButtonUp += (_, _) => { if (Note != null) NoteStore.RemoveTag(Note, tag); };
        System.Windows.Automation.AutomationProperties.SetName(remove, "Remove tag " + tag);
        row.Children.Add(remove);
        var chip = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 3, 8, 3), Margin = new Thickness(0, 0, 6, 6), Child = row, VerticalAlignment = VerticalAlignment.Center };
        chip.SetResourceReference(Border.BackgroundProperty, "Brush.SurfaceAlt");
        return chip;
    }

    private Popup? _tagPopup;

    private void ShowTagPopup(UIElement anchor)
    {
        if (Note == null) return;
        var box = new TextBox { Width = 240, FontSize = 13.5 };
        System.Windows.Automation.AutomationProperties.SetName(box, "New tag");
        var hint = Ui.Text("Type a tag, press Enter. Nest with /", muted: true, size: 12).Also(t => { t.IsHitTestVisible = false; t.Margin = new Thickness(10, 0, 0, 0); });
        var suggestions = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        void Fill()
        {
            hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            suggestions.Children.Clear();
            string q = box.Text.Trim();
            foreach (var t in NoteStore.AllTags
                         .Where(t => !Note!.Tags.Contains(t, StringComparer.OrdinalIgnoreCase) && (q.Length == 0 || t.Contains(q, StringComparison.CurrentCultureIgnoreCase)))
                         .Take(8))
            {
                var b = new Button { Style = Ui.S("BaseButton"), HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 5, 8, 5), Content = Ui.Text(NoteFormat.TagLabel(t), size: 13) };
                string tag = t;
                b.Click += (_, _) => Add(tag);
                suggestions.Children.Add(b);
            }
        }
        void Add(string tag)
        {
            if (Note == null || NoteFormat.CleanTag(tag).Length == 0) return;
            _tagPopup!.IsOpen = false;
            NoteStore.AddTag(Note, tag);
        }
        box.TextChanged += (_, _) => Fill();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Add(box.Text); }
            if (e.Key == Key.Escape) { e.Handled = true; _tagPopup!.IsOpen = false; }
        };
        var grid = new Grid();
        grid.Children.Add(box);
        grid.Children.Add(hint);
        var panel = new StackPanel();
        panel.Children.Add(grid);
        panel.Children.Add(suggestions);
        var card = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(10), Margin = new Thickness(8), Child = panel };
        card.SetResourceReference(Border.BackgroundProperty, "Brush.Surface");
        card.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
        card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.22 };
        _tagPopup = new Popup { Child = card, PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade };
        Fill();
        _tagPopup.IsOpen = true;
        Dispatcher.BeginInvoke(() => box.Focus(), DispatcherPriority.Input);
    }

    // ===================== Links between pages =====================

    private readonly Border _backlinks = new() { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(24, 8, 24, 8), Visibility = Visibility.Collapsed };

    private void UpdateBacklinks()
    {
        _backlinks.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
        if (Note == null) { _backlinks.Visibility = Visibility.Collapsed; return; }
        var from = NoteStore.Backlinks(Note);
        if (from.Count == 0) { _backlinks.Visibility = Visibility.Collapsed; return; }
        var wrap = new WrapPanel();
        wrap.Children.Add(Ui.Icon(Ic.Link, 13, "Brush.TextMuted").Also(i => i.Margin = new Thickness(0, 0, 6, 0)));
        wrap.Children.Add(Ui.Text("Linked from", muted: true, size: 12).Also(t => t.Margin = new Thickness(0, 0, 10, 0)));
        foreach (var (_, _, n) in from.Take(12))
        {
            var b = new Button { Style = Ui.S("LinkButton"), Content = n.DisplayTitle, Margin = new Thickness(0, 0, 12, 0), FontSize = 12.5 };
            var target = n;
            b.Click += (_, _) => { Flush(); MainWindow.Instance?.OpenNote(target); };
            wrap.Children.Add(b);
        }
        if (from.Count > 12) wrap.Children.Add(Ui.Text($"and {from.Count - 12} more", muted: true, size: 12));
        _backlinks.Child = wrap;
        _backlinks.Visibility = Visibility.Visible;
    }

    private static IEnumerable<Hyperlink> AllLinks(IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case Paragraph p: foreach (var h in LinksIn(p.Inlines)) yield return h; break;
                case List l: foreach (var li in l.ListItems) foreach (var h in AllLinks(li.Blocks)) yield return h; break;
                case System.Windows.Documents.Section s: foreach (var h in AllLinks(s.Blocks)) yield return h; break;
            }
        }
    }

    private static IEnumerable<Hyperlink> LinksIn(InlineCollection inlines)
    {
        foreach (var inline in inlines)
        {
            if (inline is Hyperlink h) yield return h;
            if (inline is Span span) foreach (var inner in LinksIn(span.Inlines)) yield return inner;
        }
    }

    public List<Hyperlink> Links() => AllLinks(Body.Document.Blocks).ToList();

    /// <summary>Makes links clickable and gives them the accent color and a tooltip.</summary>
    private void HookLinks()
    {
        foreach (var link in Links())
        {
            link.Click -= Link_Click;
            link.Click += Link_Click;
            link.Cursor = Cursors.Hand;
            link.SetResourceReference(TextElement.ForegroundProperty, "Brush.Accent");
            string uri = link.NavigateUri?.OriginalString ?? "";
            link.ToolTip = NoteStore.LinkTarget(uri) is Guid id
                ? NoteStore.FindNote(id) is Note n ? $"Open \"{n.DisplayTitle}\"" : "This page was deleted"
                : $"Open {uri}";
        }
    }

    private void Link_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Hyperlink h) OpenLink(h.NavigateUri?.OriginalString);
    }

    public void OpenLink(string? uri)
    {
        if (string.IsNullOrEmpty(uri)) return;
        if (NoteStore.LinkTarget(uri) is Guid id)
        {
            if (NoteStore.FindNote(id) is Note target) { Flush(); MainWindow.Instance?.OpenNote(target); }
            else Toaster.Show("That page was deleted.");
            return;
        }
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception ex) { Toaster.Show("Couldn't open the link: " + ex.Message); }
    }

    /// <summary>Inserts a link: around the selected text, or as new text at the cursor.</summary>
    public Hyperlink? InsertLink(string uri, string text)
    {
        if (Note == null) return null;
        try
        {
            Hyperlink link;
            Body.BeginChange();
            try
            {
                if (!Body.Selection.IsEmpty && Body.Selection.Start.Paragraph == Body.Selection.End.Paragraph)
                    link = new Hyperlink(Body.Selection.Start, Body.Selection.End);
                else
                {
                    link = new Hyperlink(new Run(text), Body.CaretPosition.GetInsertionPosition(LogicalDirection.Forward));
                }
                link.NavigateUri = new Uri(uri, UriKind.RelativeOrAbsolute);
            }
            finally { Body.EndChange(); }
            Body.CaretPosition = link.ElementEnd.GetInsertionPosition(LogicalDirection.Forward);
            HookLinks();
            Changed();
            return link;
        }
        catch (Exception ex)
        {
            Toaster.Show("Couldn't add the link: " + ex.Message);
            return null;
        }
    }

    /// <summary>Typing [[Page name]] turns it into a link to that page (making the page if it doesn't exist).</summary>
    public void ConvertWikiLink()
    {
        if (Note == null) return;
        var caret = Body.CaretPosition;
        var p = caret.Paragraph;
        if (p == null) return;
        string before = new TextRange(p.ContentStart, caret).Text;
        if (!before.EndsWith("]]")) return;
        int open = before.LastIndexOf("[[", StringComparison.Ordinal);
        if (open < 0) return;
        string title = before[(open + 2)..^2].Trim();
        if (title.Length == 0 || title.Contains('[') || title.Contains(']')) return;
        int length = before.Length - open;
        var start = caret;
        for (int i = 0; i < length && start != null; i++) start = start.GetNextInsertionPosition(LogicalDirection.Backward);
        if (start == null || new TextRange(start, caret).Text != before[open..]) return;

        var target = NoteStore.FindByTitle(title);
        if (target == null && NoteStore.Locate(Note) is { } where)
        {
            target = NoteStore.AddNote(where.Section, title);
            Toaster.Show($"Made a new page: {title}");
        }
        if (target == null) return;
        Body.BeginChange();
        Hyperlink link;
        try
        {
            new TextRange(start, caret).Text = "";
            link = new Hyperlink(new Run(title), start.GetInsertionPosition(LogicalDirection.Forward)) { NavigateUri = new Uri(NoteStore.LinkTo(target)) };
        }
        finally { Body.EndChange(); }
        Body.CaretPosition = link.ElementEnd.GetInsertionPosition(LogicalDirection.Forward);
        HookLinks();
        Changed();
    }

    private void ShowLinkDialog()
    {
        if (Note == null) return;
        string selected = Body.Selection.Text.Trim();
        var d = new LinkDialog(selected, Note);
        if (d.ShowDialog() != true || d.Uri == null) return;
        Body.Focus();
        InsertLink(d.Uri, selected.Length > 0 ? selected : d.LinkText);
    }

    // ===================== Outline and folding =====================

    private readonly Dictionary<Paragraph, List<Block>> _folds = [];
    private readonly StackPanel _outlineList = new();
    private Border? _outlinePanel;
    private DispatcherTimer? _outlineTimer;
    private const string FoldChipTag = "nh-fold";
    private const string CollapsedTag = "collapsed";

    private UIElement BuildOutlinePanel()
    {
        var dock = new DockPanel { Width = 240 };
        var head = new DockPanel { Margin = new Thickness(14, 12, 8, 8) };
        var close = new Button { Style = Ui.S("BaseButton"), Padding = new Thickness(5), MinHeight = 26, MinWidth = 26, ToolTip = "Close outline", Content = Ui.Icon(Ic.Dismiss, 11, "Brush.TextMuted") };
        close.Click += (_, _) => ToggleOutline();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(Ui.Text("Outline", size: 14, weight: FontWeights.SemiBold));
        SetDock(head, Dock.Top);
        dock.Children.Add(head);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 6) };
        var foldAll = new Button { Style = Ui.S("LinkButton"), Content = "Fold all", Margin = new Thickness(4, 0, 12, 0) };
        foldAll.Click += (_, _) => FoldAll(true);
        var unfoldAll = new Button { Style = Ui.S("LinkButton"), Content = "Unfold all" };
        unfoldAll.Click += (_, _) => FoldAll(false);
        buttons.Children.Add(foldAll);
        buttons.Children.Add(unfoldAll);
        SetDock(buttons, Dock.Top);
        dock.Children.Add(buttons);
        dock.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = _outlineList, Padding = new Thickness(6, 0, 6, 12) });
        _outlinePanel = new Border { BorderThickness = new Thickness(1, 0, 0, 0), Child = dock, Visibility = App.Settings.ShowOutline ? Visibility.Visible : Visibility.Collapsed };
        _outlinePanel.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
        _outlinePanel.SetResourceReference(Border.BackgroundProperty, "Brush.Surface");
        return _outlinePanel;
    }

    public void ToggleOutline()
    {
        App.Settings.ShowOutline = !App.Settings.ShowOutline;
        App.Settings.Save();
        if (_outlinePanel != null) _outlinePanel.Visibility = App.Settings.ShowOutline ? Visibility.Visible : Visibility.Collapsed;
        RefreshOutline();
    }

    /// <summary>Heading level of a paragraph (1–3) from its size and weight, or 0 for normal text.</summary>
    public static int HeadingLevel(Paragraph p)
    {
        double size = p.FontSize;
        FontWeight weight = p.FontWeight;
        if (size <= 15.5 && p.Inlines.FirstInline is Run r && r.Text.Trim().Length > 0)
        {
            size = r.FontSize;
            weight = r.FontWeight;
        }
        if (weight.ToOpenTypeWeight() < 600) return 0;
        return size >= 24 ? 1 : size >= 19 ? 2 : size >= 16.5 ? 3 : 0;
    }

    /// <summary>The page's headings (top-level paragraphs only), in order.</summary>
    public List<(Paragraph Para, int Level)> Headings() =>
        Body.Document.Blocks.OfType<Paragraph>().Select(p => (p, HeadingLevel(p))).Where(h => h.Item2 > 0)
            .Where(h => HeadingText(h.p).Length > 0).ToList();

    private static string HeadingText(Paragraph p) =>
        string.Concat(p.Inlines.Where(i => i is not InlineUIContainer { Tag: FoldChipTag }).Select(i => new TextRange(i.ContentStart, i.ContentEnd).Text)).Trim();

    private void RefreshOutlineSoon()
    {
        if (!App.Settings.ShowOutline) return;
        _outlineTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => { _outlineTimer!.Stop(); RefreshOutline(); }, Dispatcher);
        _outlineTimer.Stop();
        _outlineTimer.Start();
    }

    public void RefreshOutline()
    {
        if (!App.Settings.ShowOutline || Note == null) return;
        _outlineList.Children.Clear();
        var headings = Headings();
        if (headings.Count == 0)
        {
            _outlineList.Children.Add(Ui.Wrap("No headings yet. Use Style › Heading 1, 2 or 3 to add some; they show up here.", muted: true, size: 12.5).Also(t => t.Margin = new Thickness(8, 4, 8, 0)));
            return;
        }
        foreach (var (para, level) in headings)
        {
            bool folded = _folds.ContainsKey(para);
            bool canFold = folded || HasContentBelow(para, level);
            var row = new DockPanel { Margin = new Thickness(14 * (level - 1), 0, 0, 0) };
            var chevron = new Border { Width = 20, Height = 22, Background = Brushes.Transparent, Cursor = canFold ? Cursors.Hand : Cursors.Arrow, ToolTip = folded ? "Unfold" : canFold ? "Fold" : null };
            if (canFold) chevron.Child = Ui.Icon(folded ? Ic.ChevronRight : Ic.ChevronDown, 10, "Brush.TextMuted").Also(i => i.HorizontalAlignment = HorizontalAlignment.Center);
            chevron.MouseLeftButtonUp += (_, _) => { if (!canFold) return; if (folded) Expand(para); else Collapse(para); RefreshOutline(); };
            DockPanel.SetDock(chevron, Dock.Left);
            row.Children.Add(chevron);
            var b = new Button { Style = Ui.S("BaseButton"), HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(6, 4, 6, 4), ToolTip = "Jump to this heading" };
            b.Content = Ui.Text(HeadingText(para), size: level == 1 ? 13.5 : 13, weight: level == 1 ? FontWeights.SemiBold : FontWeights.Normal).Also(t => t.Opacity = folded ? 0.7 : 1);
            b.Click += (_, _) => { para.BringIntoView(); Body.Focus(); Body.CaretPosition = para.ContentStart.GetInsertionPosition(LogicalDirection.Forward); };
            row.Children.Add(b);
            _outlineList.Children.Add(row);
        }
    }

    private static bool HasContentBelow(Paragraph heading, int level)
    {
        var next = heading.NextBlock;
        return next != null && !(next is Paragraph p && HeadingLevel(p) is int l && l > 0 && l <= level);
    }

    private void FoldAll(bool fold)
    {
        if (fold) foreach (var (p, _) in Headings().Where(h => h.Level == Headings().Min(x => x.Level)).ToList()) Collapse(p);
        else foreach (var p in _folds.Keys.ToList()) Expand(p);
        RefreshOutline();
    }

    /// <summary>Hides everything under a heading until the next heading of the same or a higher level.</summary>
    public bool Collapse(Paragraph heading)
    {
        int level = HeadingLevel(heading);
        if (level == 0 || _folds.ContainsKey(heading) || heading.Parent != Body.Document) return false;
        // Unfold headings inside first, so their text folds along with this one.
        foreach (var inner in RangeBelow(heading, level).OfType<Paragraph>().Where(_folds.ContainsKey).ToList()) Expand(inner);
        var hidden = RangeBelow(heading, level);
        if (hidden.Count == 0) return false;
        WithoutUndo(() =>
        {
            foreach (var b in hidden) Body.Document.Blocks.Remove(b);
            heading.Tag = CollapsedTag;
            heading.Inlines.Add(FoldChip(heading, hidden.Count));
        });
        _folds[heading] = hidden;
        if (!_loading) Changed();
        return true;
    }

    public bool Expand(Paragraph heading)
    {
        if (!_folds.Remove(heading, out var blocks)) return false;
        WithoutUndo(() =>
        {
            Block anchor = heading;
            foreach (var b in blocks)
            {
                if (heading.Parent == Body.Document) Body.Document.Blocks.InsertAfter(anchor, b);
                else Body.Document.Blocks.Add(b);
                anchor = b;
            }
            foreach (var chip in heading.Inlines.OfType<InlineUIContainer>().Where(i => i.Tag is FoldChipTag).ToList()) heading.Inlines.Remove(chip);
            heading.Tag = null;
        });
        if (!_loading) Changed();
        return true;
    }

    public bool IsFolded(Paragraph heading) => _folds.ContainsKey(heading);

    private static List<Block> RangeBelow(Paragraph heading, int level)
    {
        var list = new List<Block>();
        for (var b = heading.NextBlock; b != null; b = b.NextBlock)
        {
            if (b is Paragraph p && HeadingLevel(p) is int l && l > 0 && l <= level) break;
            list.Add(b);
        }
        return list;
    }

    private InlineUIContainer FoldChip(Paragraph heading, int count)
    {
        // Plain elements with fixed colors: this chip is never saved (Serialize removes it).
        var text = new TextBlock
        {
            Text = $"  ⋯ {count} hidden  ", FontSize = 11.5, FontWeight = FontWeights.Normal,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x87, 0x99)),
            Background = new SolidColorBrush(Color.FromArgb(0x26, 0x8A, 0x87, 0x99)),
            Cursor = Cursors.Hand, ToolTip = "Unfold", Margin = new Thickness(8, 0, 0, 0),
        };
        text.MouseLeftButtonUp += (_, e) => { e.Handled = true; Expand(heading); RefreshOutline(); };
        return new InlineUIContainer(text) { Tag = FoldChipTag, BaselineAlignment = BaselineAlignment.Center };
    }

    private void WithoutUndo(Action change)
    {
        // Folding moves text in and out of the page; keeping it out of undo avoids undo putting back a copy.
        Body.IsUndoEnabled = false;
        try { change(); }
        finally { Body.IsUndoEnabled = true; }
    }

    /// <summary>Re-folds headings that were folded when the page was saved.</summary>
    private void RestoreFolds()
    {
        foreach (var p in Body.Document.Blocks.OfType<Paragraph>().Where(p => p.Tag as string == CollapsedTag).ToList())
        {
            p.Tag = null;
            if (p.Parent == Body.Document) Collapse(p);
        }
    }

    /// <summary>
    /// The page as saved: XAML and plain text including folded (hidden) parts, with fold chips left out.
    /// Folded headings keep Tag="collapsed" so they fold again next time.
    /// </summary>
    public (string Xaml, string Text) Serialize()
    {
        var doc = Body.Document;
        foreach (var (heading, blocks) in _folds.ToList())
        {
            // The heading itself was deleted while folded: put its text back at the end rather than lose it.
            if (heading.Parent == doc) continue;
            WithoutUndo(() => { foreach (var b in blocks) doc.Blocks.Add(b); });
            _folds.Remove(heading);
        }
        if (_folds.Count == 0) return (SaveDocument(doc), PlainText(doc));

        var clone = (FlowDocument)XamlReader.Parse(SaveDocument(doc));
        var live = doc.Blocks.ToList();
        var copies = clone.Blocks.ToList();
        foreach (var (heading, blocks) in _folds.OrderByDescending(f => live.IndexOf(f.Key)))
        {
            int i = live.IndexOf(heading);
            if (i < 0 || i >= copies.Count) continue;
            Block anchor = copies[i];
            foreach (var b in blocks)
            {
                var copy = CloneBlock(b);
                clone.Blocks.InsertAfter(anchor, copy);
                anchor = copy;
            }
        }
        foreach (var p in clone.Blocks.OfType<Paragraph>().ToList()) // materialize: removing inlines changes the document
            foreach (var chip in p.Inlines.OfType<InlineUIContainer>().Where(c => c.Tag is FoldChipTag).ToList()) p.Inlines.Remove(chip);
        return (XamlWriter.Save(clone), PlainText(clone));
    }

    private static Block CloneBlock(Block b)
    {
        string xaml = ImageStore.WithoutSources(ImageStore.ImagesIn(b), () => XamlWriter.Save(b));
        return (Block)XamlReader.Parse(xaml);
    }
}

/// <summary>Pick a page to link to, or type a web address.</summary>
public sealed class LinkDialog : DialogShell
{
    private readonly TextBox _query = new() { FontSize = 15 };
    private readonly StackPanel _results = new();
    private readonly Note _from;
    private object? _choice;

    public string? Uri { get; private set; }
    public string LinkText { get; private set; } = "";

    public LinkDialog(string selected, Note from)
        : base("Add a link", "Link to another page, or paste a web address.", allowDelete: false, "Add link", width: 520)
    {
        HeaderGlyph = Ic.Link;
        _from = from;
        _query.Text = LooksLikeWeb(selected) ? selected : "";
        AddField("Page or web address", _query);
        AddField("Results", _results);
        _query.TextChanged += (_, _) => Fill();
        Loaded += (_, _) => _query.Focus();
        Fill();
    }

    private static bool LooksLikeWeb(string s) =>
        s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
        s.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || s.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ||
        (!s.Contains(' ') && s.Contains('.') && s.Length > 4 && !s.EndsWith('.'));

    private void Fill()
    {
        _results.Children.Clear();
        _choice = null;
        string q = _query.Text.Trim();
        var options = new List<(object Value, string Glyph, string Title, string Detail)>();
        if (LooksLikeWeb(q)) options.Add((q, Ic.Globe, q, "Web address"));
        var pages = NoteStore.ActiveNotes.Where(x => x.Note != _from)
            .Where(x => q.Length == 0 || x.Note.DisplayTitle.Contains(q, StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(x => q.Length > 0 && x.Note.DisplayTitle.StartsWith(q, StringComparison.CurrentCultureIgnoreCase))
            .ThenByDescending(x => x.Note.Edited).Take(8);
        foreach (var (b, s, n) in pages) options.Add((n, Ic.Note, n.DisplayTitle, $"{b.Name} › {s.Name}"));
        if (options.Count == 0) { _results.Children.Add(Ui.Text(q.Length == 0 ? "Type to find a page." : "No pages match. Type a full web address to link to a website.", muted: true, size: 12.5)); return; }
        foreach (var (value, glyph, title, detail) in options)
        {
            var rb = new RadioButton { GroupName = "link", Style = Ui.S("ChipRadio"), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 4) };
            var row = new DockPanel();
            row.Children.Add(Ui.Icon(glyph, 14, "Brush.Accent").Also(i => { i.Margin = new Thickness(0, 0, 10, 0); DockPanel.SetDock(i, Dock.Left); }));
            row.Children.Add(Ui.Text(detail, muted: true, size: 11.5).Also(t => { t.Margin = new Thickness(10, 0, 0, 0); DockPanel.SetDock(t, Dock.Right); }));
            row.Children.Add(Ui.Text(title));
            rb.Content = row;
            var v = value;
            rb.Checked += (_, _) => _choice = v;
            rb.MouseDoubleClick += (_, _) => { _choice = v; if (TrySave() == null) DialogResult = true; };
            _results.Children.Add(rb);
        }
        ((RadioButton)_results.Children[0]).IsChecked = true;
    }

    protected override string? TrySave()
    {
        switch (_choice)
        {
            case Note n:
                Uri = NoteStore.LinkTo(n);
                LinkText = n.DisplayTitle;
                return null;
            case string web:
                Uri = web.Contains("://") || web.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? web : "https://" + web;
                LinkText = web;
                return null;
        }
        return "Pick a page or type a web address.";
    }
}
