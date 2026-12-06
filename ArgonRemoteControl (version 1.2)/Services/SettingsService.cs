using System.Text.Json;
using ArgonRemoteControl.Models;

namespace ArgonRemoteControl.Services;

public static class SettingsService
{
    private static readonly object Sync = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static AppSettings _current = LoadCore();

    public static AppSettings Current
    {
        get { lock (Sync) return _current; }
    }

    public static AppSettings Load()
    {
        lock (Sync)
        {
            _current = LoadCore();
            return _current;
        }
    }

    public static void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Normalize();
        lock (Sync)
        {
            AppPaths.EnsureDirectory();
            WriteAtomically(AppPaths.SettingsFile, JsonSerializer.Serialize(settings, JsonOptions));
            _current = settings;
        }
    }

    public static void Reset() => Save(new AppSettings());

    private static AppSettings LoadCore()
    {
        AppPaths.EnsureDirectory();
        AppSettings settings;
        var rewriteLegacySettings = false;
        try
        {
            if (!File.Exists(AppPaths.SettingsFile))
            {
                settings = new AppSettings();
                settings.Normalize();
                WriteAtomically(AppPaths.SettingsFile, JsonSerializer.Serialize(settings, JsonOptions));
                return settings;
            }

            var json = File.ReadAllText(AppPaths.SettingsFile);
            rewriteLegacySettings = json.Contains("\"AuthToken\"", StringComparison.OrdinalIgnoreCase);
            settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            try
            {
                if (File.Exists(AppPaths.SettingsFile))
                {
                    var corrupt = AppPaths.SettingsFile + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                    File.Move(AppPaths.SettingsFile, corrupt, overwrite: true);
                }
            }
            catch { }
            settings = new AppSettings();
        }

        settings.Normalize();
        if (rewriteLegacySettings)
            WriteAtomically(AppPaths.SettingsFile, JsonSerializer.Serialize(settings, JsonOptions));
        return settings;
    }

    private static void WriteAtomically(string path, string content)
    {
        var tempPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(tempPath, content);
            if (File.Exists(path)) File.Move(tempPath, path, overwrite: true);
            else File.Move(tempPath, path);
        }
        finally { try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { } }
    }
}
