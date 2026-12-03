using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>
/// Picking several pages in the list at once: Ctrl+click adds or removes a page, Shift+click picks a run of pages,
/// Ctrl+A picks them all, or click "Select" to tick pages with plain clicks. The bar above the list then moves them
/// to the Trash (one Undo brings them all back), pins, stars or exports them together.
/// </summary>
public sealed partial class NotesView
{
    private readonly HashSet<Note> _picked = [];
    private readonly Dictionary<Note, Border> _checks = [];
    private Note? _anchor;
    private bool _picking;
    private readonly Border _pickBar = new() { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 6, 6, 6), Margin = new Thickness(14, 0, 14, 10), Visibility = Visibility.Collapsed };
    private readonly TextBlock _pickCount = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _pickTrash = new() { Padding = new Thickness(7), MinHeight = 30, MinWidth = 30, ToolTip = "Move to Trash (Delete)" };
    private readonly Button _pickMore = new() { Padding = new Thickness(7), MinHeight = 30, MinWidth = 30, ToolTip = "More" };
    private readonly Button _pickButton = new() { Padding = new Thickness(7), MinHeight = 32, MinWidth = 32, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Top };

    /// <summary>The pages picked in the list, in list order.</summary>
    public IReadOnlyList<Note> Picked => Visible().Where(_picked.Contains).ToList();

    /// <summary>True while ticking pages (the Select button is on, or pages are picked).</summary>
    public bool Picking => _picking || _picked.Count > 0;

    private bool IsLit(Note note) => _picked.Count > 0 ? _picked.Contains(note) : note == Current;

    // ===== Building =====

    private Button BuildPickButton()
    {
        _pickButton.Style = Ui.S("BaseButton");
        _pickButton.SetResourceReference(ForegroundProperty, "Brush.Text");
        _pickButton.Content = Ui.Icon(Ic.MultiSelect, 15);
        _pickButton.ToolTip = "Select pages (or Ctrl+click and Shift+click)";
        _pickButton.Click += (_, _) => { if (Picking) ClearPicks(); else StartPicking(null); };
        System.Windows.Automation.AutomationProperties.SetName(_pickButton, "Select pages");
        return _pickButton;
    }

    private Border BuildPickBar()
    {
        _pickBar.SetResourceReference(Border.BackgroundProperty, "Brush.AccentSoft");
        var dock = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };

        var all = SmallButton(Ic.SelectAll, "Select all (Ctrl+A)");
        all.Click += (_, _) => PickAll();
        buttons.Children.Add(all);

        _pickMore.Style = Ui.S("BaseButton");
        _pickMore.SetResourceReference(ForegroundProperty, "Brush.Text");
        _pickMore.Content = Ui.Icon(Ic.More, 14);
        _pickMore.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = _pickMore, Placement = PlacementMode.Bottom };
            AddPickItems(menu, includeTrash: false);
            if (menu.Items.Count > 0) menu.IsOpen = true;
        };
        System.Windows.Automation.AutomationProperties.SetName(_pickMore, "More for the selected pages");
        buttons.Children.Add(_pickMore);

        _pickTrash.Style = Ui.S("BaseButton");
        _pickTrash.Content = Ui.Icon(Ic.Delete, 14, "Brush.Danger");
        _pickTrash.Click += (_, _) => DeletePicked();
        System.Windows.Automation.AutomationProperties.SetName(_pickTrash, "Move the selected pages to the Trash");
        buttons.Children.Add(_pickTrash);

        var done = SmallButton(Ic.Dismiss, "Stop selecting (Esc)");
        done.Click += (_, _) => ClearPicks();
        buttons.Children.Add(done);

        DockPanel.SetDock(buttons, Dock.Right);
        dock.Children.Add(buttons);
        _pickCount.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
        dock.Children.Add(_pickCount);
        _pickBar.Child = dock;
        return _pickBar;

        static Button SmallButton(string glyph, string tip)
        {
            var b = new Button { Style = Ui.S("BaseButton"), Padding = new Thickness(7), MinHeight = 30, MinWidth = 30, ToolTip = tip, Margin = new Thickness(0, 0, 2, 0) };
            b.SetResourceReference(ForegroundProperty, "Brush.Text");
            b.Content = Ui.Icon(glyph, 14);
            System.Windows.Automation.AutomationProperties.SetName(b, tip);
            return b;
        }
    }

    private void FillCheck(Note note)
    {
        if (!_checks.TryGetValue(note, out var slot)) return;
        bool on = _picked.Contains(note);
        slot.Visibility = Picking ? Visibility.Visible : Visibility.Collapsed;
        slot.Child = Ui.Icon(on ? Ic.Checked : Ic.Unchecked, 17, on ? "Brush.Accent" : "Brush.TextMuted", filled: on);
        System.Windows.Automation.AutomationProperties.SetName(slot, on ? "Selected" : "Not selected");
    }

    private void UpdatePickBar()
    {
        bool show = Picking;
        _pickBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _newPage.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        int n = _picked.Count;
        _pickCount.Text = n == 0 ? "Click pages to select them" : n == 1 ? "1 page selected" : $"{n} pages selected";
        _pickCount.FontWeight = n == 0 ? FontWeights.Normal : FontWeights.SemiBold;
        bool canEdit = Book?.ReadOnly != true;
        _pickTrash.IsEnabled = n > 0 && canEdit;
        _pickMore.IsEnabled = n > 0;
        _pickButton.Content = Ui.Icon(Ic.MultiSelect, 15, show ? "Brush.Accent" : null);
        _pickButton.ToolTip = show ? "Stop selecting (Esc)" : "Select pages (or Ctrl+click and Shift+click)";
    }

    private void PicksChanged()
    {
        HighlightSelected();
        UpdatePickBar();
    }

    // ===== Picking =====

    private void CardClicked(Note note, MouseButtonEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        bool ctrl = mods.HasFlag(ModifierKeys.Control), shift = mods.HasFlag(ModifierKeys.Shift);
        if (shift) { PickRange(note, add: ctrl); _list.Focus(); return; }
        if (ctrl || _picking || _picked.Count > 0 && e.OriginalSource is DependencyObject d && IsInCheck(d))
        {
            // The page that's open counts as the first pick, like Explorer.
            if (_picked.Count == 0 && !_picking && Current != null && Current != note && Visible().Contains(Current)) _picked.Add(Current);
            TogglePick(note);
            _list.Focus();
            return;
        }
        if (_picked.Count > 0) { _picked.Clear(); _anchor = null; PicksChanged(); }
        _anchor = note;
        if (note != Current) ShowNote(note);
    }

    private bool IsInCheck(DependencyObject d)
    {
        for (var x = d; x != null; x = VisualTreeHelper.GetParent(x))
            if (x is Border b && _checks.ContainsValue(b)) return true;
        return false;
    }

    /// <summary>Adds the page to the picks, or takes it out again.</summary>
    public void TogglePick(Note note)
    {
        if (!_picked.Add(note)) _picked.Remove(note);
        _anchor = note;
        PicksChanged();
    }

    /// <summary>Picks every page from the last one clicked to this one (adding to the picks when <paramref name="add"/>).</summary>
    public void PickRange(Note note, bool add = false)
    {
        var list = Visible();
        var from = _anchor != null && list.Contains(_anchor) ? _anchor : Current != null && list.Contains(Current) ? Current : note;
        int a = list.IndexOf(from), b = list.IndexOf(note);
        if (a < 0 || b < 0) return;
        if (!add) _picked.Clear();
        for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) _picked.Add(list[i]);
        _anchor ??= from;
        PicksChanged();
    }

    public void PickAll()
    {
        _picked.UnionWith(Visible());
        _picking = true;
        PicksChanged();
    }

    /// <summary>Turns on ticking pages with plain clicks (starting with <paramref name="first"/>, if given).</summary>
    public void StartPicking(Note? first)
    {
        _picking = true;
        if (first != null) { _picked.Add(first); _anchor = first; }
        PicksChanged();
        _list.Focus();
    }

    public void ClearPicks()
    {
        ResetPicks();
        PicksChanged();
    }

    private void ResetPicks()
    {
        _picked.Clear();
        _picking = false;
        _anchor = null;
    }

    private void OnPickKeys(object sender, KeyEventArgs e)
    {
        // Leave keys alone while typing in the page, its title or the filter box.
        if (Keyboard.FocusedElement is TextBoxBase or PasswordBox) return;
        if (Keyboard.FocusedElement is Visual v && Editor.IsAncestorOf(v)) return;
        if (e.Key == Key.Escape && Picking) { ClearPicks(); e.Handled = true; }
        else if (e.Key == Key.Delete && _picked.Count > 0) { DeletePicked(); e.Handled = true; }
        else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control && (_list.IsKeyboardFocusWithin || Picking)) { PickAll(); e.Handled = true; }
    }

    // ===== Doing things with the picks =====

    /// <summary>Right-clicking one of several picked pages: the menu acts on all of them.</summary>
    private bool FillPickMenu(ContextMenu menu, Note note)
    {
        if (_picked.Count < 2 || !_picked.Contains(note)) return false;
        AddPickItems(menu, includeTrash: true);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Ic.Dismiss, "Clear selection", ClearPicks));
        return true;
    }

    private void AddPickItems(ContextMenu menu, bool includeTrash)
    {
        var notes = Picked;
        if (notes.Count == 0) return;
        string many = notes.Count == 1 ? "page" : $"{notes.Count} pages";
        bool allPinned = notes.All(n => n.Pinned), allStarred = notes.All(n => n.Favorite);
        menu.Items.Add(Item(Ic.Pin, allPinned ? "Unpin" : "Pin to top", () => { foreach (var n in Picked) n.Pinned = !allPinned; NoteStore.Commit(); }));
        menu.Items.Add(Item(Ic.Star, allStarred ? "Remove from favorites" : "Add to favorites", () => { foreach (var n in Picked) n.Favorite = !allStarred; NoteStore.Commit(); }));
        foreach (var mi in ExportUi.Items(() => Picked, many, Section?.Name ?? "Pages")) menu.Items.Add(mi);
        if (includeTrash && Book?.ReadOnly != true)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(Ic.Delete, $"Move {many} to Trash", DeletePicked, danger: true));
        }
    }

    /// <summary>Moves every picked page to the Trash. One Undo puts them all back.</summary>
    public void DeletePicked()
    {
        var notes = Picked;
        if (notes.Count == 0 || Book?.ReadOnly == true) return;
        if (!ConfirmForGood(notes)) return;
        int linked = notes.Sum(TaskHawkLink.SentLinks);
        if (linked > 0)
        {
            var d = new DeletePageDialog(notes, linked);
            if (d.ShowDialog() != true) return;
            TaskHawkLink.DeleteTasksWithNextPage = d.DeleteTasks;
        }
        if (Current != null && notes.Contains(Current)) Editor.Show(null);
        ResetPicks();
        var items = NoteStore.DeleteNotes(notes);
        UpdatePickBar();
        MainWindow.UndoDeleteMany(items);
    }
}
