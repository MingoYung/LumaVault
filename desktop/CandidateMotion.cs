using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace LumaVault.Desktop
{
    // The panel belongs to Weasel. Only follow its bounds while its editor has focus.
    internal sealed class CandidateMotion : IDisposable
    {
        private readonly Timer frames = new Timer { Interval = 15 };
        private readonly Stopwatch clock = new Stopwatch();
        private readonly CandidateGlass glass = new CandidateGlass();
        private IntPtr editor, panel;
        private readonly WinEventCallback onPanelEvent;
        private IntPtr events;
        private uint monitoredThread;

        internal CandidateMotion()
        {
            frames.Tick += delegate { DrawFrame(); };
            onPanelEvent = OnPanelEvent;
            if (Allowed()) glass.Prepare();
        }

        internal static bool Allowed()
        {
            return !SystemInformation.HighContrast;
        }

        internal void Begin(IntPtr foreground)
        {
            if (panel != IntPtr.Zero && editor == foreground && IsWindowVisible(panel))
            {
                DrawFrame();
                return;
            }
            if (editor != foreground || panel != IntPtr.Zero) Finish();
            editor = foreground;
            glass.Prepare();
            // A Rime wakeup precedes the candidate HWND's first paint. Observe
            // SHOW even when there is no visible candidate to enumerate yet.
            uint process;
            uint preferred = GetWindowThreadProcessId(FocusWindow(), out process);
            WatchThread(preferred, process);
            frames.Interval = 15;
            clock.Restart();
            frames.Start();
            DrawFrame();
        }

        private void DrawFrame()
        {
            if (GetForegroundWindow() != editor || !Allowed()) { Finish(); return; }
            if (panel == IntPtr.Zero)
            {
                if (clock.ElapsedMilliseconds > 240) { Finish(); return; }
                uint process;
                panel = FindPanel(GetWindowThreadProcessId(FocusWindow(), out process));
                if (panel == IntPtr.Zero)
                    panel = FindPanel(GetWindowThreadProcessId(editor, out process));
                if (panel == IntPtr.Zero)
                {
                    IntPtr server = FindWindow("WeaselIPCWindow_1.0", null);
                    if (server != IntPtr.Zero) panel = FindPanel(GetWindowThreadProcessId(server, out process));
                }
                if (panel == IntPtr.Zero) return;
                uint thread = GetWindowThreadProcessId(panel, out process);
                // Delivery stays on our UI thread, scoped to the verified panel's
                // process and thread. The callback acts only on the panel itself.
                WatchThread(thread, process);
                frames.Interval = events == IntPtr.Zero ? 15 : 32;
            }
            BoundsRect bar;
            if (!IsWindowVisible(panel) || !GetWindowRect(panel, out bar))
            { Finish(); return; }
            double scale = Math.Max(1, GetDpiForWindow(panel) / 96.0);
            // Match the native theme's 3-DIP shadow, 1-DIP border and 2-DIP offset.
            int shadow = (int)(3 * scale), border = (int)scale;
            int side = 2 * shadow - shadow / 2 + 2 * border;
            int vertical = side + (int)(2 * scale);
            var bounds = Rectangle.FromLTRB(bar.left + side, bar.top + vertical,
                                            bar.right - side, bar.bottom - vertical);
            if (bounds.Width < 24 * scale || bounds.Height < 16 * scale ||
                bounds.Width > 1200 * scale || bounds.Height > 500 * scale)
            { Finish(); return; }
            glass.Track(panel, bounds, (int)Math.Ceiling(scale), 8 * scale);
        }

        private IntPtr FocusWindow()
        {
            var info = new GuiThreadInfo { Size = Marshal.SizeOf(typeof(GuiThreadInfo)) };
            if (GetGUIThreadInfo(0, ref info) && info.Focus != IntPtr.Zero &&
                (info.Active == editor || GetAncestor(info.Focus, 3) == editor || IsChild(editor, info.Focus)))
                return info.Focus;
            return editor;
        }

        private void WatchThread(uint thread, uint process)
        {
            if (thread == 0 || process == 0 || (monitoredThread == thread && events != IntPtr.Zero)) return;
            if (events != IntPtr.Zero) UnhookWinEvent(events);
            monitoredThread = thread;
            events = SetWinEventHook(0x8001, 0x800b, IntPtr.Zero, onPanelEvent, process, thread, 0);
        }

        private void OnPanelEvent(IntPtr hook, uint eventId, IntPtr window, int objectId,
                                  int childId, uint threadId, uint timestamp)
        {
            if (hook != events || objectId != 0 || childId != 0 || window == IntPtr.Zero) return;
            if (panel == IntPtr.Zero && eventId == 0x8002)
            {
                DrawFrame();
                return;
            }
            if (window != panel) return;
            // Always consult the current state; queued events may be superseded.
            if (eventId == 0x8001 || eventId == 0x8002 || eventId == 0x8003 || eventId == 0x800b)
                DrawFrame();
        }

        private void Finish()
        {
            frames.Stop();
            if (events != IntPtr.Zero) UnhookWinEvent(events);
            events = IntPtr.Zero;
            monitoredThread = 0;
            glass.Hide();
            panel = IntPtr.Zero;
            editor = IntPtr.Zero;
        }

        private static IntPtr FindPanel(uint thread)
        {
            if (thread == 0) return IntPtr.Zero;
            IntPtr result = IntPtr.Zero;
            EnumThreadWindows(thread, delegate(IntPtr handle, IntPtr _)
            {
                const int required = 0x08000088; // no-activate, topmost tool window
                if (!IsWindowVisible(handle) || (GetWindowLong(handle, -20) & required) != required) return true;
                var name = new StringBuilder(64);
                if (GetClassName(handle, name, name.Capacity) == 0 ||
                    !name.ToString().StartsWith("ATL:", StringComparison.Ordinal)) return true;
                if (!WeaselClass(handle)) return true;
                result = handle;
                return false;
            }, IntPtr.Zero);
            return result;
        }

        private static bool WeaselClass(IntPtr window)
        {
            IntPtr module = GetClassLongPtr(window, -16); // OS window-class registration
            if (module == IntPtr.Zero) return false;
            uint pid;
            GetWindowThreadProcessId(window, out pid);
            IntPtr process = OpenProcess(0x0400, false, pid); // query metadata only
            if (process == IntPtr.Zero) return false;
            var mapped = new StringBuilder(1024);
            try
            {
                if (GetMappedFileName(process, module, mapped, mapped.Capacity) == 0) return false;
            }
            finally { CloseHandle(process); }
            string path = mapped.ToString();
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            foreach (string folder in new [] {"System32", "SysWOW64"})
                if (String.Equals(path, DevicePath(Path.Combine(windows, folder, "weasel.dll")),
                                  StringComparison.OrdinalIgnoreCase)) return true;
            string program = DevicePath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Rime"));
            if (program == null || !path.StartsWith(program + @"\weasel-", StringComparison.OrdinalIgnoreCase)) return false;
            return String.Equals(Path.GetFileName(path), "WeaselServer.exe", StringComparison.OrdinalIgnoreCase);
        }

        private static string DevicePath(string file)
        {
            var device = new StringBuilder(512);
            return QueryDosDevice(file.Substring(0, 2), device, device.Capacity) == 0 ?
                   null : device.ToString() + file.Substring(2);
        }

        public void Dispose()
        {
            Finish();
            frames.Dispose();
            glass.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)] private struct BoundsRect { internal int left, top, right, bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct GuiThreadInfo
        {
            internal int Size, Flags;
            internal IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
            internal BoundsRect CaretRect;
        }
        private delegate bool EnumWindow(IntPtr window, IntPtr parameter);
        private delegate void WinEventCallback(IntPtr hook, uint eventId, IntPtr hwnd, int objectId, int childId,
                                               uint threadId, uint timestamp);
        [DllImport("user32")] private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module,
            WinEventCallback callback, uint process, uint thread, uint flags);
        [DllImport("user32")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
        [DllImport("user32")] private static extern IntPtr GetAncestor(IntPtr window, uint flag);
        [DllImport("user32")] private static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("user32")] private static extern bool EnumThreadWindows(uint thread, EnumWindow callback, IntPtr parameter);
        [DllImport("user32")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32")] private static extern bool GetWindowRect(IntPtr window, out BoundsRect rectangle);
        [DllImport("user32")] private static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32", CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int length);
        [DllImport("user32", EntryPoint="GetClassLongPtrW")] private static extern IntPtr GetClassLongPtr(IntPtr window, int index);
        [DllImport("user32", EntryPoint="GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32", CharSet=CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string title);
        [DllImport("kernel32")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32")] private static extern bool CloseHandle(IntPtr process);
        [DllImport("psapi", CharSet=CharSet.Unicode)] private static extern uint GetMappedFileName(IntPtr process, IntPtr module, StringBuilder file, int length);
        [DllImport("kernel32", CharSet=CharSet.Unicode)] private static extern uint QueryDosDevice(string drive, StringBuilder name, int length);
    }
}
