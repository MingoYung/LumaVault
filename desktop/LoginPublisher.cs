using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace LumaVault.Desktop
{
    internal static class LoginPublisher
    {
        [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
        private struct SignedFile
        {
            internal uint Size;
            [MarshalAs(UnmanagedType.LPWStr)] internal string Path;
            internal IntPtr Handle, Subject;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct TrustData
        {
            internal uint Size;
            internal IntPtr CallbackData, ClientData;
            internal uint Dialog, Revocation, Choice;
            internal IntPtr File;
            internal uint StateAction;
            internal IntPtr State, Url;
            internal uint Flags, Context;
            internal IntPtr SignatureSettings;
        }
        [DllImport("wintrust.dll", ExactSpelling=true)]
        private static extern int WinVerifyTrust(IntPtr window, ref Guid policy, ref TrustData data);

        // A family name or a model's guess alone cannot establish a native app's identity.
        internal static bool Recognized(QuickTarget target)
        {
            try
            {
                target.ValidateRoot();
                using (var process = Process.GetProcessById((int)QuickTarget.Pid(target.Root)))
                    return RecognizedFile(target.App, process.MainModule.FileName);
            }
            catch (Exception) { return false; }
        }
        private static bool RecognizedFile(string app, string path)
        {
            if (!String.Equals(Path.GetFileNameWithoutExtension(path), app, StringComparison.OrdinalIgnoreCase)) return false;
            string company;
            switch (app.ToLowerInvariant())
            {
                case "steam": case "steamwebhelper":
                    company = @"^(Valve Corp\.?|Valve Corporation)$"; break;
                case "qq": case "wegame": case "wegameclient": case "tgp_daemon": case "wechat": case "weixin":
                    company = @"^(Tencent Technology \(Shenzhen\) Company Limited|Shenzhen Tencent Computer Systems Company Limited|腾讯科技[（(]深圳[）)]有限公司|深圳市腾讯计算机系统有限公司)$"; break;
                default: return false;
            }
            try
            {
                using (var image = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var file = new SignedFile { Size = (uint)Marshal.SizeOf(typeof(SignedFile)), Path = image.Name,
                        Handle = image.SafeFileHandle.DangerousGetHandle() };
                    var data = new TrustData { Size = (uint)Marshal.SizeOf(typeof(TrustData)), Dialog = 2, Choice = 1,
                        File = Marshal.AllocHGlobal((int)file.Size), Flags = 0x1000 }; // Local trust cache only, no UI.
                    Marshal.StructureToPtr(file, data.File, false);
                    try
                    {
                        var policy = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
                        if (WinVerifyTrust(new IntPtr(-1), ref policy, ref data) != 0) return false;
                        using (var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(image.Name)))
                            return Regex.IsMatch(cert.GetNameInfo(X509NameType.SimpleName, false), company,
                                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    }
                    finally
                    {
                        Marshal.DestroyStructure(data.File, typeof(SignedFile));
                        Marshal.FreeHGlobal(data.File);
                    }
                }
            }
            catch (Exception) { return false; }
        }
    }
}
