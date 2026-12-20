using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace AlekrythaeCore;

public partial class CosmicGate
{
    private bool _fullscreenRestoreQueued;
    private bool _applyingFullscreen;

    private void AttachFullscreenLifecycle()
    {
        SourceInitialized += (_, _) => { if (_startFullscreen) ApplyWindowedFullscreen(); };
        Activated += (_, _) => QueueFullscreenRestore();
        StateChanged += (_, _) => QueueFullscreenRestore();
        IsVisibleChanged += (_, _) => QueueFullscreenRestore();
        Deactivated += (_, _) => MarkShellFullscreen(false);
        Closed += (_, _) => MarkShellFullscreen(false);
    }

    private void QueueFullscreenRestore()
    {
        if (_applyingFullscreen || _fullscreenRestoreQueued || !ShouldRestoreFullscreen()) return;
        _fullscreenRestoreQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _fullscreenRestoreQueued = false;
            // Another app may have gained focus while this callback was queued.
            if (ShouldRestoreFullscreen()) ApplyWindowedFullscreen();
        }));
    }

    private bool ShouldRestoreFullscreen() => FullscreenPolicy.ShouldRestore(
        _startFullscreen, _isWindowedFullscreen, IsActive, IsVisible,
        WindowState == WindowState.Minimized, _isClosing);

    private void ToggleWindowedFullscreen()
    {
        if (_isWindowedFullscreen) RestoreWindow();
        else ApplyWindowedFullscreen();
    }

    private void ApplyWindowedFullscreen()
    {
        if (_applyingFullscreen || _isClosing) return;
        _applyingFullscreen = true;
        try
        {
            if (!_isWindowedFullscreen) _restoreBounds = new Rect(Left, Top, Width, Height);
            WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            IntPtr handle = new WindowInteropHelper(this).Handle;
            var area = Forms.Screen.FromHandle(handle).Bounds;
            var source = PresentationSource.FromVisual(this);
            Matrix fromDevice = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            Point topLeft = fromDevice.Transform(new Point(area.Left, area.Top));
            Point bottomRight = fromDevice.Transform(new Point(area.Right, area.Bottom));
            Left = topLeft.X;
            Top = topLeft.Y;
            Width = bottomRight.X - topLeft.X;
            Height = bottomRight.Y - topLeft.Y;
            _isWindowedFullscreen = true;
            if (IsActive)
            {
                // HWND_TOP promotes only this active, non-topmost window. No focus stealing.
                SetFullscreenWindowPos(handle, IntPtr.Zero, area.Left, area.Top, area.Width, area.Height, 0x0030);
            }
            MarkShellFullscreen(true);
        }
        finally { _applyingFullscreen = false; }
    }

    private void RestoreWindow()
    {
        _isWindowedFullscreen = false;
        MarkShellFullscreen(false);
        WindowState = WindowState.Normal;
        ResizeMode = ResizeMode.NoResize;
        if (_restoreBounds.Width <= 0 || _restoreBounds.Height <= 0) return;
        Left = _restoreBounds.Left;
        Top = _restoreBounds.Top;
        Width = _restoreBounds.Width;
        Height = _restoreBounds.Height;
    }

    private bool MarkShellFullscreen(bool fullscreen)
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return false;
        object? instance = null;
        try
        {
            Type? taskbarType = Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11D0-958A-006097C9A090"));
            if (taskbarType == null) return false;
            instance = Activator.CreateInstance(taskbarType);
            if (instance is not IFullscreenTaskbar taskbar) return false;
            int initialized = taskbar.HrInit();
            // Windows moves its taskbar below an active window marked fullscreen.
            int marked = taskbar.MarkFullscreenWindow(handle, fullscreen);
            if (marked < 0)
                AppendWebLog($"fullscreen shell: init=0x{initialized:X8}, mark=0x{marked:X8}");
            return marked >= 0;
        }
        catch (Exception error) when (error is COMException or NotImplementedException or InvalidCastException)
        {
            AppendWebLog("fullscreen shell unavailable: " + error.Message);
            return false;
        }
        finally
        {
            if (instance != null && Marshal.IsComObject(instance)) Marshal.ReleaseComObject(instance);
        }
    }

    [DllImport("user32.dll", EntryPoint = "SetWindowPos", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFullscreenWindowPos(IntPtr hwnd, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);

    [ComImport, Guid("602D4995-B13A-429B-A66E-1935E44F4317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFullscreenTaskbar
    {
        [PreserveSig] int HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
        [PreserveSig] int MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
    }
}
