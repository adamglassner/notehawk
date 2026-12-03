using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NoteHawk.Services;

/// <summary>How a picture sits in the page.</summary>
public enum ImageLayout { Inline, Left, Center, Right, WrapLeft, WrapRight }

/// <summary>
/// Pictures in notes. Each picture is saved once in the data folder's images\ folder (named by its content hash),
/// and the page stores only that file name in the Image's Tag. Sources are cleared when a page is saved and filled
/// back in when it's loaded.
/// </summary>
public static class ImageStore
{
    public static string Folder => Path.Combine(AppSettings.Root, "images");

    private static readonly Dictionary<string, BitmapImage> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".webp"];

    public static bool IsImageFile(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Saves picture bytes and returns the stored file name.</summary>
    public static string Save(byte[] bytes, string extension)
    {
        extension = extension.StartsWith('.') ? extension.ToLowerInvariant() : "." + extension.ToLowerInvariant();
        if (extension == ".jpeg") extension = ".jpg";
        string name = Convert.ToHexString(SHA256.HashData(bytes))[..24].ToLowerInvariant() + extension;
        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, name);
        if (!File.Exists(path)) File.WriteAllBytes(path, bytes);
        return name;
    }

    public static string SaveFile(string file) => Save(File.ReadAllBytes(file), Path.GetExtension(file));

    /// <summary>Saves an in-memory picture (from the clipboard) as PNG.</summary>
    public static string Save(BitmapSource bitmap)
    {
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var ms = new MemoryStream();
        png.Save(ms);
        return Save(ms.ToArray(), ".png");
    }

    public static string PathOf(string name) => Path.Combine(Folder, Path.GetFileName(name));

    /// <summary>The picture's bytes, or null.</summary>
    public static byte[]? Bytes(string name)
    {
        try { return File.Exists(PathOf(name)) ? File.ReadAllBytes(PathOf(name)) : null; }
        catch { return null; }
    }

    public static void ClearCache() => Cache.Clear();

    public static BitmapImage? Load(string name)
    {
        if (Cache.TryGetValue(name, out var cached)) return cached;
        var bytes = Bytes(name);
        if (bytes == null) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad; // don't keep the file locked
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            Cache[name] = bmp;
            return bmp;
        }
        catch { return null; }
    }

    // ===== Pictures inside a FlowDocument =====

    public const double DefaultWidth = 420;

    /// <summary>A new picture element for a stored image name.</summary>
    public static Image Create(string name, double width = 0)
    {
        var bmp = Load(name);
        if (width <= 0) width = Math.Min(DefaultWidth, bmp?.PixelWidth ?? DefaultWidth);
        return new Image { Tag = name, Source = bmp, Width = width, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both, Margin = new Thickness(2) };
    }

    public static IEnumerable<Image> AllImages(FlowDocument doc) => Walk(doc.Blocks).ToList();

    public static List<Image> ImagesIn(Block block) => Walk([block]).ToList();

    private static IEnumerable<Image> Walk(IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case BlockUIContainer { Child: Image img }: yield return img; break;
                case Paragraph p: foreach (var i in WalkInlines(p.Inlines)) yield return i; break;
                case List list: foreach (var li in list.ListItems) foreach (var i in Walk(li.Blocks)) yield return i; break;
                case Section s: foreach (var i in Walk(s.Blocks)) yield return i; break;
                case Table t:
                    foreach (var g in t.RowGroups) foreach (var r in g.Rows) foreach (var c in r.Cells) foreach (var i in Walk(c.Blocks)) yield return i;
                    break;
            }
        }
    }

    private static IEnumerable<Image> WalkInlines(InlineCollection inlines)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case InlineUIContainer { Child: Image img }: yield return img; break;
                case AnchoredBlock anchored: foreach (var i in Walk(anchored.Blocks)) yield return i; break;
                case Span span: foreach (var i in WalkInlines(span.Inlines)) yield return i; break;
            }
        }
    }

    private static readonly System.Text.RegularExpressions.Regex NamePattern =
        new(@"[0-9a-f]{24}\.(?:png|jpg|gif|bmp|tif|tiff|webp)", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Picture file names mentioned in some saved page XAML.</summary>
    public static IEnumerable<string> NamesIn(string? xaml) =>
        string.IsNullOrEmpty(xaml) ? [] : NamePattern.Matches(xaml).Select(m => m.Value);

    /// <summary>Deletes pictures no page, Trash item, template or page history uses any more. Pictures newer than
    /// <paramref name="minAge"/> stay (they may be in a page that hasn't been saved yet).</summary>
    public static int CleanUnused(TimeSpan? minAge = null)
    {
        try
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var xamls = NoteStore.AllNotes.Select(x => x.Note.Xaml)
                .Concat(NoteStore.Trash.SelectMany(t => t.Pages).Select(n => n.Xaml))
                .Concat(NoteStore.MyTemplates.Select(t => t.Xaml))
                .Concat(PageHistory.AllXaml());
            foreach (var x in xamls) { used.UnionWith(NamesIn(x)); files.UnionWith(Attachments.NamesIn(x)); }
            // Pages in locked sections aren't readable now, but their sections list what they use.
            foreach (var f in SectionLocks.LockedFiles())
            {
                if (f.StartsWith("images/")) used.Add(f[7..]);
                else if (f.StartsWith("attachments/")) files.Add(f[12..]);
            }
            var age = minAge ?? TimeSpan.FromMinutes(10);
            Attachments.CleanUnused(files, age);
            if (!Directory.Exists(Folder)) return 0;
            int removed = 0;
            foreach (var file in Directory.GetFiles(Folder))
            {
                string name = Path.GetFileName(file);
                if (used.Contains(name) || !NamePattern.IsMatch(name)) continue;
                if (DateTime.Now - File.GetLastWriteTime(file) < age) continue;
                try { File.Delete(file); Cache.Remove(name); removed++; } catch (IOException) { }
            }
            return removed;
        }
        catch { return 0; }
    }

    /// <summary>Fills in each picture's Source from its Tag (after loading or pasting).</summary>
    public static void Rehydrate(FlowDocument doc)
    {
        foreach (var img in AllImages(doc))
            if (img.Source == null && img.Tag is string name) img.Source = Load(name);
    }

    /// <summary>Runs <paramref name="save"/> with picture Sources cleared, so only the file names are written.</summary>
    public static T WithoutSources<T>(FlowDocument doc, Func<T> save) => WithoutSources(AllImages(doc).ToList(), save);

    public static T WithoutSources<T>(List<Image> images, Func<T> save)
    {
        var sources = images.Select(i => i.Source).ToList();
        var effects = images.Select(i => i.Effect).ToList(); // the selection glow isn't part of the page
        foreach (var i in images) { if (i.Tag is string) i.Source = null; i.Effect = null; }
        try { return save(); }
        finally
        {
            for (int k = 0; k < images.Count; k++) { images[k].Source = sources[k]; images[k].Effect = effects[k]; }
        }
    }

    public static ImageLayout LayoutOf(Image img) => img.Parent switch
    {
        BlockUIContainer => img.HorizontalAlignment switch
        {
            HorizontalAlignment.Left => ImageLayout.Left,
            HorizontalAlignment.Right => ImageLayout.Right,
            _ => ImageLayout.Center,
        },
        InlineUIContainer { Parent: Paragraph { Parent: Floater f } } => f.HorizontalAlignment == HorizontalAlignment.Right ? ImageLayout.WrapRight : ImageLayout.WrapLeft,
        _ => ImageLayout.Inline,
    };

    /// <summary>Puts a picture into the page at the cursor with the chosen layout.</summary>
    public static Image Insert(RichTextBox box, string name, ImageLayout layout = ImageLayout.Center, double width = 0)
    {
        var img = Create(name, width);
        Place(box, img, box.CaretPosition, layout);
        return img;
    }

    /// <summary>Moves a picture into a different layout, keeping its place in the page.</summary>
    public static void ChangeLayout(RichTextBox box, Image img, ImageLayout layout)
    {
        if (LayoutOf(img) == layout)
        {
            if (img.Parent is BlockUIContainer) img.HorizontalAlignment = Align(layout);
            return;
        }
        TextPointer where = Detach(box.Document, img);
        Place(box, img, where, layout);
    }

    /// <summary>Removes the picture from the page and returns where it was.</summary>
    public static TextPointer Detach(FlowDocument doc, Image img)
    {
        switch (img.Parent)
        {
            case BlockUIContainer block:
            {
                var after = block.NextBlock?.ContentStart ?? block.PreviousBlock?.ContentEnd;
                RemoveBlock(block);
                block.Child = null;
                if (after == null) { doc.Blocks.Add(new Paragraph()); after = doc.ContentStart; }
                return after;
            }
            case InlineUIContainer inline when inline.Parent is Paragraph { Parent: Floater floater }:
            {
                var at = floater.ElementStart;
                (floater.Parent as Paragraph)?.Inlines.Remove(floater);
                inline.Child = null;
                return at.IsInSameDocument(doc.ContentStart) ? at : doc.ContentEnd;
            }
            case InlineUIContainer inline:
            {
                var at = inline.ElementStart;
                (inline.Parent as Paragraph)?.Inlines.Remove(inline);
                (inline.Parent as Span)?.Inlines.Remove(inline);
                inline.Child = null;
                return at.IsInSameDocument(doc.ContentStart) ? at : doc.ContentEnd;
            }
        }
        return doc.ContentEnd;
    }

    private static void RemoveBlock(Block block)
    {
        switch (block.Parent)
        {
            case FlowDocument d: d.Blocks.Remove(block); break;
            case Section s: s.Blocks.Remove(block); break;
            case ListItem li: li.Blocks.Remove(block); break;
            case TableCell c: c.Blocks.Remove(block); break;
        }
    }

    private static HorizontalAlignment Align(ImageLayout layout) => layout switch
    {
        ImageLayout.Left or ImageLayout.WrapLeft => HorizontalAlignment.Left,
        ImageLayout.Right or ImageLayout.WrapRight => HorizontalAlignment.Right,
        _ => HorizontalAlignment.Center,
    };

    private static void Place(RichTextBox box, Image img, TextPointer at, ImageLayout layout)
    {
        var doc = box.Document;
        img.HorizontalAlignment = layout is ImageLayout.Inline or ImageLayout.WrapLeft or ImageLayout.WrapRight ? HorizontalAlignment.Left : Align(layout);
        switch (layout)
        {
            case ImageLayout.Inline:
            {
                var pos = at.GetInsertionPosition(LogicalDirection.Forward);
                if (pos.Paragraph == null) { var p = new Paragraph(); doc.Blocks.Add(p); pos = p.ContentStart; }
                new InlineUIContainer(img, pos) { BaselineAlignment = BaselineAlignment.Bottom };
                break;
            }
            case ImageLayout.WrapLeft or ImageLayout.WrapRight:
            {
                // A floater at the start of the paragraph: the paragraph's text flows beside the picture.
                var para = at.Paragraph ?? at.GetInsertionPosition(LogicalDirection.Forward).Paragraph;
                if (para == null) { para = new Paragraph(); doc.Blocks.Add(para); }
                var floater = new Floater(new Paragraph(new InlineUIContainer(img)) { Margin = new Thickness(0) })
                {
                    HorizontalAlignment = Align(layout),
                    Width = img.Width + 8,
                    Padding = new Thickness(0),
                    Margin = layout == ImageLayout.WrapLeft ? new Thickness(0, 4, 14, 4) : new Thickness(14, 4, 0, 4),
                };
                if (para.Inlines.FirstInline != null) para.Inlines.InsertBefore(para.Inlines.FirstInline, floater);
                else para.Inlines.Add(floater);
                break;
            }
            default:
            {
                // Its own line: split the paragraph at the cursor if needed and put the picture between.
                var block = new BlockUIContainer(img) { Margin = new Thickness(0, 6, 0, 6) };
                var para = at.Paragraph;
                if (para == null)
                {
                    var target = at.GetInsertionPosition(LogicalDirection.Forward).Paragraph;
                    if (target != null) InsertAfter(target, block); else doc.Blocks.Add(block);
                }
                else
                {
                    var pos = at.GetInsertionPosition(LogicalDirection.Forward);
                    bool atStart = new TextRange(para.ContentStart, pos).Text.Length == 0;
                    bool atEnd = new TextRange(pos, para.ContentEnd).Text.Length == 0;
                    if (atStart && !atEnd) InsertBefore(para, block);
                    else if (atEnd) InsertAfter(para, block);
                    else
                    {
                        var after = pos.InsertParagraphBreak().Paragraph!;
                        InsertBefore(after, block);
                    }
                }
                if (block.NextBlock == null) InsertAfter(block, new Paragraph()); // somewhere to keep typing
                break;
            }
        }
    }

    private static void InsertAfter(Block existing, Block block)
    {
        switch (existing.Parent)
        {
            case FlowDocument d: d.Blocks.InsertAfter(existing, block); break;
            case Section s: s.Blocks.InsertAfter(existing, block); break;
            case ListItem li: li.Blocks.InsertAfter(existing, block); break;
            case TableCell c: c.Blocks.InsertAfter(existing, block); break;
        }
    }

    private static void InsertBefore(Block existing, Block block)
    {
        switch (existing.Parent)
        {
            case FlowDocument d: d.Blocks.InsertBefore(existing, block); break;
            case Section s: s.Blocks.InsertBefore(existing, block); break;
            case ListItem li: li.Blocks.InsertBefore(existing, block); break;
            case TableCell c: c.Blocks.InsertBefore(existing, block); break;
        }
    }

    /// <summary>Changes a picture's width (wrapped pictures resize their floater too).</summary>
    public static void Resize(Image img, double width)
    {
        img.Width = Math.Max(40, width);
        if (img.Parent is InlineUIContainer { Parent: Paragraph { Parent: Floater f } }) f.Width = img.Width + 8;
    }

    public static void Remove(FlowDocument doc, Image img) => Detach(doc, img);
}
