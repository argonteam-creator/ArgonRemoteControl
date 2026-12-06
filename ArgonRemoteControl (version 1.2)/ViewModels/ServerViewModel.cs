using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Bitmap = Avalonia.Media.Imaging.Bitmap;
using Avalonia.Threading;
using ArgonRemoteControl.Models;
using ArgonRemoteControl.Network;
using ArgonRemoteControl.Services;
using ArgonRemoteControl.Utils;
using ArgonRemoteControl;
using System.Collections.ObjectModel;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace ArgonRemoteControl.ViewModels;

public sealed class ServerViewModel : ViewModelBase, IDisposable, IAsyncDisposable
{
    private readonly ServerService _serverService = new();
    private readonly NotificationService? _notifications;
    private readonly List<ClientInfo> _savedClients;
    private readonly ConcurrentDictionary<TcpConnection, DateTimeOffset> _pendingScreenshotRequests = new();
    private readonly ConcurrentDictionary<TcpConnection, DateTimeOffset> _pendingClipboardRequests = new();
    private readonly ConcurrentDictionary<TcpConnection, DateTimeOffset> _pendingCommandErrors = new();
    private bool _isServerRunning;
    private string _status = "Сервер остановлен.";
    private ClientInfo? _selectedClient;
    private Bitmap? _screenshot;
    private Bitmap? _frame;
    private ServerSettingsWindow? _settingsWindow;
    private int _disposed;
    private bool _isDisplayExpanded;

    public ObservableCollection<ClientInfo> Clients { get; } = new();
    public bool HasClients => Clients.Count > 0;
    public bool HasNoClients => Clients.Count == 0;
    public bool HasNoScreenImage => Screenshot is null && Frame is null;
    public bool IsServerRunning
    {
        get => _isServerRunning;
        private set
        {
            if (!SetProperty(ref _isServerRunning, value)) return;
            StartServerCommand?.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(ServerStateLabel));
        }
    }
    public string ServerStateLabel => IsServerRunning ? "Работает" : "Не запущен";
    public string Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value)) _notifications?.Show(value);
        }
    }
    public bool IsDisplayExpanded
    {
        get => _isDisplayExpanded;
        set
        {
            if (!SetProperty(ref _isDisplayExpanded, value)) return;
            OnPropertyChanged(nameof(IsDisplayNormal));
            OnPropertyChanged(nameof(DisplayExpandButtonText));
        }
    }
    public bool IsDisplayNormal => !IsDisplayExpanded;
    public string DisplayExpandButtonText => IsDisplayExpanded ? "Свернуть" : "На весь экран";
    public ClientInfo? SelectedClient
    {
        get => _selectedClient;
        set
        {
            if (ReferenceEquals(_selectedClient, value)) return;
            var previous = _selectedClient;
            if (previous is not null && (previous.IsStreaming || previous.IsStreamPending) &&
                previous.Connection is { IsClosed: false } previousConnection)
            {
                previous.IsStreaming = false;
                previous.IsStreamPending = true;
                _ = StopClientStreamAsync(previous, previousConnection);
            }
            _selectedClient = value;
            OnPropertyChanged();
            Screenshot = null;
            Frame = null;
            OnPropertyChanged(nameof(IsStreaming));
            OnPropertyChanged(nameof(StreamButtonText));
            RaiseClientCommands();
        }
    }
    public bool IsStreaming => SelectedClient?.IsStreaming == true;
    public string StreamButtonText => IsStreaming ? "Остановить трансляцию" : "Начать трансляцию";
    public Bitmap? Screenshot
    {
        get => _screenshot;
        private set
        {
            if (ReferenceEquals(_screenshot, value)) return;
            ReplaceBitmap(ref _screenshot, value, nameof(Screenshot));
            OnPropertyChanged(nameof(HasNoScreenImage));
        }
    }
    public Bitmap? Frame
    {
        get => _frame;
        private set
        {
            if (ReferenceEquals(_frame, value)) return;
            ReplaceBitmap(ref _frame, value, nameof(Frame));
            OnPropertyChanged(nameof(HasNoScreenImage));
        }
    }

    public string CurrentIp
    {
        get
        {
            var settings = SettingsService.Current;
            var ip = settings.AutoIp ? NetworkHelper.GetIpByAdapter(settings.SelectedAdapterId) : settings.IpAddress;
            if (string.IsNullOrWhiteSpace(ip) || ip == IPAddress.Any.ToString()) ip = NetworkHelper.GetDefaultLanIp();
            return string.IsNullOrWhiteSpace(ip) ? "Нет доступного IPv4-адреса" : ip;
        }
    }
    public int Port => SettingsService.Current.Port;
    public AsyncRelayCommand StartServerCommand { get; }
    public AsyncRelayCommand StopServerCommand { get; }
    public AsyncRelayCommand ShutdownCommand { get; }
    public AsyncRelayCommand RestartCommand { get; }
    public AsyncRelayCommand ClipboardCommand { get; }
    public AsyncRelayCommand ScreenshotCommand { get; }
    public AsyncRelayCommand ToggleStreamCommand { get; }
    public RelayCommand<ClientInfo> ForgetDeviceCommand { get; }
    public RelayCommand<ClientInfo> DisconnectClientCommand { get; }
    public RelayCommand ToggleDisplayExpandedCommand { get; }
    public RelayCommand OpenSettingsCommand { get; }
    public RelayCommand<ClientInfo> OpenClientSettingsCommand { get; }

    public ServerViewModel(NotificationService? notifications = null)
    {
        _notifications = notifications;
        Clients.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasClients));
            OnPropertyChanged(nameof(HasNoClients));
        };
        _savedClients = ClientStorageService.Load();
        foreach (var client in _savedClients)
        {
            client.IsOnline = false;
            client.IsStreaming = false;
            Clients.Add(client);
        }

        _serverService.OnClientConnected += HandleClient;
        _serverService.OnPairingRequested += HandlePairingRequested;
        _serverService.OnClientDisconnected += HandleClientDisconnected;
        _serverService.OnError += ex =>
        {
            Debug.WriteLine("Ошибка сервера: " + RussianErrorMessages.From(ex));
            Dispatcher.UIThread.Post(() => Status = "Сетевая ошибка: " + RussianErrorMessages.From(ex));
        };
        _serverService.OnStoppedUnexpectedly += () => Dispatcher.UIThread.Post(() =>
        {
            IsServerRunning = false;
            Status = "Сервер остановился из-за сетевой ошибки.";
            RaiseClientCommands();
        });

        StartServerCommand = new AsyncRelayCommand(StartServerAsync, () => !IsServerRunning);
        StopServerCommand = new AsyncRelayCommand(StopServerAsync, () => IsServerRunning);
        ShutdownCommand = new AsyncRelayCommand(() => SendCommandAsync(CommandType.Shutdown), CanControlClient);
        RestartCommand = new AsyncRelayCommand(() => SendCommandAsync(CommandType.Restart), CanControlClient);
        ClipboardCommand = new AsyncRelayCommand(() => SendCommandAsync(CommandType.ClipboardRequest), CanControlClient);
        ScreenshotCommand = new AsyncRelayCommand(() => SendCommandAsync(CommandType.Screenshot), CanControlClient);
        ToggleStreamCommand = new AsyncRelayCommand(ToggleStreamAsync, CanToggleStream);
        ForgetDeviceCommand = new RelayCommand<ClientInfo>(ForgetClient, client => client is not null);
        DisconnectClientCommand = new RelayCommand<ClientInfo>(DisconnectClient, CanDisconnectClient);
        ToggleDisplayExpandedCommand = new RelayCommand(() => IsDisplayExpanded = !IsDisplayExpanded);
        OpenSettingsCommand = new RelayCommand(OpenSettings);
        OpenClientSettingsCommand = new RelayCommand<ClientInfo>(OpenClientSettings, c => c is not null);

        foreach (var command in new[] { StartServerCommand, StopServerCommand, ShutdownCommand, RestartCommand,
                     ClipboardCommand, ScreenshotCommand, ToggleStreamCommand })
            command.ExecutionFailed += ex => Status = "Не удалось выполнить действие. " + RussianErrorMessages.From(ex);
    }

    private bool CanControlClient() => IsServerRunning && SelectedClient is { IsOnline: true, Connection.IsClosed: false };

    private bool CanDisconnectClient(ClientInfo? client)
        => IsServerRunning && client is { IsOnline: true, Connection.IsClosed: false };

    private void DisconnectClient(ClientInfo? client)
    {
        if (client?.Connection is not { IsClosed: false } connection || !IsServerRunning) return;

        var deviceName = client.Name;
        _pendingScreenshotRequests.TryRemove(connection, out _);
        _pendingClipboardRequests.TryRemove(connection, out _);
        _pendingCommandErrors.TryRemove(connection, out _);

        // Clear the model reference before closing so the asynchronous disconnect callback
        // from the old session cannot affect a later reconnection of the same device.
        client.Connection = null;
        client.IsOnline = false;
        client.IsStreaming = false;
        client.IsStreamPending = false;
        connection.Close();

        if (ReferenceEquals(SelectedClient, client))
        {
            Screenshot = null;
            Frame = null;
            OnPropertyChanged(nameof(IsStreaming));
            OnPropertyChanged(nameof(StreamButtonText));
        }

        Status = $"Соединение с устройством «{deviceName}» разорвано. Запись устройства сохранена.";
        RaiseClientCommands();
    }
    private bool CanToggleStream() => CanControlClient() && SelectedClient is { IsStreamPending: false };

    private async Task StartServerAsync()
    {
        var settings = SettingsService.Current;
        var ip = settings.AutoIp
            ? NetworkHelper.GetIpByAdapter(settings.SelectedAdapterId)
            : settings.IpAddress.Trim();
        if (string.IsNullOrWhiteSpace(ip)) ip = NetworkHelper.GetDefaultLanIp();
        if (string.IsNullOrWhiteSpace(ip))
            throw new InvalidOperationException("Не найден активный IPv4-адаптер. Проверьте сетевые настройки.");
        if (!IPAddress.TryParse(ip, out _)) throw new InvalidOperationException("Некорректный IP-адрес для привязки.");

        await _serverService.StartAsync(ip, settings.Port);
        IsServerRunning = true;
        Status = $"Сервер запущен по адресу {CurrentIp}:{Port}. Клиенту нужны только IP-адрес и порт; затем оба пользователя сверят восьмизначный код.";
        OnPropertyChanged(nameof(CurrentIp));
        OnPropertyChanged(nameof(Port));
        RaiseClientCommands();
    }

    private async Task StopServerAsync()
    {
        await _serverService.StopAsync();
        IsServerRunning = false;
        _pendingScreenshotRequests.Clear();
        _pendingClipboardRequests.Clear();
        _pendingCommandErrors.Clear();
        foreach (var client in Clients)
        {
            client.IsOnline = false;
            client.IsStreaming = false;
            client.IsStreamPending = false;
            client.Connection = null;
        }
        Status = "Сервер остановлен.";
        Screenshot = null;
        Frame = null;
        OnPropertyChanged(nameof(IsStreaming));
        OnPropertyChanged(nameof(StreamButtonText));
        RaiseClientCommands();
    }

    private Task HandlePairingRequested(PendingPairingRequest request)
        => ShowPairingConfirmationAsync(request);

    private async Task ShowPairingConfirmationAsync(PendingPairingRequest request)
    {
        var accepted = false;
        try
        {
            accepted = await PairingDialogService.ShowAsync(
                request.Code, $"{request.DeviceName} ({request.RemoteIp})",
                serverSide: true, request.DialogCancellationToken);
        }
        catch (OperationCanceledException)
        {
            accepted = false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Не удалось показать окно подтверждения: " + RussianErrorMessages.From(ex));
            accepted = false;
        }
        request.SetServerDecision(accepted);
    }

    private void HandleClient(TcpConnection connection, AuthRequest request)
    {
        connection.MessageReceived += (header, data) => HandleClientMessageAsync(connection, header, data);

        var ip = GetRemoteIp(connection.RemoteEndPoint);
        Dispatcher.UIThread.Post(() =>
        {
            if (Volatile.Read(ref _disposed) != 0) { connection.Close(); return; }
            var client = Clients.FirstOrDefault(c => c.DeviceId == request.DeviceId)
                ?? Clients.FirstOrDefault(c => string.IsNullOrWhiteSpace(c.DeviceId) && c.Ip == ip);

            if (client is null)
            {
                client = new ClientInfo { DeviceId = request.DeviceId, Ip = ip, Name = request.DeviceName };
                _savedClients.Add(client);
                Clients.Add(client);
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(client.DeviceId) && client.DeviceId != request.DeviceId)
                    client.DeviceId = request.DeviceId;
                else client.DeviceId = request.DeviceId;
                var oldConnection = client.Connection;
                if (oldConnection is not null && !ReferenceEquals(oldConnection, connection)) oldConnection.Close();
                if (string.IsNullOrWhiteSpace(client.Name) || client.Name == "Новое устройство") client.Name = request.DeviceName;
                if (!_savedClients.Contains(client)) _savedClients.Add(client);
                if (!Clients.Contains(client)) Clients.Add(client);
            }

            client.Ip = ip;
            client.Connection = connection;
            client.IsOnline = true;
            client.IsStreaming = false;
            client.IsStreamPending = false;
            SaveClientList();
            Status = $"Подключено устройство: {client.Name} ({client.Ip}).";
            RaiseClientCommands();
            _ = SendClientSettingsAsync(client);
        });
    }

    private async Task HandleClientMessageAsync(TcpConnection connection, MessageHeader header, byte[] data)
    {
        switch (header.Type)
        {
            case MessageType.Screenshot:
            {
                if (!ConsumePendingRequest(_pendingScreenshotRequests, connection)) return;
                await DecodeImageMessageAsync(connection, header.Type, data).ConfigureAwait(false);
                break;
            }
            case MessageType.Frame:
            {
                await DecodeImageMessageAsync(connection, header.Type, data).ConfigureAwait(false);
                break;
            }
            case MessageType.StreamStatus:
            {
                var streamStatus = NetworkProtocol.Deserialize<StreamStatusMessage>(data);
                if (streamStatus is null) return;
                await DispatcherAsync.InvokeAsync(() =>
                {
                    if (Volatile.Read(ref _disposed) != 0) return;
                    var client = Clients.FirstOrDefault(c => ReferenceEquals(c.Connection, connection));
                    if (client is null) return;
                    var hasPendingOneShot = HasPendingRequest(_pendingScreenshotRequests, connection) ||
                        HasPendingRequest(_pendingClipboardRequests, connection) ||
                        HasPendingRequest(_pendingCommandErrors, connection);
                    if (!client.IsStreamPending && !client.IsStreaming &&
                        !(hasPendingOneShot && !string.IsNullOrWhiteSpace(streamStatus.Error))) return;
                    if (!string.IsNullOrWhiteSpace(streamStatus.Error))
                    {
                        _pendingScreenshotRequests.TryRemove(connection, out _);
                        _pendingClipboardRequests.TryRemove(connection, out _);
                        _pendingCommandErrors.TryRemove(connection, out _);
                    }
                    client.IsStreaming = streamStatus.IsStreaming;
                    client.IsStreamPending = false;
                    if (ReferenceEquals(SelectedClient, client))
            {
                OnPropertyChanged(nameof(IsStreaming));
                OnPropertyChanged(nameof(StreamButtonText));
            }
                    var remoteError = SanitizeRemoteStatus(streamStatus.Error);
                    Status = !string.IsNullOrWhiteSpace(remoteError)
                        ? $"Удалённая операция отклонена на устройстве {client.Name}: {RussianErrorMessages.From(new InvalidOperationException(remoteError))}"
                        : streamStatus.IsStreaming
                            ? $"Трансляция запущена: {client.Name}."
                            : $"Трансляция остановлена: {client.Name}.";
                    RaiseClientCommands();
                }).ConfigureAwait(false);
                break;
            }
            case MessageType.Clipboard:
            {
                if (!ConsumePendingRequest(_pendingClipboardRequests, connection)) return;
                var text = Encoding.UTF8.GetString(data);
                if (text.Length > 1_000_000) return;
                await DispatcherAsync.InvokeAsync(async () =>
                {
                    if (Volatile.Read(ref _disposed) != 0) return;
                    var client = Clients.FirstOrDefault(c => ReferenceEquals(c.Connection, connection) && c.IsOnline);
                    if (client is null) return;
                    var desktop = Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
                    var clipboard = desktop?.MainWindow?.Clipboard;
                    if (clipboard is not null)
                    {
                        await clipboard.SetTextAsync(text);
                        Status = "Текст буфера обмена получен.";
                    }
                }).ConfigureAwait(false);
                break;
            }
        }
    }

    private void HandleClientDisconnected(TcpConnection connection, AuthRequest request)
        => Dispatcher.UIThread.Post(() => MarkClientOffline(connection, request.DeviceId));

    private void MarkClientOffline(TcpConnection connection, string deviceId)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var client = Clients.FirstOrDefault(c => c.DeviceId == deviceId && ReferenceEquals(c.Connection, connection));
        if (client is null) return; // Ignore disconnect notifications from an old session.
        _pendingScreenshotRequests.TryRemove(connection, out _);
        _pendingClipboardRequests.TryRemove(connection, out _);
        _pendingCommandErrors.TryRemove(connection, out _);
        client.Connection = null;
        client.IsOnline = false;
        client.IsStreaming = false;
        client.IsStreamPending = false;
        if (ReferenceEquals(SelectedClient, client))
        {
            Screenshot = null;
            Frame = null;
            OnPropertyChanged(nameof(IsStreaming));
            OnPropertyChanged(nameof(StreamButtonText));
        }
        Status = $"Устройство отключено: {client.Name}.";
        RaiseClientCommands();
    }

    private async Task StopClientStreamAsync(ClientInfo client, TcpConnection connection)
    {
        try
        {
            await connection.SendAsync(new MessageHeader { Type = MessageType.Command },
                NetworkProtocol.Serialize(new CommandMessage { Command = CommandType.StopStream }));
            _ = ClearPendingStreamStateAfterTimeoutAsync(client, connection, desiredStreaming: false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Не удалось остановить трансляцию предыдущего устройства: " + RussianErrorMessages.From(ex));
            await DispatcherAsync.InvokeAsync(() =>
            {
                if (ReferenceEquals(client.Connection, connection)) client.IsStreamPending = false;
                RaiseClientCommands();
            }).ConfigureAwait(false);
        }
    }

    private async Task SendCommandAsync(CommandType commandType)
    {
        var client = SelectedClient;
        var connection = client?.Connection;
        if (connection is null || !client!.IsOnline || connection.IsClosed)
            throw new InvalidOperationException("Выберите подключённое устройство.");

        var expiry = DateTimeOffset.UtcNow.AddSeconds(15);
        if (commandType == CommandType.Screenshot) _pendingScreenshotRequests[connection] = expiry;
        if (commandType == CommandType.ClipboardRequest) _pendingClipboardRequests[connection] = expiry;
        if (commandType is CommandType.Shutdown or CommandType.Restart) _pendingCommandErrors[connection] = expiry;
        try
        {
            await connection.SendAsync(new MessageHeader { Type = MessageType.Command },
                NetworkProtocol.Serialize(new CommandMessage { Command = commandType }));
            Status = $"Команда «{GetCommandDisplayName(commandType)}» отправлена.";
        }
        catch
        {
            _pendingScreenshotRequests.TryRemove(connection, out _);
            _pendingClipboardRequests.TryRemove(connection, out _);
            _pendingCommandErrors.TryRemove(connection, out _);
            throw;
        }
    }

    private static bool ConsumePendingRequest(ConcurrentDictionary<TcpConnection, DateTimeOffset> requests, TcpConnection connection)
    {
        if (!requests.TryRemove(connection, out var expiresAt)) return false;
        return expiresAt >= DateTimeOffset.UtcNow;
    }

    private static bool HasPendingRequest(ConcurrentDictionary<TcpConnection, DateTimeOffset> requests, TcpConnection connection)
    {
        if (!requests.TryGetValue(connection, out var expiresAt)) return false;
        if (expiresAt >= DateTimeOffset.UtcNow) return true;
        requests.TryRemove(connection, out _);
        return false;
    }

    private static string SanitizeRemoteStatus(string? value)
        => new string((value ?? string.Empty).Where(ch => !char.IsControl(ch)).Take(256).ToArray()).Trim();

    private async Task DecodeImageMessageAsync(TcpConnection connection, MessageType type, byte[] data)
    {
        if (type is not (MessageType.Frame or MessageType.Screenshot)) return;
        // Validate untrusted image headers and decode off the UI thread to avoid freezing the interface.
        ImagePayloadValidator.Validate(data);
        var decoded = await Task.Run(() =>
        {
            using var stream = new MemoryStream(data, writable: false);
            return new Bitmap(stream);
        }).ConfigureAwait(false);

        var assigned = false;
        try
        {
            await DispatcherAsync.InvokeAsync(() =>
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                var client = Clients.FirstOrDefault(c => ReferenceEquals(c.Connection, connection));
                if (client is null || !ReferenceEquals(SelectedClient, client)) return;
                if (type == MessageType.Frame && !client.IsStreaming) return;
                if (type == MessageType.Screenshot)
                {
                    Screenshot = decoded;
                    Status = $"Снимок экрана получен от устройства «{client.Name}».";
                }
                else Frame = decoded;
                assigned = true;
            }).ConfigureAwait(false);
        }
        finally
        {
            // Bitmap ownership transfers to the view model only if the frame was accepted.
            if (!assigned) decoded.Dispose();
        }
    }

    private async Task ToggleStreamAsync()
    {
        var client = SelectedClient;
        var connection = client?.Connection;
        if (client is null || connection is null || !client.IsOnline || connection.IsClosed)
            throw new InvalidOperationException("Выберите подключённое устройство.");
        if (client.IsStreamPending) return;

        var wasStreaming = client.IsStreaming;
        var targetStreaming = !wasStreaming;
        client.IsStreamPending = true;
        if (!targetStreaming) client.IsStreaming = false; // Stop accepting local input immediately.
        RaiseClientCommands();
        try
        {
            if (targetStreaming)
            {
                var settings = SettingsService.Current;
                var payload = new CommandMessage
                {
                    Command = CommandType.SetStreamSettings,
                    Resolution = settings.StreamResolution,
                    Quality = settings.StreamQuality,
                    FPS = settings.FPS
                };
                await connection.SendAsync(new MessageHeader { Type = MessageType.Command }, NetworkProtocol.Serialize(payload));
                await connection.SendAsync(new MessageHeader { Type = MessageType.Command },
                    NetworkProtocol.Serialize(new CommandMessage { Command = CommandType.StartStream }));
                Status = "Ожидание подтверждения запуска трансляции…";
            }
            else
            {
                await connection.SendAsync(new MessageHeader { Type = MessageType.Command },
                    NetworkProtocol.Serialize(new CommandMessage { Command = CommandType.StopStream }));
                Status = "Ожидание подтверждения остановки трансляции…";
            }
            _ = ClearPendingStreamStateAfterTimeoutAsync(client, connection, targetStreaming);
        }
        catch
        {
            if (ReferenceEquals(client.Connection, connection))
            {
                client.IsStreamPending = false;
                client.IsStreaming = wasStreaming;
            }
            RaiseClientCommands();
            throw;
        }
        OnPropertyChanged(nameof(IsStreaming));
        OnPropertyChanged(nameof(StreamButtonText));
        ToggleStreamCommand.RaiseCanExecuteChanged();
    }

    private async Task ClearPendingStreamStateAfterTimeoutAsync(ClientInfo client, TcpConnection connection, bool desiredStreaming)
    {
        await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await DispatcherAsync.InvokeAsync(() =>
        {
            if (!ReferenceEquals(client.Connection, connection) || !client.IsStreamPending) return;
            client.IsStreamPending = false;
            // No acknowledgement for a requested start means the stream should not be treated as active.
            if (desiredStreaming) client.IsStreaming = false;
            Status = "Не получено подтверждение состояния трансляции. Проверьте подключение.";
            if (ReferenceEquals(SelectedClient, client))
            {
                OnPropertyChanged(nameof(IsStreaming));
                OnPropertyChanged(nameof(StreamButtonText));
            }
            RaiseClientCommands();
        }).ConfigureAwait(false);
    }

    private async Task SendClientSettingsAsync(ClientInfo client)
    {
        if (client.Connection is null || client.Connection.IsClosed) return;
        try
        {
            var payload = new CommandMessage
            {
                Command = CommandType.SetClientSettings,
                AllowMouse = client.AllowMouse,
                AllowKeyboard = client.AllowKeyboard
            };
            await client.Connection.SendAsync(new MessageHeader { Type = MessageType.Command }, NetworkProtocol.Serialize(payload));
        }
        catch (Exception ex) { Debug.WriteLine("Не удалось отправить настройки устройства: " + RussianErrorMessages.From(ex)); }
    }

    private void OpenClientSettings(ClientInfo? client)
    {
        if (client is null) return;
        var vm = new ClientSettingsViewModel(client);
        var window = new ClientSettingsWindow { DataContext = vm };
        vm.CloseAction = window.Close;
        vm.Saved += () =>
        {
            SaveClientList();
            _ = SendClientSettingsAsync(client);
        };
        window.Show();
    }

    private void OpenSettings()
    {
        if (_settingsWindow is not null) { _settingsWindow.Activate(); return; }
        var vm = new ServerSettingsViewModel();
        var window = new ServerSettingsWindow { DataContext = vm };
        _settingsWindow = window;
        vm.CloseAction = window.Close;
        vm.SettingsSaved += settings => _ = ApplySettingsAsync(settings);
        window.Closed += (_, _) => _settingsWindow = null;
        window.Show();
    }

    private async Task ApplySettingsAsync(AppSettings settings)
    {
        try
        {
            if (IsServerRunning)
            {
                var ip = settings.AutoIp
                    ? NetworkHelper.GetIpByAdapter(settings.SelectedAdapterId)
                    : settings.IpAddress.Trim();
                if (string.IsNullOrWhiteSpace(ip)) ip = NetworkHelper.GetDefaultLanIp();
                await _serverService.RestartAsync(ip, settings.Port);
                IsServerRunning = true;
                Status = $"Настройки применены. Сервер принимает подключения по адресу {CurrentIp}:{Port}.";
            }
            OnPropertyChanged(nameof(CurrentIp));
            OnPropertyChanged(nameof(Port));
        }
        catch (Exception ex)
        {
            IsServerRunning = _serverService.IsRunning;
            Status = "Не удалось применить настройки. " + RussianErrorMessages.From(ex);
        }
    }

    private void SaveClientList()
    {
        try { ClientStorageService.Save(_savedClients); }
        catch (Exception ex)
        {
            Debug.WriteLine("Не удалось сохранить список устройств: " + RussianErrorMessages.From(ex));
            Status = "Не удалось сохранить список устройств. " + RussianErrorMessages.From(ex);
        }
    }

    private void ForgetClient(ClientInfo? client)
    {
        if (client is null) return;
        var wasSelected = ReferenceEquals(SelectedClient, client);
        var connection = client.Connection;
        if (connection is not null)
        {
            _pendingScreenshotRequests.TryRemove(connection, out _);
            _pendingClipboardRequests.TryRemove(connection, out _);
            _pendingCommandErrors.TryRemove(connection, out _);
            client.Connection = null;
            connection.Close();
        }
        _savedClients.RemoveAll(c => c.DeviceId == client.DeviceId ||
            (string.IsNullOrWhiteSpace(c.DeviceId) && c.Ip == client.Ip));
        Clients.Remove(client);
        if (wasSelected) SelectedClient = null;
        SaveClientList();
        Status = $"Устройство «{client.Name}» удалено из списка.";
        RaiseClientCommands();
    }

    public async Task SendMouseMove(double x, double y)
    {
        var client = GetControllableClient(mouse: true);
        if (client is null || !double.IsFinite(x) || !double.IsFinite(y)) return;
        await SendInputAsync(client, new InputMessage { Type = "mouse", MouseAction = "move", X = Math.Clamp(x, 0, 1), Y = Math.Clamp(y, 0, 1) });
    }

    public async Task SendMouseClick(string action)
    {
        var client = GetControllableClient(mouse: true);
        if (client is null) return;
        if (action is not ("left_down" or "left_up" or "right_down" or "right_up" or "middle_down" or "middle_up")) return;
        await SendInputAsync(client, new InputMessage { Type = "mouse", MouseAction = action });
    }

    public async Task SendMouseWheel(int delta)
    {
        var client = GetControllableClient(mouse: true);
        if (client is null) return;
        await SendInputAsync(client, new InputMessage { Type = "mouse", MouseAction = "wheel", WheelDelta = Math.Clamp(delta, -1200, 1200) });
    }

    public async Task SendKey(int virtualKey, bool isDown)
    {
        var client = GetControllableClient(mouse: false);
        if (client is null || virtualKey is < 1 or > 255) return;
        await SendInputAsync(client, new InputMessage { Type = "keyboard", KeyCode = virtualKey, KeyAction = isDown ? "down" : "up" });
    }

    public async Task SendText(string text)
    {
        var client = GetControllableClient(mouse: false);
        if (client is null || string.IsNullOrEmpty(text)) return;
        // Keep escaped JSON comfortably below the 16 KiB input-message limit.
        text = new string(text.Take(1000).ToArray());
        await SendInputAsync(client, new InputMessage { Type = "text", Text = text });
    }

    private ClientInfo? GetControllableClient(bool mouse)
    {
        var client = SelectedClient;
        if (!IsServerRunning || client is not { IsOnline: true, IsStreaming: true } || client.Connection is null || client.Connection.IsClosed)
            return null;
        if (mouse ? !client.AllowMouse : !client.AllowKeyboard) return null;
        return client;
    }

    private static async Task SendInputAsync(ClientInfo client, InputMessage message)
    {
        if (client.Connection is null || client.Connection.IsClosed) return;
        await client.Connection.SendAsync(new MessageHeader { Type = MessageType.Input }, NetworkProtocol.Serialize(message));
    }

    private void RaiseClientCommands()
    {
        StartServerCommand?.RaiseCanExecuteChanged();
        StopServerCommand?.RaiseCanExecuteChanged();
        ShutdownCommand?.RaiseCanExecuteChanged();
        RestartCommand?.RaiseCanExecuteChanged();
        ClipboardCommand?.RaiseCanExecuteChanged();
        ScreenshotCommand?.RaiseCanExecuteChanged();
        ToggleStreamCommand?.RaiseCanExecuteChanged();
        ForgetDeviceCommand?.RaiseCanExecuteChanged();
        DisconnectClientCommand?.RaiseCanExecuteChanged();
        OpenClientSettingsCommand?.RaiseCanExecuteChanged();
    }

    private static string GetCommandDisplayName(CommandType commandType) => commandType switch
    {
        CommandType.Shutdown => "завершение работы",
        CommandType.Restart => "перезагрузка",
        CommandType.ClipboardRequest => "получение текста из буфера обмена",
        CommandType.Screenshot => "создание снимка экрана",
        CommandType.StartStream => "запуск передачи изображения",
        CommandType.StopStream => "остановка передачи изображения",
        CommandType.SetStreamSettings => "изменение настроек передачи изображения",
        CommandType.SetClientSettings => "изменение разрешений управления",
        _ => "неизвестная команда"
    };

    private static string GetRemoteIp(string endpoint)
    {
        if (IPEndPoint.TryParse(endpoint, out var endPoint)) return endPoint.Address.ToString();
        return endpoint;
    }

    private void ReplaceBitmap(ref Bitmap? field, Bitmap? value, string propertyName)
    {
        if (ReferenceEquals(field, value)) return;
        var old = field;
        field = value;
        OnPropertyChanged(propertyName);
        if (old is not null) old.Dispose();
    }

    public void Dispose() => _ = DisposeAsync().AsTask();

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _serverService.OnClientConnected -= HandleClient;
        _serverService.OnPairingRequested -= HandlePairingRequested;
        _serverService.OnClientDisconnected -= HandleClientDisconnected;
        _pendingScreenshotRequests.Clear();
        _pendingClipboardRequests.Clear();
        _pendingCommandErrors.Clear();
        await _serverService.DisposeAsync().ConfigureAwait(false);
        await DispatcherAsync.InvokeAsync(() =>
        {
            foreach (var client in Clients)
            {
                client.Connection?.Close();
                client.Connection = null;
                client.IsOnline = false;
                client.IsStreaming = false;
                client.IsStreamPending = false;
            }
            Screenshot = null;
            Frame = null;
            _settingsWindow?.Close();
            _settingsWindow = null;
        }).ConfigureAwait(false);
    }
}
