using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace LumaVault.Desktop
{
    internal sealed partial class QuickTarget
    {
        internal sealed class Slot
        {
            internal QuickTarget Target;
            internal string[] Hints;
            internal bool Has(string hint){return Array.IndexOf(Hints,hint)>=0;}
            internal bool Excluded { get { return Has("otp") || Has("new") || Has("confirm") || Has("search") || Has("other"); } }
            internal bool StillCompatible()
            {
                if (Target.element==null) return true;
                var current=PublicHints(Target.element);
                if(current.Any(h=>h=="new" || h=="confirm" || h=="otp" || h=="other" || h=="search"))return false;
                return new[]{"key","key_id","secret_key","session_token","api_key"}.All(h=>Has(h)==current.Contains(h));
            }
        }
        internal sealed class Layout
        {
            internal QuickTarget Active;
            internal readonly List<Slot> Slots=new List<Slot>();
            internal int FocusIndex=-1;
            internal Point Anchor;
            internal IntPtr FocusHandle;
            internal string Origin="";
            internal string LoginBinding;
            internal Point Pointer;
            internal bool PointerInWindow,RequiresFieldConfirmation;
            internal Slot Focused { get { return FocusIndex>=0 && FocusIndex<Slots.Count ? Slots[FocusIndex] : null; } }
            internal bool SensitiveFlow { get { return Slots.Any(s=>s.Has("new") || s.Has("confirm")); } }
            // Only the owner shortcut can infer an unlabelled username. The
            // separate MCP path still needs two explicitly identified fields.
            internal bool OwnerPair(out int user,out int password)
            {
                if(Pair(out user,out password))return true;
                if(Focused==null || Slots.Count!=2 || Slots.Any(s=>s.Excluded || s.Has("key")))return false;
                var plain=Slots[0];var masked=Slots[1];
                if(plain.Target.Password || plain.Hints.Length!=0 || !masked.Target.Password ||
                    !masked.Has("password") || masked.Has("account"))return false;
                try{
                    var top=plain.Target.element.Current.BoundingRectangle;
                    var bottom=masked.Target.element.Current.BoundingRectangle;
                    if(top.IsEmpty || bottom.IsEmpty || top.Width<72 || top.Height<12 ||
                        bottom.Top<top.Bottom-2 || bottom.Top-top.Bottom>Math.Max(95,top.Height*3) ||
                        Math.Abs(top.Left-bottom.Left)>12 || Math.Abs(top.Width-bottom.Width)>top.Width*.2)return false;
                    user=0;password=1;return true;
                }catch(Exception){return false;}
            }
            internal bool Pair(out int user,out int password)
            {
                user=password=-1;
                var u=Slots.Select((s,i)=>new {s,i}).Where(x=>!x.s.Target.Password && x.s.Has("account") &&
                    !x.s.Excluded && !x.s.Has("key")).ToArray();
                var p=Slots.Select((s,i)=>new {s,i}).Where(x=>x.s.Target.Password &&
                    !x.s.Excluded && !x.s.Has("key")).ToArray();
                if(u.Length!=1 || p.Length!=1 || SensitiveFlow)return false;
                if(FocusIndex!=u[0].i && FocusIndex!=p[0].i)return false;
                user=u[0].i;password=p[0].i;return true;
            }
        }
        [StructLayout(LayoutKind.Sequential)] private struct Rect {internal int Left,Top,Right,Bottom;}
        [StructLayout(LayoutKind.Sequential)] private struct ComboInfo {
            internal int size; internal Rect itemRect,buttonRect; internal int buttonState; internal IntPtr combo,item,list;
        }
        [DllImport("user32.dll")] private static extern bool GetComboBoxInfo(IntPtr hwnd,ref ComboInfo info);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
        private static readonly Condition Edits=new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit),
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ComboBox));

        internal void CheckWritable()
        {
            ValidateRoot();
            if(edit==IntPtr.Zero)CurrentPattern();
            else if(!ValidEdit() || ProtectedEdit(edit)!=Password)throw new InvalidOperationException();
        }
        private bool SameField(QuickTarget other)
        {
            if(edit!=IntPtr.Zero && edit==other.edit)return true;
            try{return element!=null && other.element!=null && Automation.Compare(element,other.element);}
            catch(Exception){return false;}
        }
        private static string[] PublicHints(AutomationElement el)
        {
            // Accessible labels stay here. Only fixed tokens can reach the optional classifier.
            string text="";
            try{text=(el.Current.Name+" "+el.Current.AutomationId+" "+el.Current.HelpText).ToLowerInvariant();}
            catch(Exception){}
            try{var label=el.Current.LabeledBy;if(label!=null)text+=" "+label.Current.Name.ToLowerInvariant();}
            catch(Exception){}
            var hints=new List<string>();
            if(Regex.IsMatch(text,@"user[ _-]?(?:name|id)|account|e.?mail|login[ _-]?(?:name|id)|phone|mobile|identifier|\b(?:login|user|uid|tel|mail)\b|账号|帐号|账户|邮箱|手机号|手机号码|用户名|用户[名号]|帐户|qq\s*号|微信号|登录名|会员名|电子邮件"))hints.Add("account");
            if(Regex.IsMatch(text,@"password|passcode|\b(?:pass|pwd)\b|口令|密码"))hints.Add("password");
            if(Regex.IsMatch(text,@"confirm|repeat|again|确认|重复|再输|再次输入"))hints.Add("confirm");
            if(Regex.IsMatch(text,@"new.?pass|create.?pass|set.?password|sign.?up|register|新密码|新口令|设置密码|注册|创建密码"))hints.Add("new");
            if(Regex.IsMatch(text,@"one.?time|verif|captcha|passcode|(?:^|[^a-z0-9])(?:mfa|2fa|totp|otp|pin|cvv|cvc)(?:$|[^a-z0-9])|验证码|动态码|动态口令|令牌码|安全码|校验码|短信码|支付密码"))hints.Add("otp");
            if(Regex.IsMatch(text,@"api.?key|access.?key|secret.?key|token|密钥|令牌|接口密钥"))hints.Add("key");
            if(Regex.IsMatch(text,@"access.?key.?id|密钥.?id"))hints.Add("key_id");
            if(Regex.IsMatch(text,@"secret.?access.?key|secret.?key|access.?key.?secret|密钥秘密"))hints.Add("secret_key");
            if(Regex.IsMatch(text,@"session.?token|会话令牌"))hints.Add("session_token");
            if(Regex.IsMatch(text,@"api.?key|api.?token|api.?密钥|接口密钥"))hints.Add("api_key");
            if(Regex.IsMatch(text,@"search|搜索"))hints.Add("search");
            if(Regex.IsMatch(text,@"coupon|promo.?code|invite|credit.?card|card.?number|address.?line|first.?name|last.?name|full.?name|company.?name|organization|tenant|邀请码|优惠码|银行卡|信用卡|姓名|收件人|收货地址|备注|租户|企业名称"))hints.Add("other");
            return hints.ToArray();
        }
        private static bool WritableType(AutomationElement el)
        {
            var type=el.Current.ControlType;
            if(type==ControlType.Edit)return true;
            object text;
            return type==ControlType.ComboBox && el.TryGetCurrentPattern(TextPattern.Pattern,out text);
        }
        private static QuickTarget NativeField(IntPtr child,IntPtr root,Process proc,AutomationElement el)
        {
            if(child==IntPtr.Zero || BrowserProcess(proc.ProcessName) || GetAncestor(child,2)!=root || Pid(child)!=proc.Id)return null;
            if(!StandardEdit(Class(child)) || !IsWindowVisible(child) || !IsWindowEnabled(child) ||
                (GetStyle(child,-16).ToInt64()&0x800)!=0)return null;
            return new QuickTarget(root,proc,child,el,null,ProtectedEdit(child));
        }
        private static QuickTarget Bound(AutomationElement el,IntPtr root,Process proc)
        {
            try{
                if(el==null || el.Current.IsOffscreen || !el.Current.IsEnabled)return null;
                var type=el.Current.ControlType;
                if(type!=ControlType.Edit && type!=ControlType.ComboBox)return null;
                IntPtr child=new IntPtr(el.Current.NativeWindowHandle);
                if(child!=IntPtr.Zero && StandardEdit(Class(child)) && (GetStyle(child,-16).ToInt64()&0x800)!=0)return null;
                if(type==ControlType.ComboBox){
                    var cb=new ComboInfo{size=Marshal.SizeOf(typeof(ComboInfo))};
                    if(child!=IntPtr.Zero && GetComboBoxInfo(child,ref cb)){
                        if((GetStyle(child,-16).ToInt64()&3)==3 || cb.item==child)return null;
                        return NativeField(cb.item,root,proc,AutomationElement.FromHandle(cb.item));
                    }
                    var children=el.FindAll(TreeScope.Children,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit));
                    if(children.Count==1)return Bound(children[0],root,proc);
                    if(children.Count>1 || !WritableType(el))return null;
                }
                var native=NativeField(child,root,proc,el);
                if(native!=null)return native;
                var rect=el.Current.BoundingRectangle;
                if(rect.IsEmpty || rect.Width<3 || rect.Height<3)return null;
                object pattern;int[] doc;
                if(!SameTree(el,root,out doc) || (BrowserProcess(proc.ProcessName) && doc==null) ||
                    !el.TryGetCurrentPattern(ValuePattern.Pattern,out pattern) || ((ValuePattern)pattern).Current.IsReadOnly)return null;
                return new QuickTarget(root,proc,IntPtr.Zero,el,doc,el.Current.IsPassword);
            }catch(Exception){return null;}
        }
        internal static Layout WindowLayout(IntPtr root)
        {
            if(root==IntPtr.Zero || root!=GetForegroundWindow() || Pid(root)==OwnPid || !IsWindowEnabled(root))return null;
            try{
                using(var proc=Process.GetProcessById((int)Pid(root))){
                    uint pid;var gui=new ThreadGui{size=Marshal.SizeOf(typeof(ThreadGui))};Rect r;Point point;
                    if(!GetWindowRect(root,out r))return null;
                    bool pointerInWindow=GetCursorPos(out point) && Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom).Contains(point) &&
                        GetAncestor(WindowFromPoint(point),2)==root;
                    if(!pointerInWindow)
                        point=new Point((r.Left+r.Right)/2,(r.Top+r.Bottom)/2);
                    GetGUIThreadInfo(GetWindowThreadProcessId(root,out pid),ref gui);
                    return new Layout{Active=new QuickTarget(root,proc,IntPtr.Zero,null,null,false),FocusHandle=gui.focus,Anchor=point,Pointer=point,PointerInWindow=pointerInWindow};
                }
            }catch(Exception){return null;}
        }
        internal static Layout FocusedLayout(Layout window)
        {return ResolveLayout(window,false);}
        internal static Layout ShortcutLayout(Layout window)
        {return ResolveLayout(window,true);}
        // Explicit click on the key may focus the *same* accessible editor that
        // was under the pointer when the owner triggered the shortcut.
        internal bool FocusPointedEditor(Point original,string origin)
        {
            ValidateRoot();
            if(element==null || GetForegroundWindow()!=Root || GetAncestor(WindowFromPoint(original),2)!=Root ||
                !element.Current.BoundingRectangle.Contains(original.X,original.Y) ||
                (IsBrowser && String.IsNullOrEmpty(origin)))return false;
            CheckOrigin(origin);
            using(var proc=Process.GetProcessById((int)pid)){
                var current=Bound(AutomationElement.FocusedElement,Root,proc);
                if(current!=null)return SameField(current);
                var hit=AutomationElement.FromPoint(new System.Windows.Point(original.X,original.Y));
                for(int i=0;i<4 && hit!=null;i++,hit=TreeWalker.RawViewWalker.GetParent(hit)){
                    var pointed=Bound(hit,Root,proc);
                    if(pointed==null)continue;
                    if(!SameField(pointed) || GetForegroundWindow()!=Root)return false;
                    element.SetFocus();
                    for(int n=0;n<5 && GetForegroundWindow()==Root;n++){
                        if(IsCurrentFocus()){CheckOrigin(origin);return true;}
                        System.Threading.Thread.Sleep(30);
                    }
                    return false;
                }
            }
            return false;
        }
        private static Layout ResolveLayout(Layout window,bool allowPointed)
        {
            var root=window.Active.Root;
            try{
                window.Active.ValidateRoot();
                using(var proc=Process.GetProcessById((int)Pid(root))){
                    AutomationElement active=null;
                    if(GetForegroundWindow()==root){try{active=AutomationElement.FocusedElement;}catch(Exception){}}
                    var target=Bound(active,root,proc);
                    if(target==null && window.FocusHandle!=IntPtr.Zero && GetAncestor(window.FocusHandle,2)==root){
                        active=AutomationElement.FromHandle(window.FocusHandle);
                        target=NativeField(window.FocusHandle,root,proc,active)??Bound(active,root,proc);
                    }
                    bool pointed=false;
                    if(target==null && allowPointed && window.PointerInWindow && GetForegroundWindow()==root &&
                        GetAncestor(WindowFromPoint(window.Pointer),2)==root){
                        // Some Chromium hosts move focus to the document on a global shortcut.
                        // The picker may offer the exact editor under the original pointer for confirmation.
                        active=AutomationElement.FromPoint(new System.Windows.Point(window.Pointer.X,window.Pointer.Y));
                        for(int depth=0;active!=null && depth<4;depth++){
                            if(active.Current.ControlType==ControlType.Document)break;
                            target=Bound(active,root,proc);
                            if(target!=null){pointed=true;break;}
                            active=TreeWalker.RawViewWalker.GetParent(active);
                        }
                    }
                    if(target==null)return window;
                    var layout=new Layout{Active=target,Anchor=window.Anchor,Pointer=window.Pointer,PointerInWindow=window.PointerInWindow,
                        RequiresFieldConfirmation=pointed,FocusIndex=0,Origin=target.ReadOrigin()};
                    layout.Slots.Add(new Slot{Target=target,Hints=PublicHints(active)});
                    try{
                        var r=active.Current.BoundingRectangle;
                        if(!r.IsEmpty)layout.Anchor=new Point((int)r.Left,(int)r.Bottom+6);
                        var group=active;
                        int previousCount=0;
                        for(int level=0;level<13;level++){
                            group=TreeWalker.ControlViewWalker.GetParent(group);
                            if(group==null)break;
                            int[] scope;if(!SameTree(group,root,out scope))break;
                            if(target.document!=null && (scope==null || !target.document.SequenceEqual(scope)))break;
                            var found=group.FindAll(TreeScope.Descendants,Edits);
                            if(found.Count>32)break;
                            bool boundary=group.Current.ControlType==ControlType.Document || group.Current.NativeWindowHandle==root.ToInt64();
                            if(found.Count<=previousCount){
                                if(boundary)break;
                                continue;
                            }
                            previousCount=found.Count;
                            var candidates=new List<Slot>();int selected=-1;
                            foreach(AutomationElement field in found){
                                var exact=Bound(field,root,proc);
                                if(exact==null || (target.document!=null && (exact.document==null || !target.document.SequenceEqual(exact.document))))continue;
                                int i=candidates.FindIndex(s=>s.Target.SameField(exact));
                                if(i<0){i=candidates.Count;candidates.Add(new Slot{Target=exact,Hints=PublicHints(field)});}
                                else candidates[i].Hints=candidates[i].Hints.Union(PublicHints(field)).ToArray();
                                if(target.SameField(exact))selected=i;
                            }
                            if(candidates.Count>18)break;
                            if(candidates.Count>=2 && selected>=0){
                                layout.Slots.Clear();layout.Slots.AddRange(candidates);layout.FocusIndex=selected;
                                // A nested search or country-code field may appear before the password.
                                if(candidates.Any(slot=>slot.Target.Password) || layout.SensitiveFlow)break;
                            }
                            if(boundary)break;
                        }
                    }catch(Exception){/* Some applications expose an editor but no traversable form. */}
                    return layout;
                }
            }catch(Exception){return window;}
        }
    }
}
