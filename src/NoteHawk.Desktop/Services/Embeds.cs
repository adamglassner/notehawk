using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NoteHawk.Models;
using Section = System.Windows.Documents.Section;
using NoteHawk.Views;

namespace NoteHawk.Services;

/// <summary>
/// Things inside a page that aren't plain text: file attachments (cards), equations and code blocks. A page stores
/// only a tag for each (the file, the equation's source, the code's language); the visible parts are rebuilt when the
/// page loads, so saved pages stay small and follow light and dark mode.
/// </summary>
public static class Embeds
{
    public const string AttachPrefix = "attach:";
    public const string MathPrefix = "math:";
    public const string CodePrefix = "code:";
    public const string CodeHeadTag = "codehead";

    /// <summary>Raised when an attachment card or equation changed the page (removed, edited).</summary>
    public static event Action<FlowDocument>? DocumentChanged;

    internal static void Touch(DependencyObject inside)
    {
        if (FindDocument(inside) is { } doc) DocumentChanged?.Invoke(doc);
    }

    private static FlowDocument? FindDocument(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is FlowDocument doc) return doc;
            d = d is FrameworkElement fe ? fe.Parent ?? LogicalTreeHelper.GetParent(fe) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    /// <summary>Every embedded holder (Border with an attach:/math: tag) in a document.</summary>
    public static IEnumerable<Border> Holders(FlowDocument doc) => Walk(doc.Blocks).ToList();

    private static IEnumerable<Border> Walk(IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case BlockUIContainer { Child: Border b } when b.Tag is string: yield return b; break;
                case Paragraph p: foreach (var b in WalkInlines(p.Inlines)) yield return b; break;
                case List list: foreach (var li in list.ListItems) foreach (var b in Walk(li.Blocks)) yield return b; break;
                case Section s: foreach (var b in Walk(s.Blocks)) yield return b; break;
                case Table t:
                    foreach (var g in t.RowGroups) foreach (var r in g.Rows) foreach (var c in r.Cells) foreach (var b in Walk(c.Blocks)) yield return b;
                    break;
            }
        }
    }

    private static IEnumerable<Border> WalkInlines(InlineCollection inlines)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case InlineUIContainer { Child: Border b } when b.Tag is string: yield return b; break;
                case Span span: foreach (var b in WalkInlines(span.Inlines)) yield return b; break;
            }
        }
    }

    public static IEnumerable<Section> CodeSections(IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case Section s when s.Tag is string t && t.StartsWith(CodePrefix): yield return s; break;
                case Section s: foreach (var c in CodeSections(s.Blocks)) yield return c; break;
                case List list: foreach (var li in list.ListItems) foreach (var c in CodeSections(li.Blocks)) yield return c; break;
                case Table t:
                    foreach (var g in t.RowGroups) foreach (var r in g.Rows) foreach (var c in r.Cells) foreach (var cs in CodeSections(c.Blocks)) yield return cs;
                    break;
            }
        }
    }

    /// <summary>Builds the visible parts after a page loads.</summary>
    public static void Rehydrate(FlowDocument doc)
    {
        foreach (var holder in Holders(doc))
        {
            if (holder.Child != null) continue;
            string tag = (string)holder.Tag;
            if (tag.StartsWith(AttachPrefix)) holder.Child = Attachments.Card(holder, tag);
            else if (tag.StartsWith(InkBlocks.Prefix)) holder.Child = new InkBlockView(holder);
            else if (tag.StartsWith(AudioClips.Prefix)) holder.Child = new AudioCard(holder);
            else if (tag.StartsWith(MathPrefix)) holder.Child = MathRender.Render(tag[MathPrefix.Length..]);
            if (tag.StartsWith(MathPrefix)) MathRender.Hook(holder);
        }
        foreach (var code in CodeSections(doc.Blocks).ToList()) CodeBlocks.Prepare(code);
    }

    /// <summary>Runs <paramref name="save"/> with the visible parts taken out, so only the tags are written.</summary>
    public static T WithoutCards<T>(FlowDocument doc, Func<T> save)
    {
        var holders = Holders(doc).Where(h => h.Child != null).Select(h => (h, h.Child)).ToList();
        var heads = CodeSections(doc.Blocks).SelectMany(s => s.Blocks.OfType<BlockUIContainer>().Where(b => b.Tag as string == CodeHeadTag).Select(b => (s, b))).ToList();
        foreach (var (h, _) in holders) h.Child = null;
        var removed = new List<(Section S, BlockUIContainer B, Block? After)>();
        foreach (var (s, b) in heads)
        {
            removed.Add((s, b, b.PreviousBlock));
            s.Blocks.Remove(b);
        }
        try { return save(); }
        finally
        {
            foreach (var (h, child) in holders) h.Child = child;
            foreach (var (s, b, after) in removed)
            {
                if (after != null && after.Parent == s) s.Blocks.InsertAfter(after, b);
                else if (s.Blocks.FirstBlock != null) s.Blocks.InsertBefore(s.Blocks.FirstBlock, b);
                else s.Blocks.Add(b);
            }
        }
    }

    /// <summary>Text for search: attachment names and equations (code is already plain text).</summary>
    public static string SearchText(FlowDocument doc)
    {
        var sb = new StringBuilder();
        foreach (var h in Holders(doc))
        {
            string tag = (string)h.Tag;
            if (Attachments.Parse(tag) is { } a) sb.Append('\n').Append("📎 ").Append(a.Name);
            else if (AudioClips.Parse(tag) is { } rec) sb.Append('\n').Append("🎙 ").Append(rec.Name);
            else if (tag.StartsWith(InkBlocks.Prefix)) sb.Append('\n').Append("✏ Drawing");
            else if (tag.StartsWith(MathPrefix)) sb.Append('\n').Append(tag[MathPrefix.Length..]);
        }
        return sb.ToString();
    }

    /// <summary>The paragraph's container block list, for inserting a block after the caret's paragraph.</summary>
    public static void InsertBlockAfterCaret(RichTextBox box, Block block)
    {
        var p = box.CaretPosition.Paragraph;
        if (p == null)
        {
            box.Document.Blocks.Add(block);
        }
        else if (p.Inlines.Count == 0 || new TextRange(p.ContentStart, p.ContentEnd).Text.Length == 0)
        {
            p.SiblingBlocks!.InsertBefore(p, block); // an empty line: use it (it stays as the line after)
        }
        else p.SiblingBlocks!.InsertAfter(p, block);
        if (block.NextBlock == null) block.SiblingBlocks!.InsertAfter(block, new Paragraph());
        box.CaretPosition = block.NextBlock!.ContentStart;
    }
}

/// <summary>Files attached to pages. Stored in the data folder's attachments\ folder.</summary>
public static class Attachments
{
    public const long MaxBytes = 100L * 1024 * 1024;

    public static string Folder => System.IO.Path.Combine(AppSettings.Root, "attachments");
    public static string PathOf(string stored) => System.IO.Path.Combine(Folder, System.IO.Path.GetFileName(stored));

    public sealed record Info(string Stored, string Name, long Size);

    // Attached files, drawings (ink:) and recordings (audio:) all keep their file in the attachments folder.
    private static readonly Regex StoredPattern = new(@"(?:attach|ink|audio):([0-9a-f]{24}(?:\.[a-z0-9]{1,10})?)\|", RegexOptions.Compiled);

    public static IEnumerable<string> NamesIn(string? xaml) =>
        string.IsNullOrEmpty(xaml) ? [] : StoredPattern.Matches(xaml).Select(m => m.Groups[1].Value);

    public static Info? Parse(string? tag)
    {
        if (tag == null || !tag.StartsWith(Embeds.AttachPrefix)) return null;
        var parts = tag[Embeds.AttachPrefix.Length..].Split('|');
        if (parts.Length < 3 || !long.TryParse(parts[2], out var size)) return null;
        return new Info(parts[0], parts[1], size);
    }

    public static string Tag(Info i) => $"{Embeds.AttachPrefix}{i.Stored}|{i.Name.Replace("|", "_")}|{i.Size}";

    /// <summary>Copies a file in. Returns null (with a message) when it's too big.</summary>
    public static Info? Save(string file)
    {
        var fi = new FileInfo(file);
        if (fi.Length > MaxBytes)
        {
            Toaster.Show($"{fi.Name} is too big to attach (the limit is {MaxBytes / 1024 / 1024} MB).");
            return null;
        }
        var bytes = File.ReadAllBytes(file);
        string ext = System.IO.Path.GetExtension(file).ToLowerInvariant();
        if (ext.Length > 11 || !Regex.IsMatch(ext, @"^\.[a-z0-9]+$")) ext = "";
        string stored = Convert.ToHexString(SHA256.HashData(bytes))[..24].ToLowerInvariant() + ext;
        Directory.CreateDirectory(Folder);
        if (!File.Exists(PathOf(stored))) File.WriteAllBytes(PathOf(stored), bytes);
        return new Info(stored, fi.Name, fi.Length);
    }

    /// <summary>Attaches files at the caret (each on its own line).</summary>
    public static int Insert(RichTextBox box, IEnumerable<string> files)
    {
        int n = 0;
        foreach (var f in files)
        {
            if (Save(f) is not { } info) continue;
            var holder = new Border { Tag = Tag(info) };
            holder.Child = Card(holder, (string)holder.Tag);
            Embeds.InsertBlockAfterCaret(box, new BlockUIContainer(holder) { Margin = new Thickness(0, 4, 0, 4) });
            n++;
        }
        return n;
    }

    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} bytes",
        < 1024 * 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes / 1024.0 / 1024.0:0.#} MB",
    };

    private static string GlyphFor(string name) => System.IO.Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".pdf" => Ic.Pdf,
        ".zip" or ".7z" or ".rar" => Ic.Zip,
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" => Ic.Image,
        ".xlsx" or ".xls" or ".csv" => Ic.Grid,
        ".mp3" or ".wav" or ".m4a" => Ic.Mic,
        _ => Ic.Document,
    };

    /// <summary>The card shown in the page: icon, name, size; click to open, right-click for more.</summary>
    public static FrameworkElement Card(Border holder, string tag)
    {
        var info = Parse(tag);
        var card = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(12, 8, 14, 8), HorizontalAlignment = HorizontalAlignment.Left, Cursor = Cursors.Hand, MinWidth = 220 };
        card.SetResourceReference(Border.BackgroundProperty, "Brush.Surface");
        card.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
        var row = new DockPanel();
        var badge = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 10, 0), Child = Ui.Icon(info == null ? Ic.Attach : GlyphFor(info.Name), 16, "Brush.Accent").Also(i => i.HorizontalAlignment = HorizontalAlignment.Center) };
        badge.SetResourceReference(Border.BackgroundProperty, "Brush.AccentSoft");
        DockPanel.SetDock(badge, Dock.Left);
        row.Children.Add(badge);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Ui.Text(info?.Name ?? "Attachment", size: 13.5, weight: FontWeights.SemiBold));
        bool here = info != null && File.Exists(PathOf(info.Stored));
        text.Children.Add(Ui.Text(info == null ? "" : here ? $"{Size(info.Size)} · click to open" : $"{Size(info.Size)} · not on this PC yet (it arrives with sync)", muted: true, size: 11.5));
        row.Children.Add(text);
        card.Child = row;
        card.ToolTip = info?.Name;
        System.Windows.Automation.AutomationProperties.SetName(card, "Attachment " + info?.Name);
        if (info != null)
        {
            card.MouseLeftButtonUp += (_, e) => { e.Handled = true; Open(info); };
            var menu = new ContextMenu();
            menu.Items.Add(NotesView.Item(Ic.Open, "Open", () => Open(info)));
            menu.Items.Add(NotesView.Item(Ic.Download, "Save a copy…", () => SaveCopy(info)));
            menu.Items.Add(NotesView.Item(Ic.Delete, "Remove from page", () => Remove(holder), danger: true));
            card.ContextMenu = menu;
        }
        return card;
    }

    /// <summary>The file's bytes, or null when it isn't on this PC.</summary>
    public static byte[]? Bytes(string stored)
    {
        try { return File.Exists(PathOf(stored)) ? File.ReadAllBytes(PathOf(stored)) : null; }
        catch { return null; }
    }

    /// <summary>Opens a copy with its own name in a temporary folder, in the app Windows uses for it.</summary>
    public static string? Open(Info info, bool launch = true)
    {
        var bytes = Bytes(info.Stored);
        if (bytes == null) { Toaster.Show($"{info.Name} isn't on this PC yet. It arrives the next time NoteHawk syncs."); return null; }
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "NoteHawk", "open", info.Stored[..12]);
        Directory.CreateDirectory(dir);
        string path = System.IO.Path.Combine(dir, string.Concat(info.Name.Split(System.IO.Path.GetInvalidFileNameChars())));
        try
        {
            File.WriteAllBytes(path, bytes);
            if (launch) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception e) { Toaster.Show($"Couldn't open {info.Name}: {e.Message}"); return null; }
        return path;
    }

    private static void SaveCopy(Info info)
    {
        var bytes = Bytes(info.Stored);
        if (bytes == null) { Toaster.Show($"{info.Name} isn't on this PC yet."); return; }
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = info.Name, Title = "Save a copy" };
        if (dlg.ShowDialog() != true) return;
        File.WriteAllBytes(dlg.FileName, bytes);
        Toaster.Show($"Saved {System.IO.Path.GetFileName(dlg.FileName)}");
    }

    private static void Remove(Border holder)
    {
        switch (holder.Parent)
        {
            case BlockUIContainer block when block.SiblingBlocks != null:
                var siblings = block.SiblingBlocks;
                Embeds.Touch(block);
                siblings.Remove(block);
                break;
            case InlineUIContainer inline when inline.SiblingInlines != null:
                Embeds.Touch(inline);
                inline.SiblingInlines.Remove(inline);
                break;
        }
    }

    /// <summary>Deletes attachment files no page, Trash item, template or page history uses.</summary>
    public static int CleanUnused(HashSet<string> used, TimeSpan age)
    {
        if (!Directory.Exists(Folder)) return 0;
        int removed = 0;
        foreach (var file in Directory.GetFiles(Folder))
        {
            string name = System.IO.Path.GetFileName(file);
            if (used.Contains(name) || DateTime.Now - File.GetLastWriteTime(file) < age) continue;
            try { File.Delete(file); removed++; } catch (IOException) { }
        }
        return removed;
    }
}

/// <summary>
/// Equations typed in a simple linear form: x^2, x_1, \frac{a}{b}, \sqrt{x}, Greek letters (\alpha, \pi…) and
/// symbols (\le, \ne, \infty, \sum, \int…). Shown as a small formula in the line.
/// </summary>
public static class MathRender
{
    private static readonly Dictionary<string, string> Symbols = new()
    {
        ["alpha"] = "α", ["beta"] = "β", ["gamma"] = "γ", ["delta"] = "δ", ["epsilon"] = "ε", ["zeta"] = "ζ", ["eta"] = "η", ["theta"] = "θ",
        ["iota"] = "ι", ["kappa"] = "κ", ["lambda"] = "λ", ["mu"] = "μ", ["nu"] = "ν", ["xi"] = "ξ", ["pi"] = "π", ["rho"] = "ρ", ["sigma"] = "σ",
        ["tau"] = "τ", ["phi"] = "φ", ["chi"] = "χ", ["psi"] = "ψ", ["omega"] = "ω",
        ["Gamma"] = "Γ", ["Delta"] = "Δ", ["Theta"] = "Θ", ["Lambda"] = "Λ", ["Pi"] = "Π", ["Sigma"] = "Σ", ["Phi"] = "Φ", ["Psi"] = "Ψ", ["Omega"] = "Ω",
        ["infty"] = "∞", ["sum"] = "∑", ["prod"] = "∏", ["int"] = "∫", ["pm"] = "±", ["mp"] = "∓", ["times"] = "×", ["cdot"] = "·", ["div"] = "÷",
        ["le"] = "≤", ["leq"] = "≤", ["ge"] = "≥", ["geq"] = "≥", ["ne"] = "≠", ["neq"] = "≠", ["approx"] = "≈", ["equiv"] = "≡", ["to"] = "→",
        ["rightarrow"] = "→", ["leftarrow"] = "←", ["Rightarrow"] = "⇒", ["deg"] = "°", ["partial"] = "∂", ["nabla"] = "∇", ["in"] = "∈",
        ["notin"] = "∉", ["subset"] = "⊂", ["cup"] = "∪", ["cap"] = "∩", ["forall"] = "∀", ["exists"] = "∃", ["emptyset"] = "∅", ["degree"] = "°",
        ["angle"] = "∠", ["perp"] = "⊥", ["propto"] = "∝", ["sqrt"] = "√", ["ldots"] = "…", ["cdots"] = "⋯",
    };

    private static readonly FontFamily MathFont = new("Cambria Math, Cambria, Segoe UI");

    // ----- Parsing -----

    private abstract record MNode;
    private sealed record MText(string Text, bool Italic) : MNode;
    private sealed record MRow(List<MNode> Items) : MNode;
    private sealed record MScript(MNode Base, MNode? Sup, MNode? Sub) : MNode;
    private sealed record MFrac(MNode Num, MNode Den) : MNode;
    private sealed record MSqrt(MNode Body) : MNode;

    private sealed class Parser(string s)
    {
        private int _i;

        public MRow Row(char? until = null)
        {
            var items = new List<MNode>();
            while (_i < s.Length && (until == null || s[_i] != until))
            {
                var atom = Atom();
                if (atom == null) continue;
                MNode? sup = null, sub = null;
                while (_i < s.Length && (s[_i] == '^' || s[_i] == '_'))
                {
                    char op = s[_i++];
                    var arg = Argument() ?? new MText("", false);
                    if (op == '^') sup = arg; else sub = arg;
                }
                items.Add(sup != null || sub != null ? new MScript(atom, sup, sub) : atom);
            }
            if (until != null && _i < s.Length) _i++; // closing } or )
            return new MRow(items);
        }

        /// <summary>After ^ or _ or \frac: {group}, (group) or a single atom.</summary>
        private MNode? Argument()
        {
            while (_i < s.Length && s[_i] == ' ') _i++;
            if (_i >= s.Length) return null;
            if (s[_i] == '{') { _i++; return Row('}'); }
            if (s[_i] == '(') { _i++; return Row(')'); }
            if (char.IsDigit(s[_i])) return new MText(s[_i++].ToString(), false);
            return Atom();
        }

        private MNode? Atom()
        {
            char c = s[_i];
            if (c == ' ') { _i++; return new MText(" ", false); }
            if (c == '{') { _i++; return Row('}'); }
            if (c == '\\')
            {
                int start = ++_i;
                while (_i < s.Length && char.IsLetter(s[_i])) _i++;
                string name = s[start.._i];
                if (name == "frac") return new MFrac(Argument() ?? new MText("", false), Argument() ?? new MText("", false));
                if (name == "sqrt") return new MSqrt(Argument() ?? new MText("", false));
                if (name.Length == 0 && _i < s.Length) return new MText(s[_i++].ToString(), false); // \{ \\ …
                return new MText(Symbols.GetValueOrDefault(name, "\\" + name), false);
            }
            if (s.AsSpan(_i).StartsWith("sqrt(")) { _i += 5; return new MSqrt(Row(')')); }
            if (char.IsDigit(c) || c == '.')
            {
                int start = _i;
                while (_i < s.Length && (char.IsDigit(s[_i]) || s[_i] == '.')) _i++;
                return new MText(s[start.._i], false);
            }
            _i++;
            if (char.IsLetter(c)) return new MText(c.ToString(), Italic: c < 128);
            return new MText(c switch { '-' => "−", '*' => "·", _ => c.ToString() }, false);
        }
    }

    // ----- Drawing -----

    /// <summary>The formula as a small element (inherits the text color).</summary>
    public static FrameworkElement Render(string source, double size = 17)
    {
        FrameworkElement el;
        try { el = Draw(new Parser(source).Row(), size); }
        catch { el = Text(source, size, false); }
        el.Margin = new Thickness(2, 0, 2, 0);
        el.VerticalAlignment = VerticalAlignment.Center;
        el.Cursor = Cursors.Hand;
        el.ToolTip = "Equation · click to edit";
        System.Windows.Automation.AutomationProperties.SetName(el, "Equation " + source);
        return el;
    }

    private static TextBlock Text(string t, double size, bool italic) => new()
    {
        Text = t, FontFamily = MathFont, FontSize = size, FontStyle = italic ? FontStyles.Italic : FontStyles.Normal,
        VerticalAlignment = VerticalAlignment.Center, Margin = t is "=" or "+" or "−" or "≤" or "≥" or "≠" or "≈" or "×" or "±" or "→" ? new Thickness(3, 0, 3, 0) : new Thickness(0),
    };

    private static FrameworkElement Draw(MNode node, double size) => node switch
    {
        MText t => Text(t.Text, size, t.Italic),
        MRow r => Row(r, size),
        MScript sc => Script(sc, size),
        MFrac f => Fraction(f, size),
        MSqrt q => Root(q, size),
        _ => new TextBlock(),
    };

    private static FrameworkElement Row(MRow r, double size)
    {
        if (r.Items.Count == 1) return Draw(r.Items[0], size);
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var item in r.Items) panel.Children.Add(Draw(item, size));
        return panel;
    }

    private static FrameworkElement Script(MScript sc, double size)
    {
        var grid = new Grid { VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(Draw(sc.Base, size));
        double small = Math.Max(9, size * 0.68);
        var scripts = new StackPanel { Margin = new Thickness(1, 0, 0, 0) };
        if (sc.Sup != null && sc.Sub != null)
        {
            // Both: stacked beside the base, centered on it.
            scripts.VerticalAlignment = VerticalAlignment.Center;
            scripts.Children.Add(Draw(sc.Sup, small).Also(e => e.HorizontalAlignment = HorizontalAlignment.Left));
            scripts.Children.Add(new Border { Height = size * 0.15 });
            scripts.Children.Add(Draw(sc.Sub, small).Also(e => e.HorizontalAlignment = HorizontalAlignment.Left));
        }
        else if (sc.Sup != null)
        {
            // Raised: its middle level with the top of the base letters.
            scripts.VerticalAlignment = VerticalAlignment.Top;
            scripts.Margin = new Thickness(1, -size * 0.12, 0, 0);
            scripts.Children.Add(Draw(sc.Sup, small));
            grid.Margin = new Thickness(0, size * 0.12, 0, 0);
        }
        else if (sc.Sub != null)
        {
            scripts.VerticalAlignment = VerticalAlignment.Bottom;
            scripts.Margin = new Thickness(1, 0, 0, -size * 0.18);
            scripts.Children.Add(Draw(sc.Sub, small));
            grid.Margin = new Thickness(0, 0, 0, size * 0.18);
        }
        Grid.SetColumn(scripts, 1);
        grid.Children.Add(scripts);
        return grid;
    }

    private static Rectangle Rule(double thickness)
    {
        var line = new Rectangle { Height = thickness, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(1, 2, 1, 2) };
        line.SetBinding(Shape.FillProperty, new Binding("(TextElement.Foreground)") { RelativeSource = RelativeSource.Self });
        return line;
    }

    private static FrameworkElement Fraction(MFrac f, double size)
    {
        double inner = Math.Max(10, size * 0.82);
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 0) };
        // The bar reaches a little past the wider of the two parts.
        panel.Children.Add(Draw(f.Num, inner).Also(e => { e.HorizontalAlignment = HorizontalAlignment.Center; e.Margin = new Thickness(4, 0, 4, 0); }));
        panel.Children.Add(Rule(Math.Max(1, size / 16)).Also(r => r.Margin = new Thickness(0, 1, 0, 2)));
        panel.Children.Add(Draw(f.Den, inner).Also(e => { e.HorizontalAlignment = HorizontalAlignment.Center; e.Margin = new Thickness(4, 0, 4, 0); }));
        return panel;
    }

    private static FrameworkElement Root(MSqrt q, double size)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(Text("√", size * 1.15, false));
        var body = new StackPanel();
        body.Children.Add(Rule(1).Also(r => r.Margin = new Thickness(0, 1, 0, 1)));
        body.Children.Add(Draw(q.Body, size));
        row.Children.Add(body);
        return row;
    }

    // ----- In a page -----

    /// <summary>Inserts an equation at the caret.</summary>
    public static void Insert(RichTextBox box, string source)
    {
        var holder = new Border { Tag = Embeds.MathPrefix + source, Child = Render(source) };
        Hook(holder);
        var container = new InlineUIContainer(holder, box.Selection.IsEmpty ? box.CaretPosition : box.Selection.End) { BaselineAlignment = BaselineAlignment.Center };
        box.CaretPosition = container.ElementEnd;
    }

    /// <summary>Clicking an equation edits it.</summary>
    public static void Hook(Border holder)
    {
        holder.MouseLeftButtonUp -= Holder_Click;
        holder.MouseLeftButtonUp += Holder_Click;
    }

    private static void Holder_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border holder || holder.Tag is not string tag) return;
        e.Handled = true;
        if (Views.NoteEditor.IsReadOnlyFor(holder)) return;
        if (Views.MathDialog.Ask(tag[Embeds.MathPrefix.Length..], editing: true) is not string next) return;
        if (next.Length == 0)
        {
            if (holder.Parent is InlineUIContainer c && c.SiblingInlines != null) { Embeds.Touch(c); c.SiblingInlines.Remove(c); }
            return;
        }
        holder.Tag = Embeds.MathPrefix + next;
        holder.Child = Render(next);
        Embeds.Touch(holder);
    }
}

/// <summary>Code blocks: a tinted block in a monospace font, colored for its language, with a Copy button.</summary>
public static class CodeBlocks
{
    public static readonly string[] Languages = ["Plain text", "C#", "JavaScript", "TypeScript", "Python", "HTML", "CSS", "SQL", "JSON", "PowerShell", "Bash", "Java", "C++"];

    private static readonly FontFamily Mono = new("Cascadia Code, Consolas, Courier New");

    private static readonly Dictionary<string, string[]> Keywords = new()
    {
        ["C#"] = ["abstract", "as", "async", "await", "base", "bool", "break", "case", "catch", "class", "const", "continue", "decimal", "default", "do", "double", "else", "enum", "false", "finally", "float", "for", "foreach", "if", "in", "int", "interface", "internal", "is", "long", "namespace", "new", "null", "object", "out", "override", "private", "protected", "public", "readonly", "record", "ref", "return", "sealed", "static", "string", "struct", "switch", "this", "throw", "true", "try", "using", "var", "void", "while", "yield", "get", "set", "init"],
        ["JavaScript"] = ["async", "await", "break", "case", "catch", "class", "const", "continue", "default", "delete", "do", "else", "export", "extends", "false", "finally", "for", "function", "if", "import", "in", "instanceof", "let", "new", "null", "of", "return", "static", "super", "switch", "this", "throw", "true", "try", "typeof", "undefined", "var", "void", "while", "yield", "from"],
        ["Python"] = ["and", "as", "assert", "async", "await", "break", "class", "continue", "def", "del", "elif", "else", "except", "False", "finally", "for", "from", "global", "if", "import", "in", "is", "lambda", "None", "nonlocal", "not", "or", "pass", "raise", "return", "True", "try", "while", "with", "yield", "self", "print"],
        ["SQL"] = ["select", "from", "where", "and", "or", "not", "insert", "into", "values", "update", "set", "delete", "create", "table", "drop", "alter", "join", "left", "right", "inner", "outer", "on", "group", "by", "order", "having", "limit", "as", "distinct", "null", "is", "in", "like", "primary", "key", "index", "count", "sum", "avg", "min", "max", "asc", "desc", "union", "case", "when", "then", "else", "end"],
        ["PowerShell"] = ["function", "param", "if", "else", "elseif", "foreach", "for", "while", "do", "switch", "return", "try", "catch", "finally", "throw", "in", "begin", "process", "end", "$true", "$false", "$null"],
        ["Bash"] = ["if", "then", "else", "elif", "fi", "for", "in", "do", "done", "while", "case", "esac", "function", "return", "echo", "export", "local", "sudo", "cd", "exit"],
        ["Java"] = ["abstract", "boolean", "break", "case", "catch", "class", "continue", "default", "do", "double", "else", "enum", "extends", "false", "final", "finally", "float", "for", "if", "implements", "import", "int", "interface", "long", "new", "null", "package", "private", "protected", "public", "return", "static", "String", "super", "switch", "this", "throw", "throws", "true", "try", "void", "while", "var"],
        ["C++"] = ["auto", "bool", "break", "case", "catch", "char", "class", "const", "continue", "default", "delete", "do", "double", "else", "enum", "false", "float", "for", "if", "include", "int", "long", "namespace", "new", "nullptr", "private", "protected", "public", "return", "static", "std", "struct", "switch", "template", "this", "throw", "true", "try", "using", "void", "while"],
        ["CSS"] = ["important", "media", "import", "root"],
        ["HTML"] = [],
        ["JSON"] = ["true", "false", "null"],
    };

    // Colors that read well on light and dark pages.
    private static readonly Brush Keyword = Freeze(new SolidColorBrush(Color.FromRgb(0x5B, 0x7F, 0xF0)));
    private static readonly Brush Str = Freeze(new SolidColorBrush(Color.FromRgb(0xD9, 0x7A, 0x2B)));
    private static readonly Brush Comment = Freeze(new SolidColorBrush(Color.FromRgb(0x7E, 0x8C, 0x8D)));
    private static readonly Brush Number = Freeze(new SolidColorBrush(Color.FromRgb(0xB5, 0x65, 0xD9)));
    private static readonly Brush Tag = Freeze(new SolidColorBrush(Color.FromRgb(0x22, 0xA0, 0x6B)));

    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    public static string LanguageOf(Section s) => s.Tag is string t && t.StartsWith(Embeds.CodePrefix) ? t[Embeds.CodePrefix.Length..] : "Plain text";

    /// <summary>A new, empty code block at the caret.</summary>
    public static Section Insert(RichTextBox box, string language, string text = "")
    {
        var section = new Section { Tag = Embeds.CodePrefix + language };
        foreach (var line in (text.Length == 0 ? "" : text.Replace("\r\n", "\n")).Split('\n')) section.Blocks.Add(new Paragraph(new Run(line)));
        Style(section);
        Embeds.InsertBlockAfterCaret(box, section);
        Prepare(section);
        box.CaretPosition = section.Blocks.OfType<Paragraph>().Last().ContentEnd;
        return section;
    }

    private static void Style(Section s)
    {
        s.FontFamily = Mono;
        s.FontSize = 13.5;
        s.LineHeight = 20;
        s.Padding = new Thickness(14, 8, 14, 10);
        s.Margin = new Thickness(0, 6, 0, 6);
        s.Background = new SolidColorBrush(Color.FromArgb(0x1C, 0x80, 0x80, 0x90));
        s.BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, 0x80, 0x80, 0x90));
        s.BorderThickness = new Thickness(1);
        foreach (var p in s.Blocks.OfType<Paragraph>()) p.Margin = new Thickness(0);
    }

    /// <summary>Adds the header (language and Copy) and colors the code. Run after loading or inserting.</summary>
    public static void Prepare(Section s)
    {
        Style(s);
        if (s.Blocks.FirstBlock is not BlockUIContainer { Tag: Embeds.CodeHeadTag })
        {
            var head = new BlockUIContainer { Tag = Embeds.CodeHeadTag, Margin = new Thickness(0, 0, 0, 4) };
            head.Child = Header(s);
            if (s.Blocks.FirstBlock is { } first) s.Blocks.InsertBefore(first, head); else s.Blocks.Add(head);
        }
        if (!s.Blocks.OfType<Paragraph>().Any()) s.Blocks.Add(new Paragraph { Margin = new Thickness(0) });
        Colorize(s);
    }

    private static FrameworkElement Header(Section s)
    {
        var row = new DockPanel();
        var copy = new Button { Style = Ui.S("LinkButton"), Content = "Copy", FontSize = 12, Focusable = false, Cursor = Cursors.Hand };
        copy.Click += (_, _) => { try { Clipboard.SetText(TextOf(s)); Toaster.Show("Copied the code"); } catch { } };
        DockPanel.SetDock(copy, Dock.Right);
        row.Children.Add(copy);
        var lang = new Button { Style = Ui.S("LinkButton"), Content = LanguageOf(s), FontSize = 12, Focusable = false, ToolTip = "Change the language", Cursor = Cursors.Hand };
        lang.SetResourceReference(Control.ForegroundProperty, "Brush.TextMuted");
        lang.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = lang, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var l in Languages)
            {
                string pick = l;
                menu.Items.Add(NotesView.Item(Ic.CodeBlock, l, () => { s.Tag = Embeds.CodePrefix + pick; lang.Content = pick; Colorize(s, force: true); Embeds.Touch(s); }));
            }
            menu.IsOpen = true;
        };
        row.Children.Add(lang);
        System.Windows.Automation.AutomationProperties.SetName(copy, "Copy code");
        return row;
    }

    /// <summary>The code as plain text (lines joined with newlines).</summary>
    public static string TextOf(Section s) =>
        string.Join("\n", s.Blocks.OfType<Paragraph>().Select(p => new TextRange(p.ContentStart, p.ContentEnd).Text));

    private static readonly Dictionary<Section, string> Colored = [];

    /// <summary>Recolors the code (only if its text changed). Keeps the caret where it was.</summary>
    public static void Colorize(Section s, bool force = false, RichTextBox? box = null)
    {
        string text = TextOf(s) + "\u0001" + LanguageOf(s);
        if (!force && Colored.TryGetValue(s, out var last) && last == text) return;
        // Remember the caret as (paragraph, characters into it)
        int caretPara = -1, caretChar = 0;
        var paras = s.Blocks.OfType<Paragraph>().ToList();
        if (box != null && box.CaretPosition.Paragraph is { } cp && paras.IndexOf(cp) is int idx and >= 0)
        {
            caretPara = idx;
            caretChar = new TextRange(cp.ContentStart, box.CaretPosition).Text.Length;
        }
        string lang = LanguageOf(s);
        bool inBlockComment = false;
        foreach (var p in paras)
        {
            string line = new TextRange(p.ContentStart, p.ContentEnd).Text;
            p.Inlines.Clear();
            foreach (var (part, brush) in Tokens(line, lang, ref inBlockComment))
            {
                var run = new Run(part);
                if (brush != null) run.Foreground = brush;
                p.Inlines.Add(run);
            }
        }
        Colored[s] = text;
        if (caretPara >= 0 && box != null) box.CaretPosition = PositionAt(paras[caretPara], caretChar);
    }

    private static TextPointer PositionAt(Paragraph p, int chars)
    {
        var pos = p.ContentStart;
        while (chars > 0 && pos != null && pos.CompareTo(p.ContentEnd) < 0)
        {
            if (pos.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
            {
                int len = pos.GetTextRunLength(LogicalDirection.Forward);
                if (len >= chars) return pos.GetPositionAtOffset(chars) ?? p.ContentEnd;
                chars -= len;
                pos = pos.GetPositionAtOffset(len);
            }
            else pos = pos.GetNextContextPosition(LogicalDirection.Forward);
        }
        return pos ?? p.ContentEnd;
    }

    private static readonly Regex TokenPattern = new(
        @"(?<comment>//.*$|#.*$|--.*$)|(?<block>/\*.*?(\*/|$))|(?<str>""(?:[^""\\]|\\.)*""?|'(?:[^'\\]|\\.)*'?|`[^`]*`?)|(?<num>\b\d+(?:\.\d+)?\b)|(?<tag></?[A-Za-z][\w-]*|/?>)|(?<word>[$@]?[A-Za-z_][\w-]*)",
        RegexOptions.Compiled);

    private static IEnumerable<(string Text, Brush? Brush)> Tokens(string line, string lang, ref bool inBlockComment)
    {
        var list = new List<(string, Brush?)>();
        if (lang == "Plain text" || line.Length == 0) { list.Add((line, null)); return list; }
        int i = 0;
        if (inBlockComment)
        {
            int end = line.IndexOf("*/", StringComparison.Ordinal);
            if (end < 0) { list.Add((line, Comment)); return list; }
            list.Add((line[..(end + 2)], Comment));
            i = end + 2;
            inBlockComment = false;
        }
        var words = Keywords.GetValueOrDefault(lang == "TypeScript" ? "JavaScript" : lang, []);
        bool ci = lang is "SQL" or "PowerShell";
        int offset = i;
        foreach (Match m in TokenPattern.Matches(line[offset..]))
        {
            int start = offset + m.Index;
            if (start < i) continue;
            Brush? brush = null;
            if (m.Groups["comment"].Success)
            {
                string c = m.Value;
                bool isComment = c.StartsWith("//") ? lang is not ("Python" or "Bash" or "PowerShell" or "SQL" or "HTML" or "JSON")
                    : c.StartsWith('#') ? lang is "Python" or "Bash" or "PowerShell"
                    : lang == "SQL";
                if (!isComment) continue;
                brush = Comment;
            }
            else if (m.Groups["block"].Success)
            {
                if (lang is "Python" or "Bash" or "PowerShell" or "HTML") continue;
                brush = Comment;
                if (!m.Value.EndsWith("*/") || m.Value.Length < 4) inBlockComment = true;
            }
            else if (m.Groups["str"].Success) brush = Str;
            else if (m.Groups["num"].Success) brush = Number;
            else if (m.Groups["tag"].Success) { if (lang is "HTML") brush = Tag; else continue; }
            else if (m.Groups["word"].Success)
            {
                if (words.Contains(m.Value, ci ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)) brush = Keyword;
                else if (lang is "CSS" && start + m.Length < line.Length && line[start + m.Length] == ':') brush = Tag;
                else continue;
            }
            list.Add((line[i..start], null));
            list.Add((m.Value, brush));
            i = start + m.Length;
            if (inBlockComment) break;
        }
        if (i < line.Length) list.Add((line[i..], inBlockComment ? Comment : null));
        return list.Where(t => t.Item1.Length > 0).DefaultIfEmpty(("", null));
    }
}
