using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LumaVault.Desktop
{
    // An owner performs both clicks and both ordinary paste commands in the original app.
    // Only a single field is fetched at a time, after the owner's click has been verified.
    internal sealed class GuidedLogin : Form
    {
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attr,ref int value,int length);
        private readonly QuickTarget target;
        private readonly Rectangle original;
        private readonly LoginVision.Plan plan;
        private readonly string singleLabel;
        private readonly Func<string,Task<string>> fetch;
        private readonly Action<string> write;
        private readonly Action clear;
        private readonly Timer timer=new Timer {Interval=22};
        private readonly Stopwatch elapsed=Stopwatch.StartNew();
        private readonly TaskCompletionSource<bool> completion=new TaskCompletionSource<bool>();
        private readonly Label step=new Label(),hint=new Label();
        private bool pressed,loading,ended,ownsCopy;
        private Point down,accountPoint;
        private int stage;

        internal GuidedLogin(QuickTarget recipient,LoginVision.Plan regions,Func<string,Task<string>> get,Action<string> copy,Action release,string singleLabel=null)
        {
            target=recipient;plan=regions;fetch=get;write=copy;clear=release;original=LoginVision.Client(target.Root);this.singleLabel=singleLabel;
            FormBorderStyle=FormBorderStyle.None;StartPosition=FormStartPosition.Manual;TopMost=true;ShowInTaskbar=false;
            Text="Luma Vault · 分栏粘贴";BackColor=SystemInformation.HighContrast?SystemColors.Window:Color.FromArgb(247,245,251);
            Font=new Font("Microsoft YaHei UI",9.5f);AutoScaleMode=AutoScaleMode.None;
            float scale;using(var g=CreateGraphics())scale=g.DpiX/96f;
            ClientSize=new Size((int)(335*scale),(int)(73*scale));var pad=(int)(14*scale);
            step.Font=new Font(Font,FontStyle.Bold);step.ForeColor=SystemColors.WindowText;
            hint.ForeColor=SystemInformation.HighContrast?SystemColors.WindowText:Color.FromArgb(75,70,86);
            step.SetBounds(pad,pad/2,ClientSize.Width-pad*2,(int)(24*scale));
            hint.SetBounds(pad,step.Bottom,ClientSize.Width-pad*2,ClientSize.Height-step.Bottom-3);
            Controls.Add(step);Controls.Add(hint);
            var screen=Screen.FromHandle(target.Root).WorkingArea;
            int left=Math.Max(screen.Left,Math.Min(original.Left,screen.Right-Width));
            int top=original.Top-Height-6;
            if(top<screen.Top)top=original.Bottom+Height+6<=screen.Bottom?original.Bottom+6:Math.Min(screen.Bottom-Height,original.Top+4);
            Location=new Point(left,top);
            if(singleLabel==null)Note("①  点一下原窗口里的账号框","准备好后，在该框按 Ctrl+V。Esc 可结束。");
            else Note("点一下原窗口里的目标输入框","准备「"+singleLabel+"」后，在该框按 Ctrl+V。Esc 可结束。");
            timer.Tick+=(s,e)=>Watch();
        }
        protected override bool ShowWithoutActivation {get{return true;}}
        protected override CreateParams CreateParams {get{var cp=base.CreateParams;cp.ExStyle|=0x08000080;return cp;}}
        protected override void WndProc(ref Message m)
        {
            if(m.Msg==0x21){m.Result=new IntPtr(3);return;}
            base.WndProc(ref m);
        }
        private void Note(string first,string second){step.Text=first;hint.Text=second;AccessibleName=first;}
        private bool Current()
        {
            target.ValidateRoot();
            return !target.IsBrowser && QuickTarget.GetForegroundWindow()==target.Root && original==LoginVision.Client(target.Root);
        }
        private bool InTarget(Point p)
        {
            return original.Contains(p) && QuickTarget.GetAncestor(QuickTarget.WindowFromPoint(p),2)==target.Root;
        }
        internal Task<bool> Run()
        {
            if(!Current())throw new InvalidOperationException();
            Show();int round=2;try{DwmSetWindowAttribute(Handle,33,ref round,4);}catch(EntryPointNotFoundException){}
            pressed=GetAsyncKeyState(1)<0;down=new Point(int.MinValue,int.MinValue);timer.Start();return completion.Task;
        }
        private void Finish(bool done)
        {
            if(ended)return;
            ended=true;timer.Stop();
            try{if(ownsCopy)clear();}finally{Hide();completion.TrySetResult(done);}
        }
        private bool AtField(Point p,bool password)
        {
            if(!InTarget(p))return false;
            if(plan!=null){
                var box=password?plan.PasswordBox:plan.UserBox;
                if(!box.IsEmpty && !box.Contains(p))return false;
            }
            return !password || Math.Abs(p.X-accountPoint.X)>10 || Math.Abs(p.Y-accountPoint.Y)>10;
        }
        private async void Watch()
        {
            if(ended)return;
            try{
                if(!Current() || elapsed.ElapsedMilliseconds>30000 || GetAsyncKeyState(27)<0){Finish(false);return;}
                bool now=GetAsyncKeyState(1)<0;
                bool clicked=!now && pressed;var at=Cursor.Position;
                if(now && !pressed){
                    down=at;
                    if(stage==2 || loading){Finish(false);return;}
                }
                pressed=now;
                if(loading)return;
                if(stage==2){
                    if(GetAsyncKeyState(17)<0 && GetAsyncKeyState(86)<0){
                        // Let an ordinary Windows paste finish before releasing our clipboard ownership.
                        loading=true;await Task.Delay(600);
                        if(!ended && target.IsWeGame && (singleLabel==null || singleLabel=="密码")){
                            clear();ownsCopy=false;
                            Note("请看 WeGame 的密码框","如果没有出现圆点，点登录窗下方的「扫码登录」。");
                            await Task.Delay(3000);
                        }
                        Finish(true);
                    }
                    return;
                }
                if(!clicked || !AtField(down,stage==1) || !AtField(at,stage==1) ||
                    Math.Abs(at.X-down.X)>8 || Math.Abs(at.Y-down.Y)>8)return;
                if(ownsCopy){clear();ownsCopy=false;}
                loading=true;bool password=stage==1;
                string label=singleLabel??(password?"密码":"账号");
                Note("正在准备"+label+"…","看到「已就绪」后，在刚点的输入框按 Ctrl+V。");
                string value=await fetch(label);
                if(ended || !Current() || !AtField(at,password) || Cursor.Position!=at){Finish(false);return;}
                write(value);ownsCopy=true;elapsed.Restart();loading=false;
                if(singleLabel!=null || password){
                    stage=2;Note((password?"②  ":"")+label+"已就绪，按 Ctrl+V",
                        target.IsWeGame && label=="密码"?"如果没有出现圆点，点登录窗下方的「扫码登录」。":"由你在当前框粘贴。完成后会清除剪贴板。");
                }
                else{accountPoint=at;stage=1;Note("①  账号已就绪，按 Ctrl+V","核对账号后，点一下原窗口里的密码框。");}
            }catch(Exception){Finish(false);}
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing){Finish(false);timer.Dispose();}
            base.Dispose(disposing);
        }
    }
}
