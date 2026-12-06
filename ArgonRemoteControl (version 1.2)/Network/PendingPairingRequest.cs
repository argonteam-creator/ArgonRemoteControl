namespace ArgonRemoteControl.Network;

/// <summary>One incoming connection awaiting a decision on both computers.</summary>
public sealed class PendingPairingRequest : IDisposable
{
    private readonly object _sync = new();
    private readonly TaskCompletionSource<bool> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _dialogCts;
    private bool? _serverAccepted;
    private bool? _clientAccepted;

    public string RemoteIp { get; }
    public string DeviceName { get; }
    public string Code { get; }
    /// <summary>Token used to close the server confirmation window on timeout or rejection. </summary>
    public CancellationToken DialogCancellationToken => _dialogCts.Token;
    public Task<bool> DecisionTask => _completion.Task;

    public PendingPairingRequest(
        string remoteIp, string deviceName, string code, CancellationToken cancellationToken)
    {
        RemoteIp = remoteIp;
        DeviceName = deviceName;
        Code = code;
        _dialogCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    }

    public void SetServerDecision(bool accepted) => SetDecision(serverSide: true, accepted);
    public void SetClientDecision(bool accepted) => SetDecision(serverSide: false, accepted);

    public Task<bool> WaitForDecisionAsync(CancellationToken cancellationToken)
        => DecisionTask.WaitAsync(cancellationToken);

    /// <summary>Closes the local confirmation window when the other endpoint rejects the request.</summary>
    public void CancelDialog()
    {
        try { _dialogCts.Cancel(); } catch (ObjectDisposedException) { }
    }

    private void SetDecision(bool serverSide, bool accepted)
    {
        var cancelDialog = false;
        lock (_sync)
        {
            if (_completion.Task.IsCompleted) return;

            if (serverSide)
            {
                if (_serverAccepted.HasValue) return;
                _serverAccepted = accepted;
            }
            else
            {
                if (_clientAccepted.HasValue) return;
                _clientAccepted = accepted;
            }

            // A single rejection is enough to reject the connection. Approval requires both sides.
            if (!accepted)
            {
                _completion.TrySetResult(false);
                cancelDialog = true;
            }
            else if (_serverAccepted == true && _clientAccepted == true)
            {
                _completion.TrySetResult(true);
            }
        }

        // Never execute cancellation callbacks while holding the state lock.
        if (cancelDialog) CancelDialog();
    }

    public void Dispose()
    {
        CancelDialog();
        _dialogCts.Dispose();
    }
}
