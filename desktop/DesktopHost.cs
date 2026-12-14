using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LumaVault.Desktop
{
    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static int Main(string[] args)
        {
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); }
            catch (EntryPointNotFoundException) { SetProcessDPIAware(); }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string tag = null;
            bool background = args.Length == 3 && args[2] == "--background";
            if ((args.Length == 2 || background) && args[0] == "--instance" && Regex.IsMatch(args[1], @"\A[0-9a-f]{32}\z"))
                tag = args[1];
            else if (args.Length != 0)
                return 1;

            string input = Console.In.ReadLine();
            // The launcher may already have exited before it sent the initial URL.
            if (tag != null && input == null) return 1;
            Uri start;
            if (!Uri.TryCreate(input, UriKind.Absolute, out start) ||
                start.Scheme != "http" || start.Host != "127.0.0.1" ||
                start.UserInfo.Length != 0 || start.AbsolutePath != "/" || start.Query.Length != 0)
            {
                MessageBox.Show("请通过 Luma Vault 主程序打开保险库。", "Luma Vault",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 1;
            }

            string tempRoot = Path.GetFullPath(Path.GetTempPath());
            string profile = Path.Combine(tempRoot, "LumaVault-WebView-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (VaultWindow form = new VaultWindow(start, tag, profile))
                {
                    if (background)
                    {
                        using (var loop = new ApplicationContext())
                        {
                            form.FormClosed += (s, e) => loop.ExitThread();
                            form.StartInTray();
                            Application.Run(loop);
                        }
                    }
                    else Application.Run(form);
                    return form.ExitCode;
                }
            }
            catch (Exception)
            {
                if (!background) MessageBox.Show("桌面窗口无法启动，请确认 Windows 已安装 Microsoft Edge WebView2 Runtime，然后重试。",
                    "Luma Vault", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
            finally
            {
                // This directory is freshly generated for this run and never takes user input.
                if (String.Equals(Path.GetDirectoryName(Path.GetFullPath(profile)), tempRoot.TrimEnd(Path.DirectorySeparatorChar),
                                  StringComparison.OrdinalIgnoreCase))
                {
                    for (int i = 0; i < 12 && Directory.Exists(profile); i++)
                    {
                        try { Directory.Delete(profile, true); break; }
                        catch (IOException) { Thread.Sleep(120); }
                        catch (UnauthorizedAccessException) { Thread.Sleep(120); }
                    }
                }
            }
        }
    }

    // Keep the real action name in WM_GETTEXT and UI Automation. The symbol
    // is only the visual representation, including when the window is zoomed.
    internal sealed class WindowButton : Button
    {
        internal string Glyph { get; set; }

        protected override void OnPaint(PaintEventArgs e)
        {
            bool over = ClientRectangle.Contains(PointToClient(Cursor.Position));
            Color fill = over ? (Capture && Control.MouseButtons == MouseButtons.Left
                ? FlatAppearance.MouseDownBackColor : FlatAppearance.MouseOverBackColor) : BackColor;
            e.Graphics.Clear(SystemInformation.HighContrast ? SystemColors.Control : fill);
            TextRenderer.DrawText(e.Graphics, Glyph, Font, ClientRectangle,
                SystemInformation.HighContrast ? SystemColors.ControlText : ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -3, -3));
        }
    }

    internal sealed partial class VaultWindow : Form
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetProp(IntPtr window, string name, IntPtr value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr RemoveProp(IntPtr window, string name);
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        private const int RestoreMessage = 0x8058;
        private enum PendingRequest { None, Hide, Lock, Exit }
        private Uri firstPage;
        private readonly Uri home;
        private readonly string property;
        private readonly string profilePath;
        private WebView2 view;
        private readonly Label loading;
        private readonly Panel caption;
        private readonly WindowButton maximize;
        private readonly NotifyIcon tray;
        private readonly ContextMenuStrip trayMenu;
        private QuickMenu quickMenu;
        private readonly ToolStripMenuItem quickSetting;
        private readonly JavaScriptSerializer wire=new JavaScriptSerializer { MaxJsonLength=20*1024*1024 };
        private TaskCompletionSource<QuickReply> quickCall;
        private string pendingEdit;
        private bool pageReady;
        private readonly System.Windows.Forms.Timer replyTimer;
        private PendingRequest pending;
        private bool inTray;
        private bool hostReady;
        private bool restoreAfterReply;
        private bool closing;
        private bool failed;
        private bool sentFinal;
        private bool systemCaption;
        internal int ExitCode { get; private set; }

        internal VaultWindow(Uri start, string tag, string profilePath)
        {
            firstPage = start;
            home = new Uri(start, "/");
            this.property = tag == null ? null : "LumaVault.Instance." + tag;
            this.profilePath = profilePath;
            Text = "Luma Vault";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            BackColor = Color.FromArgb(247, 247, 252);
            MinimumSize = new Size(380, 420);
            Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
            Size = new Size(Math.Min(1250, area.Width), Math.Min(825, area.Height));
            StartPosition = FormStartPosition.CenterScreen;

            loading = new Label {
                Dock = DockStyle.Fill, Text = "正在打开保险库…", TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Microsoft YaHei UI", 11f), ForeColor = Color.FromArgb(91, 82, 117)
            };
            Controls.Add(loading);
            caption = new Panel { BackColor = BackColor, TabStop = false, AccessibleName = "窗口控制" };
            var minimize = CaptionButton("最小化窗口", "\uE921", () => WindowState = FormWindowState.Minimized);
            maximize = CaptionButton("最大化窗口", "\uE922", () => WindowState =
                WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized);
            var close = CaptionButton("关闭窗口", "\uE8BB", AskToCloseWindow);
            close.FlatAppearance.MouseOverBackColor = Color.FromArgb(248, 220, 226);
            close.FlatAppearance.MouseDownBackColor = Color.FromArgb(241, 194, 203);
            caption.Controls.AddRange(new Control[] { minimize, maximize, close });
            Controls.Add(caption);
            ArrangeCaption();
            trayMenu = new ContextMenuStrip();
            trayMenu.Items.Add("打开保险库", null, (s, e) => RestoreWindow());
            trayMenu.Items.Add("锁定保险库", null, (s, e) => Request(PendingRequest.Lock, "lock"));
            BuildShortcutMenu();
            quickSetting=new ToolStripMenuItem("输入框右键菜单") {CheckOnClick=true,Checked=false};
            trayMenu.Items.Add(quickSetting);
            quickSetting.Click+=(s,e)=>{
                bool enabled=quickMenu.Enable(quickSetting.Checked); quickSetting.Checked=enabled;
                Console.Out.WriteLine(enabled?"menu-on":"menu-off");Console.Out.Flush();
            };
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("退出 Luma Vault", null, (s, e) => Request(PendingRequest.Exit, "exit"));
            tray = new NotifyIcon { Icon = Icon, Text = "Luma Vault", ContextMenuStrip = trayMenu };
            tray.DoubleClick += (s, e) => RestoreWindow();
            tray.BalloonTipClicked += (s, e) => RestoreWindow();
            replyTimer = new System.Windows.Forms.Timer { Interval = 15000 };
            replyTimer.Tick += (s, e) => Stop(true);
        }

        // Keep the system resize frame and window commands. The application's
        // workspace header occupies the area formerly used by the title strip.
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                if (!systemCaption) cp.Style &= ~0x00C00000; // WS_CAPTION
                return cp;
            }
        }

        private WindowButton CaptionButton(string name, string glyph, Action action)
        {
            var button = new WindowButton { AccessibleName = name, AccessibleRole = AccessibleRole.PushButton,
                Text = name, Glyph = glyph, FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe MDL2 Assets", 9.5f), ForeColor = Color.FromArgb(77, 69, 94),
                BackColor = BackColor, TabStop = true, UseVisualStyleBackColor = false };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(233, 229, 244);
            button.FlatAppearance.MouseDownBackColor = Color.FromArgb(220, 215, 234);
            button.Click += (s, e) => action();
            return button;
        }

        private void ShadeCaption(bool modal)
        {
            // Composite the same backdrop tint as dialogs.css over the workspace header.
            Color fill = modal ? Color.FromArgb(200, 199, 209) : BackColor;
            caption.BackColor = fill;
            foreach (Control button in caption.Controls) button.BackColor = fill;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            ArrangeCaption();
        }

        private void ArrangeCaption()
        {
            if (caption == null || caption.Controls.Count != 3 || !IsHandleCreated) return;
            float scale;
            try { scale = GetDpiForWindow(Handle) / 96f; }
            catch (EntryPointNotFoundException) { using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f; }
            if (scale <= 0) scale = 1;
            int w = (int)Math.Round(38 * scale), h = (int)Math.Round(32 * scale);
            bool compact = ClientSize.Width <= 720 * scale;
            caption.SetBounds(ClientSize.Width - 3*w - (int)Math.Round(8*scale),
                (int)Math.Round((compact ? 10 : 17)*scale), 3*w, h);
            for (int i = 0; i < 3; i++) caption.Controls[i].SetBounds(i*w, 0, w, h);
            bool full = WindowState == FormWindowState.Maximized;
            maximize.Glyph = full ? "\uE923" : "\uE922";
            maximize.Text = maximize.AccessibleName = full ? "还原窗口" : "最大化窗口";
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (property != null) SetProp(Handle, property, new IntPtr(1));
            if(hostReady && shortcutMenu!=null)RegisterShortcut();
            int edge = ColorTranslator.ToWin32(Color.FromArgb(218, 214, 228));
            int face = ColorTranslator.ToWin32(BackColor);
            DwmSetWindowAttribute(Handle, 34, ref edge, 4); // DWMWA_BORDER_COLOR
            DwmSetWindowAttribute(Handle, 35, ref face, 4); // DWMWA_CAPTION_COLOR
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if(shortcutActive) {UnregisterHotKey(Handle,ShortcutId);shortcutActive=false;}
            if (property != null) RemoveProp(Handle, property);
            base.OnHandleDestroyed(e);
        }

        private bool Local(string value)
        {
            Uri uri;
            return Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Scheme == home.Scheme &&
                   uri.Host == home.Host && uri.Port == home.Port && uri.UserInfo.Length == 0;
        }

        private void StartHost()
        {
            if (hostReady) return;
            hostReady = true;
            var handle = Handle;
            tray.Visible = true;
            Task.Run((Action)WatchParent);
            quickMenu=new QuickMenu(this,OpenQuick);
            RegisterShortcut();
            StartAgentFill();
            StartInputRequests();
            StartPredictionRequests();
            Console.Out.WriteLine("menu-state");Console.Out.Flush();
        }

        internal void StartInTray()
        {
            inTray = true;
            tray.Text = "Luma Vault · 后台运行";
            StartHost();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            StartHost();
            if (firstPage != null)
            {
                var page = firstPage;
                firstPage = null;
                OpenPage(page);
            }
        }

        private async void OpenPage(Uri page)
        {
            var current = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor };
            current.AllowExternalDrop = false;
            view = current;
            Controls.Add(current);
            loading.Show();
            loading.BringToFront();
            ShadeCaption(false);
            caption.BringToFront();
            try
            {
                var environment = await CoreWebView2Environment.CreateAsync(null, profilePath);
                if (closing || view != current) return;
                var options = environment.CreateCoreWebView2ControllerOptions();
                options.IsInPrivateModeEnabled = true;
                options.ProfileName = "Vault";
                await current.EnsureCoreWebView2Async(environment, options);
                if (closing || view != current) return;

                var core = current.CoreWebView2;
                var settings = core.Settings;
                settings.AreDevToolsEnabled = false;
                settings.AreDefaultContextMenusEnabled = false;
                settings.AreDefaultScriptDialogsEnabled = false;
                settings.AreHostObjectsAllowed = false;
                settings.AreBrowserAcceleratorKeysEnabled = false;
                settings.IsStatusBarEnabled = false;
                settings.IsWebMessageEnabled = true;
                settings.IsBuiltInErrorPageEnabled = false;
                settings.IsSwipeNavigationEnabled = false;
                try
                {
                    settings.IsNonClientRegionSupportEnabled = true;
                    settings.UserAgent += " LumaVaultDesktop/1";
                }
                catch (NotImplementedException)
                {
                    // An older WebView2 runtime still needs a draggable title bar.
                    systemCaption = true;
                    caption.Visible = false;
                    UpdateStyles();
                }
                core.Profile.IsPasswordAutosaveEnabled = false;
                core.Profile.IsGeneralAutofillEnabled = false;
                // The only page-to-window messages affect paint. All window and
                // vault commands remain on their existing, independent paths.
                core.WebMessageReceived += (s, request) => {
                    if (current != view || !Local(request.Source)) return;
                    if (request.WebMessageAsJson == "\"caption-dim\"") ShadeCaption(true);
                    else if (request.WebMessageAsJson == "\"caption-normal\"") ShadeCaption(false);
                    else if(request.WebMessageAsJson=="\"quick-ready\"") {pageReady=true;SendEdit();}
                    else if(request.WebMessageAsJson=="\"vault-locked\"") {temporaryCopy.Clear();nextEntry=null;}
                };

                core.NewWindowRequested += (s, request) => request.Handled = true;
                core.LaunchingExternalUriScheme += (s, request) => request.Cancel = true;
                core.DownloadStarting += (s, request) => { request.Cancel = true; request.Handled = true; };
                core.PermissionRequested += (s, request) => request.State = CoreWebView2PermissionState.Deny;
                core.NavigationStarting += (s, request) => {
                    if (!Local(request.Uri)) { request.Cancel = true; return; }
                    var target = new Uri(request.Uri);
                    request.Cancel = target.AbsolutePath != "/" && target.AbsolutePath != "/index.html";
                };
                core.FrameNavigationStarting += (s, request) => request.Cancel = true;
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += (s, request) => {
                    if (!Local(request.Request.Uri))
                        request.Response = environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
                };
                core.NavigationCompleted += (s, navigation) => {
                    if (closing || view != current || pending == PendingRequest.Hide) return;
                    if (navigation.IsSuccess) { loading.Hide(); current.Focus(); }
                    else if (navigation.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                        Fail("无法连接本机保险库，请关闭窗口后重新启动 Luma Vault。");
                };
                core.ProcessFailed += (s, failure) => {
                    if (view == current && (failure.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited ||
                        failure.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited))
                        Fail("保险库显示进程意外退出，请重新启动 Luma Vault。");
                };
                core.Navigate(page.AbsoluteUri);
            }
            catch (Exception)
            {
                if (current == view) Fail("无法启动桌面界面。请确认 Microsoft Edge WebView2 Runtime 可用，并检查临时目录的可用空间。");
            }
        }

        private void WatchParent()
        {
            try
            {
                string line;
                while ((line = Console.In.ReadLine()) != null)
                {
                    string reply = line;
                    BeginInvoke(new Action(() => Receive(reply)));
                }
            }
            catch (IOException) { }
            catch (InvalidOperationException) { return; }
            try { BeginInvoke(new Action(() => Stop(true))); }
            catch (InvalidOperationException) { }
        }

        private void Request(PendingRequest request, string line)
        {
            if (closing || failed || pending != PendingRequest.None) return;
            pending = request;
            replyTimer.Start();
            try { Console.Out.WriteLine(line); Console.Out.Flush(); }
            catch (IOException) { Stop(true); }
        }

        private void Receive(string reply)
        {
            if (closing || failed) return;
            if (reply.StartsWith("fill-request ", StringComparison.Ordinal))
            {
                ReceiveAgentFill(reply.Substring(13)); return;
            }
            if (reply.StartsWith("fill-withdraw ", StringComparison.Ordinal))
            {
                if (agentRequest != null && agentRequest.ticket == reply.Substring(14)) ResetAgentFill();
                return;
            }
            if (reply.StartsWith("prediction ",StringComparison.Ordinal))
            {
                ReceivePrediction(reply.Substring(11));
                return;
            }
            if(reply=="menu-on" || reply=="menu-off") {
                quickSetting.Checked=quickMenu.Enable(reply=="menu-on");return;
            }
            if(reply.StartsWith("quick ",StringComparison.Ordinal)) {
                var waiter=quickCall;
                if(waiter!=null) {
                    quickCall=null;
                    try { waiter.TrySetResult(wire.Deserialize<QuickReply>(Encoding.UTF8.GetString(Convert.FromBase64String(reply.Substring(6))))); }
                    catch {waiter.TrySetException(new IOException());}
                }
                return;
            }
            var request = pending;
            pending = PendingRequest.None;
            replyTimer.Stop();
            if (reply == "exit" && (request == PendingRequest.Hide || request == PendingRequest.Exit))
            {
                Stop(false);
                return;
            }
            bool remembered = Regex.IsMatch(reply, @"\Ahidden [A-Za-z0-9_-]{43}\z");
            if ((reply == "hidden" || remembered) && request == PendingRequest.Hide)
            {
                inTray = true;
                Hide();
                ReleasePage();
                firstPage = remembered ? new Uri(home, "#launch=" + reply.Substring(7)) : home;
                tray.Text = "Luma Vault · 后台运行";
            }
            else if (reply == "locked" && request == PendingRequest.Lock)
            {
                ResetAgentFill();
                InvalidatePredictions(IntPtr.Zero, 0, IntPtr.Zero, 0, 0, 0, 0);
                temporaryCopy.Clear();nextEntry=null;
                firstPage = null;
                if (inTray)
                {
                    tray.Text = "Luma Vault · 已锁定";
                    tray.ShowBalloonTip(2500, "保险库已锁定", "AI 调用已暂停。打开保险库可重新解锁。", ToolTipIcon.Info);
                }
                else
                {
                    // Locking from the tray must also replace the visible owner page.
                    ReleasePage();
                    OpenPage(home);
                }
            }
            else { Stop(true); return; }
            if (restoreAfterReply) { restoreAfterReply = false; RestoreWindow(); }
        }

        private void ReleasePage()
        {
            pageReady=false;
            var old = view;
            view = null;
            if (old == null) return;
            Controls.Remove(old);
            old.Dispose();
        }

        private Task<QuickReply> QuickCall(object request)
        {
            if(quickCall!=null || closing || failed)throw new IOException();
            var waiter=new TaskCompletionSource<QuickReply>();quickCall=waiter;
            try {
                string message=Convert.ToBase64String(Encoding.UTF8.GetBytes(wire.Serialize(request)));
                Console.Out.WriteLine("quick "+message);Console.Out.Flush();
            } catch {quickCall=null;throw;}
            return waiter.Task;
        }
        private async void OpenQuick(QuickTarget target,bool saving)
        {
            if(quickMenu.Busy || closing || pending!=PendingRequest.None)return;
            quickMenu.Busy=true;
            try {
                var options=await QuickCall(new {action=saving?"save-menu":"fill-menu"});
                if(options.error!=null) {
                    if(options.locked)RestoreWindow();
                    MessageBox.Show(options.error,"Luma Vault",MessageBoxButtons.OK,MessageBoxIcon.Information);return;
                }
                using(var prompt=new QuickDialog(target,options,saving,QuickCall)) {
                    prompt.Icon=Icon;
                    prompt.ShowDialog();
                    if(prompt.SavedId==null && !prompt.Filled) await QuickCall(new {action="end",ticket=options.ticket});
                    if(prompt.SavedId!=null) {
                        if(prompt.Organize) {pendingEdit=prompt.SavedId;RestoreWindow();SendEdit();}
                        else if(pageReady && view!=null) view.CoreWebView2.PostWebMessageAsString("quick-refresh");
                    }
                    if(!prompt.Organize) target.RestoreFocus();
                }
            } catch {if(!closing)MessageBox.Show("保险库连接中断，请重新打开 Luma Vault。","Luma Vault");}
            finally {quickMenu.Busy=false;}
        }
        private void SendEdit()
        {
            if(pendingEdit==null || !pageReady || view==null)return;
            view.CoreWebView2.PostWebMessageAsString("quick-edit:"+pendingEdit);pendingEdit=null;
        }

        private void RestoreWindow()
        {
            if (closing || failed) return;
            if (pending != PendingRequest.None) { restoreAfterReply = true; return; }
            if (inTray)
            {
                inTray = false;
                tray.Text = "Luma Vault";
                var page = firstPage ?? home;
                firstPage = null;
                loading.Text = "正在打开保险库…";
                loading.Show();
                Show();
                OpenPage(page);
            }
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        protected override void WndProc(ref Message message)
        {
            if(HandleFillMessage(ref message))return;
            if (message.Msg == RestoreMessage)
            {
                RestoreWindow();
                return;
            }
            // CloseMainWindow uses WM_CLOSE directly, while the title bar uses SC_CLOSE.
            // The framework labels a direct WM_CLOSE as TaskManagerClosing; both are
            // requests to close this window. Session shutdown has its own messages.
            bool closeWindow = message.Msg == 0x0010 ||
                (message.Msg == 0x0112 && (message.WParam.ToInt64() & 0xfff0) == 0xf060);
            if (closeWindow && !closing && !failed)
            {
                AskToCloseWindow();
                return;
            }
            base.WndProc(ref message);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && inTray && !closing) BeginInvoke(new Action(RestoreWindow));
        }

        private void Stop(bool broken)
        {
            if (IsDisposed) return;
            closing = true;
            if (broken) ExitCode = 1;
            Close();
        }

        private void SendFinal()
        {
            if (sentFinal) return;
            sentFinal = true;
            try { Console.Out.WriteLine(ExitCode == 0 ? "closed" : "failed"); Console.Out.Flush(); }
            catch (IOException) { }
        }

        private void Fail(string message)
        {
            if (closing || failed) return;
            failed = true;
            ExitCode = 1;
            BeginInvoke(new Action(delegate {
                if (closing) return;
                // End any broker access immediately, including while the window is
                // recovering from a renderer failure. EOF also closes this error view.
                ReleasePage();
                loading.Text = message;
                loading.Show();
                SendFinal();
                replyTimer.Start();
            }));
        }

        private void AskToCloseWindow()
        {
            loading.Show();
            loading.BringToFront();
            if (view != null) view.Hide();
            Request(PendingRequest.Hide, "hide");
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && !closing && !failed)
            {
                e.Cancel = true;
                AskToCloseWindow();
            }
            else if (!closing && e.CloseReason != CloseReason.UserClosing)
            {
                closing = true;
                ExitCode = 1;
                SendFinal();
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            closing = true;
            SendFinal();
            replyTimer.Dispose();
            temporaryCopy.Dispose();
            if(fillBadge!=null)fillBadge.Dismiss();
            ResetAgentFill();
            agentTimer.Dispose();
            StopInputRequests();
            StopPredictionRequests();
            if(quickMenu!=null)quickMenu.Dispose();
            tray.Visible = false;
            tray.Dispose();
            trayMenu.Dispose();
            ReleasePage();
            base.OnFormClosed(e);
        }
    }
}
