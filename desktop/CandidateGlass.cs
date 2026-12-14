using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LumaVault.Desktop
{
    // A single persistent, non-activating blur surface. Weasel owns all text,
    // selection, borders, shadows and hit testing in the native window above it.
    internal sealed class CandidateGlass : NativeWindow, IDisposable
    {
        private CandidateBackdrop host;
        private bool triedHost, configured, dark, transparent, acrylic, extendedFrame;
        private Rectangle lastBounds;

        internal void Prepare()
        {
            const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
            bool darkMode = Equals(Registry.GetValue(key, "AppsUseLightTheme", 1), 0);
            bool transparency = !Equals(Registry.GetValue(key, "EnableTransparency", 1), 0);
            if (configured && darkMode == dark && transparency == transparent) return;
            dark = darkMode;
            transparent = transparency;
            if (Handle == IntPtr.Zero)
            {
                CreateHandle(new CreateParams {
                    Caption = "Luma · 玻璃背板",
                    Style = unchecked((int)0x88000000), // POPUP | DISABLED; no system frame or frame shadow
                    ExStyle = 0x082000a8 // NOACTIVATE | NOREDIRECTIONBITMAP | TRANSPARENT | TOOLWINDOW | TOPMOST
                });
            }
            if (transparent && !triedHost)
            {
                triedHost = true;
                var material = new CandidateBackdrop();
                if (material.TryAttach(Handle)) host = material;
            }
            if (host != null) host.Show(transparent);
            if (host != null && transparent)
            {
                // The sprite already supplies blur and its rounded clip. Extending
                // DWM's non-client frame here would add a separate window shadow.
                if (extendedFrame)
                {
                    var clear = new Margins();
                    DwmExtendFrameIntoClientArea(Handle, ref clear);
                    int defaults = 0, none = 1;
                    DwmSetWindowAttribute(Handle, 33, ref defaults, 4);
                    DwmSetWindowAttribute(Handle, 38, ref none, 4);
                    extendedFrame = false;
                }
                acrylic = true;
                configured = true;
                return;
            }
            int theme = dark ? 1 : 0, type = transparent && host == null ? 3 : 1;
            int noBorder = unchecked((int)0xfffffffe), rounded = 2;
            DwmSetWindowAttribute(Handle, 20, ref theme, 4);
            DwmSetWindowAttribute(Handle, 33, ref rounded, 4);
            DwmSetWindowAttribute(Handle, 34, ref noBorder, 4);
            var margins = new Margins { Left = -1, Top = -1, Right = -1, Bottom = -1 };
            bool extended = DwmExtendFrameIntoClientArea(Handle, ref margins) == 0;
            extendedFrame = extended;
            bool accepted = DwmSetWindowAttribute(Handle, 38, ref type, 4) == 0;
            acrylic = transparent && accepted && extended;
            configured = true;
            InvalidateRect(Handle, IntPtr.Zero, true);
        }

        internal void Track(IntPtr panel, Rectangle bounds, int inset, double radius)
        {
            bounds.Inflate(-inset, -inset);
            if (bounds == lastBounds && GetWindow(panel, 2) == Handle) return;
            if (host != null && bounds.Size != lastBounds.Size)
                host.Clip(bounds.Width, bounds.Height, (float)Math.Max(0, radius - inset));
            const uint place = 0x10 | 0x40 | 0x200; // NOACTIVATE | SHOWWINDOW | NOOWNERZORDER
            if (SetWindowPos(Handle, panel, bounds.X, bounds.Y, bounds.Width, bounds.Height, place))
                lastBounds = bounds;
        }

        internal void Hide()
        {
            if (lastBounds.IsEmpty) return;
            ShowWindow(Handle, 0);
            lastBounds = Rectangle.Empty;
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x84) { message.Result = new IntPtr(-1); return; } // HTTRANSPARENT
            if (message.Msg == 0x21) { message.Result = new IntPtr(3); return; }  // MA_NOACTIVATE
            if (message.Msg == 0x83) { message.Result = IntPtr.Zero; return; }
            if (message.Msg == 0x14)
            {
                Rect client;
                GetClientRect(Handle, out client);
                FillRect(message.WParam, ref client, GetStockObject(acrylic || dark ? 4 : 0));
                message.Result = new IntPtr(1);
                return;
            }
            base.WndProc(ref message);
        }

        public void Dispose()
        {
            Hide();
            if (host != null) host.Dispose();
            if (Handle != IntPtr.Zero) DestroyHandle();
        }

        [StructLayout(LayoutKind.Sequential)] private struct Rect { internal int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct Margins { internal int Left, Right, Top, Bottom; }
        [DllImport("dwmapi")] private static extern int DwmSetWindowAttribute(IntPtr window, int attr, ref int value, int length);
        [DllImport("dwmapi")] private static extern int DwmExtendFrameIntoClientArea(IntPtr window, ref Margins margins);
        [DllImport("user32")] private static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32")] private static extern bool GetClientRect(IntPtr window, out Rect rect);
        [DllImport("user32")] private static extern bool InvalidateRect(IntPtr window, IntPtr rect, bool erase);
        [DllImport("user32")] private static extern int FillRect(IntPtr dc, ref Rect rect, IntPtr brush);
        [DllImport("user32")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32")] private static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("gdi32")] private static extern IntPtr GetStockObject(int index);
    }
}
