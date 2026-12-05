using System.Windows;

namespace NoteHawk.Services;

/// <summary>Short messages at the bottom of the window, sometimes with a button (like Undo).</summary>
public static class Toaster
{
    public static void Show(string message) => MainWindow.Instance?.ShowToast(message);

    /// <summary>A message with a button, like "Moved to the Trash · Undo".</summary>
    public static void Show(string message, string actionLabel, Action action) => MainWindow.Instance?.ShowToast(message, actionLabel, action);
}
