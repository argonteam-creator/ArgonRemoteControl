using System.Text.Json;
using ArgonRemoteControl.Models;

namespace ArgonRemoteControl.Services;

public static class ClientStorageService
{
    private static readonly object Sync = new();
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static List<ClientInfo> Load()
    {
        lock (Sync)
        {
            AppPaths.EnsureDirectory();
            if (!File.Exists(AppPaths.ClientsFile)) return new List<ClientInfo>();
            try
            {
                var loaded = JsonSerializer.Deserialize<List<ClientInfo>>(File.ReadAllText(AppPaths.ClientsFile), Options)
                    ?? new List<ClientInfo>();
                return loaded.Where(c => c is not null).Select(c =>
                {
                    c!.DeviceId ??= string.Empty;
                    c.Ip ??= string.Empty;
                    c.Name = string.IsNullOrWhiteSpace(c.Name) ? "Новое устройство" : c.Name;
                    return c;
                }).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                try
                {
                    File.Move(AppPaths.ClientsFile, AppPaths.ClientsFile + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"), true);
                }
                catch { }
                return new List<ClientInfo>();
            }
        }
    }

    public static void Save(IEnumerable<ClientInfo> clients)
    {
        ArgumentNullException.ThrowIfNull(clients);
        lock (Sync)
        {
            AppPaths.EnsureDirectory();
            var serializable = clients.Select(c => new ClientInfo
            {
                DeviceId = c.DeviceId,
                Ip = c.Ip,
                Name = c.Name,
                AllowMouse = c.AllowMouse,
                AllowKeyboard = c.AllowKeyboard
            }).ToList();
            var path = AppPaths.ClientsFile;
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(serializable, Options));
            if (File.Exists(path)) File.Move(temp, path, true); else File.Move(temp, path);
        }
    }
}
