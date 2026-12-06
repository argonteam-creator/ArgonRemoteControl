namespace ArgonRemoteControl.Models;

public sealed class AppSettings
{
    public bool AutoIp { get; set; } = true;
    public string IpAddress { get; set; } = "";
    public string SelectedAdapterId { get; set; } = "";
    public int Port { get; set; } = 5000;
    public int StreamResolution { get; set; } = 1280;
    public int StreamQuality { get; set; } = 50;
    public int FPS { get; set; } = 10;

    public void Normalize()
    {
        if (Port is < 1 or > 65535) Port = 5000;
        if (StreamResolution is < 320 or > 2560) StreamResolution = 1280;
        if (StreamQuality is < 10 or > 90) StreamQuality = 50;
        if (FPS is < 1 or > 60) FPS = 10;
        IpAddress ??= "";
        SelectedAdapterId ??= "";
    }
}
