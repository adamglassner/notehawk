using System.Globalization;
using System.Windows.Input;

namespace NoteHawk.Services;

/// <summary>One keyboard shortcut. App-wide ones can be changed in Settings; editing ones are fixed.</summary>
public sealed record ShortcutDef(string Id, string Group, string Label, string Keys, bool Changeable = true);

/// <summary>Every keyboard shortcut, and the keys you picked for the ones you changed.</summary>
public static class Shortcuts
{
    public static readonly List<ShortcutDef> All =
    [
        new("new-note", "App", "New note", "Ctrl+N"),
        new("new-from-template", "App", "New page from a template", "Ctrl+Shift+N"),
        new("clip", "App", "Clip a web page", "Ctrl+Shift+W", true),
        new("search", "App", "Search all notes", "Ctrl+F"),
        new("journal", "App", "Today's journal", "Ctrl+Shift+J"),
        new("calendar", "App", "Calendar", "Ctrl+Shift+C"),
        new("settings", "App", "Settings", "Ctrl+OemComma"),
        new("shortcuts", "App", "Keyboard shortcuts", "Ctrl+OemQuestion"),
        new("sync", "App", "Sync now", "F5"),
        new("lock", "App", "Lock all password-protected sections", "Ctrl+Alt+L"),
        new("find", "Page", "Find and replace in the page", "Ctrl+H"),
        new("print", "Page", "Print", "Ctrl+P"),
        new("history", "Page", "Page history", "Ctrl+Shift+H"),
        new("remind", "Page", "Remind me", "Ctrl+Shift+R"),
        new("comment", "Page", "Comment on what's selected", "Ctrl+Alt+M"),

        new("undo", "Editing", "Undo", "Ctrl+Z", false),
        new("redo", "Editing", "Redo", "Ctrl+Y", false),
        new("bold", "Editing", "Bold", "Ctrl+B", false),
        new("italic", "Editing", "Italic", "Ctrl+I", false),
        new("underline", "Editing", "Underline", "Ctrl+U", false),
        new("link", "Editing", "Link to a page or web address", "Ctrl+K", false),
        new("wiki", "Editing", "Link by typing [[Page name]]", "[[ ]]", false),
        new("align-left", "Editing", "Align left", "Ctrl+L", false),
        new("align-center", "Editing", "Center", "Ctrl+E", false),
        new("align-right", "Editing", "Align right", "Ctrl+R", false),
        new("justify", "Editing", "Justify", "Ctrl+J", false),
        new("indent", "Editing", "Indent / outdent a list item", "Tab / Shift+Tab", false),
        new("table-next", "Tables", "Next cell (adds a row at the end)", "Tab", false),
        new("table-prev", "Tables", "Previous cell", "Shift+Tab", false),
        new("pic-delete", "Pictures", "Remove the selected picture", "Delete", false),
        new("pic-size", "Pictures", "Make it larger / smaller", "+ / −", false),
        new("title-body", "Pages", "From the title to the page", "Enter", false),
        new("pick-one", "Page list", "Select several pages", "Ctrl+click", false),
        new("pick-range", "Page list", "Select a run of pages", "Shift+click", false),
        new("pick-all", "Page list", "Select every page in the list", "Ctrl+A", false),
        new("pick-delete", "Page list", "Move the selected pages to the Trash", "Delete", false),
        new("pick-clear", "Page list", "Stop selecting", "Esc", false),
    ];

    public static ShortcutDef? Find(string id) => All.FirstOrDefault(s => s.Id == id);

    /// <summary>The keys for a shortcut now (yours if you changed it).</summary>
    public static string KeysFor(string id) =>
        App.Settings.Shortcuts.TryGetValue(id, out var k) ? k : Find(id)?.Keys ?? "";

    private static readonly KeyGestureConverter Converter = new();

    public static KeyGesture? Parse(string keys)
    {
        if (string.IsNullOrWhiteSpace(keys)) return null;
        try { return Converter.ConvertFromInvariantString(keys) as KeyGesture; }
        catch { return null; }
    }

    /// <summary>"Ctrl+OemComma" → "Ctrl+,".</summary>
    public static string Display(string keys)
    {
        var g = Parse(keys);
        if (g == null) return keys;
        var parts = new List<string>();
        if (g.Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (g.Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (g.Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        parts.Add(KeyName(g.Key));
        return string.Join("+", parts);
    }

    public static string KeyName(Key k) => k switch
    {
        Key.OemComma => ",", Key.OemPeriod => ".", Key.OemQuestion => "/", Key.OemPlus => "=", Key.OemMinus => "-",
        Key.OemSemicolon => ";", Key.OemQuotes => "'", Key.OemOpenBrackets => "[", Key.OemCloseBrackets => "]",
        Key.OemPipe => "\\", Key.OemTilde => "`", Key.Return => "Enter", Key.Back => "Backspace",
        >= Key.D0 and <= Key.D9 => ((int)(k - Key.D0)).ToString(CultureInfo.InvariantCulture),
        _ => k.ToString(),
    };

    /// <summary>The shortcut (changeable ones only) these key presses are, or null.</summary>
    public static string? Match(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        foreach (var s in All.Where(s => s.Changeable))
            if (Parse(KeysFor(s.Id)) is { } g && g.Key == key && g.Modifiers == mods) return s.Id;
        return null;
    }

    /// <summary>Turns key presses into keys text ("Ctrl+Shift+J"), or null if they can't be a shortcut.</summary>
    public static string? FromPress(Key key, ModifierKeys mods)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System) return null;
        bool function = key is >= Key.F1 and <= Key.F24;
        if (!function && (mods & (ModifierKeys.Control | ModifierKeys.Alt)) == 0) return null; // letters alone would type text
        try
        {
            var g = new KeyGesture(key, mods);
            return (string?)Converter.ConvertToInvariantString(g);
        }
        catch { return null; }
    }

    /// <summary>Which other shortcut already uses these keys.</summary>
    public static ShortcutDef? UsedBy(string keys, string exceptId) =>
        All.FirstOrDefault(s => s.Id != exceptId && Display(s.Changeable ? KeysFor(s.Id) : s.Keys) == Display(keys));

    public static void Set(string id, string? keys)
    {
        if (keys == null || keys == Find(id)?.Keys) App.Settings.Shortcuts.Remove(id);
        else App.Settings.Shortcuts[id] = keys;
        App.Settings.Save();
    }

    public static void ResetAll()
    {
        App.Settings.Shortcuts.Clear();
        App.Settings.Save();
    }
}
