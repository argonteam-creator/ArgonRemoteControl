namespace ArgonRemoteControl.Network;

public enum CommandType
{
    Shutdown = 1,
    Restart = 2,
    ClipboardRequest = 3,
    Screenshot = 4,
    StartStream = 5,
    StopStream = 6,
    SetStreamSettings = 7,
    SetClientSettings = 8
}

public sealed class CommandMessage
{
    public CommandType Command { get; set; }
    public int Resolution { get; set; }
    public int Quality { get; set; }
    public int FPS { get; set; }
    public bool AllowMouse { get; set; } = true;
    public bool AllowKeyboard { get; set; } = true;
}
