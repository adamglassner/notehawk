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

        await Check("toast", async () => { Toaster.Soon("Self-test"); await Idle(); });

        Lines.Add(_failures == 0 ? "ALL PASSED" : $"{_failures} FAILED");
        try { File.WriteAllLines(OutputFile!, Lines); } catch { /* nothing else we can do */ }
        try { Directory.Delete(AppSettings.Root, true); } catch { /* temp folder */ }
        return _failures;
    }
}
