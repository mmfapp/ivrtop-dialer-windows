namespace IVRTOP.Dialer.Security;

/// <summary>
/// Per-user data locations (%LOCALAPPDATA%\IVRTOP\Dialer). Works identically for MSIX (virtualized
/// to the package's LocalState) and the EXE/Velopack install. Nothing is written under Program Files.
/// </summary>
public static class AppPaths
{
    public static string Root { get; } = Ensure(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IVRTOP", "Dialer"));
    public static string Database => Path.Combine(Root, "dialer.db");
    public static string Settings => Path.Combine(Root, "settings.json");
    public static string Secrets { get; } = Ensure(Path.Combine(Root, "secrets"));
    public static string Logs { get; } = Ensure(Path.Combine(Root, "logs"));
    public static string Photos { get; } = Ensure(Path.Combine(Root, "photos"));
    public static string Recordings { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "IVRTOP Recordings");

    private static string Ensure(string p) { Directory.CreateDirectory(p); return p; }

    /// <summary>Deletes ALL user data (accounts, secrets, history, logs). Used by "Delete my data" and uninstall-with-purge.</summary>
    public static void PurgeAll()
    {
        if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
    }
}
