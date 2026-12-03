using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NoteHawk.Models;
using NoteHawk.Services;
using Section = NoteHawk.Models.Section;

namespace NoteHawk.Views;

/// <summary>Pick files from Evernote, OneNote, Word or the web, and where to put them.</summary>
public sealed class ImportDialog : DialogShell
{
    private readonly List<string> _files = [];
    private readonly StackPanel _fileList = new();
    private readonly WrapPanel _destination;
    private readonly TextBox _newNotebook = new() { Text = "Imported notes", MaxLength = 80 };
    private readonly TextBox _section = new() { Text = $"Imported {DateTime.Now:MMM d}", MaxLength = 80 };
    private const string NewNotebookKey = "__new__";

    public ImportResult? Result { get; private set; }

    public ImportDialog(IEnumerable<string>? files = null, Notebook? into = null)
        : base("Import notes", "Bring in notes from Evernote, OneNote, Word or saved web pages.", allowDelete: false, "Import", width: 560)
    {
        HeaderGlyph = Ic.Import;

        var help = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        help.Children.Add(HelpRow("Evernote", "In Evernote, right-click a notebook › Export notebook… › .enex file. Each .enex becomes a section, with tags, dates, checklists and pictures."));
        help.Children.Add(HelpRow("OneNote", "In OneNote, choose File › Export, pick a page or section, and save as Word Document (.docx) or Single File Web Page (.mht)."));
        help.Children.Add(HelpRow("Word", "Pick .docx files. Each document becomes one note, with headings, formatting, lists and pictures."));
        Body.Children.Add(help);

        var pick = new Button { Style = Ui.S("GhostButton"), HorizontalAlignment = HorizontalAlignment.Left };
        pick.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Icon(Ic.Folder, 14).Also(i => i.Margin = new Thickness(0, 0, 8, 0)), new TextBlock { Text = "Choose files…" } } };
        pick.Click += (_, _) => PickFiles();
        var filesPanel = new StackPanel();
        filesPanel.Children.Add(pick);
        filesPanel.Children.Add(_fileList.Also(f => f.Margin = new Thickness(0, 8, 0, 0)));
        AddField("Files", filesPanel, "You can also drag files onto the NoteHawk window.", required: true);

        var options = NoteStore.Notebooks.Select(b => (b.Id.ToString(), b.Name)).Append((NewNotebookKey, "+ New notebook"));
        _destination = new WrapPanel();
        SetChips(_destination, options, into?.Id.ToString() ?? NewNotebookKey);
        foreach (var chip in _destination.Children.OfType<RadioButton>())
            chip.Checked += (_, _) => ShowField(_newNotebook, Selected(_destination) == NewNotebookKey);
        AddField("Put them in", _destination);
        AddField("New notebook name", _newNotebook);
        ShowField(_newNotebook, Selected(_destination) == NewNotebookKey);
        AddField("Section for Word and web-page files", _section, "Evernote files get their own section, named after the file.");

        if (files != null) foreach (var f in files.Where(Importer.IsSupported)) _files.Add(f);
        ShowFiles();
    }

    private static UIElement HelpRow(string app, string text)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        row.Children.Add(Ui.Text(app, weight: FontWeights.SemiBold).Also(t => { t.Width = 84; t.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(t, Dock.Left); }));
        row.Children.Add(Ui.Wrap(text, muted: true, size: 12.5, lineHeight: 18));
        return row;
    }

    private void PickFiles()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Import notes", Filter = Importer.FileFilter, Multiselect = true };
        if (dlg.ShowDialog(this) != true) return;
        foreach (var f in dlg.FileNames) if (!_files.Contains(f)) _files.Add(f);
        ShowFiles();
    }

    private void ShowFiles()
    {
        _fileList.Children.Clear();
        foreach (var f in _files.ToList())
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var remove = new Button { Style = Ui.S("BaseButton"), Padding = new Thickness(5), MinHeight = 24, MinWidth = 24, ToolTip = "Remove", Content = Ui.Icon(Ic.Dismiss, 10, "Brush.TextMuted") };
            remove.Click += (_, _) => { _files.Remove(f); ShowFiles(); };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            string ext = Path.GetExtension(f).ToLowerInvariant();
            row.Children.Add(Ui.Icon(ext == ".docx" ? Ic.Document : ext == ".enex" ? Ic.Notebook : Ic.Globe, 14, "Brush.Accent").Also(i => { i.Margin = new Thickness(0, 0, 8, 0); DockPanel.SetDock(i, Dock.Left); }));
            row.Children.Add(Ui.Text(Path.GetFileName(f)).Also(t => t.ToolTip = f));
            _fileList.Children.Add(row);
        }
        if (_files.Count == 0) _fileList.Children.Add(Ui.Text("No files chosen yet.", muted: true, size: 12.5));
    }

    protected override string? TrySave()
    {
        if (_files.Count == 0) return "Choose at least one file to import.";
        string dest = Selected(_destination) ?? NewNotebookKey;
        if (dest == NewNotebookKey && _newNotebook.Text.Trim().Length == 0) return "Name the new notebook.";
        if (_section.Text.Trim().Length == 0) _section.Text = "Imported";
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var book = dest == NewNotebookKey
                ? NoteStore.AddNotebook(_newNotebook.Text, NoteStore.NextColor(NoteStore.Notebooks.Select(b => b.Color)))
                : NoteStore.Notebooks.First(b => b.Id.ToString() == dest);
            // A brand-new notebook starts with an empty "Quick notes" section; drop it if the import filled others.
            var placeholder = dest == NewNotebookKey ? book.Sections.FirstOrDefault() : null;
            Result = Importer.Import(_files, book, _section.Text.Trim());
            if (placeholder != null && placeholder.Notes.Count == 0 && book.Sections.Count > 1) NoteStore.DeleteSection(book, placeholder);
            else NoteStore.UpdateNotebook(book, book.Name, book.Color); // refresh lists
        }
        finally { Mouse.OverrideCursor = null; }
        return null;
    }

    /// <summary>Shows the dialog and, after importing, opens the first imported note.</summary>
    public static void Run(IEnumerable<string>? files = null, Notebook? into = null)
    {
        var d = new ImportDialog(files, into);
        if (d.ShowDialog() != true || d.Result is not ImportResult r) return;
        string msg = r.Notes == 1 ? "Imported 1 note" : $"Imported {r.Notes} notes";
        if (r.Pictures > 0) msg += $" with {r.Pictures} picture{(r.Pictures == 1 ? "" : "s")}";
        msg += ".";
        if (r.Problems.Count > 0) msg += $" {r.Problems.Count} file{(r.Problems.Count == 1 ? "" : "s")} couldn't be read: {string.Join("; ", r.Problems.Take(2))}";
        Toaster.Show(msg);
        if (r.FirstNote != null) MainWindow.Instance?.OpenNote(r.FirstNote);
    }
}

/// <summary>Export pages, sections and notebooks to Word or PDF (asks where to save).</summary>
public static class ExportUi
{
    public static MenuItem[] Items(Func<IReadOnlyList<Note>> notes, string what, string fileName) =>
    [
        NotesView.Item(Ic.Document, $"Export {what} as Word…", () => Run(notes(), fileName, pdf: false)),
        NotesView.Item(Ic.Pdf, $"Export {what} as PDF…", () => Run(notes(), fileName, pdf: true)),
        NotesView.Item(Ic.Print, $"Print {what}…", () => PrintUi.Preview(notes(), fileName)),
    ];

    public static void Run(IReadOnlyList<Note> notes, string fileName, bool pdf)
    {
        if (notes.Count == 0) { Toaster.Show("There are no pages to export."); return; }
        MainWindow.Instance?.FlushEditor();
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = pdf ? "Export as PDF" : "Export as Word document",
            FileName = Safe(fileName),
            DefaultExt = pdf ? ".pdf" : ".docx",
            Filter = pdf ? "PDF (*.pdf)|*.pdf" : "Word document (*.docx)|*.docx",
        };
        if (dlg.ShowDialog(Application.Current.MainWindow) != true) return;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            if (pdf) Exporter.ToPdf(notes, dlg.FileName, withTitles: true);
            else Exporter.ToDocx(notes, dlg.FileName, withTitles: true);
            Toaster.Show($"Saved {Path.GetFileName(dlg.FileName)}.");
        }
        catch (Exception ex)
        {
            Toaster.Show("Couldn't export: " + ex.Message);
        }
        finally { Mouse.OverrideCursor = null; }
    }

    private static string Safe(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, ' ');
        return name.Trim().Length == 0 ? "NoteHawk export" : name.Trim();
    }
}
