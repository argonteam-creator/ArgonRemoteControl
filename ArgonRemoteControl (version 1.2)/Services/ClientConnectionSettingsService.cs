using System.Text.Json;

namespace ArgonRemoteControl.Services;

public sealed class ClientConnectionSettings
{
    public string Ip { get; set; } = "";
    public int Port { get; set; } = 5000;
    public string DeviceId { get; set; } = Guid.NewGuid().ToString("N");
    public string DeviceName { get; set; } = Environment.MachineName;

    // Разрешения действуют только в текущем сеансе и по умолчанию выключены.
    [System.Text.Json.Serialization.JsonIgnore] public bool AllowRemoteMouse { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool AllowRemoteKeyboard { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool AllowRemoteScreen { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool AllowRemoteClipboard { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool AllowRemotePowerCommands { get; set; }
}

public static class ClientConnectionSettingsService
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static ClientConnectionSettings Load()
    {
        AppPaths.EnsureDirectory();
        try
        {
            if (File.Exists(AppPaths.ClientConnectionFile))
            {
                var json = File.ReadAllText(AppPaths.ClientConnectionFile);
                var value = JsonSerializer.Deserialize<ClientConnectionSettings>(json, Options);
                if (value is not null)
                {
                    if (string.IsNullOrWhiteSpace(value.DeviceId) || !Guid.TryParse(value.DeviceId, out _))
                        value.DeviceId = Guid.NewGuid().ToString("N");
                    if (string.IsNullOrWhiteSpace(value.DeviceName) || value.DeviceName.Any(char.IsControl))
                        value.DeviceName = Environment.MachineName;
                    if (value.Port is < 1 or > 65535) value.Port = 5000;

                    // Удаляем устаревшие токен и отпечаток из настроек предыдущих версий.
                    if (json.Contains("\"AuthToken\"", StringComparison.OrdinalIgnoreCase) ||
                        json.Contains("\"ServerFingerprint\"", StringComparison.OrdinalIgnoreCase))
                        Save(value);
                    return value;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            try
            {
                if (File.Exists(AppPaths.ClientConnectionFile))
                {
                    var backup = AppPaths.ClientConnectionFile + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                    File.Move(AppPaths.ClientConnectionFile, backup, overwrite: true);
                }
            }
            catch { }
        }

        return new ClientConnectionSettings();
    }

    public static void Save(ClientConnectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        AppPaths.EnsureDirectory();
        var path = AppPaths.ClientConnectionFile;
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        var stored = new ClientConnectionSettings
        {
            Ip = settings.Ip,
            Port = settings.Port,
            DeviceId = settings.DeviceId,
            DeviceName = settings.DeviceName
        };
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(stored, Options));
            if (File.Exists(path)) File.Move(temp, path, true); else File.Move(temp, path);
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
    }
}
