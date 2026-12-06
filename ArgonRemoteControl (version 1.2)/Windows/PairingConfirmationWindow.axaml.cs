using Avalonia.Controls;

namespace ArgonRemoteControl.Windows;

public partial class PairingConfirmationWindow : Window
{
    public string PairingCode { get; }
    public string DialogTitle { get; }
    public string RemoteDescription { get; }

    public PairingConfirmationWindow(string code, string remoteDescription, bool serverSide)
    {
        PairingCode = code;
        DialogTitle = serverSide ? "Подтвердите входящее подключение" : "Подтвердите подключение к серверу";
        RemoteDescription = serverSide
            ? $"Компьютер {remoteDescription} запрашивает удалённое подключение."
            : $"Подключение к управляющему компьютеру {remoteDescription}.";
        InitializeComponent();
        DataContext = this;
    }

    private void Approve_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close(true);
    private void Reject_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close(false);
}
