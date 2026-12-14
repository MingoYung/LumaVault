using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Pixel = System.Drawing.Point;

namespace LumaVault.Desktop
{
    // A non-activating surface: the original editor retains the caret for the
    // entire recognition pass. The owner picker is created only on request.
    internal sealed class FillBadge : Window
    {
        internal enum Intent { Cancel, Fill, Manual }
        private readonly IntPtr target;
        private readonly Pixel anchor;
        private readonly DispatcherTimer watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(65) };
        private readonly TaskCompletionSource<Intent> request = new TaskCompletionSource<Intent>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> chooser = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Button primary, alternate;
        private readonly Path key, spinner, tick;
        private readonly ScaleTransform scale = new ScaleTransform(1, 1);
        private readonly RotateTransform rotation = new RotateTransform();
        private readonly Grid surface;
        private readonly bool animate = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        private bool busy, offered, completed;
        private DateTime lastUsed = DateTime.UtcNow;
        internal bool Dismissed { get; private set; }
        internal Task<Intent> Decision { get { return request.Task; } }
        internal bool Active { get { return !Dismissed && QuickTarget.GetForegroundWindow() == target; } }

        [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);

        private static SolidColorBrush Paint(string color)
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        }
        private static Button Control(string name, FrameworkElement content)
        {
            var button = new Button {
                Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) },
                Content = content, Cursor = Cursors.Hand, Focusable = false, IsTabStop = false,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
            };
            AutomationProperties.SetName(button, name);
            ToolTipService.SetInitialShowDelay(button, 1350);
            ToolTipService.SetPlacement(button, PlacementMode.Bottom);
            return button;
        }
        private static Path Stroke(string data, Brush color, double thickness)
        {
            return new Path { Data = Geometry.Parse(data), Stroke = color, StrokeThickness = thickness,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        }
        private static DropShadowEffect Shadow()
        {
            return new DropShadowEffect { Color = Color.FromRgb(9, 25, 34), BlurRadius = 9, ShadowDepth = 2, Direction = 270, Opacity = .32 };
        }
        internal FillBadge(IntPtr root, Pixel pointer)
        {
            target = root;
            anchor = pointer;
            Title = "Luma Vault · 快捷填入";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowActivated = false;
            ShowInTaskbar = false;
            Topmost = true;
            Focusable = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            UseLayoutRounding = true;
            Width = Height = 56;
            var area = Forms.Screen.FromPoint(pointer).WorkingArea;
            double dpi = Math.Max(1, GetDpiForWindow(root) / 96.0);
            Left = Math.Max(area.Left, Math.Min(pointer.X + 5, area.Right - Width * dpi)) / dpi;
            Top = Math.Max(area.Top, Math.Min(pointer.Y - Height * dpi / 2, area.Bottom - Height * dpi)) / dpi;
            bool high = SystemParameters.HighContrast;
            Brush ink = high ? SystemColors.HighlightTextBrush : Paint("#072E35");
            Brush mint = high ? (Brush)SystemColors.HighlightBrush : new LinearGradientBrush(
                Color.FromRgb(161, 255, 222), Color.FromRgb(34, 222, 194), 70);
            var glyph = new Grid { Width = 40, Height = 40, RenderTransform = scale, RenderTransformOrigin = new Point(.5,.5) };
            glyph.Children.Add(new Border { CornerRadius = new CornerRadius(14), Background = high ? SystemColors.WindowTextBrush : Paint("#153F45"),
                Effect = high ? null : Shadow() });
            glyph.Children.Add(new Border { Margin = new Thickness(1.2), CornerRadius = new CornerRadius(13),
                Background = mint, BorderBrush = high ? SystemColors.HighlightTextBrush : Paint("#CBFFFFFF"), BorderThickness = new Thickness(1) });
            // Key bow, cutout and teeth are one filled path to stay crisp at small sizes.
            key = new Path { Fill = ink, Data = Geometry.Parse(
                "F0 M18.1,17.8 A7.1,7.1 0 1 1 22.2,21.9 L19.6,24.5 16.6,24.5 16.6,27.5 13.9,27.5 13.9,30 9.3,30 9.3,25.9 Z " +
                "M27.6,14.2 A2.2,2.2 0 1 1 23.2,14.2 A2.2,2.2 0 1 1 27.6,14.2 Z") };
            spinner = Stroke("M12.1,25.7 A9.8,9.8 0 1 1 29.8,20", ink, 2.8);
            spinner.RenderTransform = rotation;
            spinner.RenderTransformOrigin = new Point(.5,.5);
            spinner.Visibility = Visibility.Collapsed;
            tick = Stroke("M10.8,20.4 L16.9,26.3 29.3,13.8", ink, 3.1);
            tick.Visibility = Visibility.Collapsed;
            glyph.Children.Add(key);
            glyph.Children.Add(spinner);
            glyph.Children.Add(tick);
            primary = Control("识别并填入", glyph);
            primary.ToolTip = "识别并填入 · 右键手动选择";
            primary.MouseEnter += (s,e) => Zoom(1.065);
            primary.MouseLeave += (s,e) => Zoom(1);
            primary.PreviewMouseLeftButtonDown += (s,e) => Zoom(.92);
            primary.Click += (s,e) => { if (!offered) ActivateAction(); };
            primary.PreviewMouseRightButtonUp += (s,e) => { e.Handled = true; SelectManually(); };

            var text = new TextBlock { Text = "手动选择", FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI"),
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, FontSize = 13,
                FontWeight = FontWeights.Medium, Foreground = high ? SystemColors.WindowTextBrush : Paint("#F6FAFD") };
            var pill = new Border { Width = 88, Height = 36, CornerRadius = new CornerRadius(13),
                Background = high ? SystemColors.WindowBrush : Paint("#F5222B35"), BorderThickness = new Thickness(1),
                BorderBrush = high ? SystemColors.WindowTextBrush : Paint("#839EA9B3"), Child = text, Effect = high ? null : Shadow() };
            alternate = Control("手动选择", pill);
            alternate.Click += (s,e) => SelectManually();
            alternate.MouseEnter += (s,e) => { if (!high) pill.Background = Paint("#354651"); };
            alternate.MouseLeave += (s,e) => { if (!high) pill.Background = Paint("#F5222B35"); };
            surface = new Grid { Margin = new Thickness(8), Background = null };
            surface.Children.Add(primary);
            Content = surface;
            SourceInitialized += (s,e) => {
                var handle = new WindowInteropHelper(this).Handle;
                var source = HwndSource.FromHwnd(handle);
                SetWindowLongPtrW(handle, -20, new IntPtr(GetWindowLongPtrW(handle,-20).ToInt64() | 0x08000080L));
                source.AddHook(KeepFocus);
                Position();
            };
            Loaded += (s,e) => {
                Position();
                if (animate) {
                    scale.ScaleX = scale.ScaleY = .78;
                    Zoom(1);
                }
                watch.Start();
            };
            watch.Tick += (s,e) => {
                if (IsMouseOver) lastUsed = DateTime.UtcNow;
                if (!Active || GetAsyncKeyState(0x1B) < 0 ||
                    (!busy && !completed && ((DateTime.UtcNow - lastUsed).TotalSeconds > 14 ||
                        (!IsMouseOver && (GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0))))) Dismiss();
            };
            Closed += (s,e) => {
                Dismissed = true;
                watch.Stop();
                request.TrySetResult(Intent.Cancel);
                chooser.TrySetResult(false);
            };
        }
        private IntPtr KeepFocus(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == 0x21) { handled = true; return new IntPtr(3); }
            return IntPtr.Zero;
        }
        private void Position()
        {
            var handle = new WindowInteropHelper(this).Handle;
            var area = Forms.Screen.FromPoint(anchor).WorkingArea;
            double dpi = Math.Max(1, GetDpiForWindow(handle) / 96.0);
            int size = (int)Math.Round(56 * dpi), extra = (int)Math.Round(96 * dpi);
            int x = anchor.X + (int)(5 * dpi), y = anchor.Y - size/2;
            if (x + size > area.Right) x = anchor.X - size - (int)(5 * dpi);
            x = Math.Max(area.Left, Math.Min(x, area.Right - size));
            y = Math.Max(area.Top, Math.Min(y, area.Bottom - size));
            bool flip = x + size + extra > area.Right;
            if (offered && flip) x -= extra;
            primary.HorizontalAlignment = flip ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            alternate.HorizontalAlignment = flip ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            Width = offered ? 152 : 56;
            SetWindowPos(handle, IntPtr.Zero, Math.Max(area.Left,x), y, size + (offered ? extra : 0), size, 0x14);
        }
        private void Zoom(double to)
        {
            if (!animate) return;
            var change = new DoubleAnimation(to, TimeSpan.FromMilliseconds(130)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, change);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, change);
        }
        internal void ActivateAction()
        {
            if (!Active || completed || busy) return;
            if (offered) { SelectManually(); return; }
            busy = true;
            Zoom(1);
            primary.ToolTip = null;
            AutomationProperties.SetName(primary, "正在识别");
            key.Visibility = Visibility.Collapsed;
            spinner.Visibility = Visibility.Visible;
            if (animate) rotation.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(780)) { RepeatBehavior = RepeatBehavior.Forever });
            request.TrySetResult(Intent.Fill);
        }
        private void SelectManually()
        {
            if (!Active || busy || completed) return;
            if (offered) chooser.TrySetResult(true);
            else request.TrySetResult(Intent.Manual);
        }
        internal Task<bool> OfferChoice(string reason)
        {
            if (!Active) return Task.FromResult(false);
            busy = false;
            offered = true;
            lastUsed = DateTime.UtcNow;
            rotation.BeginAnimation(RotateTransform.AngleProperty, null);
            spinner.Visibility = Visibility.Collapsed;
            key.Visibility = Visibility.Visible;
            surface.Children.Add(alternate);
            primary.ToolTip = null;
            alternate.ToolTip = reason;
            primary.Cursor = Cursors.Arrow;
            AutomationProperties.SetName(primary, "需要手动选择");
            Position();
            if (animate) alternate.BeginAnimation(OpacityProperty, new DoubleAnimation(.1,1,TimeSpan.FromMilliseconds(140)));
            return chooser.Task;
        }
        internal async Task Complete()
        {
            if (!Active) return;
            completed = true;
            spinner.Visibility = key.Visibility = Visibility.Collapsed;
            rotation.BeginAnimation(RotateTransform.AngleProperty, null);
            tick.Visibility = Visibility.Visible;
            primary.ToolTip = null;
            AutomationProperties.SetName(primary, "已填入");
            await Task.Delay(410);
        }
        internal void Dismiss() { if (!Dismissed) Close(); }
    }
}
