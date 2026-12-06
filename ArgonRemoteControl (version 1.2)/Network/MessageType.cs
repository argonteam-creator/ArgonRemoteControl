namespace ArgonRemoteControl.Network;

public enum MessageType
{
    PairingStart = 1,
    PairingDecision = 2,
    PairingResult = 3,
    Command = 4,
    Input = 5,
    Screenshot = 6,
    Frame = 7,
    Clipboard = 8,
    Disconnect = 9,
    StreamStatus = 10
}
