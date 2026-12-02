using System.Reflection;
using System.Windows;
using Microsoft.Win32;
using NoteHawk.Services;

namespace NoteHawk;

public partial class App : Application
{
    public static AppSettings Settings { get; private set; } = new();

    private static Mutex? _single;
    private static EventWaitHandle? _showSignal;

    /// <summary>True when the dark palette is currently applied.</summary>
    public static bool IsDark { get; private set; }

    /// <summary>Raised after the light/dark palette has been swapped.</summary>
    public static event EventHandler? ThemeChanged;

    /// <summary>Optional first page from the command line: <c>NoteHawk.exe --page notes</c>.</summary>
    public static string? StartPage { get; private set; }

    /// <summary>A notehawk://open?note=…&amp;item=… link to open once the window is up (from TaskHawk's Open note).</summary>
    public static string? StartLink { get; private set; }

    private static string HandoffFile => System.IO.Path.Combine(System.IO.Path.GetTempPath(), "NoteHawk-open-link.txt");

    /// <summary>"0.1.0", from the &lt;Version&gt; in the .csproj (set by build.ps1 / CI).</summary>
    public static string VersionText { get; } = GetVersion();

    private static string GetVersion()
    {
        var info = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(info)) return Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
        int plus = info.IndexOf('+');
        return plus > 0 ? info[..plus] : info;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        for (int i = 0; i + 1 < e.Args.Length; i++)
        {
            if (e.Args[i] == "--self-test") SelfTest.OutputFile = e.Args[i + 1];
            if (e.Args[i] == "--screenshots") Screenshots.OutputFolder = e.Args[i + 1];
            if (e.Args[i] == "--page") StartPage = e.Args[i + 1].ToLowerInvariant();
        }
        StartLink = e.Args.FirstOrDefault(a => a.StartsWith("notehawk:", StringComparison.OrdinalIgnoreCase));

        // One NoteHawk at a time: a second launch brings the running one to the front.
        if (!SelfTest.IsRunning && !Screenshots.IsRunning)
        {
            _single = new Mutex(true, @"Local\NoteHawk.SingleInstance", out bool first);
            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\NoteHawk.Show");
            if (!first)
            {
                if (StartLink != null) try { System.IO.File.WriteAllText(HandoffFile, StartLink); } catch { }
                _showSignal.Set();
                Shutdown();
                return;
            }
            var listener = new Thread(() =>
            {
                while (_showSignal.WaitOne())
                    Current.Dispatcher.BeginInvoke(() =>
                    {
                        NoteHawk.MainWindow.Instance?.BringToFront();
                        try
                        {
                            if (System.IO.File.Exists(HandoffFile))
                            {
                                var link = System.IO.File.ReadAllText(HandoffFile);
                                System.IO.File.Delete(HandoffFile);
                                OpenLink(link);
                            }
                        }
                        catch { }
                    });
            }) { IsBackground = true, Name = "NoteHawk show listener" };
            listener.Start();
        }

        // Automated test runs work in a fresh temporary folder so they never touch real notes.
        if (SelfTest.IsRunning || Screenshots.IsRunning)
        {
            AppSettings.Root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"NoteHawk-test-{Environment.ProcessId}");
            try { if (System.IO.Directory.Exists(AppSettings.Root)) System.IO.Directory.Delete(AppSettings.Root, true); } catch { /* fresh enough */ }
        }
        Settings = AppSettings.Load();
        NoteStore.Load();
        ApplyTheme(Settings.Theme);

        // Last-resort safety net: report unexpected errors instead of closing the app.
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            if (SelfTest.IsRunning) { SelfTest.RecordUnhandled(args.Exception); return; }
            MessageBox.Show("Something went wrong.\n\n" + args.Exception.Message, "NoteHawk", MessageBoxButton.OK, MessageBoxImage.Warning);
        };

        // Follow Windows when the user picked "Match Windows".
        SystemEvents.UserPreferenceChanged += (_, args) =>
        {
            if (args.Category == UserPreferenceCategory.General && Settings.Theme == AppTheme.System)
                Current.Dispatcher.Invoke(() => ApplyTheme(AppTheme.System));
        };

        base.OnStartup(e);
        var window = new MainWindow();
        MainWindow = window;
        window.Show();

        if (!SelfTest.IsRunning && !Screenshots.IsRunning) RegisterLinks();
        TaskHawkLink.Start();
        if (StartLink != null) window.Dispatcher.BeginInvoke(() => OpenLink(StartLink), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    /// <summary>notehawk:// links (TaskHawk's Open note button) open NoteHawk. Per user, no administrator needed.</summary>
    private static void RegisterLinks()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\notehawk");
            key.SetValue("", "URL:NoteHawk");
            key.SetValue("URL Protocol", "");
            using var icon = key.CreateSubKey("DefaultIcon");
            icon.SetValue("", $"\"{exe}\",0");
            using var cmd = key.CreateSubKey(@"shell\open\command");
            var want = $"\"{exe}\" \"%1\"";
            if (cmd.GetValue("") as string != want) cmd.SetValue("", want);
        }
        catch { /* links from TaskHawk just won't open NoteHawk */ }
    }

    /// <summary>Opens the page (and item) a notehawk://open?note=…&amp;item=… link points to.</summary>
    public static void OpenLink(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || !uri.Scheme.Equals("notehawk", StringComparison.OrdinalIgnoreCase)) return;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        if (!Guid.TryParse(query["note"], out var id)) return;
        var note = NoteStore.AllNotes.Select(x => x.Note).FirstOrDefault(n => n.Id == id);
        if (note == null) { Toaster.Show("That page isn't in NoteHawk any more."); return; }
        var w = NoteHawk.MainWindow.Instance;
        if (w == null) return;
        w.BringToFront();
        w.OpenNote(note);
        if (query["item"] is { Length: > 0 } item)
            w.Dispatcher.BeginInvoke(() => TaskHawkLink.OpenEditor(note)?.FocusLink(item), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!SelfTest.IsRunning && !Screenshots.IsRunning && NoteStore.HasPendingSave) NoteStore.SaveNow();
        try { _single?.ReleaseMutex(); } catch (ApplicationException) { /* not owned */ }
        base.OnExit(e);
    }

    /// <summary>Apply "System", "Light" or "Dark".</summary>
    public static void ApplyTheme(string mode)
    {
        bool dark = mode switch
        {
            AppTheme.Dark => true,
            AppTheme.Light => false,
            _ => SystemTheme.WindowsAppsUseDarkMode(),
        };
        IsDark = dark;
        Current.Resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = new Uri(dark ? "pack://application:,,,/Themes/Dark.xaml" : "pack://application:,,,/Themes/Light.xaml", UriKind.Absolute),
        };
        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void SetThemePreference(string mode)
    {
        Settings.Theme = mode;
        Settings.Save();
        ApplyTheme(mode);
    }
}
