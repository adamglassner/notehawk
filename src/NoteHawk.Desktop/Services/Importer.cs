using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using HtmlAgilityPack;
using NoteHawk.Models;
using W = DocumentFormat.OpenXml.Wordprocessing;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using Section = NoteHawk.Models.Section;

namespace NoteHawk.Services;

/// <summary>A note read from another app, before it's added to a section.</summary>
public sealed record ImportedNote(string Title, FlowDocument Doc, DateTime Created, DateTime Edited, List<string> Tags);

public sealed record ImportResult(int Notes, int Pictures, List<string> Problems, Section? FirstSection, Note? FirstNote);

/// <summary>
/// Brings notes in from other apps:
/// Evernote (.enex export), Word (.docx), OneNote (export a page/section as Word .docx or "Single File Web Page" .mht),
/// and web pages (.mht, .mhtml, .html, .htm). Each Evernote export becomes its own section; other files become one note each.
/// </summary>
public static class Importer
{
    public const string FileFilter =
        "All supported notes|*.enex;*.docx;*.mht;*.mhtml;*.html;*.htm|Evernote export (*.enex)|*.enex|Word or OneNote export (*.docx)|*.docx|OneNote or web page (*.mht, *.mhtml)|*.mht;*.mhtml|Web page (*.html, *.htm)|*.html;*.htm";

    public static bool IsSupported(string path) => Path.GetExtension(path).ToLowerInvariant() is ".enex" or ".docx" or ".mht" or ".mhtml" or ".html" or ".htm";

    static Importer()
    {
        // Web pages saved by older apps can use Windows code pages (e.g. windows-1252).
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>Imports files into a notebook. Evernote files get a section each (named after the file);
    /// everything else goes into <paramref name="sectionName"/>.</summary>
    public static ImportResult Import(IEnumerable<string> files, Notebook book, string sectionName)
    {
        var problems = new List<string>();
        int notes = 0, pictures = 0;
        Section? shared = null, first = null;
        Note? firstNote = null;
        foreach (var file in files)
        {
            string name = Path.GetFileName(file);
            try
            {
                List<ImportedNote> read;
                Section target;
                if (Path.GetExtension(file).Equals(".enex", StringComparison.OrdinalIgnoreCase))
                {
                    read = ReadEnex(file, out int p);
                    pictures += p;
                    target = NoteStore.AddSection(book, Path.GetFileNameWithoutExtension(file), NoteStore.NextColor(book.Sections.Select(s => s.Color)));
                }
                else
                {
                    var one = ReadFile(file, out int p);
                    pictures += p;
                    read = [one];
                    target = shared ??= NoteStore.AddSection(book, sectionName, NoteStore.NextColor(book.Sections.Select(s => s.Color)));
                }
                first ??= target;
                foreach (var n in read)
                {
                    var note = Add(target, n);
                    firstNote ??= note;
                    notes++;
                }
                if (read.Count == 0) problems.Add($"{name}: no notes found");
            }
            catch (Exception ex)
            {
                problems.Add($"{name}: {ex.Message}");
            }
        }
        NoteStore.SaveNow();
        return new ImportResult(notes, pictures, problems, first, firstNote);
    }

    private static Note Add(Section section, ImportedNote n)
    {
        var note = new Note
        {
            Title = n.Title,
            Xaml = Views.NoteEditor.SaveDocument(n.Doc),
            Text = Views.NoteEditor.PlainText(n.Doc),
            Created = n.Created,
            Edited = n.Edited,
            Tags = n.Tags,
        };
        section = NoteStore.Writable(section);
        section.Notes.Add(note);
        return note;
    }

    /// <summary>Reads one non-Evernote file as a note.</summary>
    public static ImportedNote ReadFile(string file, out int pictures)
    {
        return Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".docx" => ReadDocx(file, out pictures),
            ".mht" or ".mhtml" => ReadMht(file, out pictures),
            ".html" or ".htm" => ReadHtml(file, out pictures),
            var ext => throw new NotSupportedException($"{ext} files can't be imported"),
        };
    }

    // ===== Evernote =====

    /// <summary>Reads an Evernote export (.enex): titles, dates, tags, formatting, checklists and pictures.</summary>
    public static List<ImportedNote> ReadEnex(string file, out int pictures)
    {
        pictures = 0;
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, IgnoreWhitespace = false };
        using var reader = XmlReader.Create(file, settings);
        var root = XDocument.Load(reader).Root ?? throw new InvalidDataException("not an Evernote export");
        var result = new List<ImportedNote>();
        foreach (var n in root.Elements("note"))
        {
            // Pictures are attached as <resource> elements and placed with <en-media hash="md5">.
            var byHash = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var attachments = new List<string>();
            foreach (var res in n.Elements("resource"))
            {
                string mime = (string?)res.Element("mime") ?? "";
                string? b64 = (string?)res.Element("data");
                if (string.IsNullOrWhiteSpace(b64)) continue;
                byte[] bytes;
                try { bytes = System.Convert.FromBase64String(b64.Trim()); } catch { continue; }
                string hash = System.Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
                string fileName = (string?)res.Element("resource-attributes")?.Element("file-name") ?? "";
                if (mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                    byHash[hash] = ImageStore.Save(bytes, ExtensionFor(mime, fileName));
                else
                    attachments.Add(fileName.Length > 0 ? fileName : mime);
            }
            string content = (string?)n.Element("content") ?? "";
            var doc = HtmlToFlow.Convert(content, node =>
            {
                string hash = node.GetAttributeValue("hash", "");
                if (hash.Length > 0) return byHash.GetValueOrDefault(hash);
                return DataUriImage(node.GetAttributeValue("src", ""));
            }, out int pics);
            pictures += pics;
            foreach (var a in attachments)
                doc.Blocks.Add(new Paragraph(new Run($"📎 {a} (attachment not imported)")) { Foreground = Brushes.Gray });
            DateTime created = EnexDate((string?)n.Element("created")) ?? DateTime.Now;
            DateTime updated = EnexDate((string?)n.Element("updated")) ?? created;
            var tags = n.Elements("tag").Select(t => t.Value.Trim()).Where(t => t.Length > 0).Distinct().ToList();
            result.Add(new ImportedNote(((string?)n.Element("title"))?.Trim() is { Length: > 0 } t ? t : "Untitled", doc, created, updated, tags));
        }
        return result;
    }

    private static DateTime? EnexDate(string? s) =>
        s != null && DateTime.TryParseExact(s.Trim(), "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
            ? d.ToLocalTime() : null;

    private static string ExtensionFor(string mime, string fileName)
    {
        string ext = Path.GetExtension(fileName);
        if (ext.Length > 1) return ext;
        return mime.ToLowerInvariant() switch
        {
            "image/jpeg" or "image/jpg" => ".jpg",
            "image/gif" => ".gif",
            "image/bmp" => ".bmp",
            "image/tiff" => ".tif",
            "image/webp" => ".webp",
            _ => ".png",
        };
    }

    private static string? DataUriImage(string src)
    {
        if (!src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return null;
        int comma = src.IndexOf(',');
        if (comma < 0 || !src[..comma].Contains("base64", StringComparison.OrdinalIgnoreCase)) return null;
        string mime = src[5..src.IndexOf(';')];
        return ImageStore.Save(System.Convert.FromBase64String(src[(comma + 1)..]), ExtensionFor(mime, ""));
    }

    // ===== Web pages (OneNote "Single File Web Page", saved pages) =====

    public static ImportedNote ReadHtml(string file, out int pictures)
    {
        string html = ReadText(File.ReadAllBytes(file), null);
        string folder = Path.GetDirectoryName(file) ?? "";
        var doc = HtmlToFlow.Convert(html, node =>
        {
            string src = node.GetAttributeValue("src", "");
            if (DataUriImage(src) is string fromData) return fromData;
            if (src.Length == 0 || src.Contains("://")) return null;
            string path = Path.GetFullPath(Path.Combine(folder, Uri.UnescapeDataString(src.Replace('/', Path.DirectorySeparatorChar))));
            return File.Exists(path) ? ImageStore.SaveFile(path) : null;
        }, out pictures);
        return new ImportedNote(HtmlToFlow.TitleOf(html) ?? Path.GetFileNameWithoutExtension(file), doc, File.GetCreationTime(file), File.GetLastWriteTime(file), []);
    }

    /// <summary>MHTML: a web page and its pictures in one MIME file (OneNote: File › Export › Single File Web Page).</summary>
    public static ImportedNote ReadMht(string file, out int pictures)
    {
        var parts = MimeParts(File.ReadAllBytes(file));
        var page = parts.FirstOrDefault(p => p.Type.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
                   ?? throw new InvalidDataException("no web page inside the file");
        string html = ReadText(page.Body, page.Charset);
        var images = parts.Where(p => p.Type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)).ToList();
        var doc = HtmlToFlow.Convert(html, node =>
        {
            string src = node.GetAttributeValue("src", "");
            if (DataUriImage(src) is string fromData) return fromData;
            if (src.Length == 0) return null;
            string key = src.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) ? src[4..] : src;
            string leaf = Uri.UnescapeDataString(key.Replace('\\', '/').Split('/').Last());
            var match = images.FirstOrDefault(p => p.Location.Equals(key, StringComparison.OrdinalIgnoreCase) || p.Id.Equals(key, StringComparison.OrdinalIgnoreCase))
                        ?? images.FirstOrDefault(p => Uri.UnescapeDataString(p.Location.Replace('\\', '/').Split('/').Last()).Equals(leaf, StringComparison.OrdinalIgnoreCase));
            return match == null ? null : ImageStore.Save(match.Body, ExtensionFor(match.Type.Split(';')[0], match.Location));
        }, out pictures);
        return new ImportedNote(HtmlToFlow.TitleOf(html) ?? Path.GetFileNameWithoutExtension(file), doc, File.GetCreationTime(file), File.GetLastWriteTime(file), []);
    }

    private sealed record MimePart(string Type, string Charset, string Location, string Id, byte[] Body);

    private static List<MimePart> MimeParts(byte[] bytes)
    {
        string all = Encoding.Latin1.GetString(bytes); // byte-for-byte, so binary parts survive
        int headerEnd = HeaderEnd(all, 0);
        string head = all[..Math.Max(0, headerEnd)];
        string? boundary = HeaderParam(head, "boundary");
        if (boundary == null)
        {
            // Not multipart: the whole file is one part.
            return [Part(head, all[(headerEnd < 0 ? 0 : headerEnd)..])];
        }
        var parts = new List<MimePart>();
        string marker = "--" + boundary;
        int pos = all.IndexOf(marker, StringComparison.Ordinal);
        while (pos >= 0)
        {
            int start = pos + marker.Length;
            if (start + 2 <= all.Length && all.Substring(start, 2) == "--") break;
            int next = all.IndexOf(marker, start, StringComparison.Ordinal);
            string chunk = next < 0 ? all[start..] : all[start..next];
            chunk = chunk.TrimStart('\r', '\n');
            int he = HeaderEnd(chunk, 0);
            if (he > 0) parts.Add(Part(chunk[..he], chunk[he..]));
            pos = next;
        }
        return parts;
    }

    private static int HeaderEnd(string s, int from)
    {
        int a = s.IndexOf("\r\n\r\n", from, StringComparison.Ordinal);
        int b = s.IndexOf("\n\n", from, StringComparison.Ordinal);
        if (a >= 0 && (b < 0 || a <= b)) return a + 4;
        return b >= 0 ? b + 2 : -1;
    }

    private static MimePart Part(string headers, string body)
    {
        // Unfold continued header lines
        headers = headers.Replace("\r\n\t", " ").Replace("\r\n ", " ").Replace("\n\t", " ").Replace("\n ", " ");
        string Header(string name) => headers.Split('\n').Select(l => l.TrimEnd('\r'))
            .FirstOrDefault(l => l.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))?[(name.Length + 1)..].Trim() ?? "";
        string type = Header("Content-Type");
        string encoding = Header("Content-Transfer-Encoding").ToLowerInvariant();
        body = body.TrimEnd('\r', '\n');
        byte[] data = encoding switch
        {
            "base64" => System.Convert.FromBase64String(new string(body.Where(c => !char.IsWhiteSpace(c)).ToArray())),
            "quoted-printable" => QuotedPrintable(body),
            _ => Encoding.Latin1.GetBytes(body),
        };
        return new MimePart(type, HeaderParam(type, "charset") ?? "", Header("Content-Location"), Header("Content-ID").Trim('<', '>'), data);
    }

    private static string? HeaderParam(string header, string name)
    {
        int i = header.IndexOf(name + "=", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        string rest = header[(i + name.Length + 1)..].TrimStart();
        if (rest.StartsWith('"')) return rest[1..rest.IndexOf('"', 1)];
        int end = rest.IndexOfAny([';', '\r', '\n', ' ']);
        return end < 0 ? rest : rest[..end];
    }

    private static byte[] QuotedPrintable(string s)
    {
        var bytes = new List<byte>(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '=' && i + 1 < s.Length)
            {
                if (s[i + 1] == '\r' && i + 2 < s.Length && s[i + 2] == '\n') { i += 2; continue; } // soft line break
                if (s[i + 1] == '\n') { i += 1; continue; }
                if (i + 2 < s.Length && Uri.IsHexDigit(s[i + 1]) && Uri.IsHexDigit(s[i + 2]))
                {
                    bytes.Add(System.Convert.ToByte(s.Substring(i + 1, 2), 16));
                    i += 2;
                    continue;
                }
            }
            bytes.Add((byte)c);
        }
        return bytes.ToArray();
    }

    /// <summary>Decodes page text using the declared charset, the page's own &lt;meta charset&gt;, or UTF-8.</summary>
    private static string ReadText(byte[] bytes, string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
        {
            string probe = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 4000));
            var m = System.Text.RegularExpressions.Regex.Match(probe, @"charset\s*=\s*[""']?([\w-]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            charset = m.Success ? m.Groups[1].Value : "utf-8";
        }
        try { return Encoding.GetEncoding(charset).GetString(bytes); }
        catch { return Encoding.UTF8.GetString(bytes); }
    }

    // ===== Word =====

    /// <summary>Reads a Word document: paragraphs, headings, formatting, alignment, lists, tables (as lines) and pictures.</summary>
    public static ImportedNote ReadDocx(string file, out int pictures)
    {
        pictures = 0;
        using var word = WordprocessingDocument.Open(file, false);
        var main = word.MainDocumentPart ?? throw new InvalidDataException("not a Word document");
        var body = main.Document?.Body ?? throw new InvalidDataException("the document is empty");
        var doc = new FlowDocument();
        var reader = new DocxReader(main, doc);
        foreach (var el in body.ChildElements) reader.ReadBlock(el);
        if (doc.Blocks.Count == 0) doc.Blocks.Add(new Paragraph());
        pictures = reader.Pictures;

        string title = word.PackageProperties.Title is { Length: > 0 } t ? t : reader.FirstHeading ?? Path.GetFileNameWithoutExtension(file);
        DateTime created = word.PackageProperties.Created?.ToLocalTime() ?? File.GetCreationTime(file);
        DateTime edited = word.PackageProperties.Modified?.ToLocalTime() ?? File.GetLastWriteTime(file);
        return new ImportedNote(title, doc, created, edited, []);
    }

    private sealed class DocxReader(MainDocumentPart main, FlowDocument doc)
    {
        public int Pictures { get; private set; }
        public string? FirstHeading { get; private set; }
        private List? _list;
        private int? _listNum;

        public void ReadBlock(DocumentFormat.OpenXml.OpenXmlElement el)
        {
            switch (el)
            {
                case W.Paragraph p: ReadParagraph(p); break;
                case W.Table t:
                    _list = null;
                    foreach (var row in t.Elements<W.TableRow>())
                    {
                        var para = new Paragraph { Margin = new Thickness(0, 0, 0, 4) };
                        bool firstCell = true;
                        foreach (var cell in row.Elements<W.TableCell>())
                        {
                            if (!firstCell) para.Inlines.Add(new Run("\t"));
                            firstCell = false;
                            foreach (var cp in cell.Elements<W.Paragraph>()) Inlines(cp, para);
                        }
                        doc.Blocks.Add(para);
                    }
                    break;
                case W.SdtBlock sdt:
                    foreach (var inner in sdt.SdtContentBlock?.ChildElements ?? Enumerable.Empty<DocumentFormat.OpenXml.OpenXmlElement>()) ReadBlock(inner);
                    break;
            }
        }

        private void ReadParagraph(W.Paragraph p)
        {
            var props = p.ParagraphProperties;
            string style = props?.ParagraphStyleId?.Val?.Value ?? "";
            var para = new Paragraph { Margin = new Thickness(0, 0, 0, 6) };
            int heading = style switch
            {
                "Title" => 1,
                _ when style.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) && int.TryParse(style[7..], out int h) => h,
                _ => 0,
            };
            if (heading > 0)
            {
                para.FontWeight = FontWeights.Bold;
                para.FontSize = heading switch { 1 => 26, 2 => 20, 3 => 17, _ => 15 };
                para.Margin = new Thickness(0, 12, 0, 4);
            }
            string? jc = props?.Justification?.Val?.ToString()?.ToLowerInvariant();
            para.TextAlignment = jc switch
            {
                "center" => TextAlignment.Center,
                "right" or "end" => TextAlignment.Right,
                "both" or "distribute" => TextAlignment.Justify,
                _ => TextAlignment.Left,
            };
            if (props?.Shading?.Fill?.Value is string fill && fill.Length == 6 && !fill.Equals("FFFFFF", StringComparison.OrdinalIgnoreCase)
                && HtmlToFlow.ParseColor("#" + fill) is Color bg)
            {
                para.Background = new SolidColorBrush(Color.FromArgb(0x33, bg.R, bg.G, bg.B));
                para.Padding = new Thickness(12, 8, 12, 8);
            }
            Inlines(p, para);
            if (heading > 0 && FirstHeading == null)
            {
                string text = new TextRange(para.ContentStart, para.ContentEnd).Text.Trim();
                if (text.Length > 0) FirstHeading = text;
            }

            // Lists: Word marks list paragraphs with a numbering id; consecutive ones share a WPF list.
            var num = props?.NumberingProperties;
            if (num?.NumberingId?.Val?.Value is int numId && numId != 0)
            {
                if (_list == null || _listNum != numId)
                {
                    _list = new List { MarkerStyle = IsBullet(numId, num.NumberingLevelReference?.Val?.Value ?? 0) ? TextMarkerStyle.Disc : TextMarkerStyle.Decimal, Margin = new Thickness(0, 2, 0, 2) };
                    _listNum = numId;
                    doc.Blocks.Add(_list);
                }
                para.Margin = new Thickness(0, 1, 0, 1);
                _list.ListItems.Add(new ListItem(para));
                return;
            }
            _list = null;
            doc.Blocks.Add(para);
        }

        private bool IsBullet(int numId, int level)
        {
            var numbering = main.NumberingDefinitionsPart?.Numbering;
            var inst = numbering?.Elements<W.NumberingInstance>().FirstOrDefault(n => n.NumberID?.Value == numId);
            int? abstractId = inst?.AbstractNumId?.Val?.Value;
            var abs = numbering?.Elements<W.AbstractNum>().FirstOrDefault(a => a.AbstractNumberId?.Value == abstractId);
            var lvl = abs?.Elements<W.Level>().FirstOrDefault(l => l.LevelIndex?.Value == level);
            string? format = lvl?.NumberingFormat?.Val?.ToString();
            return format == null || format.Equals("bullet", StringComparison.OrdinalIgnoreCase);
        }

        private void Inlines(DocumentFormat.OpenXml.OpenXmlElement parent, Paragraph para)
        {
            foreach (var el in parent.ChildElements)
            {
                switch (el)
                {
                    case W.Run r: ReadRun(r, para); break;
                    case W.Hyperlink h: Inlines(h, para); break;
                    case W.SimpleField or W.InsertedRun or W.SdtRun:
                        Inlines(el, para);
                        break;
                    case W.SdtContentRun sc: Inlines(sc, para); break;
                }
            }
        }

        private void ReadRun(W.Run r, Paragraph para)
        {
            var rp = r.RunProperties;
            foreach (var el in r.ChildElements)
            {
                switch (el)
                {
                    case W.Text t:
                        para.Inlines.Add(Styled(new System.Windows.Documents.Run(t.Text), rp));
                        break;
                    case W.TabChar:
                        para.Inlines.Add(new System.Windows.Documents.Run("\t"));
                        break;
                    case W.Break:
                    case W.CarriageReturn:
                        para.Inlines.Add(new LineBreak());
                        break;
                    case W.SymbolChar sym when sym.Char?.Value is string code && int.TryParse(code, NumberStyles.HexNumber, null, out int ch):
                        // Wingdings boxes (Word checklists) become NoteHawk checkboxes.
                        char box = ch is 0xF0FE or 0xF078 ? NoteFormat.Done : ch is 0xF0A8 or 0xF06F ? NoteFormat.Open : '\0';
                        if (box != '\0') para.Inlines.Add(new System.Windows.Documents.Run(box + " "));
                        break;
                    case W.Drawing d:
                        foreach (var blip in d.Descendants<A.Blip>())
                        {
                            if (blip.Embed?.Value is not string relId || main.GetPartById(relId) is not ImagePart part) continue;
                            using var s = part.GetStream();
                            using var ms = new MemoryStream();
                            s.CopyTo(ms);
                            string ext = part.ContentType.Split('/').Last() switch { "jpeg" => ".jpg", "png" => ".png", "gif" => ".gif", "bmp" => ".bmp", "tiff" => ".tif", var x => "." + x };
                            string name = ImageStore.Save(ms.ToArray(), ext);
                            long cx = d.Descendants<DW.Extent>().FirstOrDefault()?.Cx?.Value ?? 0;
                            double width = cx > 0 ? cx / 9525.0 : 0;
                            para.Inlines.Add(new InlineUIContainer(ImageStore.Create(name, Math.Min(width, 760))) { BaselineAlignment = BaselineAlignment.Bottom });
                            Pictures++;
                        }
                        break;
                }
            }
        }

        private static System.Windows.Documents.Run Styled(System.Windows.Documents.Run run, W.RunProperties? rp)
        {
            if (rp == null) return run;
            if (rp.Bold != null && (rp.Bold.Val?.Value ?? true)) run.FontWeight = FontWeights.Bold;
            if (rp.Italic != null && (rp.Italic.Val?.Value ?? true)) run.FontStyle = FontStyles.Italic;
            var deco = new TextDecorationCollection();
            if (rp.Underline?.Val is { } u && u.ToString() != "none") deco.Add(TextDecorations.Underline[0]);
            if (rp.Strike != null && (rp.Strike.Val?.Value ?? true)) deco.Add(TextDecorations.Strikethrough[0]);
            if (deco.Count > 0) run.TextDecorations = deco;
            if (rp.Color?.Val?.Value is string hex && hex.Length == 6 && HtmlToFlow.ParseColor("#" + hex) is Color c && !(c.R < 40 && c.G < 40 && c.B < 40))
                run.Foreground = new SolidColorBrush(c);
            Color? back = null;
            if (rp.Highlight?.Val is { } hl) back = Highlight(hl.ToString() ?? "");
            else if (rp.Shading?.Fill?.Value is string sf && sf.Length == 6 && !sf.Equals("auto", StringComparison.OrdinalIgnoreCase)) back = HtmlToFlow.ParseColor("#" + sf);
            if (back is Color b && !(b.R > 245 && b.G > 245 && b.B > 245)) run.Background = new SolidColorBrush(Color.FromArgb(0x66, b.R, b.G, b.B));
            if (rp.FontSize?.Val?.Value is string half && double.TryParse(half, NumberStyles.Float, CultureInfo.InvariantCulture, out double hp))
            {
                double px = hp / 2 * 4 / 3;
                if (Math.Abs(px - 14.67) > 1) run.FontSize = Math.Clamp(px, 8, 72);
            }
            if (rp.RunFonts?.Ascii?.Value is string font && font is not ("Calibri" or "Aptos" or "Segoe UI" or "Arial" or "Times New Roman"))
                run.FontFamily = new FontFamily(font);
            return run;
        }

        private static Color? Highlight(string name) => name.ToLowerInvariant() switch
        {
            "yellow" => Color.FromRgb(0xFF, 0xD4, 0x3B),
            "green" or "brightgreen" => Color.FromRgb(0x34, 0xD3, 0x99),
            "cyan" or "turquoise" => Color.FromRgb(0x22, 0xD3, 0xEE),
            "blue" or "darkblue" => Color.FromRgb(0x60, 0xA5, 0xFA),
            "magenta" or "pink" => Color.FromRgb(0xF4, 0x72, 0xB6),
            "red" or "darkred" => Color.FromRgb(0xF8, 0x71, 0x71),
            "lightgray" or "darkgray" => Color.FromRgb(0xB8, 0xB5, 0xC6),
            _ => null,
        };
    }
}
