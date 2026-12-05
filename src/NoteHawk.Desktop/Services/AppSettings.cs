using System.IO;
using System.Text.Json;

namespace NoteHawk.Services;

public static class AppTheme
{
    public const string System = "System";
    public const string Light = "Light";
    public const string Dark = "Dark";
}

public static class TaskHawkModes
{
    public const string Off = "off";
    public const string Picked = "picked";
    public const string Every = "every";
}

/// <summary>Per-user preferences saved to %AppData%\NoteHawk\settings.json.</summary>
public sealed class AppSettings
{
    public string Theme { get; set; } = AppTheme.System;

    // Window position and size, restored on the next start.
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }

    /// <summary>How the note list is sorted: edited, created, oldest or title.</summary>
    public string NoteSort { get; set; } = "edited";

    /// <summary>Whether the page outline panel is open.</summary>
    public bool ShowOutline { get; set; }
    public bool ShowComments { get; set; }
    public bool ShowResolvedComments { get; set; }

    /// <summary>Sidebar groups the user folded up ("favorites", "searches", "stack:Work"…).</summary>
    public List<string> CollapsedSidebar { get; set; } = [];

    public bool IsCollapsed(string key) => CollapsedSidebar.Contains(key, StringComparer.CurrentCultureIgnoreCase);

    public void ToggleCollapsed(string key)
    {
        if (CollapsedSidebar.RemoveAll(k => k.Equals(key, StringComparison.CurrentCultureIgnoreCase)) == 0) CollapsedSidebar.Add(key);
        Save();
    }

    /// <summary>Colors picked in the color picker, newest first (#RRGGBB).</summary>
    public List<string> RecentColors { get; set; } = [];

    public void AddRecentColor(string hex)
    {
        RecentColors.RemoveAll(c => string.Equals(c, hex, StringComparison.OrdinalIgnoreCase));
        RecentColors.Insert(0, hex.ToUpperInvariant());
        if (RecentColors.Count > 12) RecentColors.RemoveRange(12, RecentColors.Count - 12);
        Save();
    }

    // ----- TaskHawk linking (0.4) -----
    /// <summary>off, picked (only the items I pick) or every (every checklist item).</summary>
    public string TaskHawkMode { get; set; } = TaskHawkModes.Off;
    public string? TaskHawkToken { get; set; }
    /// <summary>Where new pages' tasks go in "every item" mode ("" = TaskHawk's Tasks).</summary>
    public string TaskHawkListId { get; set; } = "";
    public string TaskHawkListName { get; set; } = "Tasks";
    public bool TaskHawkAutoStart { get; set; } = true;
    /// <summary>Linked tasks to delete or let go of, waiting for TaskHawk (link id → delete the task?).</summary>
    public Dictionary<string, bool> TaskHawkPending { get; set; } = [];

    // ----- Page style (0.7) -----
    public string EditorFont { get; set; } = "Segoe UI";
    public double EditorFontSize { get; set; } = 15;
    /// <summary>compact, normal or relaxed.</summary>
    public string LineSpacing { get; set; } = "normal";
    /// <summary>normal, wide or full.</summary>
    public string PageWidth { get; set; } = "normal";
    /// <summary>plain, lined or grid (like OneNote's rule lines).</summary>
    public string PagePaper { get; set; } = "plain";
    public bool SpellCheck { get; set; } = true;

    // ----- Keyboard shortcuts (0.7): shortcut id → keys, only for the ones you changed -----
    public Dictionary<string, string> Shortcuts { get; set; } = [];

    // ----- Backups (0.7) -----
    public bool AutoBackup { get; set; } = true;
    public int BackupsToKeep { get; set; } = 14;
    public DateTime? LastBackup { get; set; }

    // ----- Password-protected sections (0.7, like OneNote) -----
    /// <summary>Lock protected sections after this many minutes without working in them (0 = only when I lock them).</summary>
    public int SectionLockMinutes { get; set; } = 10;
    /// <summary>Lock a protected section as soon as I go to another section.</summary>
    public bool LockOnLeave { get; set; }

    /// <summary>Days things stay in the Trash before they are deleted for good (0 = keep until I empty it).</summary>
    public int TrashDays { get; set; } = 30;

    /// <summary>Show reminder pop-ups for pages (the bell on a page).</summary>
    public bool Reminders { get; set; } = true;

    /// <summary>The calendar view last used: month, week or day.</summary>
    public string CalendarView { get; set; } = "month";

    /// <summary>The NoteHawk data folder (settings, notes, scratch pad). Automated test runs use a temporary folder.</summary>
    public static string Root { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NoteHawk");
    private static string FilePath => Path.Combine(Root, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch
        {
            // Corrupt or unreadable settings fall back to defaults.
        }
        return new AppSettings();
    }

    public void Save()
    {
        if (SelfTest.IsRunning || Screenshots.IsRunning) return; // automated runs never touch real settings
        try
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Settings are a convenience; never crash over them.
        }
    }
}
