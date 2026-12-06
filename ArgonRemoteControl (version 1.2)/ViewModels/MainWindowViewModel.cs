using Avalonia.Threading;
using ArgonRemoteControl.Utils;

namespace ArgonRemoteControl.ViewModels;

public sealed class MainWindowViewModel : ViewModelBase, IDisposable, IAsyncDisposable
{
    private readonly NotificationService _notifications = new();
    private object? _currentView;
    private string _currentMode = "Подключение к ПК";
    private bool _isSwitching;
    private string _toastMessage = "";
    private bool _isToastVisible;
    private NotificationKind _toastKind = NotificationKind.Information;
    private CancellationTokenSource? _toastCts;
    private int _disposed;

    public object? CurrentView { get => _currentView; private set => SetProperty(ref _currentView, value); }
    public string CurrentMode
    {
        get => _currentMode;
        private set
        {
            if (!SetProperty(ref _currentMode, value)) return;
            OnPropertyChanged(nameof(IsClientMode));
            OnPropertyChanged(nameof(IsServerMode));
        }
    }
    public bool IsClientMode => CurrentMode == "Подключение к ПК";
    public bool IsServerMode => CurrentMode == "Управление устройствами";

    public string ToastMessage { get => _toastMessage; private set => SetProperty(ref _toastMessage, value); }
    public bool IsToastVisible { get => _isToastVisible; private set => SetProperty(ref _isToastVisible, value); }
    public bool IsToastError => _toastKind == NotificationKind.Error;
    public bool IsToastSuccess => _toastKind == NotificationKind.Success;
    public bool IsToastNotError => _toastKind != NotificationKind.Error;

    public AsyncRelayCommand SetClientModeCommand { get; }
    public AsyncRelayCommand SetServerModeCommand { get; }
    public RelayCommand DismissToastCommand { get; }

    public MainWindowViewModel()
    {
        _notifications.NotificationRequested += OnNotificationRequested;
        SetClientModeCommand = new AsyncRelayCommand(() => SetModeAsync(clientMode: true),
            () => !_isSwitching && !IsClientMode);
        SetServerModeCommand = new AsyncRelayCommand(() => SetModeAsync(clientMode: false),
            () => !_isSwitching && !IsServerMode);
        DismissToastCommand = new RelayCommand(DismissToast);
        CurrentMode = "Подключение к ПК";
        CurrentView = new ClientViewModel(_notifications);
        UpdateCommands();
    }

    private async Task SetModeAsync(bool clientMode)
    {
        if (_isSwitching || Volatile.Read(ref _disposed) != 0) return;
        _isSwitching = true;
        UpdateCommands();
        try
        {
            await DisposeCurrentViewAsync();
            CurrentMode = clientMode ? "Подключение к ПК" : "Управление устройствами";
            CurrentView = clientMode
                ? new ClientViewModel(_notifications)
                : new ServerViewModel(_notifications);
        }
        finally
        {
            _isSwitching = false;
            UpdateCommands();
        }
    }

    private void UpdateCommands()
    {
        SetClientModeCommand.RaiseCanExecuteChanged();
        SetServerModeCommand.RaiseCanExecuteChanged();
    }

    private void OnNotificationRequested(AppNotification notification)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            _toastCts?.Cancel();
            _toastCts?.Dispose();
            _toastCts = new CancellationTokenSource();
            ToastMessage = notification.Message;
            _toastKind = notification.Kind;
            OnPropertyChanged(nameof(IsToastError));
            OnPropertyChanged(nameof(IsToastSuccess));
            OnPropertyChanged(nameof(IsToastNotError));
            IsToastVisible = true;
            _ = HideToastAfterDelayAsync(_toastCts.Token);
        });
    }

    private async Task HideToastAfterDelayAsync(CancellationToken token)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(4.5), token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        Dispatcher.UIThread.Post(() =>
        {
            if (!token.IsCancellationRequested) IsToastVisible = false;
        });
    }

    private void DismissToast()
    {
        _toastCts?.Cancel();
        IsToastVisible = false;
    }

    private async Task DisposeCurrentViewAsync()
    {
        var view = CurrentView;
        CurrentView = null;
        switch (view)
        {
            case IAsyncDisposable asyncDisposable:
                await asyncDisposable.DisposeAsync();
                break;
            case IDisposable disposable:
                disposable.Dispose();
                break;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _notifications.NotificationRequested -= OnNotificationRequested;
        _toastCts?.Cancel();
        _toastCts?.Dispose();
        await DisposeCurrentViewAsync();
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}
