namespace ArgonRemoteControl.Models;

public sealed class InputMessage
{
    public string Type { get; set; } = ""; // mouse, keyboard, text
    public double X { get; set; }
    public double Y { get; set; }
    public string MouseAction { get; set; } = "";
    public int WheelDelta { get; set; }
    public int KeyCode { get; set; }
    public int ScanCode { get; set; }
    public string KeyAction { get; set; } = "";
    public string? Text { get; set; }
}
