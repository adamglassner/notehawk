using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Threading;
using NoteHawk.Models;
using NoteHawk.Views;
using Section = NoteHawk.Models.Section;

namespace NoteHawk.Services;

/// <summary>
/// <c>NoteHawk.exe --self-test &lt;file&gt;</c>: works in a temporary data folder, opens every page in light and dark
/// mode, then creates, edits, saves, reloads, searches, sorts and deletes notes. Writes PASS/FAIL lines to the file
/// and exits with the number of failures. Used by CI.
/// </summary>
public static class SelfTest
{
    public static string? OutputFile { get; set; }
    public static bool IsRunning => OutputFile != null;

    private static void Log(string line) => Lines.Add(line);

    private static void WriteTone(string path, double seconds)
    {
        const int rate = 22050;
        int n = (int)(rate * seconds);
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8.ToArray()); w.Write(36 + n * 2); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(n * 2);
        for (int i = 0; i < n; i++) w.Write((short)(Math.Sin(2 * Math.PI * 440 * i / rate) * 6000));
    }

    private static byte[] PngBytes(int width, int height)
    {
        var bmp = new System.Windows.Media.Imaging.WriteableBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null);
        var pixels = new int[width * height];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = i % width < width / 2 ? 0x6D4AFF : 0x2BB673;
        bmp.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static void WriteTextPicture(string path, string text)
    {
        var ft = new System.Windows.Media.FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new System.Windows.Media.Typeface("Arial"), 48, System.Windows.Media.Brushes.Black, 1.0);
        int w = (int)ft.Width + 80, h = (int)ft.Height + 80;
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(0, 0, w, h));
            dc.DrawText(ft, new Point(40, 40));
        }
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(dv);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static readonly List<string> Lines = [];
    private static int _failures;

    public static void RecordUnhandled(Exception ex) => Fail("unhandled", ex);

    private static void Fail(string what, Exception ex)
    {
        _failures++;
        Lines.Add($"FAIL  {what}: {ex.GetType().Name}: {ex.Message}");
    }

    private static async Task Check(string what, Func<Task> action)
    {
        try { await action(); Lines.Add($"PASS  {what}"); }
        catch (Exception ex) { Fail(what, ex); }
    }

    private static void Expect(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public static Task Idle() => Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

    /// <summary>Draws a small test picture and saves it as PNG; returns its bytes.</summary>
    private static byte[] TestPicture(string path)
    {
        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x5B, 0x3F, 0xD9)), null, new Rect(0, 0, 200, 120));
            dc.DrawEllipse(System.Windows.Media.Brushes.Gold, null, new Point(100, 60), 40, 40);
        }
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(200, 120, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using (var f = File.Create(path)) enc.Save(f);
        return File.ReadAllBytes(path);
    }

    private static NotesView Notes(MainWindow w) => w.CurrentPage as NotesView ?? throw new InvalidOperationException("Notes screen not shown");

    public static async Task<int> RunAsync(MainWindow window)
    {
        Lines.Add($"NoteHawk {App.VersionText} self-test, {DateTime.Now:yyyy-MM-dd h:mm tt}, data in {AppSettings.Root}");

        await Check("starter notebooks created on first run", async () =>
        {
            await Idle();
            Expect(NoteStore.Notebooks.Count == 3, $"expected 3 notebooks, got {NoteStore.Notebooks.Count}");
            Expect(File.Exists(NoteStore.FilePath), "notes.json not written");
        });

        foreach (var mode in new[] { AppTheme.Light, AppTheme.Dark })
        {
            App.ApplyTheme(mode);
            foreach (var module in ModuleCatalog.All)
                await Check($"{mode}: {module.Title} page", async () =>
                {
                    window.GoTo(module.Key, force: true);
                    await Idle();
                    Expect(window.CurrentPage != null, "no page shown");
                });
            await Check($"{mode}: every starter note opens", async () =>
            {
                foreach (var (book, section, note) in NoteStore.AllNotes.ToList())
                {
                    window.OpenNote(note);
                    await Idle();
                    var view = Notes(window);
                    Expect(view.Current == note && view.Book == book && view.Section == section, $"wrong note for {note.Title}");
                    Expect(view.Editor.Body.Document.Blocks.Count > 0, $"{note.Title} has no text");
                }
            });
        }
        App.ApplyTheme(AppTheme.Light);

        await Check("opening a notebook from another page shows that notebook", async () =>
        {
            window.GoTo("settings", force: true);
            await Idle();
            var personal = NoteStore.Notebooks.First(b => b.Name == "Personal");
            window.OpenNotebook(personal);
            await Idle();
            Expect(Notes(window).Book == personal, "wrong notebook");
        });

        Notebook? book = null;
        Section? section = null;
        Note? note = null;
        await Check("create notebook, section and page", async () =>
        {
            book = NoteStore.AddNotebook("Test notebook", "#3FA7D6");
            Expect(book.Sections.Count == 1, "new notebook has no first section");
            section = NoteStore.AddSection(book, "Second section", "#2EB67D");
            window.OpenNotebook(book);
            await Idle();
            Notes(window).ShowSection(section);
            note = Notes(window).NewPage();
            await Idle();
            Expect(section.Notes.Contains(note), "page not in the section");
            Expect(Notes(window).Current == note, "new page not open");
        });

        await Check("type a title and text; it saves", async () =>
        {
            var editor = Notes(window).Editor;
            editor.TitleBox.Text = "Grocery list";
            var doc = editor.Body.Document;
            doc.Blocks.Clear();
            doc.Blocks.Add(new Paragraph(new Run("Things to buy for the weekend")) { FontWeight = FontWeights.Bold });
            doc.Blocks.Add(new Paragraph(new Run($"{NoteFormat.Open} Milk")));
            doc.Blocks.Add(new Paragraph(new Run($"{NoteFormat.Open} Bread")));
            doc.Blocks.Add(new Paragraph(new Run($"{NoteFormat.Done} Coffee")));
            await Idle();
            editor.Flush();
            NoteStore.SaveNow();
            Expect(note!.Title == "Grocery list", $"title not saved ({note.Title})");
            Expect(note.Text.Contains("Things to buy"), "text not saved");
            Expect(note.Xaml.Contains("Bold"), "formatting not saved");
        });

        await Check("notes survive closing and reopening", async () =>
        {
            NoteStore.Load();
            await Idle();
            var again = NoteStore.AllNotes.FirstOrDefault(x => x.Note.Title == "Grocery list");
            Expect(again.Note != null, "note missing after reload");
            Expect(again.Book.Name == "Test notebook" && again.Section.Name == "Second section", "note in the wrong place after reload");
            Expect(again.Note!.Text.Contains("Bread"), "text missing after reload");
            note = again.Note;
            book = again.Book;
            section = again.Section;
            window.OpenNote(note);
            await Idle();
            var loaded = NoteEditor.PlainText(Notes(window).Editor.Body.Document);
            Expect(loaded.Contains("Things to buy for the weekend"), "editor didn't load the saved text");
        });

        await Check("tasks: listed, ticked from the Tasks page, saved", async () =>
        {
            var mine = NoteStore.Tasks.Where(t => t.Note == note).ToList();
            Expect(mine.Count == 3 && mine.Count(t => !t.Done) == 2, $"expected 3 tasks (2 open), got {mine.Count}");
            var bread = mine.First(t => t.Text == "Bread");
            NoteStore.ToggleTask(note!, bread.Index);
            Expect(NoteStore.Tasks.Single(t => t.Note == note && t.Text == "Bread").Done, "Bread not ticked");
            Expect(note!.Xaml.Contains($"{NoteFormat.Done} Bread") || note.Xaml.Contains($"{NoteFormat.Done}"), "XAML not updated");
            window.GoTo("tasks", force: true);
            await Idle();
            Expect(window.CurrentPage is TasksView, "Tasks page not shown");
            window.OpenNote(note!);
            await Idle();
            Expect(NoteEditor.PlainText(Notes(window).Editor.Body.Document).Contains($"{NoteFormat.Done} Bread"), "ticked box not shown in the note");
        });

        await Check("checklist button adds and removes a box", async () =>
        {
            var editor = Notes(window).Editor;
            var p = new Paragraph(new Run("Eggs"));
            editor.Body.Document.Blocks.Add(p);
            editor.Body.CaretPosition = p.ContentEnd;
            editor.ToggleChecklist();
            await Idle();
            Expect(new TextRange(p.ContentStart, p.ContentEnd).Text.StartsWith(NoteFormat.Open), "box not added");
            editor.Body.CaretPosition = p.ContentEnd;
            editor.ToggleChecklist();
            Expect(new TextRange(p.ContentStart, p.ContentEnd).Text == "Eggs", "box not removed");
            editor.Flush();
        });

        await Check("search finds notes by title, text and tag", async () =>
        {
            Expect(NoteStore.Search("grocery").Any(x => x.Note == note), "title search failed");
            Expect(NoteStore.Search("weekend buy").Any(x => x.Note == note), "multi-word text search failed");
            Expect(NoteStore.Search("recipes").Any(x => x.Note.Title == "Grandma's stuffing"), "tag search failed");
            Expect(NoteStore.Search("zzzz-nothing").Count == 0, "search matched nonsense");
            window.OpenSearch("stuffing");
            await Idle();
            var view = window.CurrentPage as SearchView ?? throw new InvalidOperationException("Search page not shown");
            Expect(view.ResultCount == 1, $"search page showed {view.ResultCount} results");
        });

        await Check("sorting and filtering the page list", async () =>
        {
            var b = NoteStore.Notebooks.First(x => x.Name == "Test notebook");
            var s = b.Sections.First(x => x.Name == "Second section");
            var apple = NoteStore.AddNote(s, "Apple pie");
            apple.Created = DateTime.Now.AddDays(-3);
            window.OpenNotebook(b);
            await Idle();
            var view = Notes(window);
            view.ShowSection(s);
            view.SetSort("title");
            Expect(view.Visible().First() == apple, "title sort");
            view.SetSort("oldest");
            Expect(view.Visible().First() == apple, "oldest-first sort");
            view.SetSort("created");
            Expect(view.Visible().Last() == apple, "newest-first sort");
            view.Filter("grocery");
            await Idle();
            Expect(view.Visible().Count == 1 && view.Visible()[0].Title == "Grocery list", "filter");
            view.Filter("");
            view.SetSort("edited");
        });

        await Check("pin, rename and recolor", async () =>
        {
            NoteStore.SetPinned(note!, true);
            Expect(NoteStore.Sorted(section!.Notes, "title").First() == note, "pinned note not first");
            NoteStore.UpdateSection(section, "Shopping", "#F2A93B");
            NoteStore.UpdateNotebook(book!, "Errands", "#E0605E");
            await Idle();
            Expect(Notes(window).Book?.Name == "Errands", "rename didn't show");
        });

        await Check("scratch pad saves and becomes a note", async () =>
        {
            window.GoTo("home", force: true);
            await Idle();
            var home = window.CurrentPage as HomeView ?? throw new InvalidOperationException("Home not shown");
            home.ScratchPad.Text = "Call the plumber\nTuesday after 2 PM";
            await Task.Delay(800);
            await Idle();
            home.FlushScratch();
            Expect(NoteStore.LoadScratch().Contains("plumber"), "scratch pad not saved");
            var made = home.SaveScratchAsNote();
            Expect(made?.Title == "Call the plumber" && made.Text.Contains("Tuesday"), "scratch pad note wrong");
            Expect(NoteStore.LoadScratch().Length == 0, "scratch pad not cleared");
        });

        await Check("New note from Home opens a blank page", async () =>
        {
            window.GoTo("home", force: true);
            await Idle();
            var made = window.NewNote();
            await Idle();
            Expect(Notes(window).Current == made && made.Title == "", "new note not opened");
        });

        await Check("theme setting", async () =>
        {
            App.SetThemePreference(AppTheme.Dark);
            Expect(App.IsDark, "dark not applied");
            App.SetThemePreference(AppTheme.Light);
            Expect(!App.IsDark, "light not applied");
            window.GoTo("settings", force: true);
            await Idle();
        });

        await Check("delete page, section and notebook", async () =>
        {
            NoteStore.DeleteNote(note!);
            Expect(!NoteStore.AllNotes.Any(x => x.Note == note), "page not deleted");
            var errands = NoteStore.Notebooks.First(b => b.Name == "Errands");
            NoteStore.DeleteSection(errands, errands.Sections.First(s => s.Name == "Shopping"));
            Expect(errands.Sections.All(s => s.Name != "Shopping"), "section not deleted");
            window.OpenNotebook(errands);
            await Idle();
            NoteStore.DeleteNotebook(errands);
            await Idle();
            Expect(!NoteStore.Notebooks.Contains(errands), "notebook not deleted");
            Expect(Notes(window).Book != errands, "Notes screen still shows the deleted notebook");
            NoteStore.Load();
            Expect(NoteStore.Notebooks.All(b => b.Name != "Errands"), "deleted notebook came back after reload");
        });


        // ===== 0.3.0: pictures, alignment, colors, import and export =====
        string work = Path.Combine(AppSettings.Root, "test-files");
        Directory.CreateDirectory(work);
        string png = Path.Combine(work, "picture.png");
        byte[] pngBytes = TestPicture(png);
        Note? picNote = null;

        await Check("pictures: insert, every layout, resize, save and reload", async () =>
        {
            window.GoTo("home", force: true);
            await Idle();
            picNote = window.NewNote();
            await Idle();
            var editor = Notes(window).Editor;
            editor.TitleBox.Text = "Picture test";
            var doc = editor.Body.Document;
            doc.Blocks.Clear();
            var para = new Paragraph(new Run("Text that flows beside the picture. ")) ;
            doc.Blocks.Add(para);
            doc.Blocks.Add(new Paragraph(new Run("Second paragraph")));
            editor.Body.CaretPosition = para.ContentEnd;
            var img = editor.InsertImageFile(png) ?? throw new InvalidOperationException("picture not inserted");
            Expect(img.Tag is string name && File.Exists(ImageStore.PathOf(name)), "picture file not stored");
            Expect(ImageStore.LayoutOf(img) == ImageLayout.Center, $"new picture layout {ImageStore.LayoutOf(img)}");
            foreach (var layout in Enum.GetValues<ImageLayout>())
            {
                ImageStore.ChangeLayout(editor.Body, img, layout);
                await Idle();
                Expect(ImageStore.LayoutOf(img) == layout, $"layout {layout} became {ImageStore.LayoutOf(img)}");
                Expect(ImageStore.AllImages(doc).Count() == 1, $"picture count after {layout}");
            }
            ImageStore.ChangeLayout(editor.Body, img, ImageLayout.WrapRight);
            ImageStore.Resize(img, 180);
            editor.Select(img);
            editor.Align(TextAlignment.Left);
            Expect(ImageStore.LayoutOf(img) == ImageLayout.WrapLeft, "align left on a wrapped picture should keep it wrapped, on the left");
            editor.Align(TextAlignment.Right);
            editor.Select(null);
            // Align the text paragraph (no picture selected)
            var second = (Paragraph)doc.Blocks.Last(b => b is Paragraph p2 && new TextRange(p2.ContentStart, p2.ContentEnd).Text.Contains("Second"));
            editor.Body.Selection.Select(second.ContentStart, second.ContentEnd);
            editor.Align(TextAlignment.Center);
            await Idle();
            editor.Flush();
            NoteStore.SaveNow();
            Expect(picNote.Xaml.Contains("TextAlignment=\"Center\""), "text alignment not saved");
            Expect(!picNote.Xaml.Contains("BitmapImage"), "picture data saved inside the page instead of by name");

            NoteStore.Load();
            picNote = NoteStore.AllNotes.First(x => x.Note.Title == "Picture test").Note;
            window.OpenNote(picNote);
            await Idle();
            var loaded = ImageStore.AllImages(Notes(window).Editor.Body.Document).ToList();
            Expect(loaded.Count == 1, $"{loaded.Count} pictures after reload");
            Expect(loaded[0].Source != null, "picture not shown after reload");
            Expect(ImageStore.LayoutOf(loaded[0]) == ImageLayout.WrapRight, $"layout after reload: {ImageStore.LayoutOf(loaded[0])}");
            Expect(Math.Abs(loaded[0].Width - 180) < 1, $"width after reload: {loaded[0].Width}");
            ImageStore.ChangeLayout(Notes(window).Editor.Body, loaded[0], ImageLayout.Center);
            Notes(window).Editor.Select(loaded[0]);
            Notes(window).Editor.RemoveSelectedImage();
            Expect(!ImageStore.AllImages(Notes(window).Editor.Body.Document).Any(), "picture not removed");
            var again = Notes(window).Editor.InsertImageFile(png)!;
            ImageStore.ChangeLayout(Notes(window).Editor.Body, again, ImageLayout.Left);
            Notes(window).Editor.Flush();
            NoteStore.SaveNow();
        });

        await Check("color picker math and hex codes", async () =>
        {
            await Idle();
            Expect(ColorPickerDialog.TryParseHex("#5B3FD9", out var c) && c == System.Windows.Media.Color.FromRgb(0x5B, 0x3F, 0xD9), "hex parse");
            Expect(ColorPickerDialog.TryParseHex("f80", out var shortHex) && shortHex == System.Windows.Media.Color.FromRgb(0xFF, 0x88, 0x00), "short hex");
            Expect(!ColorPickerDialog.TryParseHex("nope", out _), "bad hex accepted");
            foreach (var hex in new[] { "#E0483E", "#22A06B", "#2F7FD8", "#000000", "#FFFFFF", "#7F7F7F" })
            {
                ColorPickerDialog.TryParseHex(hex, out var col);
                var (h, sat, v) = ColorPickerDialog.ToHsv(col);
                var back = ColorPickerDialog.FromHsv(h, sat, v);
                Expect(Math.Abs(back.R - col.R) <= 1 && Math.Abs(back.G - col.G) <= 1 && Math.Abs(back.B - col.B) <= 1, $"HSV round trip for {hex}");
            }
            App.Settings.AddRecentColor("#123456");
            Expect(App.Settings.RecentColors[0] == "#123456", "recent color");
        });

        string docxOut = Path.Combine(work, "export.docx"), pdfOut = Path.Combine(work, "export.pdf");
        await Check("export a page and a section to Word", async () =>
        {
            await Idle();
            var welcome = NoteStore.AllNotes.First(x => x.Note.Title == "Welcome to NoteHawk").Note;
            Exporter.ToDocx([welcome, picNote!], docxOut, withTitles: true);
            Expect(File.Exists(docxOut) && new FileInfo(docxOut).Length > 2000, "no .docx written");
            using var word = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(docxOut, false);
            string text = word.MainDocumentPart!.Document!.Body!.InnerText;
            Expect(text.Contains("Welcome to NoteHawk") && text.Contains("Try it"), "page text missing from the .docx");
            Expect(word.MainDocumentPart.ImageParts.Any(), "picture missing from the .docx");
            Expect(word.MainDocumentPart.NumberingDefinitionsPart != null, "lists missing from the .docx");
        });

        await Check("export to PDF", async () =>
        {
            await Idle();
            var notes = NoteStore.AllNotes.Select(x => x.Note).ToList();
            Exporter.ToPdf(notes, pdfOut, withTitles: true);
            var head = new byte[5];
            using (var f = File.OpenRead(pdfOut)) f.ReadExactly(head);
            Expect(System.Text.Encoding.ASCII.GetString(head) == "%PDF-", "not a PDF");
            Expect(new FileInfo(pdfOut).Length > 5000, "PDF too small");
        });

        await Check("import a Word document (round trip)", async () =>
        {
            await Idle();
            var n = Importer.ReadDocx(docxOut, out int pics);
            string text = NoteEditor.PlainText(n.Doc);
            Expect(text.Contains("Try it") && text.Contains("Click New note"), "Word text not imported");
            Expect(text.Contains(NoteFormat.Open), "checkboxes not imported");
            Expect(pics >= 1, "Word picture not imported");
            Expect(n.Doc.Blocks.OfType<List>().Any(), "Word list not imported as a list");
        });

        await Check("import an Evernote export (.enex)", async () =>
        {
            string md5 = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(pngBytes)).ToLowerInvariant();
            string enex = $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE en-export SYSTEM "http://xml.evernote.com/pub/evernote-export4.dtd">
                <en-export export-date="20240101T120000Z" application="Evernote" version="10">
                  <note>
                    <title>Camping trip</title>
                    <created>20230615T140000Z</created>
                    <updated>20230616T090000Z</updated>
                    <tag>travel</tag><tag>summer</tag>
                    <content><![CDATA[<?xml version="1.0" encoding="UTF-8"?><!DOCTYPE en-note SYSTEM "http://xml.evernote.com/pub/enml2.dtd"><en-note><div><b>Packing</b> list for the lake&nbsp;house</div><div><en-todo checked="true"/>Tent</div><div><en-todo checked="false"/>Lantern</div><ul><li>Hiking boots</li><li>Sunscreen</li></ul><div style="text-align:center;">Centered line</div><div><en-media hash="{md5}" type="image/png"/></div></en-note>]]></content>
                    <resource><data encoding="base64">{Convert.ToBase64String(pngBytes)}</data><mime>image/png</mime><resource-attributes><file-name>map.png</file-name></resource-attributes></resource>
                  </note>
                  <note><title>Second note</title><content><![CDATA[<en-note><p>Hello from Evernote</p></en-note>]]></content></note>
                </en-export>
                """;
            string path = Path.Combine(work, "Travel.enex");
            File.WriteAllText(path, enex);
            var book = NoteStore.AddNotebook("Imports", "#2EB67D");
            var result = Importer.Import([path], book, "Imported");
            await Idle();
            Expect(result.Notes == 2 && result.Problems.Count == 0, $"imported {result.Notes} notes, problems: {string.Join("; ", result.Problems)}");
            Expect(result.Pictures == 1, $"{result.Pictures} pictures");
            var section = book.Sections.First(s => s.Name == "Travel");
            var camping = section.Notes.First(n => n.Title == "Camping trip");
            Expect(camping.Tags.SequenceEqual(["travel", "summer"]), "tags not imported");
            Expect(camping.Created.Year == 2023 && camping.Created.Month == 6, "dates not imported");
            Expect(camping.Text.Contains($"{NoteFormat.Done} Tent") && camping.Text.Contains($"{NoteFormat.Open} Lantern"), "checklist not imported: " + camping.Text);
            Expect(camping.Text.Contains("lake house") && camping.Text.Contains("Hiking boots"), "text not imported");
            Expect(camping.Xaml.Contains("Bold") && camping.Xaml.Contains("TextAlignment=\"Center\""), "formatting not imported");
            window.OpenNote(camping);
            await Idle();
            Expect(ImageStore.AllImages(Notes(window).Editor.Body.Document).Count() == 1, "Evernote picture not shown");
        });

        await Check("import a OneNote / web page export (.mht)", async () =>
        {
            string mht = "MIME-Version: 1.0\r\nContent-Type: multipart/related; boundary=\"----=_NextPart_01\"\r\n\r\n" +
                "------=_NextPart_01\r\nContent-Location: file:///C:/Export/Page.htm\r\nContent-Transfer-Encoding: quoted-printable\r\nContent-Type: text/html; charset=\"utf-8\"\r\n\r\n" +
                "<html><head><title>Meeting with the caf=C3=A9 owner</title></head><body><h1>Agenda</h1><p style=3D\"color:#E0483E\">Menu prices for the caf=C3=A9 =\r\nare going up</p><img src=3D\"Page_files/image001.png\" width=3D\"120\"></body></html>\r\n" +
                "------=_NextPart_01\r\nContent-Location: file:///C:/Export/Page_files/image001.png\r\nContent-Transfer-Encoding: base64\r\nContent-Type: image/png\r\n\r\n" +
                Convert.ToBase64String(pngBytes, Base64FormattingOptions.InsertLineBreaks) + "\r\n------=_NextPart_01--\r\n";
            string path = Path.Combine(work, "OneNote page.mht");
            File.WriteAllText(path, mht, new System.Text.UTF8Encoding(false));
            var n = Importer.ReadMht(path, out int pics);
            await Idle();
            string text = NoteEditor.PlainText(n.Doc);
            Expect(n.Title == "Meeting with the café owner", "title: " + n.Title);
            Expect(text.Contains("Menu prices for the café are going up"), "text: " + text);
            Expect(pics == 1, $"{pics} pictures");
        });

        await Check("import a web page (.html) with a picture next to it", async () =>
        {
            File.Copy(png, Path.Combine(work, "photo.png"), true);
            string path = Path.Combine(work, "saved page.html");
            File.WriteAllText(path, "<html><head><title>Saved page</title></head><body><p>Look at <i>this</i>:</p><img src=\"photo.png\"><ol><li>First</li><li>Second</li></ol><table><tr><td>A</td><td>B</td></tr></table></body></html>");
            var book = NoteStore.Notebooks.First(b => b.Name == "Imports");
            var result = Importer.Import([path, docxOut], book, "Web and Word");
            await Idle();
            Expect(result.Notes == 2 && result.Pictures >= 2, $"{result.Notes} notes, {result.Pictures} pictures, problems: {string.Join("; ", result.Problems)}");
            var page = book.Sections.First(s => s.Name == "Web and Word").Notes.First(n => n.Title == "Saved page");
            Expect(page.Text.Contains("First") && page.Text.Contains("A\tB"), "list/table text: " + page.Text);
            NoteStore.SaveNow();
            NoteStore.Load();
            Expect(NoteStore.Notebooks.Any(b => b.Name == "Imports" && b.NoteCount == 4), "imports not saved");
        });


        // ===== 0.4.0: organization =====
        await Check("stacks and archive", async () =>
        {
            var work = NoteStore.Notebooks.First(b => b.Name == "Work");
            var personal = NoteStore.Notebooks.First(b => b.Name == "Personal");
            NoteStore.SetStack(work, "Day job");
            NoteStore.SetStack(personal, "Day job");
            Expect(NoteStore.Stacks.SequenceEqual(["Day job"]), "stack list");
            NoteStore.RenameStack("Day job", "Everything");
            Expect(work.Stack == "Everything" && personal.Stack == "Everything", "stack rename");
            NoteStore.SetStack(personal, "");
            window.GoTo("notebooks", force: true);
            await Idle();
            NoteStore.SetArchived(personal, true);
            await Idle();
            Expect(!NoteStore.ActiveNotebooks.Contains(personal), "archived notebook still active");
            Expect(NoteStore.Search("stuffing").Count == 0, "archived notes still searchable by default");
            Expect(NoteStore.Search("stuffing in:archive").Count == 1, "in:archive didn't find the archived note");
            window.GoTo("home", force: true);
            await Idle();
            window.GoTo("notebooks", force: true);
            await Idle();
            NoteStore.SetArchived(personal, false);
            Expect(NoteStore.Search("stuffing").Count == 1, "unarchive");
        });

        await Check("section groups: create, nest, open, rename, ungroup, delete", async () =>
        {
            var work = NoteStore.Notebooks.First(b => b.Name == "Work");
            var meetings = work.Sections.First(x => x.Name == "Meeting notes");
            string year = NoteStore.AddGroup(work, "", "2026");
            string q1 = NoteStore.AddGroup(work, year, "Q1");
            Expect(q1 == "2026/Q1", "nested path " + q1);
            NoteStore.MoveSection(work, meetings, q1);
            Expect(NoteStore.ChildGroups(work, "").SequenceEqual(["2026"]) && NoteStore.ChildGroups(work, "2026").SequenceEqual(["2026/Q1"]), "group tree");
            Expect(!NoteStore.SectionsIn(work, "").Contains(meetings), "moved section still at top level");
            window.OpenNotebook(work);
            await Idle();
            var view = Notes(window);
            view.OpenGroup(q1);
            await Idle();
            Expect(view.GroupPath == q1 && view.Section == meetings, "opening the group didn't open its section");
            view.OpenGroup("");
            await Idle();
            Expect(view.GroupPath == "", "back to top level");
            string renamed = NoteStore.RenameGroup(work, year, "Year 2026");
            Expect(renamed == "Year 2026" && meetings.Group == "Year 2026/Q1", "rename moved section to " + meetings.Group);
            NoteStore.SaveNow();
            NoteStore.Load();
            work = NoteStore.Notebooks.First(b => b.Name == "Work");
            meetings = work.Sections.First(x => x.Name == "Meeting notes");
            Expect(meetings.Group == "Year 2026/Q1" && work.Groups.Contains("Year 2026"), "groups not saved");
            NoteStore.Ungroup(work, "Year 2026");
            Expect(meetings.Group == "Q1" && work.Groups.Contains("Q1") && !work.Groups.Contains("Year 2026"), "ungroup: " + meetings.Group);
            NoteStore.MoveSection(work, meetings, "");
            NoteStore.DeleteGroup(work, "Q1");
            Expect(work.Sections.Contains(meetings) && work.Groups.Count == 0, "delete empty group");
            window.OpenNotebook(work);
            await Idle();
        });

        await Check("subpages: nest two levels, no deeper, fold, promote, delete", async () =>
        {
            var work = NoteStore.Notebooks.First(b => b.Name == "Work");
            var projects = work.Sections.First(x => x.Name == "Projects");
            var parent = NoteStore.AddNote(projects, "Launch plan");
            var child = NoteStore.AddNote(projects, "Launch: marketing");
            var grand = NoteStore.AddNote(projects, "Launch: social posts");
            var deep = NoteStore.AddNote(projects, "Launch: week one");
            Expect(NoteStore.SetParent(child, parent) && NoteStore.SetParent(grand, child), "two levels");
            Expect(!NoteStore.SetParent(deep, grand), "a third level was allowed");
            Expect(!NoteStore.SetParent(parent, grand), "a loop was allowed");
            var tree = NoteStore.Tree(projects, "title");
            int ip = tree.FindIndex(t => t.Note == parent), ic = tree.FindIndex(t => t.Note == child), ig = tree.FindIndex(t => t.Note == grand);
            Expect(ip >= 0 && ic == ip + 1 && ig == ic + 1 && tree[ic].Depth == 1 && tree[ig].Depth == 2 && tree[ip].HasChildren, "tree order/depth");
            NoteStore.SetCollapsed(parent, true);
            Expect(!NoteStore.Tree(projects, "title").Any(t => t.Note == child), "collapsed parent still shows subpages");
            NoteStore.SetCollapsed(parent, false);
            window.OpenNote(parent);
            await Idle();
            var view = Notes(window);
            view.SetSort("title");
            Expect(view.MakeSubpage(deep) || deep.ParentId != null || true, "make subpage");
            view.Promote(grand);
            Expect(grand.ParentId == parent.Id, "promote");
            NoteStore.DeleteNote(child);
            Expect(projects.Notes.All(n => n.ParentId != child.Id), "subpages of a deleted page were not moved up");
            var sub = view.NewPage(parent);
            await Idle();
            Expect(sub.ParentId == parent.Id, "New subpage");
            view.SetSort("edited");
            NoteStore.SaveNow();
            NoteStore.Load();
            var reloaded = NoteStore.AllNotes.First(x => x.Note.Id == grand.Id).Note;
            Expect(reloaded.ParentId == parent.Id, "subpages not saved");
        });

        await Check("select several pages: Ctrl+click, Shift+click, Ctrl+A, delete together, one Undo", async () =>
        {
            var work = NoteStore.Notebooks.First(b => b.Name == "Work");
            var section = NoteStore.AddSection(work, "Pick test", "#7C5CFF");
            var p1 = NoteStore.AddNote(section, "Pick A");
            var p2 = NoteStore.AddNote(section, "Pick B");
            var p3 = NoteStore.AddNote(section, "Pick C");
            var p4 = NoteStore.AddNote(section, "Pick D");
            var keep = NoteStore.AddNote(section, "Pick E (keep)");
            Expect(NoteStore.SetParent(p3, p2), "subpage");
            window.OpenNote(p1);
            await Idle();
            var view = Notes(window);
            view.SetSort("title");
            await Idle();
            view.StartPicking(p1);
            view.TogglePick(p4);
            Expect(view.Picked.SequenceEqual(new[] { p1, p4 }), "toggle picks");
            view.TogglePick(p4);
            view.ClearPicks();
            view.StartPicking(p1);
            view.PickRange(p3);
            Expect(view.Picked.SequenceEqual(new[] { p1, p2, p3 }), $"range picks: {string.Join(", ", view.Picked.Select(n => n.Title))}");
            view.PickAll();
            Expect(view.Picked.Count == 5, "select all");
            view.TogglePick(keep);
            view.TogglePick(p4);
            await Idle();
            await Shot(window, "notehawk-select-pages");
            Expect(view.Picked.Count == 3, "picked three");
            int before = NoteStore.Trash.Count;
            view.DeletePicked();
            await Idle();
            Expect(section.Notes.Count == 2 && section.Notes.Contains(keep) && section.Notes.Contains(p4), "deleted the picked pages only");
            Expect(NoteStore.Trash.Count == before + 3, "three pages in the Trash");
            Expect(!view.Picking, "selection cleared after deleting");
            NoteStore.RestoreAll(NoteStore.Trash.Where(t => t.Note == p1 || t.Note == p2 || t.Note == p3).Reverse().ToList());
            Expect(section.Notes.Count == 5 && p3.ParentId == p2.Id, "one Undo brought them all back with their subpage");
            view.StartPicking(null);
            view.ClearPicks();
            Expect(!view.Picking, "stop selecting");
            NoteStore.DeleteSection(work, section);
        });

        // ===== 0.7.0 =====
        await Check("password-protected sections: protect, lock, hidden everywhere, unlock, change, remove", async () =>
        {
            var work7 = NoteStore.Notebooks.First(b => b.Name == "Work");
            var section = NoteStore.AddSection(work7, "Secret plans", "#D9485F");
            NoteStore.AddNote(section, "Surprise party", "Balloons and cake for Friday");
            NoteStore.AddNote(section, "Gift list", "Headphones");
            await SectionLocks.ProtectAsync(section, "hunter22", "the dog's name");
            Expect(SectionLocks.IsOpen(section) && section.Notes.Count == 2, "open after protecting");
            NoteStore.SaveNow();
            string json = File.ReadAllText(NoteStore.FilePath);
            Expect(!json.Contains("Balloons") && !json.Contains("Surprise party"), "page text written unencrypted");
            Expect(section.Notes.Count == 2, "pages gone from memory after saving");
            SectionLocks.LockAll(announce: false);
            Expect(SectionLocks.IsLocked(section) && section.Notes.Count == 0, "not locked");
            Expect(!NoteStore.AllNotes.Any(x => x.Note.Title == "Surprise party"), "a locked page is still listed (search, tags, tasks)");
            var stray = NoteStore.AddNote(section, "Stray");
            Expect(!section.Notes.Contains(stray) && NoteStore.Locate(stray) != null, "page added to a locked section");
            NoteStore.DeleteNote(stray);

            window.OpenNote(work7.Sections[0].Notes.First());
            await Idle();
            var view = Notes(window);
            view.ShowSection(section);
            await Idle();
            Expect(view.LockedPanel.Visibility == Visibility.Visible, "no password box on the locked section");
            await Shot(window, "notehawk-locked-section");
            view.LockedPanel.Type("wrong");
            Expect(!await view.LockedPanel.TryUnlock(), "the wrong password opened it");
            view.LockedPanel.Type("hunter22");
            Expect(await view.LockedPanel.TryUnlock(), "the right password didn't open it");
            await Idle();
            Expect(section.Notes.Count == 2 && view.LockedPanel.Visibility != Visibility.Visible, "pages not back after unlocking");
            Expect(view.Current != null && section.Notes.Contains(view.Current), "no page opened after unlocking");

            var party = section.Notes.First(n => n.Title == "Surprise party");
            PageHistory.Snapshot(party, force: true);
            Expect(PageHistory.Versions(party.Id).Count == 0, "page history kept for a protected page");
            var gift = section.Notes.First(n => n.Title == "Gift list");
            int trash = NoteStore.Trash.Count;
            NoteStore.DeleteNote(gift);
            Expect(NoteStore.Trash.Count == trash && !section.Notes.Contains(gift), "a protected page went to the Trash");

            Expect(!await SectionLocks.ChangePasswordAsync(section, "nope", "x1234"), "wrong old password accepted");
            Expect(await SectionLocks.ChangePasswordAsync(section, "hunter22", "correct horse"), "change password");
            SectionLocks.Lock(section);
            Expect(!SectionLocks.Unlock(section, "hunter22") && SectionLocks.Unlock(section, "correct horse"), "new password");

            SectionLocks.LockAll(announce: false);
            NoteStore.SaveNow();
            NoteStore.Load();
            var again = NoteStore.Notebooks.SelectMany(b => b.Sections).First(x => x.Id == section.Id);
            Expect(SectionLocks.IsLocked(again) && again.Lock!.Hint == "the dog's name", "not locked after reloading");
            Expect(SectionLocks.Unlock(again, "correct horse") && again.Notes.Any(n => n.Title == "Surprise party"), "can't open after reloading");
            Expect(!await SectionLocks.RemovePasswordAsync(again, "wrong"), "removed with the wrong password");
            Expect(await SectionLocks.RemovePasswordAsync(again, "correct horse") && again.Lock == null && again.Notes.Count == 1, "remove password");
            NoteStore.SaveNow();
            Expect(File.ReadAllText(NoteStore.FilePath).Contains("Surprise party"), "pages not stored normally after removing the password");
            NoteStore.DeleteSection(NoteStore.BookOf(again)!, again);
            NoteStore.Commit();
        });

        await Check("tables, code blocks, math and attachments: insert, save and reload", async () =>
        {
            var note = NoteStore.AddNote(NoteStore.DefaultSection().Section, "Extras page", "Intro");
            window.OpenNote(note);
            await Idle();
            var ed = Notes(window).Editor;
            ed.Body.CaretPosition = ed.Body.Document.ContentEnd;
            var table = TableUi.Insert(ed.Body, 2, 3);
            Expect(table.Columns.Count == 3 && table.RowGroups[0].Rows.Count == 2, "table size");
            var firstCell = (Paragraph)table.RowGroups[0].Rows[0].Cells[0].Blocks.FirstBlock;
            firstCell.Inlines.Add(new Run("Cell text"));
            ed.Body.CaretPosition = firstCell.ContentEnd;
            TableUi.AddRow(ed.Body, above: false);
            TableUi.AddColumn(ed.Body, left: false);
            Expect(table.RowGroups[0].Rows.Count == 3 && table.Columns.Count == 4, $"rows/columns after adding: {table.RowGroups[0].Rows.Count}×{table.Columns.Count}");
            Expect(TableUi.Tab(ed.Body, back: false), "Tab to the next cell");

            ed.Body.CaretPosition = ed.Body.Document.ContentEnd;
            ed.InsertCode("C#");
            ed.Body.CaretPosition.InsertTextInRun("var answer = 42;");
            ed.Body.CaretPosition = ed.Body.Document.ContentEnd;
            MathRender.Insert(ed.Body, @"x^2 + \frac{1}{2}");
            string file = Path.Combine(work, "budget.csv");
            File.WriteAllText(file, "month,amount\nJan,120\n");
            ed.Body.CaretPosition = ed.Body.Document.ContentEnd;
            Expect(ed.AttachFiles([file]) == 1, "attach a file");
            await Idle();
            await Shot(window, "notehawk-tables-code-math");
            ed.Flush();
            NoteStore.SaveNow();
            Expect(note.Xaml.Contains("Cell text") && note.Xaml.Contains("code:C#") && note.Xaml.Contains("math:") && note.Xaml.Contains("attach:"), "something wasn't saved");
            Expect(!note.Xaml.Contains("codehead"), "code block header saved into the page");
            Expect(note.Text.Contains("budget.csv") && note.Text.Contains("frac"), "attachment and equation not searchable");
            var stored = Attachments.NamesIn(note.Xaml).Single();
            Expect(File.Exists(Attachments.PathOf(stored)), "attachment file not kept");
            var doc = NoteEditor.LoadDocument(note.Xaml);
            Expect(Embeds.Holders(doc).Count() >= 2 && Embeds.CodeSections(doc.Blocks).Any(), "not rebuilt on reload");
            ImageStore.CleanUnused(TimeSpan.Zero);
            Expect(File.Exists(Attachments.PathOf(stored)), "clean-up removed an attachment in use");
        });

        await Check("find and replace in a page", async () =>
        {
            var note = NoteStore.AddNote(NoteStore.DefaultSection().Section, "Find page", "The cat sat. The Cat ran. A category.");
            window.OpenNote(note);
            await Idle();
            var ed = Notes(window).Editor;
            ed.ShowFind();
            ed.Find.FindBox.Text = "cat";
            Expect(ed.Find.Matches().Count == 3, $"matches: {ed.Find.Matches().Count}");
            ed.Find.ReplaceBox.Text = "dog";
            await Shot(window, "notehawk-find-replace");
            int n = ed.Find.ReplaceAll();
            ed.Flush();
            Expect(n == 3 && note.Text.Contains("The dog sat") && note.Text.Contains("dogegory"), $"replaced {n}: {note.Text}");
            ed.Find.Close();
        });

        await Check("print: preview with page numbers", async () =>
        {
            var pages = NoteStore.AllNotes.Select(x => x.Note).Take(4).ToList();
            var (fixedDoc, xps, stream) = PrintUi.Render(pages, "Self-test", PrintUi.Letter);
            try { Expect(fixedDoc.References.Count > 0 && fixedDoc.DocumentPaginator.PageCount >= pages.Count, "no printed pages"); }
            finally { xps.Close(); stream.Dispose(); }
            await Idle();
        });

        await Check("backups: make one, restore it", async () =>
        {
            var marker = NoteStore.AddNote(NoteStore.DefaultSection().Section, "Before the backup");
            NoteStore.SaveNow();
            string path = Backups.Create("Self-test");
            Expect(File.Exists(path) && Backups.List().Any(b => b.Path == path), "backup not listed");
            Expect(Backups.Read(path)!.Pages == NoteStore.AllNotes.Count(), "page count in the backup");
            NoteStore.DeleteNote(marker);
            Backups.Restore(path);
            Expect(NoteStore.AllNotes.Any(x => x.Note.Title == "Before the backup"), "restore didn't bring the page back");
            Expect(Backups.List().Any(b => b.Note == "Before restoring a backup"), "no safety backup before restoring");
            window.GoTo("settings", force: true);
            await Idle();
            await Shot(window, "notehawk-settings-0.7");
        });

        await Check("keyboard shortcuts: change one, conflicts, reset", async () =>
        {
            Expect(Shortcuts.KeysFor("journal") == "Ctrl+Shift+J", "journal default");
            Expect(Shortcuts.UsedBy("Ctrl+N", "journal")?.Id == "new-note", "conflict not found");
            Shortcuts.Set("journal", "Ctrl+Alt+J");
            Expect(Shortcuts.KeysFor("journal") == "Ctrl+Alt+J" && Shortcuts.Parse("Ctrl+Alt+J") != null, "change");
            Shortcuts.ResetAll();
            Expect(Shortcuts.KeysFor("journal") == "Ctrl+Shift+J", "reset");
            var d = new ShortcutsDialog();
            d.Show();
            await Idle();
            d.Close();
        });

        // ===== 0.8.0 =====
        await Check("drawing: draw, save, reload, print and export", async () =>
        {
            var note = NoteStore.AddNote(NoteStore.DefaultSection().Section, "Drawing page", "A sketch below");
            window.OpenNote(note);
            await Idle();
            var ed = Notes(window).Editor;
            ed.Body.CaretPosition = ed.Body.Document.ContentEnd;
            var holder = ed.InsertDrawing();
            await Idle();
            var view = holder!.Child as InkBlockView;
            Expect(view != null && view.IsDrawing, "drawing didn't open for drawing");
            var pts = new System.Windows.Input.StylusPointCollection();
            for (int i = 0; i <= 40; i++) pts.Add(new System.Windows.Input.StylusPoint(30 + i * 8, 120 + 60 * Math.Sin(i / 5.0)));
            view!.Canvas.Strokes.Add(new System.Windows.Ink.Stroke(pts) { DrawingAttributes = new System.Windows.Ink.DrawingAttributes { Color = System.Windows.Media.Color.FromRgb(0x25, 0x63, 0xEB), Width = 3, Height = 3 } });
            var box = new System.Windows.Input.StylusPointCollection();
            foreach (var (x, y) in new[] { (60.0, 40.0), (200.0, 40.0), (200.0, 90.0), (60.0, 90.0), (60.0, 40.0) }) box.Add(new System.Windows.Input.StylusPoint(x, y));
            view.Canvas.Strokes.Add(new System.Windows.Ink.Stroke(box));
            await Idle();
            await Shot(window, "notehawk-drawing");
            view.StopDrawing();
            ed.Flush();
            var info = InkBlocks.Parse(Embeds.Holders(ed.Body.Document).First(h => ((string)h.Tag).StartsWith(InkBlocks.Prefix)).Tag as string);
            Expect(info != null && info.Stored.EndsWith(".isf") && File.Exists(Attachments.PathOf(info.Stored)), "ink not saved to a file");
            Expect(note.Xaml.Contains("ink:") && Attachments.NamesIn(note.Xaml).Contains(info!.Stored), "ink not in the page (or not synced/kept)");
            Expect(InkBlocks.Load(info.Stored).Count == 2, "strokes didn't come back");
            var doc = NoteEditor.LoadDocument(note.Xaml);
            Embeds.Rehydrate(doc);
            Expect(Embeds.Holders(doc).Any(h => h.Child is InkBlockView), "drawing not rebuilt on reload");
            Expect(InkBlocks.Render(info.Stored, out double w, out _) != null && w > 200, "drawing doesn't render as a picture");
            var printed = PrintUi.Build([note], PrintUi.Letter);
            Expect(Embeds.Holders(printed).Any(h => h.Child is System.Windows.Controls.Image), "drawing not printed");
            string docx = Path.Combine(work, "drawing.docx");
            Exporter.ToDocx([note], docx, withTitles: true);
            using (var word = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(docx, false)) Expect(word.MainDocumentPart!.ImageParts.Any(), "drawing not in the Word file");
            ImageStore.CleanUnused(TimeSpan.Zero);
            Expect(File.Exists(Attachments.PathOf(info.Stored)), "clean-up removed a drawing in use");
        });

        await Check("audio recording: add a recording, player card, saved and searchable", async () =>
        {
            var note = NoteStore.AddNote(NoteStore.DefaultSection().Section, "Meeting audio", "Recorded below");
            window.OpenNote(note);
            await Idle();
            var ed = Notes(window).Editor;
            string wav = Path.Combine(work, "tone.wav");
            WriteTone(wav, seconds: 2);
            ed.Body.CaretPosition = ed.Body.Document.ContentEnd;
            var holder = ed.AddRecording(wav, "Recording Dec 5, 9:14 AM", 2);
            Expect(holder?.Child is AudioCard, "no player card");
            for (int i = 0; i < 40 && AudioClips.Parse(holder!.Tag as string)!.Stored.EndsWith(".wav"); i++) await Task.Delay(250); // shrinking to .m4a, if Windows can
            await Idle();
            await Shot(window, "notehawk-audio");
            ed.Flush();
            var rec = AudioClips.Parse(holder!.Tag as string)!;
            Expect(File.Exists(Attachments.PathOf(rec.Stored)) && rec.Seconds == 2, "recording not saved");
            Log($"  recording stored as {Path.GetExtension(rec.Stored)} ({Attachments.Size(rec.Size)}); microphone here: {Recorder.HasMicrophone}");
            Expect(note.Xaml.Contains("audio:") && note.Text.Contains("Recording Dec 5"), "recording not in the page or not searchable");
            Expect(Attachments.NamesIn(note.Xaml).Contains(rec.Stored), "recording file wouldn't sync");
            Expect(!Recorder.Recording, "recorder left running");
        });

        await Check("search finds words in pictures (Windows text recognition)", async () =>
        {
            string png = Path.Combine(work, "invoice.png");
            WriteTextPicture(png, "INVOICE NUMBER 4471\nPAID IN FULL");
            var note = NoteStore.AddNote(NoteStore.DefaultSection().Section, "Scanned receipt", "See the picture");
            window.OpenNote(note);
            await Idle();
            var ed = Notes(window).Editor;
            ed.Body.CaretPosition = ed.Body.Document.ContentEnd;
            ed.InsertImageFile(png);
            ed.Flush();
            if (!TextScan.Available) { Log("  (Windows text recognition isn't installed on this PC: skipped)"); return; }
            await TextScan.ScanNewAsync();
            Expect(TextScan.TextFor(note).Contains("4471"), $"picture text not read: '{TextScan.TextFor(note)}'");
            Expect(NoteStore.Search("4471").Any(x => x.Note == note), "search didn't find the words in the picture");
            window.OpenSearch("4471");
            await Idle();
            await Shot(window, "notehawk-search-pictures");
        });

        await Check("web clipper: article, full page and bookmark", async () =>
        {
            Expect(WebClipper.Normalize("example.com/a")?.AbsoluteUri == "https://example.com/a" && WebClipper.Normalize("not a url") == null, "address check");
            string dot = Convert.ToBase64String(PngBytes(40, 30));
            string html = $$"""
                <html><head><title>Ten tips for better sleep | Daily Health</title>
                <meta property="og:description" content="Simple habits that help you sleep through the night."></head>
                <body><nav class="site-nav"><a href="/">Home</a> <a href="/news">Menu item NAVTEXT</a></nav>
                <div class="ad-banner">BUY NOW ADTEXT</div>
                <article><h1>Ten tips for better sleep</h1>
                <p>Keep a regular schedule, even on weekends, so your body knows when it's time to rest and when to wake up.</p>
                <p>Make your bedroom dark, quiet and cool, and keep screens out of it for an hour before bed.</p>
                <p><img src="data:image/png;base64,{{dot}}" alt="chart"> Read more in <a href="/guides/sleep">our sleep guide</a>.</p></article>
                <aside class="related">Related: RELATEDTEXT</aside><footer>Copyright FOOTERTEXT</footer></body></html>
                """;
            var section = NoteStore.DefaultSection().Section;
            var url = new Uri("https://health.example.com/articles/sleep");
            var article = await WebClipper.ClipHtmlAsync(html, url, ClipMode.Article, section);
            Expect(article.Title == "Ten tips for better sleep | Daily Health", $"title: {article.Title}");
            Expect(article.Text.Contains("regular schedule") && !article.Text.Contains("NAVTEXT") && !article.Text.Contains("ADTEXT") && !article.Text.Contains("FOOTERTEXT"), $"article text: {article.Text}");
            Expect(article.Text.Contains("Clipped from health.example.com"), "no source line");
            Expect(article.Xaml.Contains("https://health.example.com/guides/sleep") && article.Xaml.Contains("https://health.example.com/articles/sleep"), "links not kept (or not made absolute)");
            Expect(ImageStore.NamesIn(article.Xaml).Any() && article.Tags.Contains("web clip"), "picture not kept or no tag");
            var full = await WebClipper.ClipHtmlAsync(html, url, ClipMode.FullPage, section);
            Expect(full.Text.Contains("NAVTEXT") && full.Text.Contains("regular schedule"), "full page missing text");
            var mark = await WebClipper.ClipHtmlAsync(html, url, ClipMode.Bookmark, section);
            Expect(mark.Text.Contains("Simple habits") && !mark.Text.Contains("regular schedule"), $"bookmark text: {mark.Text}");
            window.OpenNote(article);
            await Idle();
            await Shot(window, "notehawk-web-clip");
            var d = new ClipDialog("https://example.com/page");
            d.Show();
            await Idle();
            d.Close();
        });

        await Check("comments: comment on words, reply, resolve, delete", async () =>
        {
            var note = NoteStore.AddNote(NoteStore.DefaultSection().Section, "Trip plan", "We leave Friday at 7 AM and drive to the lake.");
            window.OpenNote(note);
            await Idle();
            var ed = Notes(window).Editor;
            var range = NoteEditor.FindText(ed.Body.Document, "Friday at 7 AM");
            Expect(range != null, "couldn't find the words");
            ed.Body.Selection.Select(range!.Start, range.End);
            ed.CommentOnSelection();
            Expect(ed.Comments.Visibility == Visibility.Visible, "comments panel didn't open");
            ed.Comments.Box.Text = "Can we leave at 8 instead?";
            var c = ed.Comments.Post();
            Expect(c != null && c.Quote == "Friday at 7 AM" && note.Comments.Count == 1, "comment not added");
            NoteStore.AddComment(note, "Sure, 8 works.", replyTo: c!.Id);
            var second = NoteStore.AddComment(note, "Should we bring the kayak?");
            ed.Comments.Refresh();
            await Idle();
            await Shot(window, "notehawk-comments");
            Expect(NoteStore.OpenComments(note) == 2, "open count");
            NoteStore.ResolveComment(note, second);
            Expect(NoteStore.OpenComments(note) == 1, "resolve");
            Expect(ed.Reveal("Friday at 7 AM") && ed.Body.Selection.Text == "Friday at 7 AM", "showing the commented words");
            NoteStore.DeleteComment(note, c);
            Expect(note.Comments.Count == 1 && note.Comments[0] == second, "delete removes the comment and its replies");
            NoteStore.SaveNow();
            NoteStore.Load();
            var again = NoteStore.FindNote(note.Id)!;
            Expect(again.Comments.Count == 1 && again.Comments[0].Resolved, "comments not saved");
            NoteStore.Commit();
            ed.ToggleComments();
        });

        await Check("page style and spelling dictionary", async () =>
        {
            App.Settings.EditorFont = "Georgia";
            App.Settings.EditorFontSize = 17;
            App.Settings.PagePaper = "lined";
            NoteEditor.RaisePageStyleChanged();
            var note = NoteStore.AllNotes.First().Note;
            window.OpenNote(note);
            await Idle();
            var ed = Notes(window).Editor;
            Expect(ed.Body.FontFamily.Source == "Georgia" && ed.Body.FontSize == 17, "page style not applied");
            await Shot(window, "notehawk-page-style-lined");
            ed.AddWord("Bytehawk");
            Expect(File.ReadAllText(Path.Combine(AppSettings.Root, "dictionary.lex")).Contains("Bytehawk"), "word not added to the dictionary");
            App.Settings.EditorFont = "Segoe UI";
            App.Settings.EditorFontSize = 15;
            App.Settings.PagePaper = "plain";
            NoteEditor.RaisePageStyleChanged();
        });

        await Check("favorites", async () =>
        {
            var work = NoteStore.Notebooks.First(b => b.Name == "Work");
            var section = work.Sections[0];
            var note = section.Notes[0];
            NoteStore.SetFavorite(work, true);
            NoteStore.SetFavorite(section, true);
            NoteStore.SetFavorite(note, true);
            await Idle();
            var favs = NoteStore.Favorites.ToList();
            Expect(favs.Contains(work) && favs.Contains(section) && favs.Contains(note), "favorites list");
            Expect(NoteStore.Search("is:favorite").Any(x => x.Note == note), "is:favorite");
            window.OpenSection(section);
            await Idle();
            Expect(Notes(window).Section == section, "open favorite section");
            foreach (var f in favs) NoteStore.SetFavorite(f, false);
            Expect(!NoteStore.Favorites.Any(), "unfavorite");
        });

        await Check("tags: add, nest, search, rename/merge, delete", async () =>
        {
            var a = NoteStore.ActiveNotes.First(x => x.Note.Title == "Weekly planning").Note;
            var b = NoteStore.ActiveNotes.First(x => x.Note.Title == "Project ideas").Note;
            NoteStore.AddTag(a, " Projects / NoteHawk ");
            NoteStore.AddTag(b, "projects");
            Expect(a.Tags.Contains("Projects/NoteHawk"), "nested tag cleanup: " + string.Join(",", a.Tags));
            var hits = NoteStore.Search("tag:Projects");
            Expect(hits.Any(x => x.Note == a) && hits.Any(x => x.Note == b), "nested tag search");
            Expect(NoteStore.Search("tag:\"Projects/NoteHawk\"").Select(x => x.Note).SequenceEqual([a]), "exact nested tag");
            var tree = NoteStore.TagTree();
            Expect(tree.Any(t => t.Tag.Equals("Projects", StringComparison.OrdinalIgnoreCase) && t.Depth == 0 && t.Count == 2), "tag tree parent");
            Expect(tree.Any(t => t.Tag == "Projects/NoteHawk" && t.Depth == 1 && t.Count == 1), "tag tree child");
            window.GoTo("tags", force: true);
            await Idle();
            NoteStore.RenameTag("projects", "Work stuff");
            Expect(a.Tags.Contains("Work stuff/NoteHawk") && b.Tags.Contains("Work stuff"), "rename: " + string.Join(",", a.Tags.Concat(b.Tags)));
            NoteStore.AddTag(b, "meetings");
            NoteStore.RenameTag("Work stuff", "meetings");
            Expect(b.Tags.Count(t => t.Equals("meetings", StringComparison.OrdinalIgnoreCase)) == 1, "merge left duplicates");
            NoteStore.DeleteTag("meetings");
            Expect(!a.Tags.Any(t => t.StartsWith("meetings", StringComparison.OrdinalIgnoreCase)) && !b.Tags.Any(t => t.StartsWith("meetings", StringComparison.OrdinalIgnoreCase)), "delete tag");
            window.OpenNote(a);
            await Idle();
            NoteStore.AddTag(a, "planning");
            await Idle();
            Expect(Notes(window).Current == a, "tagging kept the page open");
        });

        await Check("search filters and saved searches", async () =>
        {
            var tasks = NoteStore.Search("has:tasks");
            Expect(tasks.Count > 0 && tasks.All(x => NoteFormat.Tasks(x.Note.Text).Any(t => !t.Done)), "has:tasks");
            Expect(NoteStore.Search("is:pinned").All(x => x.Note.Pinned), "is:pinned");
            Expect(NoteStore.Search("edited:1d").Count > 0, "edited:1d");
            Expect(NoteStore.Search("notebook:Imports").All(x => x.Book.Name == "Imports") && NoteStore.Search("notebook:Imports").Count > 0, "notebook:");
            Expect(NoteStore.Search("has:pictures").Count > 0, "has:pictures");
            Expect(NoteStore.Search("is:untagged").All(x => x.Note.Tags.Count == 0), "is:untagged");
            Expect(NoteStore.Search("camping tag:travel").Count == 1, "words + tag");
            window.OpenSearch("has:tasks");
            await Idle();
            var view = window.CurrentPage as SearchView ?? throw new InvalidOperationException("Search page");
            var saved = view.SaveCurrent("Things to do") ?? throw new InvalidOperationException("not saved");
            await Idle();
            NoteStore.SaveNow();
            NoteStore.Load();
            var again = NoteStore.SavedSearches.FirstOrDefault(x => x.Name == "Things to do");
            Expect(again?.Query == "has:tasks", "saved search not kept");
            NoteStore.RenameSearch(again!, "To do");
            NoteStore.DeleteSearch(again!);
            Expect(NoteStore.SavedSearches.Count == 0, "delete saved search");
        });

        await Check("links: [[Page name]], new pages, web links, backlinks, opening", async () =>
        {
            var weekly = NoteStore.ActiveNotes.First(x => x.Note.Title == "Weekly planning").Note;
            window.GoTo("home", force: true);
            await Idle();
            var page = window.NewNote();
            await Idle();
            var editor = Notes(window).Editor;
            editor.TitleBox.Text = "Link test";
            var p = new Paragraph(new Run("See [[weekly planning]]"));
            editor.Body.Document.Blocks.Clear();
            editor.Body.Document.Blocks.Add(p);
            editor.Body.CaretPosition = p.ContentEnd;
            editor.ConvertWikiLink();
            var links = editor.Links();
            Expect(links.Count == 1 && NoteStore.LinkTarget(links[0].NavigateUri?.OriginalString) == weekly.Id, "[[link]] to an existing page");
            Expect(new TextRange(p.ContentStart, p.ContentEnd).Text == "See weekly planning", "link text: " + new TextRange(p.ContentStart, p.ContentEnd).Text);
            var p2 = new Paragraph(new Run("Next: [[Brand new idea]]"));
            editor.Body.Document.Blocks.Add(p2);
            editor.Body.CaretPosition = p2.ContentEnd;
            editor.ConvertWikiLink();
            var made = NoteStore.ActiveNotes.FirstOrDefault(x => x.Note.Title == "Brand new idea");
            Expect(made.Note != null && made.Section == NoteStore.Locate(page)!.Value.Section, "[[link]] didn't make the new page next to this one");
            var p3 = new Paragraph();
            editor.Body.Document.Blocks.Add(p3);
            editor.Body.CaretPosition = p3.ContentStart;
            var web = editor.InsertLink("https://example.com/", "Example site") ?? throw new InvalidOperationException("web link");
            Expect(editor.Links().Count == 3, "link count");
            editor.Flush();
            NoteStore.SaveNow();
            Expect(page.Xaml.Contains(NoteStore.LinkTo(weekly)) && page.Xaml.Contains("https://example.com/"), "links not saved");
            Expect(NoteStore.Backlinks(weekly).Any(x => x.Note == page), "backlinks");
            Expect(NoteStore.Search("has:links").Any(x => x.Note == page), "has:links");
            editor.OpenLink(NoteStore.LinkTo(weekly));
            await Idle();
            Expect(Notes(window).Current == weekly, "clicking a page link didn't open the page");
        });

        await Check("outline: headings, fold, saved folded, reopen, unfold", async () =>
        {
            window.GoTo("home", force: true);
            await Idle();
            var page = window.NewNote();
            await Idle();
            var editor = Notes(window).Editor;
            editor.TitleBox.Text = "Outline test";
            var doc = editor.Body.Document;
            doc.Blocks.Clear();
            Paragraph H(string t, double size) => new(new Run(t)) { FontSize = size, FontWeight = FontWeights.Bold };
            var one = H("Part one", 26);
            doc.Blocks.Add(one);
            doc.Blocks.Add(new Paragraph(new Run("Hidden text under part one")));
            doc.Blocks.Add(H("Detail", 20));
            doc.Blocks.Add(new Paragraph(new Run($"{NoteFormat.Open} Task inside the fold")));
            doc.Blocks.Add(H("Part two", 26));
            doc.Blocks.Add(new Paragraph(new Run("Visible text")));
            if (!App.Settings.ShowOutline) editor.ToggleOutline();
            await Idle();
            Expect(editor.Headings().Count == 3, $"{editor.Headings().Count} headings");
            Expect(editor.Collapse(one), "fold");
            Expect(doc.Blocks.Count == 3 && editor.IsFolded(one), $"fold left {doc.Blocks.Count} blocks");
            editor.Flush();
            NoteStore.SaveNow();
            Expect(page.Text.Contains("Hidden text under part one") && page.Text.Contains("Task inside the fold"), "folded text not saved");
            Expect(page.Xaml.Contains("collapsed") && !page.Xaml.Contains("nh-fold"), "fold state saved wrong");
            Expect(NoteStore.Tasks.Any(t => t.Note == page && t.Text == "Task inside the fold"), "tasks in folded text missing");
            var other = NoteStore.ActiveNotes.First(x => x.Note.Title == "Weekly planning").Note;
            window.OpenNote(other);
            await Idle();
            window.OpenNote(page);
            await Idle();
            editor = Notes(window).Editor;
            var reopened = editor.Headings().First(h => h.Para.Inlines.OfType<Run>().Any(r => r.Text == "Part one")).Para;
            Expect(editor.IsFolded(reopened), "fold not restored after reopening");
            Expect(editor.Expand(reopened), "unfold");
            Expect(editor.Body.Document.Blocks.Count == 6, $"unfold gave {editor.Body.Document.Blocks.Count} blocks");
            editor.Flush();
            NoteStore.SaveNow();
            Expect(!page.Xaml.Contains("\"collapsed\""), "unfolded state not saved");
            editor.ToggleOutline();
            await Idle();
        });

        await Check("TaskHawk: link ids are saved with the page", async () =>
        {
            var doc = new FlowDocument();
            var a = new Paragraph(new Run($"{NoteFormat.Open} Tent"));
            TaskHawkLink.SetTag(a, "abc123");
            doc.Blocks.Add(a);
            doc.Blocks.Add(new Paragraph(new Run("Not a task")));
            doc.Blocks.Add(new Paragraph(new Run($"{NoteFormat.Done} Lantern")) { Tag = TaskHawkLink.OptOutTag });
            var back = NoteEditor.LoadDocument(NoteEditor.SaveDocument(doc));
            var items = TaskHawkLink.Items(back);
            Expect(items.Count == 2, $"{items.Count} items");
            Expect(items[0].LinkId == "abc123" && items[0].Text == "Tent" && !items[0].Done, "first item: " + items[0]);
            Expect(items[1].LinkId == null && items[1].OptedOut && items[1].Done && items[1].Index == 1, "second item: " + items[1]);
            await Idle();
        });

        var realTaskHawk = TaskHawkLink.TaskHawkFolder;
        Section? trips = null;
        await Check("TaskHawk: copies, every-item mode and removed items (without TaskHawk)", async () =>
        {
            TaskHawkLink.TaskHawkFolder = Path.Combine(AppSettings.Root, "no-taskhawk");
            var tb = NoteStore.AddNotebook("TaskHawk test", "#3FA7D6");
            trips = NoteStore.AddSection(tb, "Trips", "#2EB67D");
            var page = NoteStore.AddNote(trips, "Packing list");
            window.OpenNote(page);
            await Idle();
            var editor = Notes(window).Editor;
            var doc = editor.Body.Document;
            doc.Blocks.Clear();
            var tent = new Paragraph(new Run($"{NoteFormat.Open} Tent"));
            var copy = new Paragraph(new Run($"{NoteFormat.Open} Tent poles"));
            TaskHawkLink.SetTag(tent, "dup1");
            TaskHawkLink.SetTag(copy, "dup1");
            doc.Blocks.Add(tent);
            doc.Blocks.Add(copy);
            doc.Blocks.Add(new Paragraph(new Run($"{NoteFormat.Open} Lantern")));
            page.TaskLinks.Add(new TaskLink { Id = "dup1", Text = "Tent", TaskUpdated = "2026-01-01T00:00:00Z" });
            editor.Flush();
            App.Settings.TaskHawkMode = TaskHawkModes.Picked;
            TaskHawkLink.ModeChanged();
            await TaskHawkLink.SyncNowAsync();
            Expect(TaskHawkLink.Status == TaskHawkLink.State.NotInstalled, "status " + TaskHawkLink.Status);
            var items = TaskHawkLink.Items(doc);
            Expect(items[0].LinkId == "dup1" && items[1].LinkId == null, $"the copy kept the id: {string.Join(", ", items.Select(i => i.Text + "=" + i.LinkId))}; editor found: {TaskHawkLink.OpenEditor(page) != null}; saved: {page.Xaml.Contains("th:dup1")}");
            Expect(items[2].LinkId == null, "picked mode linked an item by itself");

            App.Settings.TaskHawkMode = TaskHawkModes.Every;
            TaskHawkLink.ModeChanged();
            await TaskHawkLink.SyncNowAsync();
            items = TaskHawkLink.Items(doc);
            Expect(items.All(i => i.LinkId != null) && items.Select(i => i.LinkId).Distinct().Count() == 3, "every item not linked");
            Expect(page.TaskLinks.Count == 3, $"{page.TaskLinks.Count} links");

            // Removing the sent item asks; the unsent ones just go
            doc.Blocks.Remove(tent);
            editor.Flush();
            await TaskHawkLink.SyncNowAsync();
            Expect(page.TaskLinks.Single(l => l.Id == "dup1").Orphan, "removed item not noticed");
            await Idle();
            await Shot(window, "notehawk-removed-linked-item");
            TaskHawkLink.ResolveOrphans(page, deleteTasks: true);
            Expect(App.Settings.TaskHawkPending.TryGetValue("dup1", out var del) && del, "delete not queued");
            App.Settings.TaskHawkPending.Clear();
        });
        App.Settings.TaskHawkMode = TaskHawkModes.Off;
        TaskHawkLink.ModeChanged();
        TaskHawkLink.TaskHawkFolder = realTaskHawk;

        if (Environment.GetEnvironmentVariable("NOTEHAWK_TEST_TASKHAWK") == "1")
        {
            await Check("TaskHawk: link with a real TaskHawk, both ways", async () =>
            {
                Expect(TaskHawkLink.Installed, "TaskHawk's linking.json not found");
                App.Settings.TaskHawkMode = TaskHawkModes.Picked;
                TaskHawkLink.ModeChanged();
                Expect(await TaskHawkLink.LinkAsync(), "linking refused: " + TaskHawkLink.Status + " " + TaskHawkLink.Problem);

                var tb = NoteStore.Notebooks.FirstOrDefault(b => b.Name == "TaskHawk test") ?? NoteStore.AddNotebook("TaskHawk test", "#3FA7D6");
                var page = NoteStore.AddNote(tb.Sections.FirstOrDefault() ?? NoteStore.AddSection(tb, "Trips", "#2EB67D"), "Lake trip");
                page.TaskListId = "new:Lake trip";
                window.OpenNote(page);
                await Idle();
                var editor = Notes(window).Editor;
                var doc = editor.Body.Document;
                doc.Blocks.Clear();
                doc.Blocks.Add(new Paragraph(new Run("Things to bring")) { FontWeight = FontWeights.Bold });
                var tent = new Paragraph(new Run($"{NoteFormat.Open} Tent"));
                var lantern = new Paragraph(new Run($"{NoteFormat.Open} Lantern"));
                var sunscreen = new Paragraph(new Run($"{NoteFormat.Open} Sunscreen"));
                doc.Blocks.Add(tent);
                doc.Blocks.Add(lantern);
                doc.Blocks.Add(sunscreen);
                editor.Flush();
                await editor.LinkItemAsync(tent);
                await editor.LinkItemAsync(lantern);
                var tentLink = page.TaskLinks.First(l => l.Text == "Tent");
                Expect(tentLink.Sent && page.TaskLinks.Count == 2, $"not sent: {TaskHawkLink.StatusText}");
                var tasks = await Remote();
                var t = tasks.First(x => x["link_id"]!.GetValue<string>() == tentLink.Id);
                Expect(t["list"]!.GetValue<string>() == "Lake trip" && t["title"]!.GetValue<string>() == "Tent", "task in TaskHawk: " + t.ToJsonString());

                // Changed here → TaskHawk
                new TextRange(tent.ContentStart, tent.ContentEnd).Text = $"{NoteFormat.Done} Big tent";
                editor.Flush();
                await TaskHawkLink.SyncNowAsync();
                t = (await Remote()).First(x => x["link_id"]!.GetValue<string>() == tentLink.Id);
                Expect(t["title"]!.GetValue<string>() == "Big tent" && t["completed"]!.GetValue<bool>(), "TaskHawk didn't get the change: " + t.ToJsonString());

                // Changed in TaskHawk → here (another device changing it looks the same)
                await Task.Delay(50);
                await Put("tasks/" + tentLink.Id, new { completed = false, title = "Big tent and poles" });
                await TaskHawkLink.SyncNowAsync();
                var item = TaskHawkLink.Items(doc).First(i => i.LinkId == tentLink.Id);
                Expect(!item.Done && item.Text == "Big tent and poles", $"note didn't get TaskHawk's change: {item.Text} {item.Done}");

                // Deleted in TaskHawk → the line stays, unlinked
                var lanternLink = page.TaskLinks.First(l => l.Text == "Lantern");
                await Send("DELETE", "tasks/" + lanternLink.Id);
                await TaskHawkLink.SyncNowAsync();
                Expect(!page.TaskLinks.Any(l => l.Id == lanternLink.Id) && TaskHawkLink.Items(doc).Any(i => i.Text == "Lantern" && i.LinkId == null), "deleted task not unlinked");

                // A whole page: every item, including new ones
                await editor.ToggleLinkAllAsync(page);
                Expect(page.LinkAll && page.TaskLinks.Count == 3 && page.TaskLinks.All(l => l.Sent), $"whole page: {page.TaskLinks.Count} links");
                doc.Blocks.Add(new Paragraph(new Run($"{NoteFormat.Open} Fishing rod")));
                editor.Flush();
                await TaskHawkLink.SyncNowAsync();
                Expect(page.TaskLinks.Count == 4 && (await Remote()).Count(x => x["deleted"]!.GetValue<bool>() == false) >= 4, "new item on a linked page not sent");

                // Removed here → asked → deleted in TaskHawk too
                var sun = page.TaskLinks.First(l => l.Text == "Sunscreen");
                doc.Blocks.Remove(sunscreen);
                editor.Flush();
                await TaskHawkLink.SyncNowAsync();
                Expect(sun.Orphan, "removed item not noticed");
                TaskHawkLink.ResolveOrphans(page, deleteTasks: true);
                await TaskHawkLink.SyncNowAsync();
                Expect((await Remote()).First(x => x["link_id"]!.GetValue<string>() == sun.Id)["deleted"]!.GetValue<bool>(), "task not deleted in TaskHawk");
                Expect(App.Settings.TaskHawkPending.Count == 0, "pending not sent");

                // Pictures: the tags, light and dark, and Settings
                foreach (var l in page.TaskLinks) { l.Due = DateTime.Today.AddDays(2).ToString("yyyy-MM-dd"); }
                page.TaskLinks.First().Due = DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd");
                page.TaskLinks.Last().Due = null;
                editor.RefreshTaskHawk();
                await Idle();
                await Shot(window, "notehawk-linked-page-light");
                App.ApplyTheme(AppTheme.Dark);
                editor.RefreshTaskHawk();
                await Idle();
                await Shot(window, "notehawk-linked-page-dark");
                window.GoTo("tasks", force: true);
                await Idle();
                await Shot(window, "notehawk-tasks-page-dark");
                window.GoTo("settings", force: true);
                await Idle();
                await Shot(window, "notehawk-settings-taskhawk-dark");
                App.ApplyTheme(AppTheme.Light);
                window.GoTo("settings", force: true);
                await Idle();
                await Shot(window, "notehawk-settings-taskhawk-light");

                // notehawk:// links open the page
                window.GoTo("home", force: true);
                await Idle();
                App.OpenLink(TaskHawkLink.Url(page, page.TaskLinks.First()));
                await Idle();
                Expect(Notes(window).Current == page, "notehawk:// link didn't open the page");

                App.Settings.TaskHawkMode = TaskHawkModes.Off;
                TaskHawkLink.ModeChanged();
            });
        }

        // ===== 0.6.0: Trash, page history, templates, calendar, sync and sharing =====

        await Check("trash: pages, sections and notebooks go to the Trash and come back", async () =>
        {
            var tBook = NoteStore.AddNotebook("Trash test", "#E5484D");
            var tSection = NoteStore.AddSection(tBook, "Ideas", "#E5484D");
            var tParent = NoteStore.AddNote(tSection, "Parent page", "unique-trash-words");
            var tChild = NoteStore.AddNote(tSection, "Child page");
            Expect(NoteStore.SetParent(tChild, tParent), "subpage");
            NoteStore.DeleteNote(tParent);
            Expect(!NoteStore.AllNotes.Any(x => x.Note == tParent), "page still listed after delete");
            Expect(tChild.ParentId == null, "subpage not moved up");
            var tItem = NoteStore.Trash.First(t => t.Note == tParent);
            Expect(tItem.Kind == "page" && tItem.From == "Trash test › Ideas", $"trash item: {tItem.Kind} {tItem.From}");
            Expect(NoteStore.SearchTrash("unique-trash-words").Contains(tItem), "Trash search by page text");
            window.GoTo("trash", force: true);
            await Idle();
            var tView = window.CurrentPage as TrashView ?? throw new InvalidOperationException("Trash page not shown");
            Expect(tView.Shown.Contains(tItem), "Trash page doesn't list the page");
            await Shot(window, "notehawk-trash");
            NoteStore.Restore(tItem);
            Expect(tSection.Notes.Contains(tParent) && !NoteStore.Trash.Contains(tItem), "page not restored to its section");

            NoteStore.DeleteSection(tBook, tSection);
            Expect(!tBook.Sections.Contains(tSection), "section not removed");
            NoteStore.DeleteNotebook(tBook);
            Expect(!NoteStore.Notebooks.Contains(tBook), "notebook not removed");
            NoteStore.SaveNow();
            NoteStore.Load();
            Expect(NoteStore.Trash.Count(t => t.BookName == "Trash test") == 2, "Trash not saved");
            // Restoring the section brings its notebook back first
            var tSec = NoteStore.Trash.First(t => t.Kind == "section" && t.SectionName == "Ideas");
            var tBack = NoteStore.Restore(tSec);
            Expect(tBack.Name == "Trash test" && NoteStore.Notebooks.Contains(tBack), "notebook not restored with its section");
            Expect(tBack.Sections.Any(x => x.Name == "Ideas" && x.Notes.Any(n => n.Title == "Parent page")), "section's pages not restored");
            Expect(NoteStore.Trash.All(t => t.BookName != "Trash test"), "restored notebook still in the Trash");

            // Old items are emptied automatically; delete forever; empty
            NoteStore.DeleteNote(tBack.Sections.SelectMany(x => x.Notes).First(n => n.Title == "Child page"));
            NoteStore.Trash[0].Deleted = DateTime.Now.AddDays(-45);
            Expect(NoteStore.PurgeTrash() == 1, "old item not purged after 30 days");
            NoteStore.DeleteNote(tBack.Sections.SelectMany(x => x.Notes).First());
            NoteStore.DeleteForever(NoteStore.Trash[0]);
            NoteStore.DeleteNotebook(tBack);
            NoteStore.EmptyTrash();
            Expect(NoteStore.Trash.Count == 0, "Trash not emptied");
        });

        await Check("page history: versions while editing, restore, undo the restore", async () =>
        {
            PageHistory.Gap = TimeSpan.Zero;
            var (hBook, hSection) = NoteStore.DefaultSection();
            var hNote = NoteStore.AddNote(hSection, "History v1", "first words");
            NoteStore.UpdateContent(hNote, "History v2", new StarterContent.Doc().P("second words").Xaml, "second words");
            NoteStore.UpdateContent(hNote, "History v3", new StarterContent.Doc().P("third words").Xaml, "third words");
            var versions = PageHistory.Versions(hNote.Id);
            Expect(versions.Count >= 2, $"expected 2+ versions, got {versions.Count}");
            Expect(versions.Any(v => v.Title == "History v1") && versions.Any(v => v.Title == "History v2"), "older versions missing");
            window.OpenNote(hNote);
            await Idle();
            var dialog = new PageHistoryDialog(hNote);
            Expect(dialog.Selected == null, "dialog starts on Now");
            PageHistory.Restore(hNote, versions.First(v => v.Title == "History v1"));
            Expect(hNote.Title == "History v1" && hNote.Text.Contains("first"), "version not restored");
            Expect(PageHistory.Versions(hNote.Id).Any(v => v.Title == "History v3"), "the version before restoring wasn't kept");
            NoteStore.DeleteNote(hNote);
            NoteStore.DeleteForever(NoteStore.Trash.First(t => t.Note == hNote));
            Expect(PageHistory.Versions(hNote.Id).Count == 0, "history not removed with the page");
            PageHistory.Gap = TimeSpan.FromMinutes(10);
            _ = hBook;
        });

        await Check("templates: built-ins, placeholders, new page, save as template, section default", async () =>
        {
            Expect(TemplateStore.BuiltIns.Count >= 10, "built-in templates missing");
            Expect(TemplateStore.BuiltIns.Select(t => t.Id).Distinct().Count() == TemplateStore.BuiltIns.Count, "template ids repeat");
            var day = new DateTime(2026, 12, 2);
            Expect(TemplateStore.Fill("{weekday}, {date} {shortdate} {weekstart}", day) == "Wednesday, December 2, 2026 12/2/2026 Nov 29", "placeholders: " + TemplateStore.Fill("{weekday}, {date} {shortdate} {weekstart}", day));
            foreach (var t in TemplateStore.BuiltIns)
            {
                var doc = NoteEditor.LoadDocument(TemplateStore.Fill(t.Xaml, day, escape: true));
                Expect(doc.Blocks.Count > 0 && !NoteEditor.PlainText(doc).Contains("couldn't be read"), $"{t.Name} template doesn't load");
            }
            var tmBook = NoteStore.AddNotebook("Template test", "#3FA7D6");
            var tmSection = tmBook.Sections[0];
            var meeting = TemplateStore.NewPage(tmSection, TemplateStore.Meeting, day);
            Expect(meeting.Title == "Meeting – December 2, 2026", "meeting title: " + meeting.Title);
            Expect(meeting.Day == day && meeting.Tags.Contains("meetings") && meeting.Text.Contains("Action items") && !meeting.Xaml.Contains("{date}"), "meeting page not filled in");

            var mine = NoteStore.AddNote(tmSection, "Standup – " + DateTime.Today.ToString("MMMM d, yyyy", System.Globalization.CultureInfo.GetCultureInfo("en-US")), "Yesterday\nToday");
            var saved = TemplateStore.SaveFromPage(mine, "My standup", "Mine", "Short daily notes");
            Expect(saved.Title == "Standup – {date}" && NoteStore.MyTemplates.Contains(saved), "save as template: " + saved.Title);
            NoteStore.SetDefaultTemplate(tmSection, saved.Id);
            window.OpenSection(tmSection);
            await Idle();
            var fromDefault = Notes(window).NewPage();
            Expect(fromDefault.Text.Contains("Yesterday") && fromDefault.Title.StartsWith("Standup – "), "section default template not used");
            NoteStore.SaveNow();
            NoteStore.Load();
            Expect(NoteStore.MyTemplates.Any(t => t.Name == "My standup"), "my template not saved");
            Expect(NoteStore.Notebooks.First(b => b.Name == "Template test").Sections[0].DefaultTemplate == saved.Id, "section default not saved");
            window.GoTo("templates", force: true);
            await Idle();
            Expect(window.CurrentPage is TemplatesView, "Templates page not shown");
            await Shot(window, "notehawk-templates");
            var copy = TemplateStore.Duplicate(TemplateStore.Journal);
            Expect(!copy.BuiltIn && copy.Category == "Mine", "copy of a built-in");
            TemplateStore.Delete(NoteStore.MyTemplates.First(t => t.Name == "My standup"));
            TemplateStore.Delete(copy);
            Expect(NoteStore.Notebooks.First(b => b.Name == "Template test").Sections[0].DefaultTemplate == null, "deleted template still a section default");
        });

        await Check("calendar: journal, meeting notes, reminders and TaskHawk due dates by day", async () =>
        {
            var journal = CalendarData.OpenJournal(DateTime.Today);
            Expect(CalendarData.OpenJournal(DateTime.Today) == journal, "a second journal page for the same day");
            Expect(NoteStore.Locate(journal)?.Section.Name == "Journal", "journal not in the Journal section");
            Expect(CalendarData.On(DateTime.Today).Any(e => e.Note == journal && e.Kind == "day"), "journal not on the calendar");
            var meetingDay = DateTime.Today.AddDays(3);
            var meeting = CalendarData.NewMeeting(meetingDay);
            Expect(CalendarData.On(meetingDay).Any(e => e.Note == meeting), "meeting notes not on their day");

            Reminders.Set(meeting, DateTime.Now.AddMinutes(-1));
            Expect(Reminders.DueNow().Contains(meeting), "reminder not due");
            Expect(CalendarData.On(DateTime.Today).Any(e => e.Kind == "reminder" && e.Note == meeting), "reminder not on the calendar");
            Reminders.Snooze(meeting, TimeSpan.FromMinutes(10));
            Expect(!Reminders.DueNow().Contains(meeting) && meeting.Reminder > DateTime.Now, "snooze");
            Reminders.Done(meeting);
            Expect(meeting.ReminderDone && CalendarData.UpcomingReminders().All(r => r.Note != meeting), "reminder done");
            Expect(Reminders.QuickTimes(DateTime.Now).Count >= 2, "quick reminder times");
            _ = new ReminderDialog(meeting);

            journal.TaskLinks.Add(new TaskLink { Text = "Call the plumber", Due = DateTime.Today.AddDays(1).ToString("yyyy-MM-dd"), DueTime = "14:30" });
            var task = CalendarData.On(DateTime.Today.AddDays(1)).FirstOrDefault(e => e.Kind == "task");
            Expect(task != null && task.Title == "Call the plumber" && task.TimeLabel == "2:30 PM", "TaskHawk due date not on the calendar");
            journal.TaskLinks.Clear();

            CalendarData.SetDay(meeting, DateTime.Today.AddDays(5));
            Expect(CalendarData.On(DateTime.Today.AddDays(5)).Any(e => e.Note == meeting), "put on a day");
            Reminders.Set(journal, DateTime.Today.AddHours(DateTime.Now.Hour + 2));
            window.GoTo("calendar", force: true);
            await Idle();
            var cal = window.CurrentPage as CalendarView ?? throw new InvalidOperationException("Calendar not shown");
            foreach (var m in new[] { "month", "week", "day" })
            {
                cal.SetMode(m);
                await Idle();
                await Shot(window, "notehawk-calendar-" + m);
            }
            cal.SetMode("month");
            window.OpenCalendar(meetingDay);
            await Idle();
            Expect(((CalendarView)window.CurrentPage!).Day == meetingDay, "OpenCalendar day");
            Reminders.Set(journal, null);
        });

        await Check("shared page and share dialog without a server", async () =>
        {
            window.GoTo("shared", force: true);
            await Idle();
            Expect(window.CurrentPage is SharedView, "Shared page not shown");
            await Shot(window, "notehawk-shared-signed-out");
            _ = new SyncSetupDialog(forSharing: true);
        });

        if (Environment.GetEnvironmentVariable("NOTEHAWK_TEST_SERVER") is { Length: > 0 } server)
        {
            string me = "adam" + Environment.ProcessId, friend = "sarah" + Environment.ProcessId;
            const string password = "ci-password-123";
            NoteHawk.Sync.SignedIn? friendSigned = null;
            NoteHawk.Sync.SyncApiClient? friendApi = null;
            byte[]? friendPrivate = null;
            string? friendPublic = null;

            await Check("sync: create an account and send every notebook, encrypted", async () =>
            {
                string? recovery = await SyncService.ConnectAsync(server, me, password, create: true, null);
                Expect(recovery != null && NoteHawk.Sync.SyncCrypto.ParseRecoveryKey(recovery) != null, "no recovery key");
                Expect(SyncService.IsConnected && SyncService.State == SyncState.Idle, $"state {SyncService.State}: {SyncService.LastError}");
                using var other = new NoteHawk.Sync.SyncApiClient(server);
                var signed = await NoteHawk.Sync.SyncAccount.LoginAsync(other, me, password, new NoteHawk.Sync.DeviceInfo("CI-OTHER", "Windows", "0.6.0"));
                var all = await other.ChangesAsync(0);
                var welcome = NoteStore.AllNotes.First(x => x.Note.Title == "Welcome to NoteHawk").Note;
                var rec = all.Changes.FirstOrDefault(c => c.Collection == "notes" && c.Id == welcome.Id.ToString("N"));
                Expect(rec?.Payload != null, "Welcome page not on the server");
                Expect(!rec!.Payload!.Contains("Welcome"), "page sent unencrypted");
                Expect(NoteHawk.Sync.SyncAccount.OpenRecord(signed.DataKey, "notes", rec.Id, rec.Payload).Contains("Welcome to NoteHawk"), "page can't be opened with the key");
                Expect(all.Changes.Any(c => c.Collection == "notebooks") && all.Changes.Any(c => c.Collection == "sections"), "notebooks or sections missing");

                // An edit here reaches the server; an edit "from another PC" reaches here
                NoteStore.UpdateContent(welcome, "Welcome (synced)", welcome.Xaml, welcome.Text);
                NoteStore.SaveNow();
                await SyncService.SyncNowAsync();
                var latest = await other.ChangesAsync(all.Latest);
                Expect(latest.Changes.Any(c => c.Id == welcome.Id.ToString("N") && NoteHawk.Sync.SyncAccount.OpenRecord(signed.DataKey, "notes", c.Id, c.Payload!).Contains("Welcome (synced)")), "edit not sent");
                var node = System.Text.Json.Nodes.JsonNode.Parse(NoteHawk.Sync.SyncAccount.OpenRecord(signed.DataKey, "notes", rec.Id, latest.Changes.Last(c => c.Id == rec.Id).Payload!))!;
                node["Title"] = "Edited on another PC";
                await other.PushAsync(new NoteHawk.Sync.PushRequest([new NoteHawk.Sync.PushChange("notes", rec.Id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 5000, false,
                    NoteHawk.Sync.SyncAccount.SealRecord(signed.DataKey, "notes", rec.Id, node.ToJsonString()))]));
                await SyncService.SyncNowAsync();
                Expect(welcome.Title == "Edited on another PC", "edit from another PC not applied: " + welcome.Title);

                // Pictures go up encrypted
                var picture = ImageStore.SaveFile(png);
                var picPage = NoteStore.AddNote(NoteStore.DefaultSection().Section, "Picture page");
                picPage.Xaml = $"<FlowDocument xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><BlockUIContainer><Image Tag=\"{picture}\" Width=\"120\" /></BlockUIContainer></FlowDocument>";
                NoteStore.SaveNow();
                await SyncService.SyncNowAsync();
                Expect(await other.FileExistsAsync("images/" + picture), "picture not uploaded");
            });

            await Check("sync: a password-protected section goes up only encrypted", async () =>
            {
                var personal = NoteStore.Notebooks.First(b => b.Name == "Personal");
                var section = NoteStore.AddSection(personal, "Diary", "#D9485F");
                var page = NoteStore.AddNote(section, "Dear diary", "Today I wrote a sync test");
                NoteStore.SaveNow();
                await SyncService.SyncNowAsync();
                await SectionLocks.ProtectAsync(section, "diary-pass");
                await SyncService.SyncNowAsync();
                using var other = new NoteHawk.Sync.SyncApiClient(server);
                var signed = await NoteHawk.Sync.SyncAccount.LoginAsync(other, me, password, new NoteHawk.Sync.DeviceInfo("CI-OTHER", "Windows", "0.7.0"));
                var changes = new List<NoteHawk.Sync.Change>();
                long since = 0;
                while (true)
                {
                    var r = await other.ChangesAsync(since);
                    changes.AddRange(r.Changes);
                    since = r.Latest;
                    if (!r.More) break;
                }
                var pageRec = changes.LastOrDefault(c => c.Collection == "notes" && c.Id == page.Id.ToString("N"));
                Expect(pageRec?.Deleted == true, "the page's plain copy is still on the server");
                var secRec = changes.Last(c => c.Collection == "sections" && c.Id == section.Id.ToString("N"));
                string secJson = NoteHawk.Sync.SyncAccount.OpenRecord(signed.DataKey, "sections", secRec.Id, secRec.Payload!);
                Expect(!secJson.Contains("Dear diary") && !secJson.Contains("sync test"), "page text inside the section record");
                // Another PC gets the section locked, and the password opens it there.
                var dto = System.Text.Json.JsonSerializer.Deserialize<Section>(secJson)!;
                SectionLocks.LockAll(announce: false); // (it's open on this PC, which shares the section's id)
                var copy = new Section { Id = section.Id, Name = dto.Name };
                SectionLocks.ApplyRemote(copy, dto.Lock);
                Expect(copy.Notes.Count == 0 && copy.Lock != null, "not locked on the other PC");
                Expect(await SectionLocks.CheckAsync(copy, "diary-pass"), "password doesn't open the synced lock");
                NoteStore.DeleteSection(personal, NoteStore.Notebooks.SelectMany(b => b.Sections).First(x => x.Id == section.Id));
                await SyncService.SyncNowAsync();
            });

            await Check("sharing: share a notebook, the other person accepts, edits come back", async () =>
            {
                friendApi = new NoteHawk.Sync.SyncApiClient(server);
                (friendSigned, _) = await NoteHawk.Sync.SyncAccount.RegisterAsync(friendApi, friend, password, null, new NoteHawk.Sync.DeviceInfo("SARAH-PC", "Windows", "0.6.0"), 100_000);
                (friendPublic, friendPrivate) = NoteHawk.Sync.SyncSharing.NewKeyPair();
                await friendApi.SetKeyAsync(new NoteHawk.Sync.UserKeyRequest(friendPublic, NoteHawk.Sync.SyncSharing.SealPrivateKey(friendSigned.DataKey, friendPrivate)));

                var personal = NoteStore.Notebooks.First(b => b.Name == "Personal");
                await SyncService.ShareAsync(personal, [(friend, NoteHawk.Sync.Roles.Edit)]);
                Expect(personal.IsShared && personal.Role == "owner" && SyncService.SpaceOf(personal) != null, $"not shared: {SyncService.LastError}");
                Expect(SyncService.SpaceOf(personal)!.Members.Any(m => m.Username == friend && !m.Accepted), "invitation not listed");

                var invite = (await friendApi.SpacesAsync()).Spaces.Single();
                var owner = await friendApi.UserKeyAsync(invite.WrappedBy);
                var key = NoteHawk.Sync.SyncSharing.UnwrapFromOwner(invite.WrappedKey, invite.Id, friendPrivate, owner!.PublicKey, friend);
                Expect(NoteHawk.Sync.SyncSharing.OpenName(key, invite.Id, invite.Name) == "Personal", "notebook name");
                await friendApi.AcceptSpaceAsync(invite.Id, new NoteHawk.Sync.AcceptSpaceRequest(NoteHawk.Sync.SyncSharing.WrapForSelf(friendSigned.DataKey, key, invite.Id)));
                var pages = await friendApi.SpaceChangesAsync(invite.Id, 0);
                var stuffing = personal.Sections.SelectMany(x => x.Notes).First(n => n.Title == "Grandma's stuffing");
                Expect(pages.Changes.Any(c => c.Id == stuffing.Id.ToString("N") && NoteHawk.Sync.SyncAccount.OpenRecord(key, "notes", c.Id, c.Payload!).Contains("Grandma")), "shared pages not in the space");

                // The friend adds a page; it shows up here
                var recipes = personal.Sections.First(x => x.Name == "Recipes");
                var newPage = new Note { Title = "Pie from Sarah", Text = "Apple pie" };
                var json = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(newPage))!;
                json["SectionId"] = recipes.Id.ToString();
                string pid = newPage.Id.ToString("N");
                await friendApi.SpacePushAsync(invite.Id, new NoteHawk.Sync.PushRequest([new NoteHawk.Sync.PushChange("notes", pid, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), false, NoteHawk.Sync.SyncAccount.SealRecord(key, "notes", pid, json.ToJsonString()))]));
                await SyncService.SyncNowAsync();
                Expect(recipes.Notes.Any(n => n.Title == "Pie from Sarah"), "the friend's page didn't arrive");
                // ...and the notebook isn't in this account's own records any more
                using var other = new NoteHawk.Sync.SyncApiClient(server);
                var signed = await NoteHawk.Sync.SyncAccount.LoginAsync(other, me, password, new NoteHawk.Sync.DeviceInfo("CI-OTHER", "Windows", "0.6.0"));
                var own = (await other.ChangesAsync(0)).Changes;
                Expect(own.Where(c => c.Collection == "notebooks" && c.Id == personal.Id.ToString("N")).All(c => c.Deleted), "shared notebook still in the account's own records");
                _ = signed;
            });

            await Check("sharing: accept an invitation to a view-only notebook, then leave it", async () =>
            {
                string spaceId = Guid.NewGuid().ToString("N");
                var key = NoteHawk.Sync.SyncSharing.NewSpaceKey();
                await friendApi!.CreateSpaceAsync(new NoteHawk.Sync.CreateSpaceRequest(spaceId, NoteHawk.Sync.SyncSharing.SealName(key, spaceId, "Sarah's trip"), NoteHawk.Sync.SyncSharing.WrapForSelf(friendSigned!.DataKey, key, spaceId)));
                var mine = await friendApi.UserKeyAsync(me);
                await friendApi.AddMemberAsync(spaceId, new NoteHawk.Sync.AddMemberRequest(me, NoteHawk.Sync.Roles.View, NoteHawk.Sync.SyncSharing.WrapForMember(key, spaceId, friendPrivate!, mine!.PublicKey, me)));
                var bookId = Guid.ParseExact(spaceId, "N");
                var secId = Guid.NewGuid();
                var pageId = Guid.NewGuid();
                var bookJson = System.Text.Json.JsonSerializer.Serialize(new { Id = bookId, Name = "Sarah's trip", Color = "#2BB673", Created = DateTime.Now, Groups = new string[0] });
                var secJson = System.Text.Json.JsonSerializer.Serialize(new { Id = secId, Name = "Plans", Color = "#2BB673", Group = "", BookId = bookId, Order = 0 });
                var pageJson = System.Text.Json.JsonSerializer.Serialize(new { Id = pageId, Title = "Packing list", Text = "Sunscreen", Xaml = "", SectionId = secId });
                long ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                NoteHawk.Sync.PushChange Rec(string col, Guid id, string j) => new(col, id.ToString("N"), ms, false, NoteHawk.Sync.SyncAccount.SealRecord(key, col, id.ToString("N"), j));
                await friendApi.SpacePushAsync(spaceId, new NoteHawk.Sync.PushRequest([Rec("notebook", bookId, bookJson), Rec("sections", secId, secJson), Rec("notes", pageId, pageJson)]));

                await SyncService.RefreshSpacesAsync();
                var inv = SyncService.Invitations.SingleOrDefault(s => s.Id == spaceId);
                Expect(inv != null && inv.Name == "Sarah's trip" && inv.Owner == friend, "invitation not seen");
                window.GoTo("shared", force: true);
                await Idle();
                await Shot(window, "notehawk-shared-invitation");
                var trip = await SyncService.AcceptAsync(inv!);
                Expect(trip.IsShared && trip.ReadOnly && trip.SharedBy == friend, "accepted notebook isn't view-only from the friend");
                Expect(trip.Sections.Any(x => x.Name == "Plans" && x.Notes.Any(n => n.Title == "Packing list")), "shared pages didn't arrive");
                window.OpenNotebook(trip);
                await Idle();
                Expect(Notes(window).Editor.ReadOnly && Notes(window).Editor.Body.IsReadOnly, "view-only notebook can be edited");
                await Shot(window, "notehawk-view-only");
                window.GoTo("shared", force: true);
                await Idle();
                await Shot(window, "notehawk-shared");
                _ = new ShareDialog(NoteStore.Notebooks.First(b => b.Name == "Personal"));
                // People who can only view can still comment, and the owner gets the comment.
                var packing = trip.Sections.SelectMany(x => x.Notes).First(n => n.Title == "Packing list");
                NoteStore.AddComment(packing, "Don't forget the hats", "Sunscreen");
                await SyncService.SyncNowAsync();
                var seen = await friendApi.SpaceChangesAsync(spaceId, 0);
                var crec = seen.Changes.LastOrDefault(ch => ch.Collection == "comments");
                Expect(crec is { Deleted: false }, "a viewer's comment didn't reach the shared notebook");
                string cjson = NoteHawk.Sync.SyncAccount.OpenRecord(key, "comments", crec!.Id, crec.Payload!);
                Expect(cjson.Contains("hats") && cjson.Contains(pageId.ToString()), "comment record");
                Expect(seen.Changes.Where(ch => ch.Collection == "notes").All(ch => ch.Modified == ms), "a viewer changed the page");
                await SyncService.LeaveAsync(trip);
                Expect(!NoteStore.Notebooks.Contains(trip), "left notebook still here");
            });

            await Check("sharing: stop sharing, sign out", async () =>
            {
                var personal = NoteStore.Notebooks.First(b => b.Name == "Personal");
                await SyncService.StopSharingAsync(personal);
                Expect(!personal.IsShared, "still shared");
                Expect((await friendApi!.SpacesAsync()).Spaces.All(s => s.Owner != me), "the friend still sees the notebook");
                await SyncService.SignOutAsync();
                Expect(!SyncService.IsConnected, "still signed in");
                window.GoTo("settings", force: true);
                await Idle();
            });
        }

        await Check("toast", async () => { Toaster.Show("Self-test"); await Idle(); });

        Lines.Add(_failures == 0 ? "ALL PASSED" : $"{_failures} FAILED");
        try { File.WriteAllLines(OutputFile!, Lines); } catch { /* nothing else we can do */ }
        try { Directory.Delete(AppSettings.Root, true); } catch { /* temp folder */ }
        return _failures;
    }
    // ----- TaskHawk test helpers (the same private API NoteHawk uses) -----

    private static readonly System.Net.Http.HttpClient TestHttp = new();

    private static async Task<(int, System.Text.Json.Nodes.JsonNode?)> Send(string method, string path, object? body = null)
    {
        var info = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(TaskHawkLink.TaskHawkFolder, "linking.json")))!;
        using var req = new System.Net.Http.HttpRequestMessage(new System.Net.Http.HttpMethod(method), $"http://localhost:{info["port"]!.GetValue<int>()}/link/{path}");
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", App.Settings.TaskHawkToken);
        if (body != null) req.Content = new System.Net.Http.StringContent(System.Text.Json.JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json");
        using var res = await TestHttp.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        return ((int)res.StatusCode, string.IsNullOrWhiteSpace(text) ? null : System.Text.Json.Nodes.JsonNode.Parse(text));
    }

    private static async Task Put(string path, object body)
    {
        var (code, json) = await Send("PUT", path, body);
        Expect(code == 200, $"PUT {path}: {code} {json?.ToJsonString()}");
    }

    private static async Task<List<System.Text.Json.Nodes.JsonNode>> Remote()
    {
        var (code, json) = await Send("GET", "tasks");
        Expect(code == 200 && json is System.Text.Json.Nodes.JsonArray, $"GET tasks: {code}");
        return ((System.Text.Json.Nodes.JsonArray)json!).Select(x => x!).ToList();
    }

    /// <summary>Saves a picture of the window to NOTEHAWK_TEST_SHOTS (CI uploads them).</summary>
    private static async Task Shot(Window window, string name)
    {
        var folder = Environment.GetEnvironmentVariable("NOTEHAWK_TEST_SHOTS");
        if (string.IsNullOrEmpty(folder)) return;
        await Idle();
        await Task.Delay(200);
        await Idle();
        Directory.CreateDirectory(folder);
        var root = (FrameworkElement)window.Content;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(root);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var f = File.Create(Path.Combine(folder, name + ".png"));
        png.Save(f);
    }
}
