using System.Net;
using ArgonRemoteControl.Models;
using ArgonRemoteControl.Services;
using ArgonRemoteControl.Utils;

namespace ArgonRemoteControl.ViewModels;

public sealed class ServerSettingsViewModel : ViewModelBase
{
    private bool _autoIp = true;
    private string _ipAddress = "";
    private string _port = "5000";
    private string _streamResolution = "1280";
    private double _streamQuality = 50;
    private double _fps = 10;
    private string? _ipError;
    private string? _portError;
    private string? _resolutionError;
    private string? _saveError;
    private NetworkAdapterInfo? _selectedAdapter;
    private List<NetworkAdapterInfo> _adapters = new();

    public bool AutoIp
    {
        get => _autoIp;
        set
        {
            if (!SetProperty(ref _autoIp, value)) return;
            OnPropertyChanged(nameof(IsManualIp));
            if (value && SelectedAdapter is not null) IpAddress = SelectedAdapter.Ip;
        }
    }

    public bool IsManualIp
    {
        get => !AutoIp;
        set => AutoIp = !value;
    }
    public string IpAddress { get => _ipAddress; set { SetProperty(ref _ipAddress, value); IpError = null; } }
    public string Port { get => _port; set { SetProperty(ref _port, value); PortError = null; } }
    public string StreamResolution
    {
        get => _streamResolution;
        set
        {
            if (SetProperty(ref _streamResolution, value)) ResolutionError = null;
        }
    }
    public double StreamQuality { get => _streamQuality; set => SetProperty(ref _streamQuality, Math.Clamp(value, 10, 90)); }
    public double FPS { get => _fps; set => SetProperty(ref _fps, Math.Clamp(value, 1, 60)); }
    public List<NetworkAdapterInfo> Adapters { get => _adapters; private set => SetProperty(ref _adapters, value); }
    public NetworkAdapterInfo? SelectedAdapter
    {
        get => _selectedAdapter;
        set
        {
            if (!SetProperty(ref _selectedAdapter, value)) return;
            if (AutoIp && value is not null) IpAddress = value.Ip;
        }
    }
    public string? IpError { get => _ipError; private set => SetProperty(ref _ipError, value); }
    public string? PortError { get => _portError; private set => SetProperty(ref _portError, value); }
    public string? ResolutionError { get => _resolutionError; private set => SetProperty(ref _resolutionError, value); }
    public string? SaveError { get => _saveError; private set => SetProperty(ref _saveError, value); }

    public Action? CloseAction { get; set; }
    public event Action<AppSettings>? SettingsSaved;
    public RelayCommand SaveCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand ResetCommand { get; }

    public ServerSettingsViewModel()
    {
        SaveCommand = new RelayCommand(Save);
        CancelCommand = new RelayCommand(() => CloseAction?.Invoke());
        ResetCommand = new RelayCommand(Reset);
        LoadFrom(SettingsService.Current);
    }

    public void LoadFrom(AppSettings settings)
    {
        Adapters = NetworkHelper.GetAdapters();
        _autoIp = settings.AutoIp;
        OnPropertyChanged(nameof(AutoIp));
        OnPropertyChanged(nameof(IsManualIp));
        _selectedAdapter = Adapters.FirstOrDefault(a => a.Id == settings.SelectedAdapterId)
            ?? Adapters.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedAdapter));
        _port = settings.Port.ToString();
        _streamResolution = settings.StreamResolution.ToString();
        _streamQuality = settings.StreamQuality;
        _fps = settings.FPS;
        _ipAddress = _autoIp && _selectedAdapter is not null ? _selectedAdapter.Ip : settings.IpAddress;
        OnPropertyChanged(nameof(Port));
        OnPropertyChanged(nameof(StreamResolution));
        OnPropertyChanged(nameof(StreamQuality));
        OnPropertyChanged(nameof(FPS));
        OnPropertyChanged(nameof(IpAddress));
        IpError = null;
        PortError = null;
        ResolutionError = null;
        SaveError = null;
    }

    private void Save()
    {
        SaveError = null;
        if (!Validate()) return;
        try
        {
            var settings = new AppSettings
            {
                AutoIp = AutoIp,
                IpAddress = AutoIp ? (SelectedAdapter?.Ip ?? "") : IpAddress.Trim(),
                SelectedAdapterId = AutoIp ? (SelectedAdapter?.Id ?? "") : "",
                Port = int.Parse(Port, System.Globalization.CultureInfo.InvariantCulture),
                StreamResolution = int.Parse(StreamResolution, System.Globalization.CultureInfo.InvariantCulture),
                StreamQuality = (int)Math.Round(StreamQuality),
                FPS = (int)Math.Round(FPS)
            };
            settings.Normalize();
            SettingsService.Save(settings);
            SettingsSaved?.Invoke(settings);
            CloseAction?.Invoke();
        }
        catch (Exception ex)
        {
            SaveError = "Не удалось сохранить настройки. " + RussianErrorMessages.From(ex);
        }
    }

    private bool Validate()
    {
        IpError = null;
        PortError = null;
        ResolutionError = null;
        var ip = AutoIp ? SelectedAdapter?.Ip : IpAddress.Trim();
        if (string.IsNullOrWhiteSpace(ip) || !IPAddress.TryParse(ip, out var parsedIp))
            IpError = "Укажите корректный IP-адрес или выберите сетевой адаптер.";
        else if (!NetworkHelper.IsLocalLanAddress(parsedIp))
            IpError = "Выберите активный локальный IPv4-адрес этого компьютера. Адрес 0.0.0.0 и внешние адреса запрещены.";

        if (!int.TryParse(Port, out var port) || port is < 1 or > 65535)
            PortError = "Порт должен быть в диапазоне 1–65535.";

        if (!int.TryParse(StreamResolution, out var resolution) || resolution is < 320 or > 2560)
            ResolutionError = "Ширина кадра должна быть в диапазоне 320–2560 пикселей.";
        return IpError is null && PortError is null && ResolutionError is null;
    }

    private void Reset()
    {
        // Reset the editable draft only. Persist/apply it only after the user presses Save.
        var defaults = new AppSettings();
        var first = Adapters.FirstOrDefault();
        defaults.AutoIp = first is not null;
        defaults.SelectedAdapterId = first?.Id ?? "";
        defaults.IpAddress = first?.Ip ?? "";
        LoadFrom(defaults);
        SaveError = null;
    }
}
