namespace NoteHawk.Server;

/// <summary>
/// Settings that need a restart, from environment variables (NH_*) or appsettings.json ("NoteHawk" section):
/// NH_DATA (data folder), NH_PORT (default 8686), NH_HTTPS_PORT + NH_HTTPS_CERT + NH_HTTPS_CERT_PASSWORD (optional),
/// NH_ADMIN_USERNAME + NH_ADMIN_PASSWORD (create the first admin without the setup page).
/// </summary>
public sealed class ServerConfig
{
    public string DataFolder { get; init; } = "";
    public int Port { get; init; } = 8686;
    public int? HttpsPort { get; init; }
    public string? HttpsCertificate { get; init; }
    public string? HttpsCertificatePassword { get; init; }
    public string? BootstrapAdmin { get; init; }
    public string? BootstrapPassword { get; init; }
    public bool InContainer { get; init; }
    public bool AsService { get; init; }

    public static ServerConfig From(IConfiguration c)
    {
        string? Get(string env, string key) => Environment.GetEnvironmentVariable(env) is { Length: > 0 } v ? v : c[$"NoteHawk:{key}"];
        bool container = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";
        string data = Get("NH_DATA", "DataFolder") ?? (container ? "/data" : System.IO.Path.Combine(AppContext.BaseDirectory, "data"));
        return new ServerConfig
        {
            DataFolder = System.IO.Path.IsPathRooted(data) ? data : System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, data)),
            Port = int.TryParse(Get("NH_PORT", "Port"), out int p) ? p : 8686,
            HttpsPort = int.TryParse(Get("NH_HTTPS_PORT", "HttpsPort"), out int hp) ? hp : null,
            HttpsCertificate = Get("NH_HTTPS_CERT", "HttpsCertificate"),
            HttpsCertificatePassword = Get("NH_HTTPS_CERT_PASSWORD", "HttpsCertificatePassword"),
            BootstrapAdmin = Get("NH_ADMIN_USERNAME", "AdminUsername"),
            BootstrapPassword = Get("NH_ADMIN_PASSWORD", "AdminPassword"),
            InContainer = container,
            AsService = Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService()
                        || Microsoft.Extensions.Hosting.Systemd.SystemdHelpers.IsSystemdService(),
        };
    }

    public string HowItRuns => InContainer ? "Docker" : AsService ? (OperatingSystem.IsWindows() ? "Windows service" : "systemd service") : "Standalone";
}
