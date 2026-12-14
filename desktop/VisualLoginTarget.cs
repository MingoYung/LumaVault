using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

namespace LumaVault.Desktop
{
    internal sealed class LoginFieldChanged : InvalidOperationException
    {
        internal LoginFieldChanged(string message):base(message){}
    }
    internal sealed partial class QuickTarget
    {
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x,int y);
        [DllImport("user32.dll")] private static extern void mouse_event(uint flags,uint dx,uint dy,uint data,UIntPtr extra);
        private bool ConfirmsPoint(Point p,bool mask)
        {
            if(!HasField || Password!=mask || GetForegroundWindow()!=Root || GetAncestor(WindowFromPoint(p),2)!=Root)return false;
            if(edit!=IntPtr.Zero){
                uint ignored;var gui=new ThreadGui{size=Marshal.SizeOf(typeof(ThreadGui))};Rect r;IntPtr ch;
                if(!GetGUIThreadInfo(GetWindowThreadProcessId(edit,out ignored),ref gui) || gui.focus!=edit || !GetWindowRect(edit,out r) ||
                    !Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom).Contains(p) || !ValidEdit())return false;
                if((GetStyle(edit,-16).ToInt64()&0x20)!=0)return mask;
                return SendMessageTimeout(edit,0xD2,IntPtr.Zero,IntPtr.Zero,2,200,out ch)!=IntPtr.Zero && (ch!=IntPtr.Zero)==mask;
            }
            return element.Current.HasKeyboardFocus && element.Current.BoundingRectangle.Contains(p.X,p.Y) && CurrentPattern()!=null;
        }
        // The OS click only activates an editor. Every secret write is addressed to a checked
        // edit handle / ValuePattern. An opaque canvas never receives simulated secret keystrokes.
        private QuickTarget ActivateEditor(LoginVision.Plan plan,Point point,bool password)
        {
            ValidateRoot();
            if(IsBrowser || GetForegroundWindow()!=Root || LoginVision.Client(Root)!=plan.Client ||
                !plan.Client.Contains(point) || GetAncestor(WindowFromPoint(point),2)!=Root)throw new InvalidOperationException();
            if(!SetCursorPos(point.X,point.Y))throw new InvalidOperationException();
            Point actual;
            if(!GetCursorPos(out actual) || actual!=point || GetAncestor(WindowFromPoint(point),2)!=Root || GetForegroundWindow()!=Root)throw new InvalidOperationException();
            mouse_event(2,0,0,0,UIntPtr.Zero);mouse_event(4,0,0,0,UIntPtr.Zero);
            var watch=Stopwatch.StartNew();
            using(var proc=Process.GetProcessById((int)pid)){
                do{
                    Thread.Sleep(25);
                    if(GetForegroundWindow()!=Root || !GetCursorPos(out actual) || actual!=point || LoginVision.Client(Root)!=plan.Client)break;
                    uint ignored;var gui=new ThreadGui{size=Marshal.SizeOf(typeof(ThreadGui))};
                    QuickTarget current=null;
                    if(GetGUIThreadInfo(GetWindowThreadProcessId(Root,out ignored),ref gui))
                        current=NativeField(gui.focus,Root,proc,null);
                    if(current==null){try{current=Bound(AutomationElement.FocusedElement,Root,proc);}catch(Exception){}}
                    if(current!=null && current.ConfirmsPoint(point,password))return current;
                }while(watch.ElapsedMilliseconds<550);
            }
            throw new InvalidOperationException();
        }
        internal void CheckVisualLogin(LoginVision.Plan plan)
        {
            ActivateEditor(plan,plan.User,false);ActivateEditor(plan,plan.Password,true);
        }
        internal void WriteVisualLogin(LoginVision.Plan plan,string account,string password)
        {
            var u=ActivateEditor(plan,plan.User,false);
            if(!u.ConfirmsPoint(plan.User,false))throw new InvalidOperationException();
            u.Fill(account);
            var p=ActivateEditor(plan,plan.Password,true);
            if(!p.ConfirmsPoint(plan.Password,true))throw new InvalidOperationException();
            p.Fill(password);
        }
        private IntPtr PointFocus(LoginVision.Plan plan,Point point,bool click)
        {
            ValidateRoot();
            if(IsBrowser || GetForegroundWindow()!=Root || LoginVision.Client(Root)!=plan.Client || GetAncestor(WindowFromPoint(point),2)!=Root)
                throw new InvalidOperationException();
            if(click){
                if(!SetCursorPos(point.X,point.Y))throw new InvalidOperationException();
                Point at;if(!GetCursorPos(out at) || at!=point || GetForegroundWindow()!=Root || GetAncestor(WindowFromPoint(point),2)!=Root)throw new InvalidOperationException();
                mouse_event(2,0,0,0,UIntPtr.Zero);mouse_event(4,0,0,0,UIntPtr.Zero);Thread.Sleep(85);
            }
            uint id;var gui=new ThreadGui{size=Marshal.SizeOf(typeof(ThreadGui))};
            if(GetForegroundWindow()!=Root || !GetGUIThreadInfo(GetWindowThreadProcessId(Root,out id),ref gui) ||
                gui.focus==IntPtr.Zero || GetAncestor(gui.focus,2)!=Root || Pid(gui.focus)!=pid)throw new InvalidOperationException();
            return gui.focus;
        }
        private bool NativeInside(IntPtr h,Rectangle box,Point center)
        {
            Rect r;
            if(h==IntPtr.Zero || !StandardEdit(Class(h)) || (GetStyle(h,-16).ToInt64()&0x800)!=0 ||
                !IsWindowVisible(h) || !IsWindowEnabled(h) || !GetWindowRect(h,out r))return false;
            var bounds=Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);box.Inflate(4,4);
            return box.Contains(bounds) && bounds.Contains(center);
        }
        private QuickTarget MarkedNative(IntPtr focused,Rectangle box,Point point,bool password)
        {
            if(!NativeInside(focused,box,point))return null;
            using(var process=Process.GetProcessById((int)pid)){
                var field=NativeField(focused,Root,process,null);
                return field!=null && field.ConfirmsPoint(point,password)?field:null;
            }
        }
        private bool HasMarkedField(LoginVision.Plan plan,bool password)
        {
            var box=password?plan.PasswordBox:plan.UserBox;
            var point=password?plan.Password:plan.User;
            var focus=PointFocus(plan,point,true);
            return MarkedNative(focus,box,point,password)!=null || LegacyLoginField.Find(Root,box,point,password)!=null;
        }
        internal bool VisiblePasteTargets(LoginVision.Plan plan)
        {
            return !plan.UserBox.IsEmpty && !plan.PasswordBox.IsEmpty && !plan.UserBox.IntersectsWith(plan.PasswordBox) &&
                HasMarkedField(plan,false) && HasMarkedField(plan,true);
        }
        private void WriteMarked(LoginVision.Plan plan,bool password,string value)
        {
            var box=password?plan.PasswordBox:plan.UserBox;
            var point=password?plan.Password:plan.User;
            var focus=PointFocus(plan,point,true);
            var native=MarkedNative(focus,box,point,password);
            if(native!=null){
                native.Fill(value);
                if(!password && !String.Equals(native.ImportAccount(),value,StringComparison.Ordinal))
                    throw new LoginFieldChanged("请核对账号栏。密码仍在保险库内。");
                return;
            }
            try{
                var field=LegacyLoginField.Find(Root,box,point,password);
                if(field==null || PointFocus(plan,point,false)!=focus)throw new InvalidOperationException();
                field.Write(value);
                if(!password && !field.AccountIs(value))throw new LoginFieldChanged("请核对账号栏。密码仍在保险库内。");
            }catch(COMException){
                throw new LoginFieldChanged("这个输入框没有接受填写，可以使用分栏粘贴。");
            }
        }
        internal void WriteMarkedLogin(LoginVision.Plan plan,string account,string password)
        {
            WriteMarked(plan,false,account);
            WriteMarked(plan,true,password);
        }
    }
}
