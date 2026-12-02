using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>All notebooks as cards, with New notebook. Right-click a card to rename or delete.</summary>
public sealed class NotebooksView : UserControl
{
    public NotebooksView()
    {
        var root = new StackPanel();
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 20) };
        var add = new Button { Style = Ui.S("PrimaryButton"), VerticalAlignment = VerticalAlignment.Center };
        add.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Icon(Ic.BookAdd, 15).Also(i => i.Margin = new Thickness(0, 0, 8, 0)), new TextBlock { Text = "New notebook" } } };
        add.Click += (_, _) => MainWindow.Instance?.NewNotebook();
        DockPanel.SetDock(add, Dock.Right);
        header.Children.Add(add);
        var import = new Button { Style = Ui.S("GhostButton"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        import.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Icon(Ic.Import, 15).Also(i => i.Margin = new Thickness(0, 0, 8, 0)), new TextBlock { Text = "Import" } } };
        import.Click += (_, _) => ImportDialog.Run();
        import.ToolTip = "Import from Evernote, OneNote or Word";
        DockPanel.SetDock(import, Dock.Right);
        header.Children.Add(import);
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = "Notebooks", Style = Ui.S("PageTitle") });
        titles.Children.Add(new TextBlock { Text = "Notebooks hold sections, and sections hold pages. Right-click a notebook to rename or delete it.", Style = Ui.S("Muted"), FontSize = 14, Margin = new Thickness(0, 4, 0, 0) });
        header.Children.Add(titles);
        root.Children.Add(header);

        var grid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, -14, 0) };
        foreach (var book in NoteStore.Notebooks)
        {
            var sp = new StackPanel();
            var band = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = Ui.Hex(book.Color), Margin = new Thickness(0, 0, 0, 14) };
            sp.Children.Add(band);
            sp.Children.Add(Ui.Text(book.Name, size: 17, weight: FontWeights.SemiBold));
            sp.Children.Add(Ui.Text($"{book.Sections.Count} section{(book.Sections.Count == 1 ? "" : "s")}  ·  {book.NoteCount} page{(book.NoteCount == 1 ? "" : "s")}", muted: true, size: 12.5).Also(t => t.Margin = new Thickness(0, 4, 0, 10)));
            var sections = new WrapPanel();
            foreach (var s in book.Sections.Take(6))
                sections.Children.Add(Ui.Chip(s.Name).Also(c => c.Margin = new Thickness(0, 0, 6, 6)));
            sp.Children.Add(sections);
            sp.Children.Add(Ui.Text($"Edited {NoteFormat.Friendly(book.LastEdited)}", muted: true, size: 11.5).Also(t => t.Margin = new Thickness(0, 6, 0, 0)));
            var card = new Button { Style = Ui.S("CardButton"), Margin = new Thickness(0, 0, 14, 14), Content = new Border { Style = Ui.S("Card"), Padding = new Thickness(20, 16, 20, 16), MinHeight = 170, Child = sp } };
            card.Click += (_, _) => MainWindow.Instance?.OpenNotebook(book);
            var menu = new ContextMenu();
            menu.Items.Add(NotesView.Item(Ic.Compose, "Rename or recolor…", () => { MainWindow.Instance?.EditNotebook(book); MainWindow.Instance?.GoTo("notebooks", force: true); }));
            foreach (var mi in ExportUi.Items(() => book.Sections.SelectMany(s => NoteStore.Sorted(s.Notes, App.Settings.NoteSort)).ToList(), "notebook", book.Name)) menu.Items.Add(mi);
            menu.Items.Add(NotesView.Item(Ic.Delete, "Delete notebook…", () => { MainWindow.Instance?.DeleteNotebook(book); MainWindow.Instance?.GoTo("notebooks", force: true); }, danger: true));
            card.ContextMenu = menu;
            System.Windows.Automation.AutomationProperties.SetName(card, book.Name);
            grid.Children.Add(card);
        }
        root.Children.Add(grid);
        if (NoteStore.Notebooks.Count == 0)
            root.Children.Add(Ui.Card(Ui.Text("No notebooks yet. Click New notebook to make one.", muted: true)));
        Content = root;
    }
}
