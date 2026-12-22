namespace AudioSwitch;

// A completed result must survive cleanup of the operation that produced it.
internal sealed class SwitchNotifications : IDisposable
{
    private SwitchToast? current;
    private bool progress;
    internal void Show(SwitchToast? next, bool isProgress = false)
    {
        CloseCurrent();
        current = next;
        progress = isProgress;
        current?.Show();
    }
    internal void ClearProgress()
    {
        if (progress) CloseCurrent();
        progress = false;
    }
    private void CloseCurrent()
    {
        if (current is { IsDisposed: false }) current.Close();
        current?.Dispose();
        current = null;
    }
    public void Dispose() => CloseCurrent();
}
