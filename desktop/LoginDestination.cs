using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace LumaVault.Desktop
{
    internal sealed partial class QuickTarget
    {
        internal bool IsBrowser { get { return BrowserProcess(App); } }
        private static string Origin(string url)
        {
            Uri u;
            if(String.IsNullOrEmpty(url) || url.Length>8192 || !Uri.TryCreate(url,UriKind.Absolute,out u) ||
                (u.Scheme!="https" && !(u.Scheme=="http" && u.IsLoopback)) || u.UserInfo.Length!=0)return "";
            return u.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
        }
        private static string DocumentOrigin(AutomationElement doc)
        {
            object value;
            // Browser document metadata only. Never inspect an Edit's value or a page title.
            if(doc.TryGetCurrentPattern(ValuePattern.Pattern,out value)){
                string origin=Origin(((ValuePattern)value).Current.Value);if(origin.Length>0)return origin;
            }
            var property=AutomationProperty.LookupById(30093); // UIA_LegacyIAccessibleValuePropertyId
            return property==null?"":Origin(doc.GetCurrentPropertyValue(property,true) as string);
        }
        private string AddressBarOrigin()
        {
            // Walk browser chrome only. Web content cannot supply this address-bar control.
            var queue=new Queue<AutomationElement>();queue.Enqueue(AutomationElement.FromHandle(Root));
            var walker=TreeWalker.ControlViewWalker;int count=0;
            while(queue.Count>0 && count<180){
                var el=queue.Dequeue();count++;
                var type=el.Current.ControlType;
                if(type==ControlType.Document || el.Current.IsOffscreen)continue;
                if(type==ControlType.Edit && el.Current.ProcessId==pid){
                    var id=el.Current.AutomationId;var label=el.Current.Name;
                    bool address=id=="addressEditBox" || id=="urlbar-input" || id=="omnibox" ||
                        Regex.IsMatch(label??"",@"^(Address and search bar|Search or enter address|地址栏和搜索栏|地址和搜索栏|地址栏|地址和搜索框)$",RegexOptions.IgnoreCase);
                    object pattern;
                    if(address && el.TryGetCurrentPattern(ValuePattern.Pattern,out pattern)){
                        string raw=((ValuePattern)pattern).Current.Value;
                        var origin=Origin(raw);
                        if(origin.Length>0)return origin;
                        // An elided scheme can corroborate the host, but cannot establish HTTPS.
                        if(!String.IsNullOrEmpty(raw) && !raw.Contains("://") && !raw.StartsWith("/") && !raw.Contains("@")){
                            var host=Origin("https://"+raw);if(host.Length>0)return host.Substring(6);
                        }
                    }
                }
                for(var c=walker.GetFirstChild(el);c!=null && queue.Count+count<180;c=walker.GetNextSibling(c))queue.Enqueue(c);
            }
            return "";
        }
        internal string ReadOrigin()
        {
            if(!IsBrowser || element==null || document==null)return "";
            try{
                string first=null;int docs=0;bool complete=false;
                for(var e=element;e!=null;e=TreeWalker.RawViewWalker.GetParent(e)){
                    if(e.Current.NativeWindowHandle==Root.ToInt64()){complete=true;break;}
                    if(e.Current.ControlType!=ControlType.Document)continue;
                    string observed=DocumentOrigin(e);docs++;
                    if(docs>1 && (String.IsNullOrEmpty(first) || observed!=first))return "";
                    if(docs==1)first=observed;
                }
                if(!complete || docs==0)return "";
                string bar=AddressBarOrigin();
                if(!String.IsNullOrEmpty(first)){
                    if(bar.Length>0 && bar!=first && bar!=new Uri(first).GetLeftPart(UriPartial.Authority).Substring(first.IndexOf(':')+1))return "";
                    return first;
                }
                return docs==1 && !bar.StartsWith("//")?bar:"";
            }catch(Exception){return "";}
        }
        internal void CheckOrigin(string expected)
        {
            if(!String.IsNullOrEmpty(expected) && ReadOrigin()!=expected)throw new InvalidOperationException();
        }
    }
}
