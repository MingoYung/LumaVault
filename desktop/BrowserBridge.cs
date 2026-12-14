using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

// A native-messaging notification only. The browser never receives vault values.
internal static class BrowserBridge
{
    private const string Origin = "chrome-extension://lklidejmmachkbocomhfdfbjpenoalbd/";
    private delegate bool EnumProc(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr hwnd,string name);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint pid);
    [StructLayout(LayoutKind.Sequential)] private struct CopyData {internal IntPtr tag; internal int length; internal IntPtr text;}
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr hwnd,int msg,IntPtr wp,ref CopyData data,uint flags,uint timeout,out IntPtr result);

    private static IntPtr VaultWindow(string property)
    {
        IntPtr found=IntPtr.Zero;
        EnumWindows(delegate(IntPtr hwnd,IntPtr ignored){
            if(GetProp(hwnd,property)==IntPtr.Zero)return true;
            found=hwnd; return false;
        },IntPtr.Zero);
        return found;
    }
    private static bool Notify(string action,string site)
    {
        IntPtr browser=GetForegroundWindow();
        uint owner;
        if(browser==IntPtr.Zero || GetWindowThreadProcessId(browser,out owner)==0) return false;
        string process;
        using(var app=Process.GetProcessById((int)owner))process=app.ProcessName.ToLowerInvariant();
        if(Array.IndexOf(new[]{"chrome","msedge","ego","brave","vivaldi","opera","quark","360chrome","360chromex","360se","qqbrowser","chromium"},process)<0)return false;
        string directory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LumaVault").ToLowerInvariant();
        string tag;
        using(var sha=SHA256.Create())tag=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(directory))).Replace("-","").Substring(0,32).ToLowerInvariant();
        string property="LumaVault.Instance."+tag;
        IntPtr window=VaultWindow(property);
        if(window==IntPtr.Zero){
            string program=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"LumaVault.exe");
            if(!File.Exists(program))return false;
            using(Process.Start(new ProcessStartInfo(program,"--tray"){UseShellExecute=false,CreateNoWindow=true})){}
            for(int i=0;i<80 && window==IntPtr.Zero;i++){Thread.Sleep(100);window=VaultWindow(property);}
        }
        if(window==IntPtr.Zero || GetForegroundWindow()!=browser)return false;
        uint pid; GetWindowThreadProcessId(window,out pid);AllowSetForegroundWindow(pid);
        string text=action+" "+site;
        IntPtr buffer=Marshal.StringToHGlobalUni(text);
        try{
            var data=new CopyData {tag=new IntPtr(0x4c564631),length=text.Length*2,text=buffer};
            IntPtr result;
            return SendMessageTimeout(window,0x004a,browser,ref data,2,2000,out result)!=IntPtr.Zero && result!=IntPtr.Zero;
        }finally{Marshal.FreeHGlobal(buffer);}
    }
    private static int Main(string[] args)
    {
        bool ok=false;
        try{
            if(args.Length==0 || args[0]!=Origin)return 1;
            using(var reader=new BinaryReader(Console.OpenStandardInput())){
                int length=reader.ReadInt32();
                if(length<2 || length>512)return 1;
                byte[] input=reader.ReadBytes(length);
                if(input.Length!=length)return 1;
                var msg=new JavaScriptSerializer().Deserialize<System.Collections.Generic.Dictionary<string,string>>(Encoding.UTF8.GetString(input));
                string action;
                if(msg!=null && msg.TryGetValue("action",out action)){
                    string site;
                    if(action=="ping" && msg.Count==1)ok=true;
                    else if((action=="fill" || action=="save") && msg.Count==2 && msg.TryGetValue("site",out site) &&
                        Regex.IsMatch(site,@"\A[a-zA-Z0-9.\-:\[\]]{1,255}\z"))ok=Notify(action,site);
                }
            }
        }catch(Exception){ok=false;}
        try{using(var writer=new BinaryWriter(Console.OpenStandardOutput())){
            var result=Encoding.UTF8.GetBytes(ok?"{\"ok\":true}":"{\"ok\":false}");writer.Write(result.Length);writer.Write(result);
        }}catch(IOException){return 1;}
        return 0;
    }
}
