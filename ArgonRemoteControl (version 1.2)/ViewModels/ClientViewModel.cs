using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using ArgonRemoteControl.Models;
using ArgonRemoteControl.Network;
using ArgonRemoteControl.Services;
using ArgonRemoteControl.Utils;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DrawingBitmap = System.Drawing.Bitmap;

namespace ArgonRemoteControl.ViewModels;

/// <summary>Runs on the computer being controlled. It does not accept unauthenticated TCP commands.</summary>
public sealed class ClientViewModel : ViewModelBase, IDisposable, IAsyncDisposable
{
    private readonly TcpClientService _clientService = new();
    private readonly NotificationService? _notifications;
    private readonly ClientConnectionSettings _saved = ClientConnectionSettingsService.Load();
    private TcpConnection? _connection;
    private string _ip = "";
    private string _port = "5000";
    private string _status = "Введите IP-адрес и порт управляющего компьютера.";
    private string? _lastConnectionError;
    private bool _isConnecting;
    private bool _controllerAllowsMouse = true;
    private bool _controllerAllowsKeyboard = true;
    private bool _isStreaming;
    private readonly object _inputSync = new();
    private readonly HashSet<int> _pressedKeys = new();
    private readonly HashSet<uint> _pressedMouseUps = new();
    private int _targetWidth = 1280;
    private int _jpegQuality = 50;
    private int _fps = 10;
    private CancellationTokenSource? _streamCts;
    private Task _streamTask = Task.CompletedTask;
    private int _disposed;

    private static readonly ImageCodecInfo JpegCodec = ImageCodecInfo.GetImageEncoders()
        .First(codec => codec.FormatID == ImageFormat.Jpeg.Guid);

    public string Ip { get => _ip; set => SetProperty(ref _ip, value); }
    public string Port { get => _port; set => SetProperty(ref _port, value); }
    public string Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value)) _notifications?.Show(value);
        }
    }
    public bool IsConnecting { get => _isConnecting; private set => SetProperty(ref _isConnecting, value); }
    public bool IsConnected => _connection is { IsClosed: false };
    public bool IsStreaming => _isStreaming;
    public bool AllowRemoteMouse
    {
        get => _saved.AllowRemoteMouse;
        set
        {
            if (_saved.AllowRemoteMouse == value) return;
            _saved.AllowRemoteMouse = value;
            OnPropertyChanged();
            if (!value) ReleaseAllInputs();
        }
    }
    public bool AllowRemoteKeyboard
    {
        get => _saved.AllowRemoteKeyboard;
        set
        {
            if (_saved.AllowRemoteKeyboard == value) return;
            _saved.AllowRemoteKeyboard = value;
            OnPropertyChanged();
            if (!value) ReleaseAllInputs();
        }
    }
    public bool AllowRemoteScreen
    {
        get => _saved.AllowRemoteScreen;
        set
        {
            if (_saved.AllowRemoteScreen == value) return;
            _saved.AllowRemoteScreen = value;
            OnPropertyChanged();
            if (!value) _ = StopStreamingAsync();
        }
    }
    public bool AllowRemoteClipboard
    {
        get => _saved.AllowRemoteClipboard;
        set { if (_saved.AllowRemoteClipboard == value) return; _saved.AllowRemoteClipboard = value; OnPropertyChanged(); }
    }
    public bool AllowRemotePowerCommands
    {
        get => _saved.AllowRemotePowerCommands;
        set { if (_saved.AllowRemotePowerCommands == value) return; _saved.AllowRemotePowerCommands = value; OnPropertyChanged(); }
    }

    public AsyncRelayCommand ConnectCommand { get; }
    public AsyncRelayCommand DisconnectCommand { get; }

    public ClientViewModel(NotificationService? notifications = null)
    {
        _notifications = notifications;
        Ip = _saved.Ip;
        Port = _saved.Port.ToString();
        ConnectCommand = new AsyncRelayCommand(ConnectAsync, () => !IsConnecting && !IsConnected);
        DisconnectCommand = new AsyncRelayCommand(DisconnectAsync, () => IsConnected);
        ConnectCommand.ExecutionFailed += ex => Status = "Ошибка подключения: " + RussianErrorMessages.From(ex);
        DisconnectCommand.ExecutionFailed += ex => Status = "Ошибка отключения: " + RussianErrorMessages.From(ex);
    }

    private async Task ConnectAsync()
    {
        if (IsConnecting || IsConnected) return;
        if (!int.TryParse(Port, out var port) || port is < 1 or > 65535)
            throw new InvalidOperationException("Порт должен быть в диапазоне 1–65535.");
        if (string.IsNullOrWhiteSpace(Ip) || !System.Net.IPAddress.TryParse(Ip.Trim(), out _))
            throw new InvalidOperationException("Введите IP-адрес контроллера.");
        if (!AllowRemoteMouse && !AllowRemoteKeyboard && !AllowRemoteScreen && !AllowRemoteClipboard && !AllowRemotePowerCommands)
            Status = "Подключение разрешено, но все возможности удалённого доступа отключены на этом компьютере.";

        IsConnecting = true;
        Status = "Устанавливается защищённое соединение. Подтвердите совпадение кода на обоих компьютерах.";
        OnPropertyChanged(nameof(IsConnected));
        try
        {
            _saved.Ip = Ip.Trim();
            _saved.Port = port;
            ClientConnectionSettingsService.Save(_saved);

            var connection = await _clientService.ConnectAsync(
                _saved.Ip, port, _saved.DeviceId, _saved.DeviceName,
                (code, endpoint, token) => PairingDialogService.ShowAsync(
                    code, endpoint, serverSide: false, token));
            _connection = connection;
            _lastConnectionError = null;
            connection.MessageReceived += HandleMessageAsync;
            connection.OnDisconnected += HandleDisconnected;
            connection.OnConnectionError += ex =>
            {
                var message = RussianErrorMessages.From(ex);
                _lastConnectionError = message;
                Debug.WriteLine("Ошибка сетевого соединения: " + message);
                Dispatcher.UIThread.Post(() => Status = "Ошибка сетевого соединения: " + message);
            };
            connection.StartListening();
            Status = "Защищённое соединение установлено после подтверждения кода на обоих компьютерах.";
            OnPropertyChanged(nameof(IsConnected));
        }
        finally
        {
            IsConnecting = false;
            ConnectCommand.RaiseCanExecuteChanged();
            DisconnectCommand.RaiseCanExecuteChanged();
        }
    }

    private async Task DisconnectAsync()
    {
        var connection = _connection;
        _connection = null;
        connection?.Close(); // Closing first also unblocks a stream send waiting on network back-pressure.
        await StopStreamingAsync().ConfigureAwait(false);
        Status = "Отключено.";
        OnPropertyChanged(nameof(IsConnected));
        ConnectCommand.RaiseCanExecuteChanged();
        DisconnectCommand.RaiseCanExecuteChanged();
    }

    private void HandleDisconnected()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (Volatile.Read(ref _disposed) != 0 || _connection is null) return;
            if (_connection.IsClosed) _connection = null;
            Status = string.IsNullOrWhiteSpace(_lastConnectionError)
                ? "Соединение закрыто."
                : "Соединение закрыто. Причина: " + _lastConnectionError;
            _lastConnectionError = null;
            OnPropertyChanged(nameof(IsConnected));
            ConnectCommand.RaiseCanExecuteChanged();
            DisconnectCommand.RaiseCanExecuteChanged();
            _ = StopStreamingAsync();
        });
    }

    private async Task HandleMessageAsync(MessageHeader header, byte[] data)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        switch (header.Type)
        {
            case MessageType.Command:
            {
                var command = NetworkProtocol.Deserialize<CommandMessage>(data);
                if (command is not null) await HandleCommandAsync(command).ConfigureAwait(false);
                break;
            }
            case MessageType.Input:
            {
                var input = NetworkProtocol.Deserialize<InputMessage>(data);
                if (input is not null) HandleInput(input);
                break;
            }
        }
    }

    private async Task HandleCommandAsync(CommandMessage command)
    {
        switch (command.Command)
        {
            case CommandType.Shutdown:
                if (_saved.AllowRemotePowerCommands) StartPowerCommand("/s /t 0");
                else await NotifyPermissionDeniedAsync("На управляемом компьютере запрещено удалённое завершение работы.").ConfigureAwait(false);
                break;
            case CommandType.Restart:
                if (_saved.AllowRemotePowerCommands) StartPowerCommand("/r /t 0");
                else await NotifyPermissionDeniedAsync("На управляемом компьютере запрещена удалённая перезагрузка.").ConfigureAwait(false);
                break;
            case CommandType.ClipboardRequest:
                if (_saved.AllowRemoteClipboard) await SendClipboardAsync().ConfigureAwait(false);
                else await NotifyPermissionDeniedAsync("На управляемом компьютере запрещён удалённый доступ к буферу обмена.").ConfigureAwait(false);
                break;
            case CommandType.Screenshot:
                if (_saved.AllowRemoteScreen) await SendScreenshotAsync().ConfigureAwait(false);
                else await NotifyPermissionDeniedAsync("На управляемом компьютере запрещена передача снимков экрана.").ConfigureAwait(false);
                break;
            case CommandType.StartStream:
                if (_saved.AllowRemoteScreen) await StartStreamingAsync().ConfigureAwait(false);
                else await NotifyPermissionDeniedAsync("На управляемом компьютере запрещена передача экрана.").ConfigureAwait(false);
                break;
            case CommandType.StopStream:
                await StopStreamingAsync().ConfigureAwait(false);
                break;
            case CommandType.SetStreamSettings:
                if (_saved.AllowRemoteScreen)
                {
                    if (command.Resolution > 0) _targetWidth = Math.Clamp(command.Resolution, 320, 2560);
                    if (command.Quality > 0) _jpegQuality = Math.Clamp(command.Quality, 10, 90);
                    if (command.FPS > 0) _fps = Math.Clamp(command.FPS, 1, 60);
                }
                break;
            case CommandType.SetClientSettings:
                // These are controller-side restrictions only. They cannot override local consent.
                _controllerAllowsMouse = command.AllowMouse;
                _controllerAllowsKeyboard = command.AllowKeyboard;
                if (!_controllerAllowsMouse || !_controllerAllowsKeyboard) ReleaseAllInputs();
                break;
            default:
                Debug.WriteLine("Получена неподдерживаемая команда управления.");
                break;
        }
    }

    private async Task NotifyPermissionDeniedAsync(string message)
    {
        var connection = _connection;
        if (connection is null || connection.IsClosed) return;
        try
        {
            await connection.SendAsync(new MessageHeader { Type = MessageType.StreamStatus },
                NetworkProtocol.Serialize(new StreamStatusMessage { IsStreaming = _isStreaming, Error = message })).ConfigureAwait(false);
        }
        catch (Exception ex) { Debug.WriteLine("Не удалось отправить сообщение об отказе: " + RussianErrorMessages.From(ex)); }
    }

    private static void StartPowerCommand(string arguments)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "shutdown.exe",
            Arguments = arguments,
            CreateNoWindow = true,
            UseShellExecute = false
        });
    }

    private void HandleInput(InputMessage input)
    {
        if (!IsStreaming) return;
        switch (input.Type)
        {
            case "mouse" when _saved.AllowRemoteMouse && _controllerAllowsMouse:
                HandleMouseInput(input);
                break;
            case "keyboard" when _saved.AllowRemoteKeyboard && _controllerAllowsKeyboard:
                if (input.KeyCode is >= 1 and <= 255 && input.KeyAction is "down" or "up")
                    SimulateKey(input.KeyCode, input.KeyAction == "down");
                break;
            case "text" when _saved.AllowRemoteKeyboard && _controllerAllowsKeyboard:
                if (!string.IsNullOrEmpty(input.Text) && input.Text.Length <= 4096)
                    SimulateText(input.Text);
                break;
        }
    }

    private void HandleMouseInput(InputMessage input)
    {
        switch (input.MouseAction)
        {
            case "move":
                if (!double.IsFinite(input.X) || !double.IsFinite(input.Y)) return;
                var x = (int)Math.Round(Math.Clamp(input.X, 0, 1) * 65535);
                var y = (int)Math.Round(Math.Clamp(input.Y, 0, 1) * 65535);
                SendMouse(x, y, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK);
                break;
            case "left_down": SetMouseButton(MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP, true); break;
            case "left_up": SetMouseButton(MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP, false); break;
            case "right_down": SetMouseButton(MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP, true); break;
            case "right_up": SetMouseButton(MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP, false); break;
            case "middle_down": SetMouseButton(MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP, true); break;
            case "middle_up": SetMouseButton(MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP, false); break;
            case "wheel": MouseWheel(Math.Clamp(input.WheelDelta, -1200, 1200)); break;
        }
    }

    private async Task StartStreamingAsync()
    {
        if (!_saved.AllowRemoteScreen)
        {
            await NotifyPermissionDeniedAsync("На управляемом компьютере запрещена передача экрана.").ConfigureAwait(false);
            return;
        }
        if (_streamCts is not null) return;
        var connection = _connection;
        if (connection is null || connection.IsClosed) return;
        var cts = new CancellationTokenSource();
        _streamCts = cts;
        _isStreaming = true;
        Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(IsStreaming)));
        await NotifyStreamStatusAsync(connection, isStreaming: true).ConfigureAwait(false);
        _streamTask = Task.Run(() => StreamLoopAsync(connection, cts.Token), cts.Token);
    }

    private async Task StopStreamingAsync()
    {
        var cts = _streamCts;
        var task = _streamTask;
        var connection = _connection;
        var wasStreaming = _isStreaming || cts is not null;
        if (cts is not null)
        {
            _streamCts = null;
            _isStreaming = false;
            Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(IsStreaming)));
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }

        // Wait even when the loop has already cleared _streamCts in its finally block.
        try { await task.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Debug.WriteLine("Ошибка при остановке трансляции: " + RussianErrorMessages.From(ex)); }

        if (cts is not null)
        {
            cts.Dispose();
            if (ReferenceEquals(_streamTask, task)) _streamTask = Task.CompletedTask;
        }
        ReleaseAllInputs();
        if (wasStreaming) await NotifyStreamStatusAsync(connection, isStreaming: false).ConfigureAwait(false);
    }

    private async Task NotifyStreamStatusAsync(TcpConnection? connection, bool isStreaming, string error = "")
    {
        if (connection is null || connection.IsClosed) return;
        try
        {
            await connection.SendAsync(new MessageHeader { Type = MessageType.StreamStatus },
                NetworkProtocol.Serialize(new StreamStatusMessage { IsStreaming = isStreaming, Error = error })).ConfigureAwait(false);
        }
        catch (Exception ex) { Debug.WriteLine("Не удалось сообщить состояние трансляции: " + RussianErrorMessages.From(ex)); }
    }

    private async Task StreamLoopAsync(TcpConnection connection, CancellationToken cancellationToken)
    {
        string streamError = "";
        try
        {
            while (!cancellationToken.IsCancellationRequested && !connection.IsClosed)
            {
                var frameInterval = TimeSpan.FromMilliseconds(1000d / Math.Clamp(Volatile.Read(ref _fps), 1, 60));
                var started = Stopwatch.GetTimestamp();
                using var original = CaptureScreen();
                var targetWidth = Math.Clamp(Volatile.Read(ref _targetWidth), 320, 2560);
                var targetHeight = Math.Max(1, (int)Math.Round(original.Height * (targetWidth / (double)original.Width)));
                using var resized = new DrawingBitmap(targetWidth, targetHeight);
                using (var graphics = Graphics.FromImage(resized))
                {
                    graphics.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighSpeed;
                    graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                    graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
                    graphics.DrawImage(original, 0, 0, targetWidth, targetHeight);
                }

                using var ms = new MemoryStream();
                using (var parameters = new EncoderParameters(1))
                {
                    parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)Math.Clamp(Volatile.Read(ref _jpegQuality), 10, 90));
                    resized.Save(ms, JpegCodec, parameters);
                }
                await connection.SendAsync(new MessageHeader { Type = MessageType.Frame }, ms.ToArray(), cancellationToken)
                    .ConfigureAwait(false);

                var elapsed = Stopwatch.GetElapsedTime(started);
                var delay = frameInterval - elapsed;
                if (delay > TimeSpan.Zero) await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            streamError = RussianErrorMessages.From(ex);
            Debug.WriteLine("Ошибка трансляции: " + RussianErrorMessages.From(ex));
            Dispatcher.UIThread.Post(() => Status = "Ошибка трансляции: " + RussianErrorMessages.From(ex));
        }
        finally
        {
            if (_streamCts is { } activeCts && activeCts.Token.Equals(cancellationToken))
            {
                _streamCts = null;
                _isStreaming = false;
                activeCts.Dispose();
                Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(IsStreaming)));
                await NotifyStreamStatusAsync(connection, isStreaming: false, error: streamError).ConfigureAwait(false);
            }
        }
    }

    // Virtual-screen metrics cover all monitors and do not require a Windows Forms reference.
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;
    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetSystemMetrics(int nIndex);

    private static DrawingBitmap CaptureScreen()
    {
        var left = GetSystemMetrics(SM_XVIRTUALSCREEN);
        var top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        var width = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        var height = GetSystemMetrics(SM_CYVIRTUALSCREEN);

        // Some unusual display configurations may report zero virtual dimensions;
        // fall back to the primary monitor while keeping the operation Windows-only.
        if (width <= 0) width = GetSystemMetrics(SM_CXSCREEN);
        if (height <= 0) height = GetSystemMetrics(SM_CYSCREEN);
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException("Не удалось определить размеры рабочего стола.");

        var bounds = new Rectangle(left, top, width, height);
        var bitmap = new DrawingBitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(bounds.Location, System.Drawing.Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private async Task SendScreenshotAsync()
    {
        if (!_saved.AllowRemoteScreen)
        {
            await NotifyPermissionDeniedAsync("На управляемом компьютере запрещена передача снимков экрана.").ConfigureAwait(false);
            return;
        }

        var connection = _connection;
        if (connection is null || connection.IsClosed) return;
        using var bitmap = CaptureScreen();
        using var ms = new MemoryStream();
        bitmap.Save(ms, ImageFormat.Png);
        if (ms.Length > NetworkProtocol.MaxPayloadLength)
        {
            await NotifyPermissionDeniedAsync("Размер снимка экрана превышает допустимый предел 32 МБ.").ConfigureAwait(false);
            return;
        }

        var payload = ms.ToArray();
        try
        {
            // Re-check consent after capture so revoking the permission prevents the send.
            if (!_saved.AllowRemoteScreen)
            {
                await NotifyPermissionDeniedAsync("Передача снимков экрана была отключена на управляемом компьютере.").ConfigureAwait(false);
                return;
            }
            await connection.SendAsync(new MessageHeader { Type = MessageType.Screenshot }, payload).ConfigureAwait(false);
        }
        finally { CryptographicOperations.ZeroMemory(payload); }
    }

    private async Task SendClipboardAsync()
    {
        if (!_saved.AllowRemoteClipboard)
        {
            await NotifyPermissionDeniedAsync("На управляемом компьютере запрещён удалённый доступ к буферу обмена.").ConfigureAwait(false);
            return;
        }

        var connection = _connection;
        if (connection is null || connection.IsClosed) return;
        var text = await DispatcherAsync.InvokeAsync(async () =>
        {
            var desktop = Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
            var clipboard = desktop?.MainWindow?.Clipboard;
            return clipboard is null ? null : await clipboard.TryGetTextAsync();
        }).ConfigureAwait(false);

        if (!_saved.AllowRemoteClipboard)
        {
            await NotifyPermissionDeniedAsync("Доступ к буферу обмена был отключён на управляемом компьютере.").ConfigureAwait(false);
            return;
        }

        text ??= string.Empty;
        if (Encoding.UTF8.GetByteCount(text) > NetworkProtocol.GetPayloadLimit(MessageType.Clipboard))
        {
            await NotifyPermissionDeniedAsync("Текст буфера обмена превышает допустимый предел 1 МБ и не был передан.").ConfigureAwait(false);
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(text);
        try
        {
            if (!_saved.AllowRemoteClipboard)
            {
                await NotifyPermissionDeniedAsync("Доступ к буферу обмена был отключён на управляемом компьютере.").ConfigureAwait(false);
                return;
            }
            await connection.SendAsync(new MessageHeader { Type = MessageType.Clipboard }, bytes).ConfigureAwait(false);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    // Win32 input support (Windows-only project target).
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion U; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData;
        public uint dwFlags, time;
        public IntPtr dwExtraInfo;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    private const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_MOVE = 0x0001, MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008, MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020, MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_WHEEL = 0x0800, MOUSEEVENTF_ABSOLUTE = 0x8000, MOUSEEVENTF_VIRTUALDESK = 0x4000;
    private const uint KEYEVENTF_KEYUP = 0x0002, KEYEVENTF_UNICODE = 0x0004;

    private static bool SendInputChecked(INPUT input)
    {
        if (SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>()) == 1) return true;
        Debug.WriteLine("Не удалось передать событие ввода Windows. Код ошибки: " + Marshal.GetLastWin32Error());
        return false;
    }

    private static void SendMouse(int x, int y, uint flags)
        => SendInputChecked(new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dx = x, dy = y, dwFlags = flags } } });

    private static void MouseClick(uint flags)
        => SendInputChecked(new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = flags } } });

    private static void MouseWheel(int delta)
        => SendInputChecked(new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { mouseData = unchecked((uint)delta), dwFlags = MOUSEEVENTF_WHEEL } } });

    private void SimulateKey(int virtualKey, bool down)
    {
        if (!SendInputChecked(new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = (ushort)virtualKey, dwFlags = down ? 0u : KEYEVENTF_KEYUP } } })) return;
        lock (_inputSync)
        {
            if (down) _pressedKeys.Add(virtualKey);
            else _pressedKeys.Remove(virtualKey);
        }
    }

    private void SetMouseButton(uint downFlag, uint upFlag, bool down)
    {
        if (!SendInputChecked(new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = down ? downFlag : upFlag } } })) return;
        lock (_inputSync)
        {
            if (down) _pressedMouseUps.Add(upFlag);
            else _pressedMouseUps.Remove(upFlag);
        }
    }

    private void ReleaseAllInputs()
    {
        int[] keys;
        uint[] mouseUps;
        lock (_inputSync)
        {
            keys = _pressedKeys.ToArray();
            mouseUps = _pressedMouseUps.ToArray();
            _pressedKeys.Clear();
            _pressedMouseUps.Clear();
        }
        foreach (var key in keys)
            SendInputChecked(new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = (ushort)key, dwFlags = KEYEVENTF_KEYUP } } });
        foreach (var upFlag in mouseUps)
            SendInputChecked(new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = upFlag } } });
    }

    private static void SimulateText(string text)
    {
        var inputs = new List<INPUT>(text.Length * 2);
        foreach (var character in text)
        {
            inputs.Add(new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wScan = character, dwFlags = KEYEVENTF_UNICODE } } });
            inputs.Add(new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wScan = character, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } } });
        }
        if (inputs.Count == 0) return;
        if (SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>()) != inputs.Count)
            Debug.WriteLine("Не удалось передать текстовый ввод Windows. Код ошибки: " + Marshal.GetLastWin32Error());
    }

    public void Dispose() => _ = DisposeAsync().AsTask();

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        var connection = _connection;
        _connection = null;
        connection?.Close(); // Break any in-flight network write before awaiting the stream loop.
        await StopStreamingAsync().ConfigureAwait(false);
        await DispatcherAsync.InvokeAsync(() =>
        {
            OnPropertyChanged(nameof(IsConnected));
            OnPropertyChanged(nameof(IsStreaming));
        }).ConfigureAwait(false);
    }
}
