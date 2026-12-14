using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LumaVault.Desktop
{
    internal static class LoginChoices
    {
        private static readonly Dictionary<string,string[]> Sites=new Dictionary<string,string[]>{
            {"accounts.google.com",new[]{"Google","Gmail","谷歌"}},{"github.com",new[]{"GitHub"}},
            {"store.steampowered.com",new[]{"Steam","蒸汽平台"}},{"steamcommunity.com",new[]{"Steam"}},
            {"login.live.com",new[]{"Microsoft","微软"}},{"account.apple.com",new[]{"Apple","苹果","iCloud"}},
            {"appleid.apple.com",new[]{"Apple","苹果","iCloud"}},{"mail.126.com",new[]{"126","网易126"}},
            {"mail.163.com",new[]{"163","网易163"}},{"mail.qq.com",new[]{"QQ邮箱","QQ"}},
            {"id.qq.com",new[]{"QQ","腾讯QQ"}},{"passport.wegame.com.cn",new[]{"WeGame","QQ"}},
            {"xui.ptlogin2.qq.com",new[]{"QQ","腾讯QQ"}},{"graph.qq.com",new[]{"QQ","腾讯QQ"}},
            {"login.microsoftonline.com",new[]{"Microsoft","微软","Office 365"}},
            {"auth.openai.com",new[]{"OpenAI","ChatGPT"}},{"chat.deepseek.com",new[]{"DeepSeek","深度求索"}},
            {"passport.bilibili.com",new[]{"bilibili","哔哩哔哩","B站"}},{"www.bilibili.com",new[]{"bilibili","哔哩哔哩","B站"}},
            {"passport.jd.com",new[]{"京东","JD"}},{"login.taobao.com",new[]{"淘宝","Taobao"}},
            {"passport.baidu.com",new[]{"百度","Baidu"}},{"accounts.feishu.cn",new[]{"飞书","Feishu"}}
        };
        private static readonly Dictionary<string,string[]> Apps=new Dictionary<string,string[]>{
            {"wegame",new[]{"WeGame","腾讯游戏平台"}},{"wegameclient",new[]{"WeGame","腾讯游戏平台"}},
            {"tgp_daemon",new[]{"WeGame","腾讯游戏平台"}},{"steamwebhelper",new[]{"Steam","蒸汽平台"}},
            {"steam",new[]{"Steam","蒸汽平台"}},{"qq",new[]{"QQ","腾讯QQ"}},{"wechat",new[]{"微信","WeChat"}},{"weixin",new[]{"微信","WeChat"}}
        };
        internal static string Service(QuickTarget.Layout layout)
        {
            if(!layout.Active.IsBrowser)return layout.Active.App.ToLowerInvariant();
            if(String.IsNullOrEmpty(layout.Origin))return "";
            var uri=new Uri(layout.Origin);
            if(uri.IsLoopback || !uri.IsDefaultPort || uri.HostNameType!=UriHostNameType.Dns)return "";
            return PublicDomain(uri.IdnHost);
        }
        private static string PublicDomain(string host)
        {
            var labels=host.ToLowerInvariant().TrimEnd('.').Split('.');
            if(labels.Length<2)return "";
            int n=Regex.IsMatch(labels[labels.Length-2],@"^(com|co|org|net|ac|gov)$") && labels[labels.Length-1].Length==2?3:2;
            return labels.Length<n?"":String.Join(".",labels.Skip(labels.Length-n));
        }
        internal static string Binding(QuickTarget.Layout layout)
        {
            if(layout.LoginBinding!=null)return layout.LoginBinding;
            string label=layout.Origin;
            if(layout.Active.IsBrowser && (String.IsNullOrEmpty(label) || !label.StartsWith("https://",StringComparison.Ordinal)))return "";
            try{
                if(!layout.Active.IsBrowser){
                    if(Regex.IsMatch(layout.Active.App,@"^(pwsh|powershell|cmd|conhost|windowsterminal|dotnet|javaw?|pythonw?[\d.]*|node|electron|wscript|cscript|rundll32|explorer|msedgewebview2)$",RegexOptions.IgnoreCase))return "";
                    using(var p=Process.GetProcessById((int)QuickTarget.Pid(layout.Active.Root))){
                        var path=p.MainModule.FileName;var info=new System.IO.FileInfo(path);
                        if(info.Length>160L*1024*1024)return "";
                        using(var stream=info.OpenRead())using(var sha=SHA256.Create())label=path.ToUpperInvariant()+"|"+Convert.ToBase64String(sha.ComputeHash(stream));
                    }
                }
                using(var hash=SHA256.Create())return layout.LoginBinding=(layout.Active.IsBrowser?"web:":"app:")+BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(label))).Replace("-","").ToLowerInvariant();
            }catch(Exception){return "";}
        }
        private static bool Match(string name,string word)
        {
            if(String.IsNullOrWhiteSpace(word) || word.Length<2)return false;
            var escaped=Regex.Escape(word.Normalize(NormalizationForm.FormKC));
            return Regex.IsMatch(name.Normalize(NormalizationForm.FormKC),"(?<![a-zA-Z0-9])"+escaped+"(?![a-zA-Z0-9])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        }
        internal static string PositionBinding(string app,LoginVision.Plan plan)
        {
            if(!app.StartsWith("app:") || plan==null || plan.UserBox.IsEmpty || plan.PasswordBox.IsEmpty)return "";
            var u=plan.UserBox;var p=plan.PasswordBox;var c=plan.Client;
            var parts=new[]{c.Width,c.Height,u.Left-c.Left,u.Top-c.Top,u.Width,u.Height,p.Left-c.Left,p.Top-c.Top,p.Width,p.Height};
            using(var sha=SHA256.Create())return "pos:"+BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(
                app+"|"+String.Join(",",parts.Select(n=>n.ToString(System.Globalization.CultureInfo.InvariantCulture)))))).Replace("-","").ToLowerInvariant();
        }
        internal static bool Remembered(QuickChoice item,string binding)
        {
            return !String.IsNullOrEmpty(binding) && item.targets!=null && item.targets.Contains(binding);
        }
        private static bool ApprovedSite(QuickChoice item,string origin)
        {
            return !String.IsNullOrEmpty(origin) && item.origins!=null && item.origins.Contains(origin,StringComparer.OrdinalIgnoreCase);
        }
        private static bool MatchesProduct(QuickChoice item,string[] aliases)
        {
            return aliases.Any(alias=>Match(item.name,alias) ||
                (!String.IsNullOrEmpty(item.brand) && item.brand!="custom" && item.brand!="monogram" &&
                    String.Equals(item.brand,alias,StringComparison.OrdinalIgnoreCase)));
        }
        internal static bool Established(QuickChoice item,QuickTarget.Layout layout,string binding)
        {
            if(Remembered(item,binding) || KnownField(item,layout,binding))return true;
            string[] aliases;
            if(!layout.Active.IsBrowser){
                if(item.kind!="password" || !Apps.TryGetValue(layout.Active.App.ToLowerInvariant(),out aliases))return false;
                bool named=MatchesProduct(item,aliases) || (layout.Active.IsWeGame && Match(item.name,"QQ") &&
                    !Regex.IsMatch(item.name,@"邮箱|mail",RegexOptions.IgnoreCase));
                return named && LoginPublisher.Recognized(layout.Active);
            }
            if(String.IsNullOrEmpty(layout.Origin))return false;
            var uri=new Uri(layout.Origin);
            if(uri.Scheme!="https" || uri.IsLoopback)return false;
            if(ApprovedSite(item,layout.Origin))return true;
            if(!uri.IsDefaultPort || item.kind!="password")return false;
            if(Sites.TryGetValue(uri.IdnHost,out aliases))return MatchesProduct(item,aliases);
            return String.Equals(item.site,uri.IdnHost,StringComparison.OrdinalIgnoreCase) &&
                Match(item.name,uri.IdnHost);
        }
        private static bool OtherSite(QuickChoice item,string host)
        {
            string[] registered;
            bool known=Sites.TryGetValue(host,out registered);
            if(!String.IsNullOrEmpty(item.site) && !String.Equals(item.site,host,StringComparison.OrdinalIgnoreCase) &&
                !(known && PublicDomain(host)==PublicDomain(item.site)))return true;
            return Sites.Any(kv=>kv.Value.Any(a=>Match(item.name,a))) &&
                (!known || !registered.Any(a=>Match(item.name,a)));
        }
        internal static string KeyField(QuickTarget.Layout layout)
        {
            var slot=layout.Focused;
            if(slot==null || !slot.Has("key") || slot.Excluded)return null;
            if(slot.Hints.Count(h=>h=="session_token" || h=="secret_key" || h=="key_id" || h=="api_key")!=1)return null;
            if(slot.Has("session_token"))return "Session Token";
            if(slot.Has("secret_key"))return "Secret Access Key";
            if(slot.Has("key_id"))return "Access Key ID";
            return "API Key";
        }
        internal static string SingleField(QuickTarget.Layout layout)
        {
            var slot=layout.Focused;
            if(slot==null || slot.Excluded || layout.SensitiveFlow || layout.RequiresFieldConfirmation)return null;
            if(slot.Has("key"))return KeyField(layout);
            if(slot.Target.Password && slot.Has("password") && layout.Slots.Count==1)return "密码";
            if(!slot.Target.Password && slot.Has("account") && !slot.Has("password") &&
                !layout.Slots.Any(s=>s.Target.Password || s.Has("key")) && layout.Slots.Count(s=>s.Has("account"))==1)return "账号";
            return null;
        }
        private static bool KnownField(QuickChoice item,QuickTarget.Layout layout,string binding)
        {
            if(String.IsNullOrEmpty(binding) || item.fieldTargets==null || item.fieldTargets.Length==0)return false;
            var field=SingleField(layout);
            return field!=null && item.fieldTargets.Contains(binding+"|"+field);
        }
        internal static QuickChoice[] Best(QuickChoice[] items,QuickTarget.Layout layout,string binding,string[] ai=null)
        {
            string keyField=KeyField(layout);
            if(keyField==null && layout.Focused!=null && layout.Focused.Has("key"))return new QuickChoice[0];
            string kind=keyField==null?"password":keyField=="API Key"?"api":"access_key";
            string required=keyField??(layout.Active.Password?"密码":"账号");
            var accounts=(items??new QuickChoice[0]).Where(i=>i.kind==kind && i.labels!=null && i.labels.Contains(required)).ToArray();
            var picked=accounts.Where(i=>KnownField(i,layout,binding)).ToArray();
            if(picked.Length>0)return picked;
            var linked=accounts.Where(i=>Remembered(i,binding)).ToArray();
            if(linked.Length>0)return linked;
            string[] aliases=null;var host="";
            if(layout.Active.IsBrowser){
                if(String.IsNullOrEmpty(layout.Origin))return new QuickChoice[0];
                var uri=new Uri(layout.Origin);
                if(uri.IsLoopback || uri.Scheme!="https")return new QuickChoice[0];
                var approved=accounts.Where(i=>ApprovedSite(i,layout.Origin)).ToArray();
                if(approved.Length>0)return approved;
                if(!uri.IsDefaultPort)return new QuickChoice[0];
                host=uri.IdnHost;
                var exact=accounts.Where(i=>String.Equals(i.site,host,StringComparison.OrdinalIgnoreCase) || Match(i.name,host)).ToArray();
                if(exact.Length>0)return exact;
                // A language model cannot declare an unrelated web origin to be a credential's site.
                if(!Sites.TryGetValue(host,out aliases)){
                    string publicSite=Service(layout);
                    aliases=publicSite.Length>0?new[]{publicSite.Split('.')[0]}:new string[0];
                }
                accounts=accounts.Where(i=>!OtherSite(i,host)).ToArray();
            }else if(!Apps.TryGetValue(layout.Active.App.ToLowerInvariant(),out aliases)){
                aliases=new[]{layout.Active.App};
            }
            var byName=accounts.Where(i=>MatchesProduct(i,aliases)).ToArray();
            if(byName.Length==0 && host=="" && aliases.Contains("WeGame")){
                byName=accounts.Where(i=>Match(i.name,"QQ") && !Regex.IsMatch(i.name,@"邮箱|mail",RegexOptions.IgnoreCase)).ToArray();
            }
            if(byName.Length>0 || ai==null)return byName;
            return accounts.Where(i=>(host=="" || !OtherSite(i,host)) && MatchesProduct(i,ai)).ToArray();
        }
    }
}
