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

        await Check("toast", async () => { Toaster.Soon("Self-test"); await Idle(); });

        Lines.Add(_failures == 0 ? "ALL PASSED" : $"{_failures} FAILED");
        try { File.WriteAllLines(OutputFile!, Lines); } catch { /* nothing else we can do */ }
        try { Directory.Delete(AppSettings.Root, true); } catch { /* temp folder */ }
        return _failures;
    }
}
