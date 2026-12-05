using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>
/// Comments down the right side of a page. Select some words and comment on them (or comment on the whole page),
/// reply, resolve and reopen. In a shared notebook everyone sees them, including people who can only view.
/// </summary>
public sealed class CommentsPanel : Border
{
    private readonly NoteEditor _editor;
    private readonly StackPanel _list = new();
    private readonly TextBlock _title = Ui.Text("Comments", size: 14, weight: FontWeights.SemiBold);
    private readonly TextBox _box = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, MaxHeight = 160, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 13.5 };
    private readonly Border _quoteChip = new() { CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
    private readonly TextBlock _quoteText = Ui.Text("", muted: true, size: 12).Also(t => { t.FontStyle = FontStyles.Italic; t.TextTrimming = TextTrimming.CharacterEllipsis; });
    private readonly Button _resolvedToggle = new() { Padding = new Thickness(0), MinHeight = 22 };
    private string _quote = "";
    private Note? _note;

    public Note? Note => _note;
    public TextBox Box => _box;

    public CommentsPanel(NoteEditor editor)
    {
        _editor = editor;
        Width = 280;
        BorderThickness = new Thickness(1, 0, 0, 0);
        SetResourceReference(BorderBrushProperty, "Brush.Border");
        SetResourceReference(BackgroundProperty, "Brush.Surface");
        Visibility = App.Settings.ShowComments ? Visibility.Visible : Visibility.Collapsed;

        var dock = new DockPanel();
        var head = new DockPanel { Margin = new Thickness(14, 12, 8, 4) };
        var close = new Button { Style = Ui.S("BaseButton"), Padding = new Thickness(5), MinHeight = 26, MinWidth = 26, ToolTip = "Close comments", Content = Ui.Icon(Ic.Dismiss, 11, "Brush.TextMuted") };
        close.Click += (_, _) => _editor.ToggleComments();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Icon(Ic.Comment, 14, "Brush.Accent").Also(i => { i.Margin = new Thickness(0, 0, 8, 0); i.VerticalAlignment = VerticalAlignment.Center; }), _title } });
        DockPanel.SetDock(head, Dock.Top);
        dock.Children.Add(head);

        _resolvedToggle.Style = Ui.S("LinkButton");
        _resolvedToggle.HorizontalAlignment = HorizontalAlignment.Left;
        _resolvedToggle.Margin = new Thickness(10, 0, 0, 4);
        _resolvedToggle.Click += (_, _) => { App.Settings.ShowResolvedComments = !App.Settings.ShowResolvedComments; App.Settings.Save(); Refresh(); };
        DockPanel.SetDock(_resolvedToggle, Dock.Top);
        dock.Children.Add(_resolvedToggle);

        // New comment box, at the bottom
        var compose = new StackPanel { Margin = new Thickness(12, 8, 12, 12) };
        _quoteChip.SetResourceReference(BackgroundProperty, "Brush.AccentSoft");
        var quoteRow = new DockPanel();
        var clearQuote = new Button { Style = Ui.S("BaseButton"), Padding = new Thickness(2), MinHeight = 18, MinWidth = 18, Content = Ui.Icon(Ic.Dismiss, 9, "Brush.TextMuted"), ToolTip = "Comment on the whole page instead" };
        clearQuote.Click += (_, _) => SetQuote("");
        DockPanel.SetDock(clearQuote, Dock.Right);
        quoteRow.Children.Add(clearQuote);
        quoteRow.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Icon(Ic.Quote, 11, "Brush.Accent").Also(i => i.Margin = new Thickness(0, 1, 6, 0)), _quoteText } });
        _quoteChip.Child = quoteRow;
        compose.Children.Add(_quoteChip);
        compose.Children.Add(Ui.HintBox(_box, "Add a comment… (Ctrl+Enter)", glyph: null));
        _box.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; _ = Post(); } };
        var post = Ui.Btn(Ic.CommentAdd, "Comment", () => Post(), "PrimaryButton").Also(b => { b.HorizontalAlignment = HorizontalAlignment.Right; b.Margin = new Thickness(0, 8, 0, 0); b.Padding = new Thickness(12, 6, 12, 6); });
        compose.Children.Add(post);
        DockPanel.SetDock(compose, Dock.Bottom);
        dock.Children.Add(compose);
        var sep = Ui.Separator(vertical: false);
        DockPanel.SetDock(sep, Dock.Bottom);
        dock.Children.Add(sep);

        dock.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = _list, Padding = new Thickness(10, 4, 10, 10) });
        Child = dock;
        System.Windows.Automation.AutomationProperties.SetName(this, "Comments");
        SyncService.CommentsArrived += n => { if (n == _note) Dispatcher.BeginInvoke(Refresh); };
    }

    public void Show(Note? note)
    {
        if (note != _note) { _box.Clear(); SetQuote(""); }
        _note = note;
        Refresh();
    }

    /// <summary>Starts a comment on what's selected in the page (or the whole page).</summary>
    public void StartComment(string quote)
    {
        SetQuote(quote);
        _box.Focus();
    }

    private void SetQuote(string quote)
    {
        _quote = quote.Trim().Replace("\r", " ").Replace("\n", " ");
        if (_quote.Length > 160) _quote = _quote[..160] + "…";
        _quoteText.Text = _quote;
        _quoteChip.Visibility = _quote.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Posts what's in the box (for the self-test too).</summary>
    public Comment? Post()
    {
        if (_note == null || _box.Text.Trim().Length == 0) return null;
        var c = NoteStore.AddComment(_note, _box.Text, _quote);
        _box.Clear();
        SetQuote("");
        Refresh();
        return c;
    }

    public void Refresh()
    {
        _list.Children.Clear();
        int open = _note == null ? 0 : NoteStore.OpenComments(_note);
        int resolved = _note?.Comments.Count(c => c.ReplyTo == null && c.Resolved) ?? 0;
        _title.Text = open > 0 ? $"Comments ({open})" : "Comments";
        _resolvedToggle.Content = App.Settings.ShowResolvedComments ? "Hide resolved" : $"Show resolved ({resolved})";
        _resolvedToggle.Visibility = resolved > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_note == null) return;
        var threads = _note.Comments.Where(c => c.ReplyTo == null && (App.Settings.ShowResolvedComments || !c.Resolved)).OrderBy(c => c.Created).ToList();
        if (threads.Count == 0)
        {
            _list.Children.Add(Ui.Wrap(_note.Comments.Count == 0
                ? "No comments yet. Select some words in the page and add a comment about them, or comment on the whole page."
                : "Every comment here is resolved.", muted: true, size: 12.5).Also(t => t.Margin = new Thickness(4, 10, 4, 0)));
            return;
        }
        foreach (var t in threads) _list.Children.Add(Thread(t));
    }

    private static string Who(string author) => author.Length == 0 || author.Equals(NoteStore.Me, StringComparison.OrdinalIgnoreCase) ? "You" : author;

    private FrameworkElement Thread(Comment root)
    {
        var card = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(12, 10, 12, 8), Margin = new Thickness(0, 6, 0, 0), Opacity = root.Resolved ? 0.65 : 1 };
        card.SetResourceReference(BackgroundProperty, "Brush.Bg");
        card.SetResourceReference(BorderBrushProperty, "Brush.Border");
        var sp = new StackPanel();
        if (root.Quote.Length > 0)
        {
            var quote = new Border { BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(8, 1, 0, 1), Margin = new Thickness(0, 0, 0, 8), Cursor = Cursors.Hand, ToolTip = "Show in the page" };
            quote.SetResourceReference(BorderBrushProperty, "Brush.Accent");
            quote.Child = Ui.Wrap(root.Quote, muted: true, size: 12).Also(t => t.FontStyle = FontStyles.Italic);
            quote.MouseLeftButtonUp += (_, _) => _editor.Reveal(root.Quote);
            sp.Children.Add(quote);
        }
        sp.Children.Add(Entry(root));
        foreach (var reply in _note!.Comments.Where(c => c.ReplyTo == root.Id).OrderBy(c => c.Created))
            sp.Children.Add(Entry(reply).Also(e => e.Margin = new Thickness(14, 10, 0, 0)));

        // Reply box (opens on Reply)
        var replyBox = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 40, FontSize = 13 };
        var replyHost = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
        replyHost.Children.Add(Ui.HintBox(replyBox, "Reply… (Ctrl+Enter)", glyph: null));
        void SendReply()
        {
            if (replyBox.Text.Trim().Length == 0) return;
            NoteStore.AddComment(_note!, replyBox.Text, replyTo: root.Id);
            Refresh();
        }
        replyBox.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; SendReply(); } };
        replyHost.Children.Add(Ui.Btn("", "Reply", SendReply, "PrimaryButton").Also(b => { b.HorizontalAlignment = HorizontalAlignment.Right; b.Margin = new Thickness(0, 6, 0, 0); b.Padding = new Thickness(10, 4, 10, 4); b.MinHeight = 28; }));
        sp.Children.Add(replyHost);

        var actions = new WrapPanel { Margin = new Thickness(-8, 6, 0, 0) };
        actions.Children.Add(Link(Ic.Reply, "Reply", () => { replyHost.Visibility = Visibility.Visible; replyBox.Focus(); }));
        actions.Children.Add(root.Resolved
            ? Link(Ic.Undo, "Reopen", () => { NoteStore.ResolveComment(_note!, root, false); Refresh(); })
            : Link(Ic.Resolve, "Resolve", () => { NoteStore.ResolveComment(_note!, root); Refresh(); }));
        sp.Children.Add(actions);
        card.Child = sp;
        return card;
    }

    private FrameworkElement Entry(Comment c)
    {
        var sp = new StackPanel();
        var top = new DockPanel();
        bool mine = Who(c.Author) == "You";
        if (mine)
        {
            var more = new Button { Style = Ui.S("BaseButton"), Padding = new Thickness(3), MinHeight = 20, MinWidth = 20, Content = Ui.Icon(Ic.More, 11, "Brush.TextMuted"), ToolTip = "Edit or delete" };
            var menu = new ContextMenu { PlacementTarget = more };
            menu.Items.Add(NotesView.Item(Ic.Edit, "Edit", () => Edit(c)));
            menu.Items.Add(NotesView.Item(Ic.Delete, c.ReplyTo == null ? "Delete comment and replies" : "Delete reply", () => { NoteStore.DeleteComment(_note!, c); Refresh(); }, danger: true));
            more.Click += (_, _) => menu.IsOpen = true;
            System.Windows.Automation.AutomationProperties.SetName(more, "Edit or delete comment");
            DockPanel.SetDock(more, Dock.Right);
            top.Children.Add(more);
        }
        var avatar = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 8, 0) };
        avatar.SetResourceReference(BackgroundProperty, mine ? "Brush.Accent" : "Brush.AccentSoft");
        avatar.Child = new TextBlock { Text = Who(c.Author)[..1].ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        ((TextBlock)avatar.Child).SetResourceReference(TextBlock.ForegroundProperty, mine ? "Brush.AccentText" : "Brush.Accent");
        DockPanel.SetDock(avatar, Dock.Left);
        top.Children.Add(avatar);
        top.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Ui.Text(Who(c.Author), size: 12.5, weight: FontWeights.SemiBold).Also(t => t.Margin = new Thickness(0, 0, 6, 0)),
                Ui.Text(CalendarView.Friendly(c.Created) + (c.Edited > c.Created.AddSeconds(5) && !c.Resolved ? " · edited" : ""), muted: true, size: 11),
            },
        });
        sp.Children.Add(top);
        sp.Children.Add(Ui.Wrap(c.Text, size: 13).Also(t => t.Margin = new Thickness(30, 4, 0, 0)));
        return sp;
    }

    private void Edit(Comment c)
    {
        var d = new TextPromptDialog("Edit comment", "", "Save", c.Text, "Comment");
        if (d.ShowDialog() == true && d.Value.Trim().Length > 0) { NoteStore.EditComment(_note!, c, d.Value); Refresh(); }
    }

    private static Button Link(string glyph, string text, Action click)
    {
        var b = new Button { Style = Ui.S("LinkButton"), Padding = new Thickness(8, 2, 8, 2), MinHeight = 24 };
        b.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Icon(glyph, 12).Also(i => i.Margin = new Thickness(0, 0, 5, 0)), new TextBlock { Text = text, FontSize = 12 } } };
        b.Click += (_, _) => click();
        System.Windows.Automation.AutomationProperties.SetName(b, text);
        return b;
    }
}
