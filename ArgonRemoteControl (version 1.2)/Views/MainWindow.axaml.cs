using Avalonia.Controls;
using ArgonRemoteControl.ViewModels;
using ArgonRemoteControl.Utils;
using System.Diagnostics;

namespace ArgonRemoteControl.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainWindowViewModel();
    }

    protected override async void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        try
        {
            if (DataContext is IAsyncDisposable asyncDisposable)
                await asyncDisposable.DisposeAsync();
            else if (DataContext is IDisposable disposable)
                disposable.Dispose();
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Не удалось корректно завершить работу приложения: " + RussianErrorMessages.From(ex));
        }
        finally
        {
            // Base OnClosed was raised before awaiting asynchronous cleanup.
        }
    }
}
