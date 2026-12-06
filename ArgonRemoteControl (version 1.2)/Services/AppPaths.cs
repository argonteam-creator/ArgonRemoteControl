namespace ArgonRemoteControl.Services;

public static class AppPaths
{
    public static string DataDirectory { get; } = InitializeDataDirectory();

    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");
    public static string ClientsFile => Path.Combine(DataDirectory, "clients.json");
    public static string ClientConnectionFile => Path.Combine(DataDirectory, "client-connection.json");
    public static string CertificateFile => Path.Combine(DataDirectory, "server-certificate.pfx");

    public static void EnsureDirectory() => Directory.CreateDirectory(DataDirectory);

    private static string InitializeDataDirectory()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var current = Path.Combine(localAppData, "ArgonRemoteControl");
        var legacy = Path.Combine(localAppData, "RemoteControl");

        // Copy old settings and the DPAPI-protected certificate without deleting the old folder.
        try
        {
            if (Directory.Exists(legacy))
            {
                Directory.CreateDirectory(current);
                foreach (var file in Directory.EnumerateFiles(legacy))
                {
                    var destination = Path.Combine(current, Path.GetFileName(file));
                    if (!File.Exists(destination))
                        File.Copy(file, destination, overwrite: false);
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return current;
    }
}
