using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using NoteHawk.Models;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using MD = MigraDoc.DocumentObjectModel;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;
using W = DocumentFormat.OpenXml.Wordprocessing;
using Wpf = System.Windows.Documents;

namespace NoteHawk.Services;

/// <summary>
/// Saves notes as Word documents (.docx) or PDFs. One file can hold one page or a whole section/notebook
/// (each page starts on a new sheet with its title as a heading).
/// </summary>
public static class Exporter
{
    // ===== A simple, format-neutral view of a page =====

    public enum ListKind { None, Bullet, Number }

    public sealed class XRun
    {
        public string Text = "";
        public bool Bold, Italic, Underline, Strike, Break;
        public Color? Color, Back;
        public double SizePx = 15;
        public string Font = "Segoe UI";
        public string? ImagePath;
        public double ImageW, ImageH;
    }

    public sealed class XPara
    {
        public List<XRun> Runs = [];
        public TextAlignment Align = TextAlignment.Left;
        public ListKind List;
        public int ListId, Level;
        public Color? Shade;
        public double SpaceBeforePx;
        public bool IsTitle;
    }

    /// <summary>Reads a note into paragraphs and runs that both writers understand.</summary>
    public static List<XPara> Read(Note note, bool withTitle)
    {
        var doc = Views.NoteEditor.LoadDocument(note.Xaml);
        // Match what the editor shows, so sizes and fonts come out the same.
        doc.FontSize = 15;
        doc.FontFamily = new FontFamily("Segoe UI");
        doc.Foreground = Brushes.Black;
        var paras = new List<XPara>();
        if (withTitle)
            paras.Add(new XPara { IsTitle = true, Runs = [new XRun { Text = note.DisplayTitle, Bold = true, SizePx = 30 }], SpaceBeforePx = 0 });
        int listId = 0;
        Blocks(doc.Blocks, paras, ListKind.None, 0, ref listId, 0);
        return paras;
    }

    private static void Blocks(IEnumerable<Wpf.Block> blocks, List<XPara> paras, ListKind list, int listIdIn, ref int listId, int level)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case Wpf.Paragraph p:
                {
                    // Wrapped pictures (floaters) come out on their own line, on the same side.
                    foreach (var floater in p.Inlines.OfType<Wpf.Floater>())
                        foreach (var img in floater.Blocks.OfType<Wpf.Paragraph>().SelectMany(fp => fp.Inlines.OfType<Wpf.InlineUIContainer>()).Select(c => c.Child).OfType<System.Windows.Controls.Image>())
                        {
                            var fp = new XPara { Align = floater.HorizontalAlignment == HorizontalAlignment.Right ? TextAlignment.Right : TextAlignment.Left };
                            if (ImageRun(img) is XRun r) fp.Runs.Add(r);
                            paras.Add(fp);
                        }
                    var x = new XPara
                    {
                        Align = p.TextAlignment, List = list, ListId = listIdIn, Level = level,
                        Shade = (p.Background as SolidColorBrush)?.Color is Color bg && bg.A > 0 ? Blend(bg) : null,
                        SpaceBeforePx = double.IsNaN(p.Margin.Top) ? 0 : Math.Clamp(p.Margin.Top, 0, 60), // "Auto" margins are NaN
                    };
                    Inlines(p.Inlines, x.Runs, new Inherit());
                    paras.Add(x);
                    break;
                }
                case Wpf.List l:
                {
                    int id = ++listId;
                    var kind = l.MarkerStyle is TextMarkerStyle.Decimal or TextMarkerStyle.LowerLatin or TextMarkerStyle.UpperLatin or TextMarkerStyle.LowerRoman or TextMarkerStyle.UpperRoman ? ListKind.Number : ListKind.Bullet;
                    foreach (var item in l.ListItems)
                        Blocks(item.Blocks, paras, kind, id, ref listId, list == ListKind.None ? 0 : level + 1);
                    break;
                }
                case Wpf.BlockUIContainer { Child: System.Windows.Controls.Border inkHolder } when InkBlocks.Parse(inkHolder.Tag as string) is { } ink:
                    if (InkBlocks.RenderToFile(ink.Stored, out double iw, out double ih) is { } png)
                        paras.Add(new XPara { Runs = [new XRun { ImagePath = png, ImageW = Math.Min(iw, 600), ImageH = ih * Math.Min(iw, 600) / iw }] });
                    break;
                case Wpf.BlockUIContainer { Child: System.Windows.Controls.Border recHolder } when AudioClips.Parse(recHolder.Tag as string) is { } rec:
                    paras.Add(new XPara { Runs = [new XRun { Text = $"🎙 {rec.Name} ({AudioClips.Clock(rec.Seconds)})" }] });
                    break;
                case Wpf.BlockUIContainer { Child: System.Windows.Controls.Border holder } when Attachments.Parse(holder.Tag as string) is { } file:
                    paras.Add(new XPara { Runs = [new XRun { Text = $"📎 {file.Name} ({Attachments.Size(file.Size)})" }] });
                    break;
                case Wpf.BlockUIContainer { Child: System.Windows.Controls.Image img }:
                {
                    var x = new XPara { Align = img.HorizontalAlignment switch { HorizontalAlignment.Left => TextAlignment.Left, HorizontalAlignment.Right => TextAlignment.Right, _ => TextAlignment.Center } };
                    if (ImageRun(img) is XRun r) { x.Runs.Add(r); paras.Add(x); }
                    break;
                }
                case Wpf.Section s:
                    Blocks(s.Blocks, paras, list, listIdIn, ref listId, level);
                    break;
                case Wpf.Table t:
                    foreach (var g in t.RowGroups)
                        foreach (var row in g.Rows)
                        {
                            var x = new XPara();
                            foreach (var cell in row.Cells)
                            {
                                if (x.Runs.Count > 0) x.Runs.Add(new XRun { Text = "\t" });
                                foreach (var cp in cell.Blocks.OfType<Wpf.Paragraph>()) Inlines(cp.Inlines, x.Runs, new Inherit());
                            }
                            paras.Add(x);
                        }
                    break;
            }
        }
    }

    private sealed record Inherit(bool Underline = false, bool Strike = false, Color? Back = null);

    private static void Inlines(Wpf.InlineCollection inlines, List<XRun> runs, Inherit inherit)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case Wpf.Run r when r.Text.Length > 0:
                    runs.Add(RunOf(r, r.Text, inherit));
                    break;
                case Wpf.LineBreak:
                    runs.Add(new XRun { Break = true });
                    break;
                case Wpf.InlineUIContainer { Child: System.Windows.Controls.Border { Tag: string math } } when math.StartsWith(Embeds.MathPrefix):
                    runs.Add(new XRun { Text = math[Embeds.MathPrefix.Length..] });
                    break;
                case Wpf.InlineUIContainer { Child: System.Windows.Controls.Image img }:
                    if (ImageRun(img) is XRun ir) runs.Add(ir);
                    break;
                case Wpf.Floater:
                    break; // handled as its own paragraph
                case Wpf.Span span:
                    Inlines(span.Inlines, runs, Decorations(span, inherit, span is Wpf.Hyperlink));
                    break;
            }
        }
    }

    private static Inherit Decorations(Wpf.Inline el, Inherit inherit, bool link = false)
    {
        var d = el.TextDecorations;
        bool u = inherit.Underline || link || (d?.Any(x => x.Location == TextDecorationLocation.Underline) ?? false);
        bool s = inherit.Strike || (d?.Any(x => x.Location == TextDecorationLocation.Strikethrough) ?? false);
        var back = (el.Background as SolidColorBrush)?.Color is Color c && c.A > 0 ? c : inherit.Back;
        return new Inherit(u, s, back);
    }

    private static XRun RunOf(Wpf.Run r, string text, Inherit inherit)
    {
        var mine = Decorations(r, inherit);
        var fg = (r.Foreground as SolidColorBrush)?.Color;
        return new XRun
        {
            Text = text,
            Bold = r.FontWeight.ToOpenTypeWeight() >= 600,
            Italic = r.FontStyle != FontStyles.Normal,
            Underline = mine.Underline,
            Strike = mine.Strike,
            Color = fg is Color c && !(c.R < 30 && c.G < 30 && c.B < 30) ? Color.FromRgb(c.R, c.G, c.B) : null,
            Back = mine.Back is Color b ? Blend(b) : null,
            SizePx = double.IsNaN(r.FontSize) || r.FontSize <= 0 ? 15 : r.FontSize,
            Font = r.FontFamily?.Source?.Split(',')[0].Trim() ?? "Segoe UI",
        };
    }

    /// <summary>See-through colors (highlights) as they look on white paper.</summary>
    private static Color Blend(Color c)
    {
        double a = c.A / 255.0;
        byte Mix(byte v) => (byte)Math.Round(v * a + 255 * (1 - a));
        return Color.FromRgb(Mix(c.R), Mix(c.G), Mix(c.B));
    }

    private static XRun? ImageRun(System.Windows.Controls.Image img)
    {
        if (img.Tag is not string name) return null;
        string path = ImageStore.PathOf(name);
        var bmp = ImageStore.Load(name);
        if (!File.Exists(path) || bmp == null || bmp.PixelWidth == 0) return null;
        double w = double.IsNaN(img.Width) || img.Width <= 0 ? Math.Min(bmp.PixelWidth, 420) : img.Width;
        double h = w * bmp.PixelHeight / bmp.PixelWidth;
        return new XRun { ImagePath = path, ImageW = w, ImageH = h };
    }

    /// <summary>A picture as PNG or JPEG (the formats Word and PDF both accept); other formats are converted.</summary>
    private static (byte[] Bytes, bool Jpeg) PortableImage(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        var raw = File.ReadAllBytes(path);
        if (ext is ".png") return (raw, false);
        if (ext is ".jpg" or ".jpeg") return (raw, true);
        using var src = new MemoryStream(raw);
        var frame = BitmapDecoder.Create(src, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var png = new PngBitmapEncoder();
        png.Frames.Add(frame);
        using var ms = new MemoryStream();
        png.Save(ms);
        return (ms.ToArray(), false);
    }

    private static IEnumerable<(string Text, bool Symbol)> SplitBoxes(string text)
    {
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is not (NoteFormat.Open or NoteFormat.Done)) continue;
            if (i > start) yield return (text[start..i], false);
            yield return (text[i].ToString(), true);
            start = i + 1;
        }
        if (start < text.Length) yield return (text[start..], false);
    }

    // ===== Word =====

    public static void ToDocx(IReadOnlyList<Note> notes, string path, bool withTitles)
    {
        using var word = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        word.PackageProperties.Title = notes.Count == 1 ? notes[0].DisplayTitle : Path.GetFileNameWithoutExtension(path);
        word.PackageProperties.Creator = "NoteHawk";
        var main = word.AddMainDocumentPart();
        var body = new W.Body();
        main.Document = new W.Document(body);

        var numbering = new W.Numbering(
            AbstractList(0, W.NumberFormatValues.Bullet, ["•", "◦", "▪"]),
            AbstractList(1, W.NumberFormatValues.Decimal, ["%1.", "%2.", "%3."]));
        var instances = new Dictionary<int, int>(); // our list id -> Word numId
        uint pictureId = 1;

        for (int n = 0; n < notes.Count; n++)
        {
            if (n > 0) body.Append(new W.Paragraph(new W.Run(new W.Break { Type = W.BreakValues.Page })));
            foreach (var x in Read(notes[n], withTitles))
            {
                var pPr = new W.ParagraphProperties();
                if (x.List != ListKind.None)
                {
                    if (!instances.TryGetValue(x.ListId, out int numId))
                    {
                        numId = instances.Count + 1;
                        instances[x.ListId] = numId;
                        numbering.Append(new W.NumberingInstance(
                            new W.AbstractNumId { Val = x.List == ListKind.Bullet ? 0 : 1 },
                            new W.LevelOverride(new W.StartOverrideNumberingValue { Val = 1 }) { LevelIndex = 0 }) { NumberID = numId });
                    }
                    pPr.Append(new W.NumberingProperties(new W.NumberingLevelReference { Val = Math.Min(x.Level, 2) }, new W.NumberingId { Val = numId }));
                }
                if (x.Shade is Color sh) pPr.Append(new W.Shading { Val = W.ShadingPatternValues.Clear, Color = "auto", Fill = Hex(sh) });
                pPr.Append(new W.SpacingBetweenLines { Before = ((int)(x.SpaceBeforePx * 15)).ToString(), After = x.List == ListKind.None ? "120" : "40" });
                pPr.Append(new W.Justification
                {
                    Val = x.Align switch
                    {
                        TextAlignment.Center => W.JustificationValues.Center,
                        TextAlignment.Right => W.JustificationValues.Right,
                        TextAlignment.Justify => W.JustificationValues.Both,
                        _ => W.JustificationValues.Left,
                    },
                });
                var para = new W.Paragraph(pPr);
                foreach (var r in x.Runs)
                {
                    if (r.Break) { para.Append(new W.Run(new W.Break())); continue; }
                    if (r.ImagePath != null) { para.Append(new W.Run(Picture(main, r, pictureId++))); continue; }
                    foreach (var (text, symbol) in SplitBoxes(r.Text))
                    {
                        var run = new W.Run(DocxProps(r, symbol));
                        var pieces = text.Split('\t');
                        for (int i = 0; i < pieces.Length; i++)
                        {
                            if (i > 0) run.Append(new W.TabChar());
                            if (pieces[i].Length > 0) run.Append(new W.Text(pieces[i]) { Space = SpaceProcessingModeValues.Preserve });
                        }
                        para.Append(run);
                    }
                }
                body.Append(para);
            }
        }
        body.Append(new W.SectionProperties(
            new W.PageSize { Width = 12240U, Height = 15840U },
            new W.PageMargin { Top = 1440, Bottom = 1440, Left = 1440U, Right = 1440U, Header = 720U, Footer = 720U, Gutter = 0U }));
        main.AddNewPart<NumberingDefinitionsPart>().Numbering = numbering;
        main.Document.Save();
    }

    private static W.AbstractNum AbstractList(int id, W.NumberFormatValues format, string[] texts)
    {
        var abs = new W.AbstractNum { AbstractNumberId = id };
        for (int level = 0; level < texts.Length; level++)
        {
            abs.Append(new W.Level(
                new W.StartNumberingValue { Val = 1 },
                new W.NumberingFormat { Val = format },
                new W.LevelText { Val = texts[level] },
                new W.LevelJustification { Val = W.LevelJustificationValues.Left },
                new W.PreviousParagraphProperties(new W.Indentation { Left = (720 + 360 * level).ToString(), Hanging = "360" }))
            { LevelIndex = level });
        }
        return abs;
    }

    private static W.RunProperties DocxProps(XRun r, bool symbol)
    {
        var p = new W.RunProperties();
        string font = symbol ? "Segoe UI Symbol" : r.Font;
        p.Append(new W.RunFonts { Ascii = font, HighAnsi = font, ComplexScript = font });
        if (r.Bold) p.Append(new W.Bold());
        if (r.Italic) p.Append(new W.Italic());
        if (r.Strike) p.Append(new W.Strike());
        if (r.Color is Color c) p.Append(new W.Color { Val = Hex(c) });
        p.Append(new W.FontSize { Val = ((int)Math.Round(r.SizePx * 0.75 * 2)).ToString() });
        if (r.Underline) p.Append(new W.Underline { Val = W.UnderlineValues.Single });
        if (r.Back is Color b) p.Append(new W.Shading { Val = W.ShadingPatternValues.Clear, Color = "auto", Fill = Hex(b) });
        return p;
    }

    private static string Hex(Color c) => $"{c.R:X2}{c.G:X2}{c.B:X2}";

    private static W.Drawing Picture(MainDocumentPart main, XRun r, uint id)
    {
        var (bytes, jpeg) = PortableImage(r.ImagePath!);
        var part = main.AddImagePart(jpeg ? ImagePartType.Jpeg : ImagePartType.Png);
        using (var ms = new MemoryStream(bytes)) part.FeedData(ms);
        string rel = main.GetIdOfPart(part);
        // Fit within the page's text width (6.5 inches).
        double w = Math.Min(r.ImageW, 624), h = r.ImageH * w / r.ImageW;
        long cx = (long)(w * 9525), cy = (long)(h * 9525);
        return new W.Drawing(
            new DW.Inline(
                new DW.Extent { Cx = cx, Cy = cy },
                new DW.EffectExtent { LeftEdge = 0L, TopEdge = 0L, RightEdge = 0L, BottomEdge = 0L },
                new DW.DocProperties { Id = id, Name = $"Picture {id}" },
                new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(new A.GraphicData(
                    new PIC.Picture(
                        new PIC.NonVisualPictureProperties(new PIC.NonVisualDrawingProperties { Id = 0U, Name = $"picture{id}" }, new PIC.NonVisualPictureDrawingProperties()),
                        new PIC.BlipFill(new A.Blip { Embed = rel }, new A.Stretch(new A.FillRectangle())),
                        new PIC.ShapeProperties(
                            new A.Transform2D(new A.Offset { X = 0L, Y = 0L }, new A.Extents { Cx = cx, Cy = cy }),
                            new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
                { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
            { DistanceFromTop = 0U, DistanceFromBottom = 0U, DistanceFromLeft = 0U, DistanceFromRight = 0U });
    }

    // ===== PDF =====

    public static void ToPdf(IReadOnlyList<Note> notes, string path, bool withTitles)
    {
        var doc = new MD.Document();
        doc.Info.Title = notes.Count == 1 ? notes[0].DisplayTitle : Path.GetFileNameWithoutExtension(path);
        doc.Info.Author = "NoteHawk";
        var normal = doc.Styles["Normal"]!;
        normal.Font.Name = "Segoe UI";
        normal.Font.Size = 11;
        var section = doc.AddSection();
        section.PageSetup = doc.DefaultPageSetup.Clone();
        section.PageSetup.PageFormat = MD.PageFormat.Letter;
        section.PageSetup.TopMargin = MD.Unit.FromInch(1);
        section.PageSetup.BottomMargin = MD.Unit.FromInch(1);
        section.PageSetup.LeftMargin = MD.Unit.FromInch(1);
        section.PageSetup.RightMargin = MD.Unit.FromInch(1);
        var temp = new List<string>();
        try
        {
            int lastList = -1;
            for (int n = 0; n < notes.Count; n++)
            {
                if (n > 0) section.AddPageBreak();
                foreach (var x in Read(notes[n], withTitles))
                {
                    var p = section.AddParagraph();
                    p.Format.Alignment = x.Align switch
                    {
                        TextAlignment.Center => MD.ParagraphAlignment.Center,
                        TextAlignment.Right => MD.ParagraphAlignment.Right,
                        TextAlignment.Justify => MD.ParagraphAlignment.Justify,
                        _ => MD.ParagraphAlignment.Left,
                    };
                    p.Format.SpaceBefore = MD.Unit.FromPoint(x.SpaceBeforePx * 0.75);
                    p.Format.SpaceAfter = MD.Unit.FromPoint(x.List == ListKind.None ? 5 : 2);
                    if (x.Shade is Color sh) p.Format.Shading.Color = new MD.Color(sh.R, sh.G, sh.B);
                    if (x.List != ListKind.None)
                    {
                        p.Format.ListInfo.ListType = x.List == ListKind.Bullet
                            ? (x.Level == 0 ? MD.ListType.BulletList1 : x.Level == 1 ? MD.ListType.BulletList2 : MD.ListType.BulletList3)
                            : (x.Level == 0 ? MD.ListType.NumberList1 : x.Level == 1 ? MD.ListType.NumberList2 : MD.ListType.NumberList3);
                        p.Format.ListInfo.ContinuePreviousList = lastList == x.ListId;
                        p.Format.ListInfo.NumberPosition = MD.Unit.FromCentimeter(0.4 + 0.6 * x.Level);
                        p.Format.LeftIndent = MD.Unit.FromCentimeter(1.0 + 0.6 * x.Level);
                        p.Format.FirstLineIndent = MD.Unit.FromCentimeter(-0.6);
                        lastList = x.ListId;
                    }
                    else lastList = -1;

                    foreach (var r in x.Runs)
                    {
                        if (r.Break) { p.AddLineBreak(); continue; }
                        if (r.ImagePath != null)
                        {
                            string file = r.ImagePath;
                            string ext = Path.GetExtension(file).ToLowerInvariant();
                            if (ext is not (".png" or ".jpg" or ".jpeg"))
                            {
                                var portable = PortableImage(r.ImagePath);
                                file = Path.Combine(Path.GetTempPath(), $"notehawk-{Guid.NewGuid():N}{(portable.Jpeg ? ".jpg" : ".png")}");
                                File.WriteAllBytes(file, portable.Bytes);
                                temp.Add(file);
                            }
                            var img = p.AddImage(file);
                            double w = Math.Min(r.ImageW * 0.75, 468);
                            img.Width = MD.Unit.FromPoint(w);
                            img.LockAspectRatio = true;
                            continue;
                        }
                        foreach (var (text, symbol) in SplitBoxes(r.Text))
                        {
                            var pieces = text.Split('\t');
                            for (int i = 0; i < pieces.Length; i++)
                            {
                                if (i > 0) p.AddTab();
                                if (pieces[i].Length == 0) continue;
                                var ft = p.AddFormattedText(pieces[i]);
                                ft.Bold = r.Bold;
                                ft.Italic = r.Italic;
                                if (r.Underline) ft.Underline = MD.Underline.Single;
                                if (r.Color is Color c) ft.Color = new MD.Color(c.R, c.G, c.B);
                                ft.Size = MD.Unit.FromPoint(r.SizePx * 0.75);
                                ft.Font.Name = symbol ? "Segoe UI Symbol" : r.Font;
                            }
                        }
                    }
                }
            }
            var renderer = new MigraDoc.Rendering.PdfDocumentRenderer { Document = doc };
            renderer.RenderDocument();
            renderer.PdfDocument.Save(path);
        }
        finally
        {
            foreach (var t in temp) try { File.Delete(t); } catch { /* temp file */ }
        }
    }
}
