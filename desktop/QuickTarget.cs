using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace LumaVault.Desktop
{
    // Retain the exact editable control chosen by the owner. No clipboard,
    // foreground typing, window-title logging or password reads are involved.
    internal sealed partial class QuickTarget
    {
        [DllImport("user32.dll")] internal static extern IntPtr WindowFromPoint(Point pt);
        [DllImport("user32.dll")] internal static extern IntPtr GetAncestor(IntPtr window, uint flags);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] internal static extern bool PostMessage(IntPtr window, int message, IntPtr w, IntPtr l);
        [StructLayout(LayoutKind.Sequential)]
        private struct ThreadGui {
            public int size,flags; public IntPtr active,focus,capture,menuOwner,move,caret;
            public int left,top,right,bottom;
        }
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread,ref ThreadGui gui);
        internal void CloseAppMenu()
        {
            uint ignored; var info=new ThreadGui {size=Marshal.SizeOf(typeof(ThreadGui))};
            if(GetGUIThreadInfo(GetWindowThreadProcessId(Root,out ignored),ref info) && info.menuOwner!=IntPtr.Zero && Pid(info.menuOwner)==pid)
                PostMessage(info.menuOwner,0x001F,IntPtr.Zero,IntPtr.Zero);
            if(edit!=IntPtr.Zero) PostMessage(edit,0x001F,IntPtr.Zero,IntPtr.Zero);
            PostMessage(Root,0x001F,IntPtr.Zero,IntPtr.Zero);
        }
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr w, StringBuilder name, int limit);
        [DllImport("user32.dll", EntryPoint="GetWindowLongPtrW")] private static extern IntPtr GetStyle(IntPtr w, int index);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr w, int msg, IntPtr a, IntPtr b, uint flags, uint wait, out IntPtr result);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr w, int msg, IntPtr a, string b, uint flags, uint wait, out IntPtr result);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr w, int msg, IntPtr a, StringBuilder b, uint flags, uint wait, out IntPtr result);

        internal readonly IntPtr Root;
        internal readonly string App;
        internal readonly bool Password;
        internal bool HasField { get { return edit!=IntPtr.Zero || element!=null; } }
        private readonly uint pid;
        private readonly long started;
        private readonly IntPtr edit;
        private readonly AutomationElement element;
        private readonly int[] document;
        private readonly string editClass;
        private static readonly int OwnPid=Process.GetCurrentProcess().Id;
        internal static uint Pid(IntPtr window) { uint p; GetWindowThreadProcessId(window, out p); return p; }
        private static string Class(IntPtr w) { var text=new StringBuilder(256); GetClassName(w,text,text.Capacity); return text.ToString(); }
        private static bool StandardEdit(string cls)
        {
            return cls.Equals("Edit",StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("WindowsForms10.EDIT.",StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("RichEdit",StringComparison.OrdinalIgnoreCase);
        }
        private QuickTarget(IntPtr root, Process process, IntPtr native, AutomationElement field, int[] doc, bool password)
        {
            Root=root; pid=(uint)process.Id; started=process.StartTime.Ticks; App=process.ProcessName;
            edit=native; element=field; document=doc; Password=password; editClass=native==IntPtr.Zero ? "" : Class(native);
        }
        private static bool SameTree(AutomationElement field, IntPtr root, out int[] doc)
        {
            doc=null;
            for (int i=0; i<45 && field!=null; ++i)
            {
                if (field.Current.ControlType==ControlType.Document && doc==null) doc=field.GetRuntimeId();
                if (field.Current.NativeWindowHandle==root.ToInt64()) return true;
                field=TreeWalker.RawViewWalker.GetParent(field);
            }
            return false;
        }
        private static QuickTarget Editable(AutomationElement field, IntPtr root, Process p, Point point)
        {
            if (field==null || field.Current.ControlType!=ControlType.Edit || !field.Current.IsEnabled ||
                !field.Current.BoundingRectangle.Contains(point.X,point.Y)) return null;
            int[] doc; object pattern;
            if (!SameTree(field,root,out doc) || !field.TryGetCurrentPattern(ValuePattern.Pattern,out pattern) ||
                ((ValuePattern)pattern).Current.IsReadOnly) return null;
            if (BrowserProcess(p.ProcessName) && doc==null) return null;
            return new QuickTarget(root,p,IntPtr.Zero,field,doc,field.Current.IsPassword);
        }
        private const string KnownBrowserNames = "chrome msedge firefox brave ego chromium vivaldi opera quark 360se 360chrome 360chromex qqbrowser iexplore arc browser yandexbrowser zen floorp librewolf waterfox pale-moon palemoon basilisk whale maxthon sogouexplorer theworld iron centbrowser sidekick thorium supermium avastbrowser avgbrowser duckduckgo";
        private static readonly HashSet<string> BrowserNames = new HashSet<string>(
            KnownBrowserNames.Split(' ').Concat((Environment.GetEnvironmentVariable("LUMA_BROWSER_NAMES") ?? "")
                .Split(new[] {'|'}, StringSplitOptions.RemoveEmptyEntries)), StringComparer.OrdinalIgnoreCase);

        private static bool BrowserProcess(string name)
        {
            return BrowserNames.Contains(name);
        }
        internal bool SameDestination(QuickTarget other)
        {
            if(other==null || Root!=other.Root || pid!=other.pid || started!=other.started)return false;
            if(document!=null || other.document!=null)return document!=null && other.document!=null && document.SequenceEqual(other.document);
            return !BrowserProcess(App);
        }
        internal bool IsWeGame
        {
            get{return String.Equals(App,"wegame",StringComparison.OrdinalIgnoreCase) ||
                String.Equals(App,"wegameclient",StringComparison.OrdinalIgnoreCase) ||
                String.Equals(App,"tgp_daemon",StringComparison.OrdinalIgnoreCase);}
        }
        internal static QuickTarget Capture(Point point, IntPtr hit, IntPtr root)
        {
            try
            {
                if (root==IntPtr.Zero || Pid(root)==OwnPid) return null;
                using (var p=Process.GetProcessById((int)Pid(root)))
                {
                    var cls=Class(hit);
                    if (StandardEdit(cls) && IsWindowEnabled(hit) && IsWindowVisible(hit))
                    {
                        long style=GetStyle(hit,-16).ToInt64();
                        return (style & 0x800)!=0 ? null : new QuickTarget(root,p,hit,null,null,ProtectedEdit(hit));
                    }
                    var at=AutomationElement.FromPoint(new System.Windows.Point(point.X,point.Y));
                    for (int i=0; at!=null && i<4; ++i,at=TreeWalker.RawViewWalker.GetParent(at))
                    {
                        var target=Editable(at,root,p,point);
                        if (target!=null) return target;
                    }
                    return Editable(AutomationElement.FocusedElement,root,p,point);
                }
            }
            catch (Exception) { return null; }
        }
        internal void ValidateRoot()
        {
            if (!IsWindowVisible(Root) || Pid(Root)!=pid) throw new InvalidOperationException();
            using (var p=Process.GetProcessById((int)pid))
                if (p.StartTime.Ticks!=started) throw new InvalidOperationException();
        }
        private bool ValidEdit()
        {
            return IsWindowVisible(edit) && IsWindowEnabled(edit) && GetAncestor(edit,2)==Root &&
                Class(edit)==editClass && (GetStyle(edit,-16).ToInt64() & 0x800)==0;
        }
        internal void RestoreFocus()
        {
            try {ValidateRoot();SetForegroundWindow(Root);} catch (Exception) { }
        }
        private static bool ProtectedEdit(IntPtr window)
        {
            IntPtr mask;
            return (GetStyle(window,-16).ToInt64() & 0x20)!=0 ||
                SendMessageTimeout(window,0x00D2,IntPtr.Zero,IntPtr.Zero,2,800,out mask)==IntPtr.Zero || mask!=IntPtr.Zero;
        }
        private ValuePattern CurrentPattern()
        {
            int[] now; object pattern;
            if (element==null || !WritableType(element) || element.Current.IsPassword!=Password ||
                element.Current.IsOffscreen || !element.Current.IsEnabled || !SameTree(element,Root,out now) ||
                (document!=null && (now==null || !document.SequenceEqual(now))) ||
                !element.TryGetCurrentPattern(ValuePattern.Pattern,out pattern) || ((ValuePattern)pattern).Current.IsReadOnly)
                throw new InvalidOperationException();
            return (ValuePattern)pattern;
        }
        internal string ImportAccount()
        {
            ValidateRoot();
            if (!HasField || Password) throw new InvalidOperationException();
            string text;
            if (edit!=IntPtr.Zero)
            {
                if (!ValidEdit() || ProtectedEdit(edit)) throw new InvalidOperationException();
                var buffer=new StringBuilder(322); IntPtr length;
                if (SendMessageTimeout(edit,0x000D,(IntPtr)322,buffer,2,1000,out length)==IntPtr.Zero) throw new InvalidOperationException();
                text=buffer.ToString();
            }
            else
            {
                var pattern=CurrentPattern();
                if (element.Current.IsPassword) throw new InvalidOperationException();
                text=pattern.Current.Value;
            }
            if (String.IsNullOrWhiteSpace(text) || text.Length>320 || text.Any(Char.IsControl)) throw new InvalidOperationException();
            return text;
        }
        internal void Fill(string value)
        {
            ValidateRoot();
            if (edit!=IntPtr.Zero)
            {
                if (!ValidEdit() || ProtectedEdit(edit)!=Password) throw new InvalidOperationException();
                IntPtr result;
                if (SendMessageTimeout(edit,0x00D5,IntPtr.Zero,IntPtr.Zero,2,1200,out result)==IntPtr.Zero ||
                    (result.ToInt64()>0 && value.Length>result.ToInt64())) throw new InvalidOperationException();
                if (SendMessageTimeout(edit,0x00B1,IntPtr.Zero,new IntPtr(-1),2,1200,out result)==IntPtr.Zero ||
                    SendMessageTimeout(edit,0x00C2,IntPtr.Zero,value,2,1200,out result)==IntPtr.Zero)
                    throw new InvalidOperationException();
                return;
            }
            CurrentPattern().SetValue(value);
        }
    }
}
