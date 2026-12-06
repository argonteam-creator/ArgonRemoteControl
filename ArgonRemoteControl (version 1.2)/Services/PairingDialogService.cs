using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ArgonRemoteControl.Windows;

namespace ArgonRemoteControl.Services;

public static class PairingDialogService
{
    public static Task<bool> ShowAsync(
        string code, string remoteDescription, bool serverSide, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(async () =>
        {
            PairingConfirmationWindow? dialog = null;
            CancellationTokenRegistration registration = default;
            try
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    completion.TrySetResult(false);
                    return;
                }

                var desktop = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
                var owner = desktop?.MainWindow;
                if (owner is null)
                {
                    completion.TrySetResult(false);
                    return;
                }

                dialog = new PairingConfirmationWindow(code, remoteDescription, serverSide);
                registration = cancellationToken.Register(() => Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        if (dialog?.IsVisible == true) dialog.Close(false);
                    }
                    catch { }
                }));

                var result = await dialog.ShowDialog<bool>(owner);
                completion.TrySetResult(result);
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
            finally
            {
                registration.Dispose();
            }
        });
        return completion.Task;
    }
}
