using System;
using System.Drawing;
using System.Windows.Forms;

namespace LumaVault.Desktop
{
    // Keep the caret in the destination even when the owner clicks Confirm.
    internal sealed class AgentFillNotice : Form
    {
        // The stock Win32 button can take the input focus on mouse-down even
        // inside a no-activate form. Keep the target editor's caret throughout
        // the click, including for applications that report focus asynchronously.
        private sealed class QuietButton : Button
        {
            private bool armed;
            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; }
                if (m.Msg == 0x201) { armed = true; Capture = true; return; }
                if (m.Msg == 0x202 && armed) {
                    armed = false; Capture = false;
                    if (Enabled && ClientRectangle.Contains(PointToClient(Cursor.Position))) PerformClick();
                    return;
                }
                if (m.Msg == 0x215) armed = false;
                base.WndProc(ref m);
            }
        }
        private sealed class QuietCheckBox : CheckBox
        {
            private bool armed;
            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; }
                if (m.Msg == 0x201) { armed = true; Capture = true; return; }
                if (m.Msg == 0x202 && armed) {
                    armed = false; Capture = false;
                    if (Enabled && ClientRectangle.Contains(PointToClient(Cursor.Position))) Checked = !Checked;
                    return;
                }
                if (m.Msg == 0x215) armed = false;
                base.WndProc(ref m);
            }
        }
        private readonly Label status;
        private readonly CheckBox remember;
        private readonly Button confirm, clientLogin;
        private readonly ToolTip tips = new ToolTip();
        private readonly Color ink = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(43, 39, 59);
        private readonly Color muted = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(86, 80, 104);
        internal bool Remember { get { return remember.Enabled && remember.Checked; } }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { var p = base.CreateParams; p.ExStyle |= 0x08000080; return p; }
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0021) { m.Result = new IntPtr(3); return; }
            base.WndProc(ref m);
        }

        internal AgentFillNotice(string name, string label, string destination, Action accept, Action cancel, Action openLogin)
        {
            Text = AccessibleName = "Luma Vault · 确认代填";
            Font = new Font("Microsoft YaHei UI", 9.5f);
            BackColor = SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(250, 248, 255);
            ForeColor = ink;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            ControlBox = false; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            ClientSize = new Size(408, 215);
            Label title = Line("填到 " + destination, 12, true);
            Label item = Line(name + "  ·  " + label, 48, false);
            status = Line("", 89, false);
            status.ForeColor = muted;
            tips.SetToolTip(title, title.Text); tips.SetToolTip(item, item.Text);
            remember = new QuietCheckBox { Text = "以后允许自动填入这个栏位", Bounds = new Rectangle(18, 123, 360, 27),
                ForeColor = muted, AutoEllipsis = true, Enabled = false, UseMnemonic = false };
            Controls.Add(remember);
            var dismiss = MakeButton("取消", 213, 72, false);
            clientLogin = MakeButton("回到 WeGame 扫码", 16, 154, false);
            clientLogin.Visible = false;
            clientLogin.Click += (s,e) => openLogin();
            confirm = MakeButton("确认填入", 294, 96, true);
            confirm.Enabled = false;
            dismiss.Click += (s,e) => cancel();
            confirm.Click += (s,e) => accept();
            var pointer = Cursor.Position;
            Load += (s,e) => {
                var area = Screen.FromPoint(pointer).WorkingArea;
                int x = Math.Max(area.Left + 6, Math.Min(pointer.X + 12, area.Right - Width - 6));
                int y = pointer.Y + 14;
                if (y + Height > area.Bottom - 6) y = Math.Max(area.Top + 6, pointer.Y - Height - 10);
                Location = new Point(x, y);
            };
        }
        private Label Line(string text, int top, bool heading)
        {
            var l = new Label { Text = text, AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft,
                Bounds = new Rectangle(18, top, 372, 29), ForeColor = ink };
            if (heading) l.Font = new Font(Font.FontFamily, 13.5f, FontStyle.Bold);
            Controls.Add(l); return l;
        }
        private Button MakeButton(string text, int left, int width, bool primary)
        {
            var b = new QuietButton { Text = text, AccessibleName = text, FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand, Bounds = new Rectangle(left, 165, width, 33), UseVisualStyleBackColor = false };
            b.FlatAppearance.BorderSize = SystemInformation.HighContrast ? 1 : 0;
            b.BackColor = primary ? (SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(93,70,133)) : BackColor;
            b.ForeColor = primary ? (SystemInformation.HighContrast ? SystemColors.HighlightText : Color.White) : ink;
            Controls.Add(b); return b;
        }
        internal void UpdateState(bool ready, bool canRemember, string message, string action = "确认填入")
        {
            status.Text = message;
            tips.SetToolTip(status, message);
            confirm.Text = confirm.AccessibleName = action;
            confirm.Enabled = ready;
            if (!canRemember) remember.Checked = false;
            remember.Enabled = ready && canRemember;
        }
        internal void ShowClientLogin(bool available)
        {
            clientLogin.Visible = available;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }
    }
}
