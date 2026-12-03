using System.Security;
using System.Text;

namespace NoteHawk.Models;

/// <summary>
/// The notebooks created the first time NoteHawk starts, so the app isn't empty. They're ordinary notes:
/// edit or delete them freely. Bodies are written as FlowDocument XAML by <see cref="Doc"/>.
/// </summary>
public static class StarterContent
{
    public static readonly string[] Palette = ["#7C5CFF", "#3FA7D6", "#2EB67D", "#F2A93B", "#E0605E", "#D45EAE", "#5B6B7F", "#14B8A6"];

    public static List<Notebook> Create()
    {
        DateTime Ago(double h) => DateTime.Now.AddHours(-h);
        Note N(string title, double hoursAgo, string[] tags, Doc body, bool pinned = false) => new()
        {
            Title = title, Xaml = body.Xaml, Text = body.Text, Tags = [.. tags], Pinned = pinned,
            Created = Ago(hoursAgo + 2), Edited = Ago(hoursAgo),
        };

        return
        [
            new()
            {
                Name = "Getting started", Color = "#7C5CFF", Created = Ago(1),
                Sections =
                [
                    new()
                    {
                        Name = "Welcome", Color = "#7C5CFF",
                        Notes =
                        [
                            N("Welcome to NoteHawk", 0.01, ["notehawk"], new Doc()
                                .P("NoteHawk keeps your notes in notebooks, with sections across the top and pages down the side, like a binder with tabbed dividers.")
                                .H("Try it")
                                .Todo("Click New note in the sidebar (or press Ctrl+N)")
                                .Todo("Type a title, then write in the page. It saves by itself")
                                .Todo("Use the toolbar for bold, lists, checklists, headings and colors")
                                .Todo("Click a checkbox like this one to tick it off")
                                .Todo("Right-click a notebook, section or note to rename or delete it")
                                .H("Good to know")
                                .Bullet("Every checklist line shows up on the Tasks page")
                                .Bullet("Search (Ctrl+F) looks through every title, page and tag")
                                .Bullet("These starter notes are yours to edit or delete")
                                .Callout("Notes save on this PC automatically. To keep them the same on every PC and share notebooks, connect your own NoteHawk Server in Settings › Sync & sharing."),
                                pinned: true),
                        ],
                    },
                ],
            },
            new()
            {
                Name = "Personal", Color = "#D45EAE", Created = Ago(300),
                Sections =
                [
                    new()
                    {
                        Name = "Journal", Color = "#D45EAE",
                        Notes =
                        [
                            N("Weekend ideas", 30, ["ideas"], new Doc()
                                .P("If the weather holds, hike the river trail. Otherwise the science museum.")
                                .Bullet("Pack lunch")
                                .Bullet("Charge the camera")),
                        ],
                    },
                    new()
                    {
                        Name = "Recipes", Color = "#F2A93B",
                        Notes =
                        [
                            N("Grandma's stuffing", 70, ["recipes", "family"], new Doc()
                                .H("Ingredients")
                                .Bullet("1 pan cornbread, crumbled")
                                .Bullet("2 stalks celery, 1 onion")
                                .Bullet("Fresh sage, butter, broth")
                                .H("Steps")
                                .P("Soften the celery and onion in butter, fold everything together, moisten with broth and bake at 350° for 40 minutes.")),
                        ],
                    },
                ],
            },
            new()
            {
                Name = "Work", Color = "#3FA7D6", Created = Ago(200),
                Sections =
                [
                    new()
                    {
                        Name = "Meeting notes", Color = "#2EB67D",
                        Notes =
                        [
                            N("Weekly planning", 20, ["meetings"], new Doc()
                                .H("Agenda")
                                .Bullet("Project updates")
                                .Bullet("Next release")
                                .H("Action items")
                                .Todo("Send the summary to the team")
                                .Done("Book the room for next week")),
                        ],
                    },
                    new()
                    {
                        Name = "Projects", Color = "#3FA7D6",
                        Notes =
                        [
                            N("Project ideas", 48, ["ideas", "projects"], new Doc()
                                .P("A place to collect ideas before they turn into plans.")
                                .Todo("Write down three ideas")
                                .Callout("Keep it simple. Opening a note should feel instant.")),
                        ],
                    },
                ],
            },
        ];
    }

    /// <summary>Builds a FlowDocument (as XAML) and its plain text at the same time.</summary>
    public sealed class Doc
    {
        private readonly StringBuilder _xaml = new();
        private readonly StringBuilder _text = new();
        private bool _inList;
        private string _listStyle = "";

        private static string E(string s) => SecurityElement.Escape(s) ?? "";

        private Doc Block(string xaml, string text)
        {
            EndList();
            _xaml.Append(xaml);
            _text.Append(text).Append('\n');
            return this;
        }

        private void EndList()
        {
            if (!_inList) return;
            _xaml.Append("</List>");
            _inList = false;
            _listStyle = "";
        }

        public Doc P(string text) => Block($"<Paragraph>{E(text)}</Paragraph>", text);

        public Doc H(string text) => Block($"<Paragraph FontSize=\"20\" FontWeight=\"Bold\" Margin=\"0,14,0,4\">{E(text)}</Paragraph>", text);

        public Doc Todo(string text) => Block($"<Paragraph Margin=\"0,2,0,2\">{NoteFormat.Open} {E(text)}</Paragraph>", $"{NoteFormat.Open} {text}");

        public Doc Done(string text) => Block($"<Paragraph Margin=\"0,2,0,2\">{NoteFormat.Done} {E(text)}</Paragraph>", $"{NoteFormat.Done} {text}");

        public Doc Callout(string text) => Block($"<Paragraph Background=\"#33F5B95A\" Padding=\"12,8,12,8\" Margin=\"0,12,0,8\">{E(text)}</Paragraph>", text);

        public Doc Bullet(string text) => Item("Disc", text);

        public Doc Number(string text) => Item("Decimal", text);

        private Doc Item(string marker, string text)
        {
            if (_inList && _listStyle != marker) EndList();
            if (!_inList) { _xaml.Append($"<List MarkerStyle=\"{marker}\" Margin=\"0,2,0,2\">"); _inList = true; _listStyle = marker; }
            _xaml.Append($"<ListItem><Paragraph Margin=\"0,1,0,1\">{E(text)}</Paragraph></ListItem>");
            _text.Append(text).Append('\n');
            return this;
        }

        /// <summary>"Label: value" with the label in bold.</summary>
        public Doc Field(string label, string value = "") =>
            Block($"<Paragraph Margin=\"0,2,0,2\"><Bold>{E(label)}:</Bold> {E(value)}</Paragraph>", $"{label}: {value}");

        /// <summary>A smaller grey line (instructions inside templates).</summary>
        public Doc Hint(string text) =>
            Block($"<Paragraph Foreground=\"#FF8A8798\" FontStyle=\"Italic\" Margin=\"0,0,0,6\">{E(text)}</Paragraph>", text);

        public Doc Blank() => Block("<Paragraph />", "");

        public string Xaml
        {
            get
            {
                EndList();
                return "<FlowDocument xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">" + _xaml + "</FlowDocument>";
            }
        }

        public string Text => _text.ToString().TrimEnd('\n');
    }
}
