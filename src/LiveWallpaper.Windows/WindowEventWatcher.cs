using System.Runtime.InteropServices;
using LiveWallpaper.Core.Diagnostics;
using LiveWallpaper.Windows.Interop;

namespace LiveWallpaper.Windows;

/// <summary>
/// Calls back when any top-level window is minimized, restored, cloaked, uncloaked, brought to the front, or finishes a
/// drag or resize: the cheap, infrequent events that usually go with a screen being covered or revealed. The callback runs on the thread that created the watcher, from its message loop, so that
/// thread must pump messages; debounce it there. One watcher per process.
/// </summary>
/// <remarks>
/// Some events are left out on purpose because they fire for far more than top-level windows, and each delivery wakes the
/// engine: EVENT_OBJECT_LOCATIONCHANGE fires on every mouse move, and EVENT_OBJECT_SHOW/HIDE for every menu, tooltip and
/// list item. Maximizing, restoring and showing a window without focusing it are caught by a periodic check instead.
/// </remarks>
public sealed unsafe class WindowEventWatcher : IDisposable
{
    private static readonly (uint Min, uint Max)[] s_events =
    [
        (User32.EVENT_SYSTEM_FOREGROUND, User32.EVENT_SYSTEM_FOREGROUND),
        (User32.EVENT_SYSTEM_MOVESIZEEND, User32.EVENT_SYSTEM_MOVESIZEEND),
        (User32.EVENT_SYSTEM_MINIMIZESTART, User32.EVENT_SYSTEM_MINIMIZEEND),
        (User32.EVENT_OBJECT_CLOAKED, User32.EVENT_OBJECT_UNCLOAKED),
    ];

    private static WindowEventWatcher? s_current;

    private readonly Action _onChange;
    private readonly List<nint> _hooks = [];

    public WindowEventWatcher(Action onChange)
    {
        ArgumentNullException.ThrowIfNull(onChange);
        if (s_current is not null)
        {
            throw new InvalidOperationException("Only one window event watcher can run at a time.");
        }
        _onChange = onChange;
        s_current = this;
        foreach (var (min, max) in s_events)
        {
            var hook = User32.SetWinEventHook(min, max, 0, &OnEvent, 0, 0, User32.WINEVENT_OUTOFCONTEXT);
            if (hook == 0)
            {
                Log.Error("engine", $"event=window-hook-failed min=0x{min:X} max=0x{max:X} error={Marshal.GetLastPInvokeError()}");
                continue;
            }
            _hooks.Add(hook);
        }
    }

    /// <summary>How many of the event hooks were installed; fewer than all means some window changes are only noticed by the periodic check.</summary>
    public int HookCount => _hooks.Count;

    public void Dispose()
    {
        foreach (var hook in _hooks)
        {
            User32.UnhookWinEvent(hook);
        }
        _hooks.Clear();
        if (ReferenceEquals(s_current, this))
        {
            s_current = null;
        }
    }

    [UnmanagedCallersOnly]
    private static void OnEvent(nint hook, uint eventType, nint hwnd, int objectId, int childId, uint threadId, uint time)
    {
        // Only whole top-level windows: skip the cursor, carets, menus' items and child controls.
        if (objectId != User32.OBJID_WINDOW || childId != 0 || hwnd == 0 || User32.GetAncestor(hwnd, User32.GA_PARENT) != User32.GetDesktopWindow())
        {
            return;
        }
        try
        {
            s_current?._onChange();
        }
        catch (Exception ex)
        {
            Log.Error("engine", "event=window-event-handler-failed", ex);
        }
    }
}
