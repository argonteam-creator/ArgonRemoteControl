using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using ArgonRemoteControl.Network;

namespace ArgonRemoteControl.Models;

public sealed class ClientInfo : INotifyPropertyChanged
{
    private string _name = "Новое устройство";
    private string _ip = "";
    private bool _allowMouse = true;
    private bool _allowKeyboard = true;
    private bool _isOnline;
    private bool _isStreaming;
    private bool _isStreamPending;

    public string DeviceId { get; set; } = "";

    public string Id => string.IsNullOrWhiteSpace(DeviceId) ? Ip : DeviceId;

    public string Ip
    {
        get => _ip;
        set { if (_ip == value) return; _ip = value; OnPropertyChanged(); }
    }

    public string Name
    {
        get => _name;
        set { if (_name == value) return; _name = string.IsNullOrWhiteSpace(value) ? "Устройство" : value.Trim(); OnPropertyChanged(); }
    }

    public bool AllowMouse
    {
        get => _allowMouse;
        set { if (_allowMouse == value) return; _allowMouse = value; OnPropertyChanged(); }
    }

    public bool AllowKeyboard
    {
        get => _allowKeyboard;
        set { if (_allowKeyboard == value) return; _allowKeyboard = value; OnPropertyChanged(); }
    }

    [JsonIgnore]
    public bool IsOnline
    {
        get => _isOnline;
        set { if (_isOnline == value) return; _isOnline = value; OnPropertyChanged(); OnPropertyChanged(nameof(StatusText)); }
    }

    [JsonIgnore]
    public bool IsStreaming
    {
        get => _isStreaming;
        set { if (_isStreaming == value) return; _isStreaming = value; OnPropertyChanged(); OnPropertyChanged(nameof(StreamStatus)); }
    }

    [JsonIgnore]
    public string StatusText => IsOnline ? "В сети" : "Не в сети";

    [JsonIgnore]
    public bool IsStreamPending
    {
        get => _isStreamPending;
        set
        {
            if (_isStreamPending == value) return;
            _isStreamPending = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StreamStatus));
        }
    }

    [JsonIgnore]
    public string StreamStatus => IsStreamPending ? "Ожидание ответа…" : IsStreaming ? "Трансляция" : "";

    [JsonIgnore]
    public TcpConnection? Connection { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
