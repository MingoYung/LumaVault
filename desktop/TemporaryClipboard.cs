using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LumaVault.Desktop
{
    // The picker and the target window have separate lifetimes. The tray window owns the copy.
    internal sealed class TemporaryClipboard : IDisposable
    {
        [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] private static extern bool EmptyClipboard();
        [DllImport("user32.dll")] private static extern bool CloseClipboard();
        [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
        [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format,IntPtr data);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string format);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags,UIntPtr bytes);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr memory);
        [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);
        private readonly Timer expiry=new Timer();
        private IntPtr owner;
        private uint sequence;
        private bool pending;

        internal TemporaryClipboard(){expiry.Tick+=(s,e)=>Clear();}
        private static void Put(uint format,string text)
        {
            if(format==0)throw new InvalidOperationException();
            int bytes=text==null?4:checked((text.Length+1)*2);
            var memory=GlobalAlloc(0x42,(UIntPtr)(uint)bytes);
            if(memory==IntPtr.Zero)throw new OutOfMemoryException();
            try{
                var ptr=GlobalLock(memory);
                if(ptr==IntPtr.Zero)throw new InvalidOperationException();
                try{
                    if(text!=null)for(int i=0;i<text.Length;i++)Marshal.WriteInt16(ptr,i*2,unchecked((short)text[i]));
                }finally{GlobalUnlock(memory);}
                if(SetClipboardData(format,memory)==IntPtr.Zero)throw new InvalidOperationException();
                memory=IntPtr.Zero; // Ownership passed to Windows.
            }finally{if(memory!=IntPtr.Zero)GlobalFree(memory);}
        }
        internal void Write(IntPtr ownerWindow,string value)
        {
            if(ownerWindow==IntPtr.Zero || String.IsNullOrEmpty(value) || value.IndexOf('\0')>=0)throw new InvalidOperationException();
            var wait=System.Diagnostics.Stopwatch.StartNew();
            while(!OpenClipboard(ownerWindow)){
                if(wait.ElapsedMilliseconds>=250)throw new InvalidOperationException();
                System.Threading.Thread.Sleep(12);
            }
            try{
                if(!EmptyClipboard())throw new InvalidOperationException();
                Put(RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"),null);
                Put(RegisterClipboardFormat("CanIncludeInClipboardHistory"),null);
                Put(RegisterClipboardFormat("CanUploadToCloudClipboard"),null);
                Put(13,value);
            }finally{CloseClipboard();}
            // Closing publishes synthesized text formats and can advance the Windows sequence.
            owner=ownerWindow;sequence=GetClipboardSequenceNumber();pending=true;
            expiry.Stop();expiry.Interval=30000;expiry.Start();
        }
        internal void Clear()
        {
            expiry.Stop();
            if(!pending)return;
            if(OpenClipboard(owner)){
                try{if(GetClipboardOwner()!=owner || GetClipboardSequenceNumber()!=sequence || EmptyClipboard())pending=false;}
                finally{CloseClipboard();}
            }
            if(pending){expiry.Interval=500;expiry.Start();}
        }
        public void Dispose(){Clear();expiry.Dispose();}
    }
}
