using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LumaVault.Desktop
{
    internal sealed class MenuStripWindow : Form
    {
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int w,int h,uint flags);
        internal void Present(Point location)
        {
            Location=location; Enabled=true; Show();
            SetWindowPos(Handle,new IntPtr(-1),location.X,location.Y,0,0,0x0051);
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { var cp=base.CreateParams; cp.ExStyle|=0x08000080; return cp; }
        }
        internal MenuStripWindow(string name)
        {
            Text=name; AccessibleName=name; FormBorderStyle=FormBorderStyle.None; ShowInTaskbar=false;
            TopMost=true; StartPosition=FormStartPosition.Manual; BackColor=Color.FromArgb(182,174,198);
            Padding=new Padding(1); AutoScaleMode=AutoScaleMode.None;
        }
        internal Label Row(string text, int top, int height, Action click)
        {
            var l=new Label { Text=text, AccessibleName=text.TrimEnd(' ', '›'), AutoSize=false, TextAlign=ContentAlignment.MiddleLeft,
                Font=new Font("Microsoft YaHei UI",9.5f), ForeColor=SystemInformation.HighContrast?SystemColors.MenuText:Color.FromArgb(48,41,65),
                Padding=new Padding(12,0,6,0), Bounds=new Rectangle(1,top,ClientSize.Width-2,height), Cursor=Cursors.Hand };
            Color basic=SystemInformation.HighContrast?SystemColors.Menu:Color.FromArgb(250,248,254);
            l.BackColor=basic; l.MouseEnter+=(s,e)=>l.BackColor=SystemInformation.HighContrast?SystemColors.Highlight:Color.FromArgb(232,226,244);
            l.MouseLeave+=(s,e)=>l.BackColor=basic; l.Click+=(s,e)=>click();
            Controls.Add(l); return l;
        }
    }

    internal sealed class QuickMenu : IDisposable
    {
        private delegate IntPtr MouseProc(int code,IntPtr message,IntPtr data);
        [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int id,MouseProc callback,IntPtr module,uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr message,IntPtr data);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        private readonly Form owner;
        private readonly Action<QuickTarget,bool> choose;
        private readonly MouseProc callback;
        private readonly Timer timer=new Timer { Interval=75 };
        private readonly MenuStripWindow strip=new MenuStripWindow("Luma Vault 快捷菜单"), flyout=new MenuStripWindow("Luma Vault 快捷操作");
        private IntPtr hook;
        private int generation;
        private Point origin;
        private bool released;
        private QuickTarget target;
        internal bool Busy;
        internal QuickMenu(Form owner,Action<QuickTarget,bool> choose)
        {
            this.owner=owner; this.choose=choose; callback=Mouse;
            int dpi; using(var g=owner.CreateGraphics()) dpi=(int)g.DpiX;
            int row=Math.Max(32,34*dpi/96);
            strip.ClientSize=new Size(145*dpi/96,row+2); flyout.ClientSize=new Size(158*dpi/96,row*2+2);
            strip.Row("Luma Vault     ›",1,row,Expand);
            flyout.Row("保存新账号密码",1,row,()=>Select(true));
            flyout.Row("填充已存凭据",1+row,row,()=>Select(false));
            timer.Tick+=(s,e)=>Tick();
        }
        internal bool Enable(bool yes)
        {
            if (!yes && hook!=IntPtr.Zero) { UnhookWindowsHookEx(hook); hook=IntPtr.Zero; Dismiss(); }
            if (yes && hook==IntPtr.Zero) hook=SetWindowsHookEx(14,callback,GetModuleHandle(null),0);
            return hook!=IntPtr.Zero;
        }
        private void Later(Action action) { if (!owner.IsDisposed && owner.IsHandleCreated) try {owner.BeginInvoke(action);} catch(InvalidOperationException){} }
        private IntPtr Mouse(int code,IntPtr msg,IntPtr data)
        {
            int message=msg.ToInt32();
            if (code>=0 && !Busy && (message==0x204 || message==0x205 || (strip.Visible && message==0x201)))
            {
                var p=new Point(Marshal.ReadInt32(data),Marshal.ReadInt32(data,4));
                if (message==0x204)
                {
                    int version=++generation; IntPtr hit=QuickTarget.WindowFromPoint(p),root=QuickTarget.GetAncestor(hit,2);
                    Later(()=>Start(p,hit,root,version));
                }
                else if (message==0x205) Later(()=>{ released=true; ShowReady(); });
                else if(!strip.Bounds.Contains(p) && !(flyout.Visible && flyout.Bounds.Contains(p))) Later(Dismiss);
            }
            return CallNextHookEx(hook,code,msg,data);
        }
        private async void Start(Point p,IntPtr hit,IntPtr root,int version)
        {
            if (version!=generation) return;
            HideWindows(); released=false; target=null; origin=p;
            var captured=await Task.Run(()=>QuickTarget.Capture(p,hit,root));
            if (version!=generation || hook==IntPtr.Zero || Busy) return;
            target=captured; ShowReady();
        }
        private void ShowReady()
        {
            if (!released || target==null || strip.Visible || QuickTarget.GetForegroundWindow()!=target.Root) return;
            Point p=Cursor.Position;
            if (Math.Abs(p.X-origin.X)>32 || Math.Abs(p.Y-origin.Y)>32) { Dismiss(); return; }
            var work=Screen.FromPoint(origin).WorkingArea;
            int x=Math.Max(work.Left,Math.Min(origin.X-strip.Width+12,work.Right-strip.Width));
            int y=origin.Y-strip.Height-4;
            if(y<work.Top) y=Math.Min(work.Bottom-strip.Height,origin.Y+5);
            strip.Present(new Point(x,y)); timer.Start();
        }
        private void Expand()
        {
            if (target==null || flyout.Visible) return;
            target.CloseAppMenu();
            var work=Screen.FromRectangle(strip.Bounds).WorkingArea;
            int x=strip.Right+flyout.Width<=work.Right ? strip.Right : strip.Left-flyout.Width;
            int y=strip.Top<origin.Y ? Math.Max(work.Top,strip.Bottom-flyout.Height) : strip.Top;
            flyout.Present(new Point(Math.Max(work.Left,x),Math.Min(y,work.Bottom-flyout.Height)));
        }
        private void Tick()
        {
            if (target==null) { Dismiss(); return; }
            var fg=QuickTarget.GetForegroundWindow();
            if ((fg!=target.Root && fg!=strip.Handle && fg!=flyout.Handle) || (GetAsyncKeyState(27)&0x8000)!=0) { Dismiss(); return; }
            if (strip.Bounds.Contains(Cursor.Position)) Expand();
        }
        private void Select(bool saving)
        {
            var chosen=target; if (chosen==null || Busy) return;
            Dismiss(); choose(chosen,saving);
        }
        private void HideWindows() { timer.Stop(); flyout.Hide(); strip.Hide(); }
        private void Dismiss() { ++generation; target=null; HideWindows(); }
        public void Dispose() { Enable(false); timer.Dispose(); strip.Dispose(); flyout.Dispose(); }
    }
}
