using Avalonia.Input;
using AvaloniaControl = Avalonia.Controls.Control;
using AvaloniaUserControl = Avalonia.Controls.UserControl;
using AvaloniaKeyEventArgs = Avalonia.Input.KeyEventArgs;
using Bitmap = Avalonia.Media.Imaging.Bitmap;
using ArgonRemoteControl.ViewModels;

namespace ArgonRemoteControl.Views;

public partial class ServerView : AvaloniaUserControl
{
    private readonly HashSet<Key> _sentKeyEvents = new();
    private long _lastMouseMoveTimestamp;
    private ServerViewModel? VM => DataContext as ServerViewModel;

    public ServerView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => Focus();
    }

    private async void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (VM is null || sender is not AvaloniaControl control) return;
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var last = Interlocked.Read(ref _lastMouseMoveTimestamp);
        if (System.Diagnostics.Stopwatch.GetElapsedTime(last, now) < TimeSpan.FromMilliseconds(16)) return;
        Interlocked.Exchange(ref _lastMouseMoveTimestamp, now);
        var image = VM.Frame ?? VM.Screenshot;
        if (image is null || control.Bounds.Width <= 0 || control.Bounds.Height <= 0) return;
        var position = e.GetPosition(control);
        if (!TryNormalizePosition(position.X, position.Y, control.Bounds.Width, control.Bounds.Height, image, out var x, out var y))
            return;
        await VM.SendMouseMove(x, y);
    }

    private async void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (VM is null || !VM.IsStreaming || VM.SelectedClient?.AllowMouse != true || sender is not AvaloniaControl control) return;
        var image = VM.Frame ?? VM.Screenshot;
        if (image is null || !TryGetNormalizedPosition(e.GetPosition(control), control, image, out var x, out var y)) return;
        control.Focus();
        // Ensure the remote pointer is moved to the click location even if a pointer-move event was throttled.
        await VM.SendMouseMove(x, y);
        var point = e.GetCurrentPoint(control);
        switch (point.Properties.PointerUpdateKind)
        {
            case PointerUpdateKind.LeftButtonPressed: await VM.SendMouseClick("left_down"); break;
            case PointerUpdateKind.RightButtonPressed: await VM.SendMouseClick("right_down"); break;
            case PointerUpdateKind.MiddleButtonPressed: await VM.SendMouseClick("middle_down"); break;
        }
    }

    private async void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (VM is null || sender is not AvaloniaControl control) return;
        var point = e.GetCurrentPoint(control);
        switch (point.Properties.PointerUpdateKind)
        {
            case PointerUpdateKind.LeftButtonReleased: await VM.SendMouseClick("left_up"); break;
            case PointerUpdateKind.RightButtonReleased: await VM.SendMouseClick("right_up"); break;
            case PointerUpdateKind.MiddleButtonReleased: await VM.SendMouseClick("middle_up"); break;
        }
    }

    private async void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (VM is null || !VM.IsStreaming || VM.SelectedClient?.AllowMouse != true || sender is not AvaloniaControl control) return;
        var image = VM.Frame ?? VM.Screenshot;
        if (image is null || !TryGetNormalizedPosition(e.GetPosition(control), control, image, out _, out _)) return;
        await VM.SendMouseWheel((int)Math.Round(e.Delta.Y * 120));
    }

    private async void OnKeyDown(object? sender, AvaloniaKeyEventArgs e)
    {
        if (VM is null || !VM.IsStreaming || VM.SelectedClient?.AllowKeyboard != true || !TryGetVirtualKey(e.Key, out var vk)) return;
        var isModifier = e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift;
        var isShortcut = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var isControlKey = IsNonTextKey(e.Key);
        if (!isModifier && !isShortcut && !isControlKey) return;
        if (_sentKeyEvents.Add(e.Key)) await VM.SendKey(vk, true);
        e.Handled = true;
    }

    private async void OnKeyUp(object? sender, AvaloniaKeyEventArgs e)
    {
        if (VM is null || !_sentKeyEvents.Remove(e.Key) || !TryGetVirtualKey(e.Key, out var vk)) return;
        await VM.SendKey(vk, false);
        e.Handled = true;
    }

    private async void OnTextInput(object? sender, TextInputEventArgs e)
    {
        if (VM is null || !VM.IsStreaming || VM.SelectedClient?.AllowKeyboard != true || string.IsNullOrEmpty(e.Text)) return;
        if (_sentKeyEvents.Contains(Key.LeftCtrl) || _sentKeyEvents.Contains(Key.RightCtrl) ||
            _sentKeyEvents.Contains(Key.LeftAlt) || _sentKeyEvents.Contains(Key.RightAlt)) return;
        var printable = new string(e.Text.Where(c => !char.IsControl(c)).ToArray());
        if (printable.Length > 0) await VM.SendText(printable);
    }


    private static bool TryGetNormalizedPosition(Avalonia.Point position, AvaloniaControl control, Bitmap bitmap,
        out double nx, out double ny)
        => TryNormalizePosition(position.X, position.Y, control.Bounds.Width, control.Bounds.Height, bitmap, out nx, out ny);

    private static bool TryNormalizePosition(double x, double y, double viewportWidth, double viewportHeight, Bitmap bitmap,
        out double nx, out double ny)
    {
        var imageWidth = bitmap.PixelSize.Width;
        var imageHeight = bitmap.PixelSize.Height;
        if (!double.IsFinite(viewportWidth) || !double.IsFinite(viewportHeight) ||
            viewportWidth <= 0 || viewportHeight <= 0 || imageWidth <= 0 || imageHeight <= 0)
        {
            nx = ny = 0;
            return false;
        }
        var scale = Math.Min(viewportWidth / imageWidth, viewportHeight / imageHeight);
        var drawWidth = imageWidth * scale;
        var drawHeight = imageHeight * scale;
        var left = (viewportWidth - drawWidth) / 2;
        var top = (viewportHeight - drawHeight) / 2;
        nx = ny = 0;
        if (x < left || y < top || x > left + drawWidth || y > top + drawHeight) return false;
        nx = Math.Clamp((x - left) / drawWidth, 0, 1);
        ny = Math.Clamp((y - top) / drawHeight, 0, 1);
        return true;
    }

    private static bool IsNonTextKey(Key key) => key is
        Key.Enter or Key.Escape or Key.Back or Key.Delete or Key.Insert or Key.Tab or
        Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown or
        Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or
        Key.CapsLock or Key.NumLock or Key.Scroll or Key.PrintScreen or Key.Pause or
        Key.F1 or Key.F2 or Key.F3 or Key.F4 or Key.F5 or Key.F6 or Key.F7 or Key.F8 or
        Key.F9 or Key.F10 or Key.F11 or Key.F12;

    private static bool TryGetVirtualKey(Key key, out int vk)
    {
        vk = key switch
        {
            Key.Back => 0x08, Key.Tab => 0x09, Key.Enter => 0x0D, Key.Escape => 0x1B,
            Key.Space => 0x20, Key.PageUp => 0x21, Key.PageDown => 0x22, Key.End => 0x23, Key.Home => 0x24,
            Key.Left => 0x25, Key.Up => 0x26, Key.Right => 0x27, Key.Down => 0x28, Key.Insert => 0x2D, Key.Delete => 0x2E,
            Key.LeftShift => 0xA0, Key.RightShift => 0xA1, Key.LeftCtrl => 0xA2, Key.RightCtrl => 0xA3,
            Key.LeftAlt => 0xA4, Key.RightAlt => 0xA5, Key.CapsLock => 0x14, Key.NumLock => 0x90,
            Key.Scroll => 0x91, Key.PrintScreen => 0x2C, Key.Pause => 0x13,
            Key.F1 => 0x70, Key.F2 => 0x71, Key.F3 => 0x72, Key.F4 => 0x73, Key.F5 => 0x74, Key.F6 => 0x75,
            Key.F7 => 0x76, Key.F8 => 0x77, Key.F9 => 0x78, Key.F10 => 0x79, Key.F11 => 0x7A, Key.F12 => 0x7B,
            _ => 0
        };
        if (vk != 0) return true;

        var name = key.ToString();
        if (name.Length == 1 && char.IsAsciiLetterOrDigit(name[0]))
        {
            vk = char.ToUpperInvariant(name[0]);
            return true;
        }
        return false;
    }
}
