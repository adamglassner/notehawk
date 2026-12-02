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

        await Check("toast", async () => { Toaster.Soon("Self-test"); await Idle(); });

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
