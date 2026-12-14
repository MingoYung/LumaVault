using Microsoft.Win32;
using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LumaVault.Desktop
{
    internal sealed partial class VaultWindow
    {
        private const int ShortcutId=0x4c56;
        private static readonly Keys[] ShortcutKeys={Keys.L,Keys.J,Keys.F8,Keys.F9};
        private const string RegistryPath=@"HKEY_CURRENT_USER\Software\LumaVault\Desktop";
        [DllImport("user32.dll",SetLastError=true)] private static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint vk);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd,int id);
        [StructLayout(LayoutKind.Sequential)] private struct FillRequest {internal IntPtr tag; internal int length; internal IntPtr text;}
        private ToolStripMenuItem shortcutMenu;
        private ToolStripMenuItem directLogins;
        private bool shortcutActive;
        private Keys shortcutKey;
        private QuickChoice nextEntry;
        private QuickTarget nextTarget;
        private string nextSite,nextOrigin;
        private DateTime nextUntil;
        private Task<QuickTarget.Layout> fieldProbe;
        private readonly TemporaryClipboard temporaryCopy=new TemporaryClipboard();
        private static string Chord(Keys key){return "Ctrl + Alt + "+key;}
        private void BuildShortcutMenu()
        {
            shortcutMenu=new ToolStripMenuItem("随手填快捷键");trayMenu.Items.Add(shortcutMenu);
            directLogins=new ToolStripMenuItem("已记住的账号直接填入"){CheckOnClick=true};
            try{directLogins.Checked=Convert.ToInt32(Registry.GetValue(RegistryPath,"DirectLogins",1)??1)!=0;}catch{directLogins.Checked=true;}
            directLogins.CheckedChanged+=(s,e)=>{try{Registry.SetValue(RegistryPath,"DirectLogins",directLogins.Checked?1:0);}catch{}};
            trayMenu.Items.Add(directLogins);
            foreach(Keys option in ShortcutKeys){
                Keys chosen=option;var item=new ToolStripMenuItem(Chord(chosen)){Tag=chosen};
                item.Click+=(s,e)=>{
                    Keys previous=shortcutKey;
                    if(shortcutActive){UnregisterHotKey(Handle,ShortcutId);shortcutActive=false;}
                    if(TryShortcut(chosen)){
                        try{Registry.SetValue(RegistryPath,"FillKey",chosen.ToString());}catch(Exception){}
                    }else{
                        if(previous!=Keys.None)TryShortcut(previous);
                        tray.ShowBalloonTip(2800,"快捷键已被占用","请在托盘菜单换一组按键。",ToolTipIcon.Info);
                    }
                    DescribeShortcut();
                };
                shortcutMenu.DropDownItems.Add(item);
            }
        }
        private bool TryShortcut(Keys key)
        {
            if(!RegisterHotKey(Handle,ShortcutId,0x4003,(uint)key))return false;
            shortcutKey=key;shortcutActive=true;return true;
        }
        private void RegisterShortcut()
        {
            if(shortcutActive)return;
            string stored=null;try{stored=Registry.GetValue(RegistryPath,"FillKey","L") as string;}catch(Exception){}
            foreach(Keys key in ShortcutKeys.OrderByDescending(k=>k.ToString()==stored))if(TryShortcut(key))break;
            DescribeShortcut();
        }
        private void DescribeShortcut()
        {
            if(shortcutActive)SetProp(Handle,"LumaVault.FillKey",new IntPtr((int)shortcutKey));
            else RemoveProp(Handle,"LumaVault.FillKey");
            shortcutMenu.Text=shortcutActive?"随手填 · "+Chord(shortcutKey):"随手填 · 选择可用快捷键";
            foreach(ToolStripMenuItem item in shortcutMenu.DropDownItems)item.Checked=shortcutActive && (Keys)item.Tag==shortcutKey;
        }
        private bool HandleFillMessage(ref Message m)
        {
            if (fillBadge!=null && m.Msg==0x0312 && m.WParam.ToInt32()==ShortcutId)
            {
                m.Result=new IntPtr(1);
                fillBadge.ActivateAction();
                return true;
            }
            if (agentRequest != null && m.Msg == 0x0312 && m.WParam.ToInt32() == ShortcutId)
            {
                m.Result = new IntPtr(1);
                ScanAgentTarget(true);
                return true;
            }
            IntPtr root;string site="";bool save=false;
            if(m.Msg==0x0312 && m.WParam.ToInt32()==ShortcutId)root=QuickTarget.GetForegroundWindow();
            else if(m.Msg==0x004a && m.LParam!=IntPtr.Zero){
                var data=(FillRequest)Marshal.PtrToStructure(m.LParam,typeof(FillRequest));
                if(data.tag.ToInt64()!=0x4c564631)return false;
                if(data.text==IntPtr.Zero || data.length<12 || data.length>524 || data.length%2!=0)return true;
                string request=Marshal.PtrToStringUni(data.text,data.length/2);
                var match=Regex.Match(request,@"\A(fill|save) ([a-zA-Z0-9.\-:\[\]]{1,255})\z");
                root=m.WParam;
                if(!match.Success || root==IntPtr.Zero || root!=QuickTarget.GetForegroundWindow())return true;
                site=match.Groups[2].Value;save=match.Groups[1].Value=="save";
            }else return false;
            if(quickMenu==null || quickMenu.Busy || closing || pending!=PendingRequest.None)return true;
            m.Result=new IntPtr(1);
            bool byKey=m.Msg==0x0312;
            BeginInvoke(new Action(()=>OpenFill(root,site,save,byKey)));
            return true;
        }
        private FillBadge fillBadge;
        private async Task<QuickTarget.Layout> InspectForm(QuickTarget.Layout window)
        {
            if (fieldProbe != null && !fieldProbe.IsCompleted)
            {
                if (await Task.WhenAny(fieldProbe,Task.Delay(600)) != fieldProbe) return window;
            }
            fieldProbe = Task.Run(() => {
                var resolved = QuickTarget.ShortcutLayout(window);
                LoginChoices.Binding(resolved);
                return resolved;
            });
            var probe = fieldProbe;
            // A slow accessibility provider cannot take over the tray message loop.
            return await Task.WhenAny(probe,Task.Delay(4500)) == probe ? await probe : window;
        }
        private void RememberNext(QuickChoice entry, QuickTarget destination, string origin, string site)
        {
            nextEntry = entry;
            nextTarget = destination;
            nextSite = site;
            nextOrigin = origin;
            nextUntil = DateTime.UtcNow.AddMinutes(1);
        }
        private QuickChoice Continuation(QuickTarget.Layout layout, QuickReply menu, string site)
        {
            var entry = nextEntry;
            nextEntry = null;
            if (entry == null || nextTarget == null || nextSite != site || DateTime.UtcNow >= nextUntil ||
                !menu.items.Any(i=>i.id==entry.id && i.revision==entry.revision)) return null;
            bool sameSite = layout.Active.IsBrowser && nextTarget.IsBrowser && layout.Active.Root==nextTarget.Root &&
                !String.IsNullOrEmpty(layout.Origin) && layout.Origin==nextOrigin;
            if (sameSite) { try { nextTarget.ValidateRoot(); } catch (Exception) { return null; } }
            if (!sameSite && (layout.Active.IsBrowser || !layout.Active.SameDestination(nextTarget))) return null;
            return layout.Focused!=null && layout.Active.Password && !layout.Focused.Has("key") &&
                !layout.Focused.Excluded && !layout.SensitiveFlow ? entry : null;
        }
        private async void OpenFill(IntPtr root,string site,bool saving,bool byKey,bool fromInputMethod=false)
        {
            if (quickMenu==null || quickMenu.Busy || root==IntPtr.Zero || root!=QuickTarget.GetForegroundWindow())return;
            var anchor=Cursor.Position;
            quickMenu.Busy=true;
            string ticket=null;
            try
            {
                var window=QuickTarget.WindowLayout(root);
                if (window==null)return;
                var menu=await QuickCall(new {action=saving?"save-menu":"fill-menu"});
                if (menu.error!=null)
                {
                    if(menu.locked)RestoreWindow();
                    tray.ShowBalloonTip(2500,"随手填",menu.error,ToolTipIcon.Info);
                    return;
                }
                ticket=menu.ticket;
                if(root!=QuickTarget.GetForegroundWindow())return;
                QuickTarget.Layout layout=null;
                QuickChoice continuation=null;
                string[] aliases=null;
                string reason=null;
                bool triedWrite=false;
                if (!saving)
                {
                    string scope=window.Active.IsBrowser?"web:":"app:";
                    bool direct=byKey && !fromInputMethod && directLogins.Checked &&
                        menu.items.Any(i=>i.targets!=null && i.targets.Any(t=>t.StartsWith(scope)));
                    Task<QuickTarget.Layout> scan=null;
                    if (direct)
                    {
                        scan=InspectForm(window);
                        // Once the key appears nothing is filled without a click.
                        if (await Task.WhenAny(scan,Task.Delay(220))==scan)
                        {
                            layout=await scan;
                            var remembered=new InstantFill(layout,menu,QuickCall,
                                ()=>!closing && !failed && QuickTarget.GetForegroundWindow()==root);
                            if(await remembered.TryFill(null,true))
                            {
                                nextEntry=null;
                                ticket=null;
                                return;
                            }
                            triedWrite=remembered.Consumed;
                            if (triedWrite) { ticket=null; reason=remembered.Reason; }
                        }
                    }
                    if(root!=QuickTarget.GetForegroundWindow() || closing)return;
                    var badge=fillBadge=new FillBadge(root,anchor);
                    badge.Show();
                    var intent=triedWrite?FillBadge.Intent.Fill:await badge.Decision;
                    if(intent==FillBadge.Intent.Cancel || !badge.Active)return;
                    if(layout==null)layout=await (scan??InspectForm(window));
                    if(!badge.Active)return;
                    continuation=Continuation(layout,menu,site);
                    if(intent==FillBadge.Intent.Fill)
                    {
                        if(!triedWrite)
                        {
                            var instant=new InstantFill(layout,menu,QuickCall,()=>badge.Active && !closing && !failed,badge);
                            bool filled=await instant.TryFill(continuation,false);
                            if(instant.Consumed)ticket=null;
                            if(filled)
                            {
                                if(instant.Continued!=null)RememberNext(instant.Continued,layout.Active,layout.Origin,site);
                                await badge.Complete();
                                return;
                            }
                            aliases=instant.Aliases;
                            reason=instant.Reason;
                        }
                        if(!await badge.OfferChoice(reason) || !badge.Active)return;
                    }
                    badge.Dismiss();
                    fillBadge=null;
                    if(ticket==null)
                    {
                        menu=await QuickCall(new {action="fill-menu"});
                        ticket=menu.ticket;
                        if(menu.error!=null)return;
                    }
                }
                else layout=await InspectForm(window);
                if(root!=QuickTarget.GetForegroundWindow() || closing)return;
                var picker=new FillPicker(layout,anchor,menu,QuickCall,value=>temporaryCopy.Write(Handle,value),
                    temporaryCopy.Clear,saving,continuation,aliases,reason);
                try{picker.ShowDialog();}finally{ticket=picker.PendingTicket;}
                if(picker.ContinuedEntry!=null && !picker.WasCopied)
                    RememberNext(picker.ContinuedEntry,picker.Destination,picker.DestinationOrigin,site);
                if(picker.SavedId!=null)
                {
                    if(picker.Organize){pendingEdit=picker.SavedId;RestoreWindow();SendEdit();}
                    else if(pageReady && view!=null)view.CoreWebView2.PostWebMessageAsString("quick-refresh");
                }
            }
            catch(Exception)
            {
                if(!closing)tray.ShowBalloonTip(2400,"随手填","请回到目标窗口，重新打开随手填。",ToolTipIcon.Info);
            }
            finally
            {
                if(fillBadge!=null)fillBadge.Dismiss();
                fillBadge=null;
                FinishFill(ticket);
            }
        }
        private async void FinishFill(string ticket)
        {
            try{if(ticket!=null)await QuickCall(new {action="end",ticket=ticket});}
            catch(Exception){}finally{quickMenu.Busy=false;}
        }
    }
}
