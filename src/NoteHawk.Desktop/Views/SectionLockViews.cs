using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NoteHawk.Models;
using NoteHawk.Services;

namespace NoteHawk.Views;

/// <summary>Password protect a section (OneNote style).</summary>
public sealed class ProtectSectionDialog : DialogShell
{
    private readonly Section _section;
    private readonly PasswordBox _password = new() { FontSize = 14 };
    private readonly PasswordBox _again = new() { FontSize = 14 };
    private readonly TextBox _hint = new() { FontSize = 14, MaxLength = 80 };

    public ProtectSectionDialog(Section section)
        : base("Password protect section", $"\"{section.Name}\" will need this password to open. Its pages are encrypted on this PC, in backups and on your NoteHawk Server.", allowDelete: false, "Protect section", width: 500)
    {
        _section = section;
        HeaderGlyph = Ic.ShieldLock;
        AddField("Password", _password, required: true);
        AddField("Password again", _again, required: true);
        AddField("Hint (optional)", _hint, "Shown on the locked section. Don't put the password here.");
        var warn = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 4, 0, 6) };
        warn.SetResourceReference(Border.BackgroundProperty, "Brush.SurfaceAlt");
        warn.Child = Ui.Wrap("If you forget the password, nobody can get these pages back, not even with your server. "
            + "While the section is open, its pages show up in search. Pictures and attached files are stored separately and aren't encrypted. "
            + "Pages deleted from a protected section are deleted for good (they don't go to the Trash), and page history isn't kept.", muted: true, size: 12.5, lineHeight: 19);
        Body.Children.Add(warn);
        Loaded += (_, _) => _password.Focus();
    }

    protected override string? TrySave()
    {
        if (_password.Password.Length < 4) return "Use at least 4 characters.";
        return _password.Password != _again.Password ? "The passwords don't match." : null;
    }

    protected override Task<string?>? SaveAsync() => Run();

    private async Task<string?> Run()
    {
        await SectionLocks.ProtectAsync(_section, _password.Password, _hint.Text);
        Toaster.Show($"\"{_section.Name}\" is password protected. Press Ctrl+Alt+L to lock it now.");
        return null;
    }
}

public sealed class ChangeSectionPasswordDialog : DialogShell
{
    private readonly Section _section;
    private readonly PasswordBox _current = new() { FontSize = 14 };
    private readonly PasswordBox _next = new() { FontSize = 14 };
    private readonly PasswordBox _again = new() { FontSize = 14 };
    private readonly TextBox _hint = new() { FontSize = 14, MaxLength = 80 };

    public ChangeSectionPasswordDialog(Section section)
        : base("Change section password", $"For \"{section.Name}\". Your other PCs will use the new password after they sync.", allowDelete: false, "Change password", width: 480)
    {
        _section = section;
        HeaderGlyph = Ic.Key;
        AddField("Current password", _current, required: true);
        AddField("New password", _next, required: true);
        AddField("New password again", _again, required: true);
        _hint.Text = section.Lock?.Hint ?? "";
        AddField("Hint (optional)", _hint);
        Loaded += (_, _) => _current.Focus();
    }

    protected override string? TrySave()
    {
        if (_current.Password.Length == 0) return "Type the current password.";
        if (_next.Password.Length < 4) return "Use at least 4 characters for the new password.";
        return _next.Password != _again.Password ? "The new passwords don't match." : null;
    }

    protected override Task<string?>? SaveAsync() => Run();

    private async Task<string?> Run()
    {
        if (!await SectionLocks.ChangePasswordAsync(_section, _current.Password, _next.Password, _hint.Text)) return "That isn't the current password.";
        Toaster.Show("Section password changed");
        return null;
    }
}

public sealed class RemoveSectionPasswordDialog : DialogShell
{
    private readonly Section _section;
    private readonly PasswordBox _password = new() { FontSize = 14 };

    public RemoveSectionPasswordDialog(Section section)
        : base("Remove password", $"\"{section.Name}\" will open without a password and its pages will be stored like any other section.", allowDelete: false, "Remove password", width: 460)
    {
        _section = section;
        HeaderGlyph = Ic.ShieldLock;
        AddField("Password", _password, required: true);
        Loaded += (_, _) => _password.Focus();
    }

    protected override string? TrySave() => _password.Password.Length == 0 ? "Type the section's password." : null;

    protected override Task<string?>? SaveAsync() => Run();

    private async Task<string?> Run()
    {
        if (!await SectionLocks.RemovePasswordAsync(_section, _password.Password)) return "That isn't the password.";
        Toaster.Show($"Removed the password from \"{_section.Name}\"");
        return null;
    }
}

/// <summary>What a locked section shows instead of its pages: a lock, the hint and a password box.</summary>
public sealed class LockedSectionPanel : Border
{
    private readonly PasswordBox _password = new() { FontSize = 15, MinHeight = 38, Padding = new Thickness(10, 7, 10, 7) };
    private readonly TextBlock _title = new() { FontSize = 20, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _hint = Ui.Wrap("", muted: true, size: 13);
    private readonly TextBlock _error = Ui.Wrap("", size: 13);
    private readonly Button _unlock = new() { Padding = new Thickness(18, 8, 18, 8), Margin = new Thickness(0, 12, 0, 0) };
    private Section? _section;

    public LockedSectionPanel()
    {
        SetResourceReference(BackgroundProperty, "Brush.Paper");
        Visibility = Visibility.Collapsed;
        var card = new StackPanel { Width = 360, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 60) };
        var badge = new Border { Width = 64, Height = 64, CornerRadius = new CornerRadius(20), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 16) };
        badge.SetResourceReference(BackgroundProperty, "Brush.AccentSoft");
        badge.Child = Ui.Icon(Ic.ShieldLock, 28, "Brush.Accent").Also(i => { i.HorizontalAlignment = HorizontalAlignment.Center; i.VerticalAlignment = VerticalAlignment.Center; });
        card.Children.Add(badge);
        card.Children.Add(_title);
        card.Children.Add(Ui.Wrap("This section is password protected. Type its password to see its pages.", muted: true, size: 13.5).Also(t => { t.TextAlignment = TextAlignment.Center; t.Margin = new Thickness(0, 6, 0, 16); }));
        System.Windows.Automation.AutomationProperties.SetName(_password, "Section password");
        _password.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = TryUnlock(); } };
        _password.PasswordChanged += (_, _) => _error.Visibility = Visibility.Collapsed;
        card.Children.Add(_password);
        _hint.Margin = new Thickness(2, 8, 0, 0);
        card.Children.Add(_hint);
        _error.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Danger");
        _error.Margin = new Thickness(2, 8, 0, 0);
        _error.Visibility = Visibility.Collapsed;
        card.Children.Add(_error);
        _unlock.Style = Ui.S("PrimaryButton");
        _unlock.HorizontalAlignment = HorizontalAlignment.Center;
        _unlock.Content = "Unlock";
        _unlock.Click += (_, _) => _ = TryUnlock();
        card.Children.Add(_unlock);
        Child = card;
    }

    public void Show(Section? section)
    {
        bool locked = SectionLocks.IsLocked(section);
        Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        if (!locked) { _section = null; _password.Clear(); return; }
        if (_section != section) { _password.Clear(); _error.Visibility = Visibility.Collapsed; }
        _section = section;
        _title.Text = section!.Name;
        string hint = section.Lock!.Hint;
        _hint.Text = hint.Length > 0 ? "Hint: " + hint : "";
        _hint.Visibility = hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Dispatcher.BeginInvoke(() => { if (IsVisible) _password.Focus(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    public async Task<bool> TryUnlock()
    {
        if (_section == null) return false;
        if (_password.Password.Length == 0) { ShowError("Type the password."); return false; }
        _unlock.IsEnabled = false;
        _unlock.Content = "Unlocking…";
        try
        {
            if (await SectionLocks.UnlockAsync(_section, _password.Password)) { _password.Clear(); return true; }
            ShowError("That password isn't right.");
            _password.SelectAll();
            _password.Focus();
            return false;
        }
        finally
        {
            _unlock.IsEnabled = true;
            _unlock.Content = "Unlock";
        }
    }

    /// <summary>For the self-test.</summary>
    public void Type(string password) => _password.Password = password;

    private void ShowError(string text)
    {
        _error.Text = text;
        _error.Visibility = Visibility.Visible;
    }
}
