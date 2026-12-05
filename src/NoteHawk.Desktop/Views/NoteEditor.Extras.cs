using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NoteHawk.Models;
using Section = System.Windows.Documents.Section;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>Tables, find and replace, attachments, code blocks, equations and spell check.</summary>
public sealed partial class NoteEditor
{
    private FindBar _find = null!;
    private readonly DispatcherTimer _codeTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };

    public FindBar Find => _find;

    private void SetUpExtras()
    {
        Embeds.DocumentChanged += doc => { if (doc == Body.Document) Changed(); };
        _codeTimer.Tick += (_, _) =>
        {
            _codeTimer.Stop();
            if (CodeSectionAt(Body.CaretPosition) is { } s) CodeBlocks.Colorize(s, box: Body);
        };
        Body.TextChanged += (_, _) =>
        {
            if (_loading) return;
            if (CodeSectionAt(Body.CaretPosition) != null) { _codeTimer.Stop(); _codeTimer.Start(); }
        };
        LoadDictionary();
    }

    /// <summary>Ctrl+H: find and replace in the page.</summary>
    public void ShowFind()
    {
        if (Note == null) return;
        _find.Open();
    }

    /// <summary>For embedded things (equations) to check whether the open page is view-only.</summary>
    public static bool IsReadOnlyFor(DependencyObject inside) => (MainWindow.Instance?.CurrentPage as NotesView)?.Editor.ReadOnly == true;

    /// <summary>A toolbar button that opens a menu.</summary>
    private Button DropCmd(string glyph, string tip, Func<ContextMenu> menu)
    {
        var b = Cmd(glyph, tip, () => { });
        b.Click += (_, _) =>
        {
            if (Note == null || _readOnly) return;
            var m = menu();
            m.PlacementTarget = b;
            m.Placement = PlacementMode.Bottom;
            m.IsOpen = true;
        };
        return b;
    }

    // ===== Attachments =====

    private void PickAttachments()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Attach files" };
        if (dlg.ShowDialog() != true) return;
        AttachFiles(dlg.FileNames);
    }

    public int AttachFiles(IReadOnlyCollection<string> files)
    {
        if (files.Count == 0 || Note == null || _readOnly) return 0;
        int n = Attachments.Insert(Body, files);
        if (n > 0) { Changed(); Toaster.Show(n == 1 ? "Attached " + Path.GetFileName(files.First()) : $"Attached {n} files"); }
        return n;
    }

    // ===== Code blocks =====

    private static Section? CodeSectionAt(TextPointer? pos)
    {
        DependencyObject? d = pos?.Parent;
        while (d != null)
        {
            if (d is Section s && s.Tag is string t && t.StartsWith(Embeds.CodePrefix)) return s;
            d = LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private ContextMenu CodeMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = "Insert a code block in…", IsEnabled = false });
        foreach (var lang in CodeBlocks.Languages)
        {
            string l = lang;
            menu.Items.Add(NotesView.Item(Ic.CodeBlock, l, () => InsertCode(l)));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(NotesView.Item(Ic.Code, "Inline code for the selected words (Ctrl+`)", ToggleInlineCode));
        return menu;
    }

    /// <summary>A code block; with words selected, they become its code.</summary>
    public Section InsertCode(string language)
    {
        string text = Body.Selection.IsEmpty ? "" : Body.Selection.Text.TrimEnd('\r', '\n');
        if (text.Length > 0) Body.Selection.Text = "";
        var s = CodeBlocks.Insert(Body, language, text);
        Changed();
        return s;
    }

    private void ToggleInlineCode()
    {
        if (Body.Selection.IsEmpty) { Toaster.Show("Select some words first."); return; }
        bool on = Body.Selection.GetPropertyValue(TextElement.FontFamilyProperty) is FontFamily f && f.Source.Contains("Consolas");
        if (on)
        {
            Body.Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, new FontFamily(App.Settings.EditorFont));
            Apply(TextElement.BackgroundProperty, DependencyProperty.UnsetValue);
        }
        else
        {
            Body.Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, new FontFamily("Cascadia Code, Consolas"));
            Body.Selection.ApplyPropertyValue(TextElement.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x26, 0x80, 0x80, 0x90)));
        }
        Changed();
    }

    // ===== Equations =====

    // ===== Comments =====

    private CommentsPanel _comments = null!;
    public CommentsPanel Comments => _comments;

    public void ToggleComments()
    {
        App.Settings.ShowComments = !App.Settings.ShowComments;
        App.Settings.Save();
        _comments.Visibility = App.Settings.ShowComments ? Visibility.Visible : Visibility.Collapsed;
        _comments.Refresh();
    }

    /// <summary>Opens the comments and starts one about the selected words (comments work in view-only pages too).</summary>
    public void CommentOnSelection()
    {
        if (Note == null) return;
        if (!App.Settings.ShowComments) ToggleComments();
        _comments.StartComment(Body.Selection.IsEmpty ? "" : Body.Selection.Text);
    }

    /// <summary>Selects the first place these words appear in the page and scrolls to it.</summary>
    public bool Reveal(string words)
    {
        var range = FindText(Body.Document, words.TrimEnd('…'));
        if (range == null) { Toaster.Show("Those words aren't in the page anymore."); return false; }
        Body.Focus();
        Body.Selection.Select(range.Start, range.End);
        range.Start.Paragraph?.BringIntoView();
        return true;
    }

    /// <summary>Finds text even when it spans several runs (bold words and so on).</summary>
    public static TextRange? FindText(FlowDocument doc, string text)
    {
        if (text.Length == 0) return null;
        var runs = new List<(TextPointer Start, int Offset)>();
        var sb = new System.Text.StringBuilder();
        for (var p = doc.ContentStart; p != null && p.CompareTo(doc.ContentEnd) < 0; p = p.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (p.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
            {
                string t = p.GetTextInRun(LogicalDirection.Forward);
                runs.Add((p, sb.Length));
                sb.Append(t);
            }
            else if (p.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart && p.GetAdjacentElement(LogicalDirection.Forward) is Paragraph or LineBreak)
                sb.Append(' ');
        }
        string all = sb.ToString();
        int at = all.IndexOf(text, StringComparison.CurrentCultureIgnoreCase);
        if (at < 0) at = all.IndexOf(text.Trim(), StringComparison.CurrentCultureIgnoreCase);
        if (at < 0) return null;
        TextPointer? Map(int index)
        {
            for (int i = runs.Count - 1; i >= 0; i--)
                if (runs[i].Offset <= index) return runs[i].Start.GetPositionAtOffset(index - runs[i].Offset);
            return null;
        }
        var start = Map(at);
        var end = Map(at + text.Trim().Length);
        return start != null && end != null ? new TextRange(start, end) : null;
    }

    // ===== Drawing and recording =====

    private readonly RecordBar _recBar = new();
    private readonly System.Windows.Threading.DispatcherTimer _recTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private Note? _recNote;

    public RecordBar Recording => _recBar;

    /// <summary>Adds a drawing sheet after the caret.</summary>
    public Border? InsertDrawing()
    {
        if (_readOnly || Note == null) return null;
        var holder = InkBlocks.Insert(Body);
        Changed();
        return holder;
    }

    public void ToggleRecording()
    {
        if (Recorder.Recording) { StopRecording(); return; }
        if (_readOnly || Note == null) return;
        if (Recorder.Start() is { } error) { Toaster.Show(error); return; }
        _recNote = Note;
        _recBar.Show(() => StopRecording(), () => CancelRecording());
        if (_recTimer.Tag == null) { _recTimer.Tag = true; _recTimer.Tick += (_, _) => _recBar.Update(Recorder.Elapsed); }
        _recTimer.Start();
    }

    private void CancelRecording()
    {
        Recorder.Cancel();
        _recTimer.Stop();
        _recBar.Hide();
        Toaster.Show("Recording discarded");
    }

    private void StopRecording()
    {
        double seconds = Recorder.Elapsed.TotalSeconds;
        string? wav = Recorder.Stop();
        _recTimer.Stop();
        _recBar.Hide();
        if (wav == null) { Toaster.Show("Couldn't save the recording."); return; }
        if (Note != _recNote || Note == null) { Toaster.Show("The recording's page isn't open, so it wasn't added."); return; }
        string name = $"Recording {DateTime.Now.ToString("MMM d, h:mm tt", System.Globalization.CultureInfo.GetCultureInfo("en-US"))}";
        AddRecording(wav, name, seconds);
    }

    /// <summary>Puts a sound file into the page as a recording, then shrinks it to .m4a in the background.</summary>
    public Border? AddRecording(string file, string name, double seconds)
    {
        var holder = AudioClips.Insert(Body, file, name, seconds);
        if (holder == null) return null;
        Changed();
        Toaster.Show($"Added a {AudioClips.Clock(seconds)} recording");
        if (Path.GetExtension(file).Equals(".wav", StringComparison.OrdinalIgnoreCase)) _ = ShrinkAsync(holder, file, name, seconds);
        return holder;
    }

    private static async Task ShrinkAsync(Border holder, string wav, string name, double seconds)
    {
        string before = holder.Tag as string ?? "";
        var m4a = await AudioClips.Compress(wav);
        if (m4a == null || holder.Tag as string != before || holder.Parent == null) return;
        if (Attachments.Save(m4a) is not { } saved) return;
        holder.Tag = AudioClips.Tag(new AudioClips.Info(saved.Stored, name, saved.Size, seconds));
        holder.Child = new AudioCard(holder);
        Embeds.Touch(holder);
    }

    private void InsertMath()
    {
        if (MathDialog.Ask() is not { Length: > 0 } source) return;
        MathRender.Insert(Body, source);
        Changed();
    }

    // ===== Keys =====

    private bool ExtrasKeyDown(KeyEventArgs e)
    {
        if (_readOnly) return false;
        if (e.Key == Key.Tab && (Keyboard.Modifiers == ModifierKeys.None || Keyboard.Modifiers == ModifierKeys.Shift) && TableUi.InTable(Body))
        {
            e.Handled = TableUi.Tab(Body, back: Keyboard.Modifiers == ModifierKeys.Shift);
            if (e.Handled) Changed();
            return e.Handled;
        }
        if (e.Key == Key.OemTilde && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; ToggleInlineCode(); return true; }
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && CodeSectionAt(Body.CaretPosition) is { } code)
        {
            // Enter on an empty last line leaves the code block; otherwise Enter is a plain new line in the code.
            var p = Body.CaretPosition.Paragraph;
            if (p != null && p == code.Blocks.LastBlock && new TextRange(p.ContentStart, p.ContentEnd).Text.Length == 0 && code.Blocks.OfType<Paragraph>().Count() > 1)
            {
                e.Handled = true;
                code.Blocks.Remove(p);
                var after = new Paragraph();
                code.SiblingBlocks!.InsertAfter(code, after);
                Body.CaretPosition = after.ContentStart;
                Changed();
                return true;
            }
            e.Handled = true;
            Body.CaretPosition = Body.CaretPosition.InsertParagraphBreak();
            Changed();
            return true;
        }
        if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None && CodeSectionAt(Body.CaretPosition) != null)
        {
            e.Handled = true;
            Body.Selection.Text = "    ";
            Body.CaretPosition = Body.Selection.End;
            return true;
        }
        return false;
    }

    // ===== Right-click =====

    private void AddExtraItems(ContextMenu menu)
    {
        if (Note == null || _readOnly) return;
        if (TableUi.InTable(Body))
        {
            menu.Items.Add(new Separator());
            var table = new MenuItem { Header = "Table", Icon = Ui.Icon(Ic.Table, 14) };
            foreach (var item in TableUi.Items(Body, Changed)) table.Items.Add(item);
            menu.Items.Add(table);
        }
        if (CodeSectionAt(Body.CaretPosition) is { } code)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(NotesView.Item(Ic.Copy, "Copy code", () => { try { Clipboard.SetText(CodeBlocks.TextOf(code)); Toaster.Show("Copied the code"); } catch { } }));
            menu.Items.Add(NotesView.Item(Ic.Note, "Turn back into text", () =>
            {
                var lines = code.Blocks.OfType<Paragraph>().Select(p => new TextRange(p.ContentStart, p.ContentEnd).Text).ToList();
                var blocks = code.SiblingBlocks!;
                Block at = code;
                foreach (var line in lines) { var np = new Paragraph(new Run(line)); blocks.InsertAfter(at, np); at = np; }
                blocks.Remove(code);
                Changed();
            }));
        }
    }

    // ===== Spell check =====

    private static string DictionaryPath => Path.Combine(AppSettings.Root, "dictionary.lex");

    /// <summary>Bytehawk's own names, so they're never marked as misspelled.</summary>
    private static string BuiltInWords
    {
        get
        {
            string path = Path.Combine(Path.GetTempPath(), "notehawk-words.lex");
            if (!File.Exists(path))
                File.WriteAllText(path, string.Join("\n", "NoteHawk", "Bytehawk", "TaskHawk", "Hawkline", "DawnHawk", "BoardHawk", "LedgerHawk", "CastHawk", "DiscHawk", "SafeHawk", "GuardHawk", "Evernote", "OneNote", "enex"));
            return path;
        }
    }

    private void LoadDictionary()
    {
        try
        {
            var list = SpellCheck.GetCustomDictionaries(Body);
            list.Clear();
            list.Add(new Uri(BuiltInWords));
            if (File.Exists(DictionaryPath)) list.Add(new Uri(DictionaryPath));
        }
        catch { /* spell check still works without your words */ }
    }

    private void AddSpellingItems(ContextMenu menu)
    {
        if (!SpellCheck.GetIsEnabled(Body) || _readOnly) return;
        var pos = Body.GetPositionFromPoint(Mouse.GetPosition(Body), snapToText: true) ?? Body.CaretPosition;
        if (Body.GetSpellingError(pos) is not { } error) return;
        var range = Body.GetSpellingErrorRange(pos);
        string word = range?.Text ?? "";
        int n = 0;
        foreach (var suggestion in error.Suggestions.Take(5))
        {
            string s = suggestion;
            var mi = new MenuItem { Header = s, FontWeight = FontWeights.SemiBold };
            mi.Click += (_, _) => { error.Correct(s); Changed(); };
            menu.Items.Add(mi);
            n++;
        }
        if (n == 0) menu.Items.Add(new MenuItem { Header = "No suggestions", IsEnabled = false });
        menu.Items.Add(NotesView.Item(Ic.Dismiss, "Ignore", () => error.IgnoreAll()));
        if (word.Length > 0)
            menu.Items.Add(NotesView.Item(Ic.Add, $"Add \"{word}\" to the dictionary", () => AddWord(word)));
        menu.Items.Add(new Separator());
    }

    /// <summary>Adds a word to your dictionary (dictionary.lex in the data folder) so it's never marked wrong.</summary>
    public void AddWord(string word)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Root);
            var words = File.Exists(DictionaryPath) ? File.ReadAllLines(DictionaryPath).ToList() : [];
            if (!words.Contains(word)) words.Add(word);
            File.WriteAllLines(DictionaryPath, words.Where(w => !w.StartsWith('#')));
            LoadDictionary();
            Toaster.Show($"Added \"{word}\" to your dictionary");
        }
        catch (Exception e) { Toaster.Show("Couldn't add the word: " + e.Message); }
    }
}
