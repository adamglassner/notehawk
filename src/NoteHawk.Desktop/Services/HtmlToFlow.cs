using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using HtmlAgilityPack;
using NoteFormat = NoteHawk.Models.NoteFormat;

namespace NoteHawk.Services;

/// <summary>
/// Turns HTML (Evernote ENML, OneNote/Word web-page exports, saved web pages) into a NoteHawk page.
/// Keeps paragraphs, headings, bold/italic/underline/strikethrough, colors, highlights, font sizes, alignment,
/// lists, checkboxes (Evernote to-dos) and pictures. Tables come in as one line per row.
/// </summary>
public sealed partial class HtmlToFlow
{
    /// <summary>Given an &lt;img src&gt; or &lt;en-media hash&gt;, returns the stored picture name (or null to skip it).</summary>
    private readonly Func<HtmlNode, string?> _image;
    private readonly FlowDocument _doc = new();
    private readonly Stack<BlockCollection> _blocks = new();
    private Paragraph? _para;
    public int Images { get; private set; }

    private HtmlToFlow(Func<HtmlNode, string?> image)
    {
        _image = image;
        _blocks.Push(_doc.Blocks);
    }

    public static FlowDocument Convert(string html, Func<HtmlNode, string?> image, out int images)
    {
        var page = new HtmlDocument { OptionFixNestedTags = true };
        page.LoadHtml(html);
        var root = page.DocumentNode.SelectSingleNode("//en-note") ?? page.DocumentNode.SelectSingleNode("//body") ?? page.DocumentNode;
        var c = new HtmlToFlow(image);
        c.Walk(root, new Fmt());
        c.Flush();
        if (c._doc.Blocks.Count == 0) c._doc.Blocks.Add(new Paragraph());
        LeftAlign(c._doc.Blocks); // FlowDocument text is justified unless told otherwise
        images = c.Images;
        return c._doc;
    }

    public static FlowDocument Convert(string html, Func<HtmlNode, string?> image) => Convert(html, image, out _);

    private static void LeftAlign(IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            if (block.ReadLocalValue(Block.TextAlignmentProperty) == DependencyProperty.UnsetValue) block.TextAlignment = TextAlignment.Left;
            switch (block)
            {
                case List list: foreach (var li in list.ListItems) LeftAlign(li.Blocks); break;
                case System.Windows.Documents.Section s: LeftAlign(s.Blocks); break;
                case Table t: foreach (var g in t.RowGroups) foreach (var r in g.Rows) foreach (var cell in r.Cells) LeftAlign(cell.Blocks); break;
            }
        }
    }

    /// <summary>The page's &lt;title&gt;, if it has one.</summary>
    public static string? TitleOf(string html)
    {
        var page = new HtmlDocument();
        page.LoadHtml(html);
        var t = page.DocumentNode.SelectSingleNode("//title")?.InnerText;
        return string.IsNullOrWhiteSpace(t) ? null : HtmlEntity.DeEntitize(t).Trim();
    }

    private sealed record Fmt
    {
        public bool Bold { get; init; }
        public bool Italic { get; init; }
        public bool Underline { get; init; }
        public bool Strike { get; init; }
        public Color? Color { get; init; }
        public Color? Back { get; init; }
        public double? Size { get; init; }
        public string? Font { get; init; }
        public bool Pre { get; init; }
        /// <summary>Web address of the link the text is in (0.8: links stay clickable).</summary>
        public Uri? Link { get; init; }
    }

    private static readonly HashSet<string> BlockTags = ["p", "div", "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "pre", "li", "tr", "section", "article", "header", "footer", "address", "center", "dd", "dt", "figure", "figcaption"];

    private void Walk(HtmlNode node, Fmt fmt)
    {
        foreach (var child in node.ChildNodes.ToList()) Visit(child, fmt);
    }

    private void Visit(HtmlNode node, Fmt fmt)
    {
        switch (node.NodeType)
        {
            case HtmlNodeType.Comment: return;
            case HtmlNodeType.Text:
                Text(HtmlEntity.DeEntitize(node.InnerText), fmt);
                return;
        }
        string tag = node.Name.ToLowerInvariant();
        if (tag is "script" or "style" or "head" or "title" or "meta" or "link") return;

        fmt = Styled(node, tag, fmt);
        switch (tag)
        {
            case "br":
                Para().Inlines.Add(new LineBreak());
                return;
            case "hr":
                Flush();
                _blocks.Peek().Add(new Paragraph(new Run("────────────")) { Foreground = Brushes.Gray, TextAlignment = TextAlignment.Center });
                return;
            case "img":
            case "en-media":
                Picture(node);
                return;
            case "en-todo":
                Text((node.GetAttributeValue("checked", "false") == "true" ? NoteFormat.Done : NoteFormat.Open) + " ", fmt with { Bold = false });
                return;
            case "input" when node.GetAttributeValue("type", "") == "checkbox":
                Text((node.Attributes.Contains("checked") ? NoteFormat.Done : NoteFormat.Open) + " ", fmt);
                return;
            case "ul":
            case "ol":
                ListOf(node, tag == "ol", fmt);
                return;
            case "table":
                foreach (var row in node.Descendants("tr").ToList())
                {
                    Flush();
                    var cells = row.Elements("td").Concat(row.Elements("th")).ToList();
                    for (int i = 0; i < cells.Count; i++)
                    {
                        if (i > 0) Para().Inlines.Add(new Run("\t"));
                        Walk(cells[i], cells[i].Name == "th" ? fmt with { Bold = true } : fmt);
                    }
                    Flush();
                }
                return;
        }

        if (BlockTags.Contains(tag))
        {
            Flush();
            Walk(node, fmt);
            if (_para != null) ApplyBlockStyle(node, tag, _para);
            Flush();
            return;
        }
        Walk(node, fmt);
    }

    private void ListOf(HtmlNode list, bool numbered, Fmt fmt)
    {
        Flush();
        bool todo = list.GetAttributeValue("data-todo", "") is "true" || list.Attributes.Contains("data-todo");
        var wpfList = new List { MarkerStyle = numbered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc, Margin = new Thickness(0, 2, 0, 2) };
        foreach (var li in list.Elements("li"))
        {
            var item = new ListItem();
            _blocks.Push(item.Blocks);
            if (todo) Text((li.GetAttributeValue("data-checked", "false") == "true" ? NoteFormat.Done : NoteFormat.Open) + " ", fmt);
            Walk(li, Styled(li, "li", fmt));
            Flush();
            _blocks.Pop();
            if (item.Blocks.Count == 0) item.Blocks.Add(new Paragraph());
            wpfList.ListItems.Add(item);
        }
        if (todo)
        {
            // Checklists read better as plain lines with boxes than as a bulleted list.
            foreach (var item in wpfList.ListItems.ToList())
                foreach (var block in item.Blocks.ToList()) { item.Blocks.Remove(block); _blocks.Peek().Add(block); }
            return;
        }
        if (wpfList.ListItems.Count > 0) _blocks.Peek().Add(wpfList);
    }

    private void Picture(HtmlNode node)
    {
        string? name = null;
        try { name = _image(node); } catch { /* skip pictures that can't be read */ }
        if (name == null)
        {
            string alt = node.GetAttributeValue("alt", "");
            if (alt.Length > 0) Para().Inlines.Add(new Run($"[{alt}]") { Foreground = Brushes.Gray });
            return;
        }
        double width = ParseLength(node.GetAttributeValue("width", "")) ?? ParseLength(StyleValue(node, "width") ?? "") ?? 0;
        var img = ImageStore.Create(name, width > 0 ? Math.Min(width, 760) : 0);
        Images++;
        Para().Inlines.Add(new InlineUIContainer(img) { BaselineAlignment = BaselineAlignment.Bottom });
    }

    private Paragraph Para()
    {
        if (_para == null)
        {
            _para = new Paragraph { Margin = new Thickness(0, 0, 0, 6) };
            _blocks.Peek().Add(_para);
        }
        return _para;
    }

    private void Flush() => _para = null;

    private void Text(string text, Fmt fmt)
    {
        if (!fmt.Pre)
        {
            text = Spaces().Replace(text, " ");
            if (_para == null || _para.Inlines.Count == 0 || EndsWithSpace(_para)) text = text.TrimStart();
            if (text.Length == 0) return;
        }
        var run = new Run(text);
        if (fmt.Bold) run.FontWeight = FontWeights.Bold;
        if (fmt.Italic) run.FontStyle = FontStyles.Italic;
        if (fmt.Underline || fmt.Strike)
        {
            var d = new TextDecorationCollection();
            if (fmt.Underline) d.Add(TextDecorations.Underline[0]);
            if (fmt.Strike) d.Add(TextDecorations.Strikethrough[0]);
            run.TextDecorations = d;
        }
        if (fmt.Color is Color c && !IsBlackOrWhite(c)) run.Foreground = new SolidColorBrush(c);
        if (fmt.Back is Color b && !IsWhite(b)) run.Background = new SolidColorBrush(Color.FromArgb(0x66, b.R, b.G, b.B));
        if (fmt.Size is double size && Math.Abs(size - 15) > 0.5) run.FontSize = Math.Clamp(size, 8, 72);
        if (!string.IsNullOrWhiteSpace(fmt.Font)) run.FontFamily = new FontFamily(fmt.Font);
        if (fmt.Link is { } uri)
        {
            // Next to the previous piece of the same link: add to it, so one link stays one link.
            if (Para().Inlines.LastInline is Hyperlink last && last.NavigateUri == uri) last.Inlines.Add(run);
            else
            {
                var link = new Hyperlink(run) { NavigateUri = uri, TextDecorations = null }; // the run has its own underline
                if (run.Foreground != null) link.Foreground = run.Foreground;
                Para().Inlines.Add(link);
            }
            return;
        }
        Para().Inlines.Add(run);
    }

    private static bool EndsWithSpace(Paragraph p) =>
        p.Inlines.LastInline is Run r ? r.Text.EndsWith(' ') || r.Text.EndsWith('\t') : p.Inlines.LastInline is LineBreak;

    // Black and white text colors are left as "automatic" so imported notes follow light/dark mode.
    private static bool IsBlackOrWhite(Color c) => (c.R < 40 && c.G < 40 && c.B < 40) || IsWhite(c);
    private static bool IsWhite(Color c) => c.R > 245 && c.G > 245 && c.B > 245;

    private static Fmt Styled(HtmlNode node, string tag, Fmt fmt)
    {
        fmt = tag switch
        {
            "b" or "strong" or "th" => fmt with { Bold = true },
            "i" or "em" or "cite" => fmt with { Italic = true },
            "u" or "ins" => fmt with { Underline = true },
            "s" or "strike" or "del" => fmt with { Strike = true },
            "a" => fmt with
            {
                Underline = true, Color = Color.FromRgb(0x2F, 0x7F, 0xD8),
                Link = Uri.TryCreate(node.GetAttributeValue("href", ""), UriKind.Absolute, out var href) && href.Scheme is "http" or "https" or "mailto" ? href : fmt.Link,
            },
            "code" or "tt" or "kbd" => fmt with { Font = "Consolas" },
            "pre" => fmt with { Font = "Consolas", Pre = true },
            "h1" => fmt with { Bold = true, Size = 26 },
            "h2" => fmt with { Bold = true, Size = 20 },
            "h3" => fmt with { Bold = true, Size = 17 },
            "h4" or "h5" or "h6" => fmt with { Bold = true },
            "mark" => fmt with { Back = Color.FromRgb(0xFF, 0xD4, 0x3B) },
            "font" => FontTag(node, fmt),
            _ => fmt,
        };
        string? style = node.GetAttributeValue("style", null);
        if (string.IsNullOrWhiteSpace(style)) return fmt;
        foreach (var part in style.Split(';'))
        {
            int colon = part.IndexOf(':');
            if (colon < 0) continue;
            string key = part[..colon].Trim().ToLowerInvariant(), value = part[(colon + 1)..].Trim().ToLowerInvariant().Replace("!important", "").Trim();
            switch (key)
            {
                case "font-weight": fmt = fmt with { Bold = value is "bold" or "bolder" || (int.TryParse(value, out int w) && w >= 600) }; break;
                case "font-style": fmt = fmt with { Italic = value.Contains("italic") || value.Contains("oblique") }; break;
                case "text-decoration" or "text-decoration-line":
                    if (value.Contains("underline")) fmt = fmt with { Underline = true };
                    if (value.Contains("line-through")) fmt = fmt with { Strike = true };
                    break;
                case "color": if (ParseColor(value) is Color c) fmt = fmt with { Color = c }; break;
                case "background-color" or "background": if (ParseColor(value) is Color b) fmt = fmt with { Back = b }; break;
                case "font-size": if (ParseLength(value) is double px) fmt = fmt with { Size = px }; break;
                case "font-family":
                    string family = value.Split(',')[0].Trim('\'', '"', ' ');
                    if (family.Length > 0 && family is not ("sans-serif" or "serif" or "calibri" or "segoe ui" or "arial" or "helvetica" or "-apple-system" or "system-ui"))
                        fmt = fmt with { Font = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(family) };
                    break;
                case "--en-highlight": if (ParseColor(value) is Color h) fmt = fmt with { Back = h }; break;
            }
        }
        return fmt;
    }

    private static Fmt FontTag(HtmlNode node, Fmt fmt)
    {
        if (ParseColor(node.GetAttributeValue("color", "")) is Color c) fmt = fmt with { Color = c };
        if (int.TryParse(node.GetAttributeValue("size", ""), out int s)) fmt = fmt with { Size = s switch { <= 1 => 10, 2 => 13, 3 => 15, 4 => 18, 5 => 24, 6 => 32, _ => 40 } };
        string face = node.GetAttributeValue("face", "");
        if (face.Length > 0) fmt = fmt with { Font = face.Split(',')[0].Trim() };
        return fmt;
    }

    private static void ApplyBlockStyle(HtmlNode node, string tag, Paragraph p)
    {
        if (tag is "h1" or "h2" or "h3" or "h4" or "h5" or "h6") p.Margin = new Thickness(0, 12, 0, 4);
        if (tag == "blockquote")
        {
            p.BorderBrush = new SolidColorBrush(Color.FromRgb(0x9C, 0x85, 0xFF));
            p.BorderThickness = new Thickness(3, 0, 0, 0);
            p.Padding = new Thickness(12, 2, 0, 2);
        }
        if (tag == "center") p.TextAlignment = TextAlignment.Center;
        string align = (StyleValue(node, "text-align") ?? node.GetAttributeValue("align", "")).ToLowerInvariant();
        // Only when the page says so (reading p.TextAlignment here gave the document's default, justified).
        if (align is "center") p.TextAlignment = TextAlignment.Center;
        else if (align is "right") p.TextAlignment = TextAlignment.Right;
        else if (align is "justify") p.TextAlignment = TextAlignment.Justify;
        if (ParseColor(StyleValue(node, "background-color") ?? "") is Color bg && !IsWhite(bg))
        {
            p.Background = new SolidColorBrush(Color.FromArgb(0x33, bg.R, bg.G, bg.B));
            p.Padding = new Thickness(12, 8, 12, 8);
        }
    }

    private static string? StyleValue(HtmlNode node, string key)
    {
        string style = node.GetAttributeValue("style", "");
        foreach (var part in style.Split(';'))
        {
            int colon = part.IndexOf(':');
            if (colon > 0 && part[..colon].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) return part[(colon + 1)..].Trim();
        }
        return null;
    }

    /// <summary>CSS lengths in WPF pixels (px, pt, em; plain numbers are px).</summary>
    public static double? ParseLength(string value)
    {
        var m = Length().Match(value.Trim().ToLowerInvariant());
        if (!m.Success || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double n)) return null;
        return m.Groups[2].Value switch
        {
            "pt" => n * 4 / 3,
            "em" or "rem" => n * 15,
            "%" => null,
            _ => n,
        };
    }

    public static Color? ParseColor(string value)
    {
        value = value.Trim();
        if (value.Length == 0) return null;
        var rgb = Rgb().Match(value);
        if (rgb.Success)
            return Color.FromRgb(Byte(rgb.Groups[1].Value), Byte(rgb.Groups[2].Value), Byte(rgb.Groups[3].Value));
        try
        {
            if (value.StartsWith('#') && value.Length == 4) value = "#" + string.Concat(value[1..].Select(ch => $"{ch}{ch}"));
            return ColorConverter.ConvertFromString(value.Split(' ')[0]) is Color c && c.A > 0 ? Color.FromRgb(c.R, c.G, c.B) : null;
        }
        catch { return null; }
    }

    private static byte Byte(string s) => (byte)Math.Clamp(double.Parse(s, CultureInfo.InvariantCulture), 0, 255);

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"^([0-9.]+)\s*(px|pt|em|rem|%)?")] private static partial Regex Length();
    [GeneratedRegex(@"rgba?\(\s*([0-9.]+)\s*,\s*([0-9.]+)\s*,\s*([0-9.]+)")] private static partial Regex Rgb();
}
