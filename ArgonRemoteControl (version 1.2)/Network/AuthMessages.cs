namespace ArgonRemoteControl.Network;

// Идентификатор и имя клиента передаются внутри уже установленного TLS-соединения.
public sealed class AuthRequest
{
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
}

public sealed class PairingStartMessage
{
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public byte[] ClientNonce { get; set; } = Array.Empty<byte>();
}

public sealed class PairingDecisionMessage
{
    public bool Accepted { get; set; }
}

public sealed class PairingResultMessage
{
    public bool Accepted { get; set; }
    public string Error { get; set; } = "";
}

public sealed class StreamStatusMessage
{
    public bool IsStreaming { get; set; }
    public string Error { get; set; } = "";
}
