using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;

namespace LumaVault.Desktop
{
    // Windows blurs and composites the background on the GPU. The host brush
    // exposes no readback of the application underneath the candidate window.
    internal sealed class CandidateBackdrop : IDisposable
    {
        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("29E691FA-4567-4DCA-B319-D0F207EB6807")]
        private interface ICompositorDesktopInterop
        {
            void CreateDesktopWindowTarget(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool topmost, out IntPtr target);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct QueueOptions { internal int Size, Thread, Apartment; }
        [DllImport("CoreMessaging")] private static extern int CreateDispatcherQueueController(QueueOptions options, out IntPtr controller);
        [DllImport("dwmapi")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int length);

        private IntPtr queue;
        private Compositor compositor;
        private SpriteVisual sprite;
        private CompositionBackdropBrush brush;
        private DesktopWindowTarget target;
        private CompositionRoundedRectangleGeometry shape;
        private CompositionGeometricClip clip;

        internal bool TryAttach(IntPtr window)
        {
            bool ready = false;
            try
            {
                if (Windows.System.DispatcherQueue.GetForCurrentThread() == null)
                {
                    var options = new QueueOptions { Size = 12, Thread = 2, Apartment = 2 }; // current STA thread
                    Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options, out queue));
                }
                int allow = 1; // DWMWA_USE_HOSTBACKDROPBRUSH
                Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(window, 17, ref allow, 4));
                compositor = new Compositor();
                IntPtr pointer;
                ((ICompositorDesktopInterop)(object)compositor).CreateDesktopWindowTarget(window, true, out pointer);
                try { target = (DesktopWindowTarget)Marshal.GetObjectForIUnknown(pointer); }
                finally { Marshal.Release(pointer); }
                sprite = compositor.CreateSpriteVisual();
                sprite.RelativeSizeAdjustment = Vector2.One;
                brush = compositor.CreateHostBackdropBrush();
                shape = compositor.CreateRoundedRectangleGeometry();
                clip = compositor.CreateGeometricClip(shape);
                sprite.Clip = clip;
                sprite.Brush = brush;
                target.Root = sprite;
                ready = true;
            }
            catch (COMException) { }
            catch (InvalidCastException) { }
            catch (TypeLoadException) { }
            catch (MissingMethodException) { }
            catch (PlatformNotSupportedException) { }
            finally { if (!ready) Dispose(); }
            return ready;
        }

        internal void Show(bool enabled) { if (target != null) target.Root = enabled ? sprite : null; }

        internal void Clip(int width, int height, float radius)
        {
            shape.Size = new Vector2(width, height);
            shape.CornerRadius = new Vector2(radius);
        }

        public void Dispose()
        {
            if (target != null) target.Root = null;
            if (sprite != null) { sprite.Brush = null; sprite.Clip = null; }
            if (clip != null) clip.Dispose();
            if (shape != null) shape.Dispose();
            if (brush != null) brush.Dispose();
            if (sprite != null) sprite.Dispose();
            if (target != null) target.Dispose();
            if (compositor != null) compositor.Dispose();
            if (queue != IntPtr.Zero) Marshal.Release(queue);
            brush = null;
            sprite = null;
            target = null;
            clip = null;
            shape = null;
            compositor = null;
            queue = IntPtr.Zero;
        }
    }
}
