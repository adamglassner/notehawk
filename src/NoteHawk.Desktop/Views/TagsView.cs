using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>Every tag (nested with "/"), how many notes use it, and rename/merge/delete.</summary>
public sealed class TagsView : UserControl
{
    public TagsView()
    {
        var root = new StackPanel();
        root.Children.Add(new TextBlock { Text = "Tags", Style = Ui.S("PageTitle") });
        root.Children.Add(new TextBlock
        {
            Text = "Add tags from the + Tag button on any page. Nest them with a slash: Projects/NoteHawk shows under Projects. Right-click a tag to rename, merge or delete it.",
            Style = Ui.S("Muted"), FontSize = 14, Margin = new Thickness(0, 4, 0, 22), TextWrapping = TextWrapping.Wrap,
        });

        var tree = NoteStore.TagTree();
        if (tree.Count == 0)
        {
            var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            empty.Children.Add(Ui.Icon(Ic.Tag, 26, "Brush.Accent").Also(i => i.HorizontalAlignment = HorizontalAlignment.Center));
            empty.Children.Add(Ui.Text("No tags yet", size: 15, weight: FontWeights.SemiBold).Also(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.Margin = new Thickness(0, 8, 0, 2); }));
            empty.Children.Add(Ui.Text("Open a page and click + Tag under its title.", muted: true).Also(t => t.HorizontalAlignment = HorizontalAlignment.Center));
            root.Children.Add(Ui.Card(empty, new Thickness(28, 30, 28, 30)));
            Content = root;
            return;
        }

        var list = new StackPanel();
        foreach (var (tag, depth, count) in tree)
        {
            var row = new Button { Style = Ui.S("BaseButton"), HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12 + 22 * depth, 9, 14, 9), ToolTip = "Show these notes · right-click for options" };
            var dock = new DockPanel();
            dock.Children.Add(Ui.Text($"{count} note{(count == 1 ? "" : "s")}", muted: true, size: 12.5).Also(t => DockPanel.SetDock(t, Dock.Right)));
            dock.Children.Add(Ui.Icon(Ic.Tag, 14, depth == 0 ? "Brush.Accent" : "Brush.TextMuted").Also(i => { i.Margin = new Thickness(0, 0, 10, 0); DockPanel.SetDock(i, Dock.Left); }));
            dock.Children.Add(Ui.Text(NoteStore.GroupName(tag), size: 14, weight: depth == 0 ? FontWeights.SemiBold : FontWeights.Normal));
            row.Content = dock;
            string t = tag;
            row.Click += (_, _) => MainWindow.Instance?.OpenSearch($"tag:\"{t}\"");
            var menu = new ContextMenu();
            menu.Items.Add(NotesView.Item(Ic.Search, "Show notes", () => MainWindow.Instance?.OpenSearch($"tag:\"{t}\"")));
            menu.Items.Add(NotesView.Item(Ic.Compose, "Rename or merge…", () => Rename(t)));
            menu.Items.Add(NotesView.Item(Ic.Delete, "Delete tag…", () => Delete(t), danger: true));
            row.ContextMenu = menu;
            System.Windows.Automation.AutomationProperties.SetName(row, NoteFormat.TagLabel(tag));
            list.Children.Add(row);
        }
        root.Children.Add(Ui.Card(list, new Thickness(8)));
        Content = root;
    }

    private static void Rename(string tag)
    {
        var others = NoteStore.AllTags.Where(x => !NoteFormat.TagMatches(x, tag));
        if (Prompts.AskText("Rename tag", "Renaming to a tag that already exists merges the two. Use / to nest it under another tag.", "Rename", tag, "New name", others) is string name)
        {
            int n = NoteStore.RenameTag(tag, name);
            Toaster.Show($"Updated {n} note{(n == 1 ? "" : "s")}.");
            MainWindow.Instance?.GoTo("tags", force: true);
        }
    }

    private static void Delete(string tag)
    {
        int n = NoteStore.ActiveNotes.Count(x => x.Note.Tags.Any(nt => NoteFormat.TagMatches(nt, tag)));
        if (Prompts.Confirm("Delete tag?", $"The tag {NoteFormat.TagLabel(tag)} (and any tags nested under it) will be removed from {n} note{(n == 1 ? "" : "s")}. The notes themselves stay.", "Delete tag"))
        {
            NoteStore.DeleteTag(tag);
            MainWindow.Instance?.GoTo("tags", force: true);
        }
    }
}
