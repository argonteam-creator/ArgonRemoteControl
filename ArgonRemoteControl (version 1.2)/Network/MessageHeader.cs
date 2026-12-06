namespace ArgonRemoteControl.Network;

public sealed class MessageHeader
{
    public int ProtocolVersion { get; set; } = 2;
    public MessageType Type { get; set; }
    public int DataLength { get; set; }
}
