using System.Runtime.InteropServices;
using LiveWallpaper.Core.Diagnostics;
using LiveWallpaper.Windows.Interop;

namespace LiveWallpaper.Windows;

public enum MessageWindowEvent
{
    ExplorerRestarted,
    DisplayChanged,
    CloseRequested,
    AttachmentCheckDue,
    CoverageCheckDue,
}

public sealed unsafe class MessageWindow : IDisposable
{
    public const string ClassName = "LiveWallpaper.Engine.MessageWindow";

    private const nuint DebounceTimerId = 1;
    private const nuint AttachmentTimerId = 2;
    private const nuint CoverageTimerId = 3;
    private const nuint CoveragePollTimerId = 4;
    private const uint DebounceMs = 500;
    // Window drags send a stream of move events; checking coverage at most this often keeps the cost negligible.
    private const uint CoverageDebounceMs = 100;

    private static readonly uint s_taskbarCreated = User32.RegisterWindowMessage("TaskbarCreated");
    private static readonly Lock s_registerGate = new();
    private static bool s_registered;
    private static MessageWindow? s_current;

    private readonly Action<MessageWindowEvent> _onEvent;
    private MessageWindowEvent? _pending;
    private bool _coverageCheckPending;

    public MessageWindow(Action<MessageWindowEvent> onEvent)
    {
        _onEvent = onEvent;
        var instance = Kernel32.GetModuleHandle(null);
        EnsureClassRegistered(instance);
        s_current = this;
        Handle = User32.CreateWindowEx(
            (uint)User32.WS_EX_TOOLWINDOW,
            ClassName,
            "Live Wallpaper Engine",
            unchecked((uint)User32.WS_POPUP),
            0, 0, 0, 0, 0, 0, instance, 0);
        if (Handle == 0)
        {
            s_current = null;
            throw new InvalidOperationException($"Could not create the engine message window (error {Marshal.GetLastPInvokeError()}).");
        }
    }

    public nint Handle { get; }

    public Func<uint, nuint, nint, bool>? RawMessageHandler { get; set; }

    public static nint FindRunning() => User32.FindWindow(ClassName, null);

    public static void PostClose(nint window) => User32.PostMessage(window, User32.WM_CLOSE, 0, 0);

    public static void Quit() => User32.PostQuitMessage(0);

    public void StartAttachmentChecks(uint intervalMs) => User32.SetTimer(Handle, AttachmentTimerId, intervalMs, 0);

    /// <summary>Raises <see cref="MessageWindowEvent.CoverageCheckDue"/> every <paramref name="intervalMs"/>, for changes no window event reports.</summary>
    public void StartCoverageChecks(uint intervalMs) => User32.SetTimer(Handle, CoveragePollTimerId, intervalMs, 0);

    /// <summary>
    /// Raises <see cref="MessageWindowEvent.CoverageCheckDue"/> shortly, once however many times this is called in the
    /// meantime. Call on the window's thread.
    /// </summary>
    public void RequestCoverageCheck()
    {
        if (_coverageCheckPending)
        {
            return;
        }
        _coverageCheckPending = true;
        User32.SetTimer(Handle, CoverageTimerId, CoverageDebounceMs, 0);
    }

    public void RunMessageLoop()
    {
        while (User32.GetMessage(out var msg, 0, 0, 0) > 0)
        {
            User32.TranslateMessage(msg);
            User32.DispatchMessage(msg);
        }
    }

    public void Dispose()
    {
        if (User32.IsWindow(Handle))
        {
            User32.KillTimer(Handle, DebounceTimerId);
            User32.KillTimer(Handle, AttachmentTimerId);
            User32.KillTimer(Handle, CoverageTimerId);
            User32.KillTimer(Handle, CoveragePollTimerId);
            User32.DestroyWindow(Handle);
        }
        if (ReferenceEquals(s_current, this))
        {
            s_current = null;
        }
    }

    private void Debounce(MessageWindowEvent e)
    {
        if (_pending != MessageWindowEvent.ExplorerRestarted)
        {
            _pending = e;
        }
        User32.SetTimer(Handle, DebounceTimerId, DebounceMs, 0);
    }

    private void Raise(MessageWindowEvent e)
    {
        try
        {
            _onEvent(e);
        }
        catch (Exception ex)
        {
            Log.Error("engine", $"event=handler-failed message={e}", ex);
        }
    }

    private nint OnMessage(uint msg, nuint wParam, nint lParam, nint hwnd)
    {
        if (msg == s_taskbarCreated)
        {
            Debounce(MessageWindowEvent.ExplorerRestarted);
            return 0;
        }
        if (RawMessageHandler is { } handler && handler(msg, wParam, lParam))
        {
            return 0;
        }
        switch (msg)
        {
            case User32.WM_DISPLAYCHANGE:
            case User32.WM_DPICHANGED:
                Debounce(MessageWindowEvent.DisplayChanged);
                return 0;
            case User32.WM_SETTINGCHANGE when wParam == User32.SPI_SETWORKAREA:
                Debounce(MessageWindowEvent.DisplayChanged);
                return 0;
            case User32.WM_TIMER when wParam == DebounceTimerId:
                User32.KillTimer(hwnd, DebounceTimerId);
                var pending = _pending;
                _pending = null;
                if (pending is { } e)
                {
                    Raise(e);
                }
                return 0;
            case User32.WM_TIMER when wParam == CoverageTimerId:
                User32.KillTimer(hwnd, CoverageTimerId);
                _coverageCheckPending = false;
                Raise(MessageWindowEvent.CoverageCheckDue);
                return 0;
            case User32.WM_TIMER when wParam == CoveragePollTimerId:
                Raise(MessageWindowEvent.CoverageCheckDue);
                return 0;
            case User32.WM_TIMER when wParam == AttachmentTimerId:
                Raise(MessageWindowEvent.AttachmentCheckDue);
                return 0;
            case User32.WM_CLOSE:
                Raise(MessageWindowEvent.CloseRequested);
                return 0;
            default:
                return User32.DefWindowProc(hwnd, msg, wParam, lParam);
        }
    }

    private static void EnsureClassRegistered(nint instance)
    {
        lock (s_registerGate)
        {
            if (s_registered)
            {
                return;
            }
            fixed (char* className = ClassName)
            {
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)sizeof(WNDCLASSEXW),
                    lpfnWndProc = &WndProc,
                    hInstance = instance,
                    lpszClassName = className,
                };
                if (User32.RegisterClassEx(wc) == 0)
                {
                    throw new InvalidOperationException($"Could not register the engine window class (error {Marshal.GetLastPInvokeError()}).");
                }
            }
            s_registered = true;
        }
    }

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        var current = s_current;
        return current is not null && current.Handle == hwnd
            ? current.OnMessage(msg, wParam, lParam, hwnd)
            : User32.DefWindowProc(hwnd, msg, wParam, lParam);
    }
}
