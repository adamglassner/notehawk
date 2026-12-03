using System.Windows;

namespace NoteHawk.Services;

/// <summary>Shows the little "coming soon" message for every not-yet-built feature.</summary>
public static class Toaster
{
    public static void Show(string message) => MainWindow.Instance?.ShowToast(message);

    /// <summary>A message with a button, like "Moved to the Trash · Undo".</summary>
    public static void Show(string message, string actionLabel, Action action) => MainWindow.Instance?.ShowToast(message, actionLabel, action);

    /// <summary>Uses the sender's Tag (if a string) as the feature name.</summary>
    public static void Soon(object? sender)
    {
        string what = (sender as FrameworkElement)?.Tag as string ?? "This feature";
        Show($"{what} is coming soon.");
    }

    public static void Soon(string what) => Show($"{what} is coming soon.");
}
