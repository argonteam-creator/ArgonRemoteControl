using ArgonRemoteControl.Models;
using ArgonRemoteControl.Utils;

namespace ArgonRemoteControl.ViewModels;

public sealed class ClientSettingsViewModel : ViewModelBase
{
    private readonly ClientInfo _client;
    private string _name = "";
    private bool _allowMouse;
    private bool _allowKeyboard;

    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public bool AllowMouse { get => _allowMouse; set => SetProperty(ref _allowMouse, value); }
    public bool AllowKeyboard { get => _allowKeyboard; set => SetProperty(ref _allowKeyboard, value); }
    public Action? CloseAction { get; set; }
    public event Action? Saved;

    public RelayCommand SaveCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand ResetCommand { get; }

    public ClientSettingsViewModel(ClientInfo client)
    {
        _client = client;
        _name = client.Name;
        _allowMouse = client.AllowMouse;
        _allowKeyboard = client.AllowKeyboard;
        SaveCommand = new RelayCommand(Save);
        CancelCommand = new RelayCommand(() => CloseAction?.Invoke());
        ResetCommand = new RelayCommand(Reset);
    }

    private void Save()
    {
        _client.Name = Name;
        _client.AllowMouse = AllowMouse;
        _client.AllowKeyboard = AllowKeyboard;
        Saved?.Invoke();
        CloseAction?.Invoke();
    }

    private void Reset()
    {
        Name = "Новое устройство";
        AllowMouse = true;
        AllowKeyboard = true;
    }
}
