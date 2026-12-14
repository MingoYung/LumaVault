using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using Point=System.Drawing.Point;
using Rectangle=System.Drawing.Rectangle;

namespace LumaVault.Desktop
{
    // Raw pixels and OCR text never leave this operation. Only two field locations survive.
    internal static class LoginVision
    {
        internal sealed class Marks
        {
            internal readonly List<Rectangle> Users=new List<Rectangle>(),Passwords=new List<Rectangle>();
            internal readonly List<Rectangle> Submit=new List<Rectangle>(),Remember=new List<Rectangle>();
            internal bool Login,OtherFlow;
        }
        internal sealed class Plan {internal Rectangle Client,UserBox,PasswordBox;internal Point User,Password;}
        [StructLayout(LayoutKind.Sequential)] private struct Bounds{internal int Left,Top,Right,Bottom;}
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd,out Bounds r);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd,ref Point pt);
        internal static Rectangle Client(IntPtr hwnd)
        {
            Bounds r;var p=Point.Empty;
            if(!GetClientRect(hwnd,out r) || !ClientToScreen(hwnd,ref p))return Rectangle.Empty;
            return new Rectangle(p.X,p.Y,r.Right,r.Bottom);
        }
        private static readonly Regex UserLabel=new Regex(@"^(?:请输入|输入|enter(?:your)?)?(?:账号|帐号|账户|用户名|邮箱|手机号|手机号码|QQ号|邮箱[/或]手机号|account|username|email(?:address)?|phonenumber)$",RegexOptions.IgnoreCase);
        private static readonly Regex PassLabel=new Regex(@"^(?:请输入|输入|enter(?:your)?|type(?:your)?)?(?:密码|口令|password)$",RegexOptions.IgnoreCase);
        private static readonly Regex SubmitLabel=new Regex(@"^(?:安全|立即|快速|快捷|账号|帐号|账户|密码)?(?:登[录陆]|signin|logon|login)$",RegexOptions.IgnoreCase);
        private static void Classify(Marks marks,string raw,Rectangle bounds)
        {
            string text=Regex.Replace(raw??"",@"[\s：:·*]","").Trim();
            if(UserLabel.IsMatch(text))Add(marks.Users,bounds);
            if(PassLabel.IsMatch(text))Add(marks.Passwords,bounds);
            if(SubmitLabel.IsMatch(text) || (text.Length<=7 && text.Contains("登录") && !text.Contains("自动") && !text.Contains("扫码"))){marks.Login=true;Add(marks.Submit,bounds);}
            if(Regex.IsMatch(text,@"记住密码|记住口令|rememberpassword",RegexOptions.IgnoreCase))Add(marks.Remember,bounds);
            if(Regex.IsMatch(text,@"确认密码|重复密码|请输入新密码|验证码输入|请输入验证码|confirm(?:new)?password|newpassword|one.?timecode",RegexOptions.IgnoreCase))marks.OtherFlow=true;
        }
        private static void Add(List<Rectangle> items,Rectangle r)
        {
            if(!items.Any(p=>p.IntersectsWith(r)))items.Add(r);
        }
        internal static Marks Labels(Bitmap image,Func<bool> active)
        {
            var first=ReadLabels(image,active,false);
            if(first==null || !active() || (first.Submit.Count>0 && (first.Passwords.Count>0 || first.Remember.Count>0)))return first;
            var second=ReadLabels(image,active,true);
            if(second!=null){
                foreach(var b in second.Submit)Add(first.Submit,b);
                foreach(var b in second.Remember)Add(first.Remember,b);
                foreach(var b in second.Users)Add(first.Users,b);
                foreach(var b in second.Passwords)Add(first.Passwords,b);
                first.Login|=second.Login;first.OtherFlow|=second.OtherFlow;
            }
            return first;
        }
        private static Marks ReadLabels(Bitmap image,Func<bool> active,bool alternate)
        {
            int scale=image.Width*2<=OcrEngine.MaxImageDimension && image.Height*2<=OcrEngine.MaxImageDimension?2:1;
            using(var bitmap=new Bitmap(image.Width*scale,image.Height*scale,PixelFormat.Format32bppArgb)){
                using(var g=Graphics.FromImage(bitmap)){if(!alternate)g.InterpolationMode=InterpolationMode.HighQualityBilinear;g.DrawImage(image,0,0,bitmap.Width,bitmap.Height);}
                var data=bitmap.LockBits(new Rectangle(0,0,bitmap.Width,bitmap.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
                var bytes=new byte[bitmap.Width*bitmap.Height*4];
                try{Marshal.Copy(data.Scan0,bytes,0,bytes.Length);}finally{bitmap.UnlockBits(data);}
                var engine=OcrEngine.TryCreateFromUserProfileLanguages();
                if(engine==null){Array.Clear(bytes,0,bytes.Length);return null;}
                using(var writer=new DataWriter()){
                    try{writer.WriteBytes(bytes);}finally{Array.Clear(bytes,0,bytes.Length);}
                    using(var frame=SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(),BitmapPixelFormat.Bgra8,bitmap.Width,bitmap.Height,BitmapAlphaMode.Ignore)){
                        var operation=engine.RecognizeAsync(frame);
                        try{
                            while(operation.Status==AsyncStatus.Started){if(!active()){operation.Cancel();return null;}Thread.Sleep(20);}
                            var marks=new Marks();
                            foreach(var line in operation.GetResults().Lines){
                                Rectangle bounds=Rectangle.Empty,cluster=Rectangle.Empty;var words=new List<string>();
                                foreach(var word in line.Words){
                                    var r=word.BoundingRect;var box=new Rectangle((int)(r.X/scale),(int)(r.Y/scale),Math.Max(1,(int)(r.Width/scale)),Math.Max(1,(int)(r.Height/scale)));
                                    if(!cluster.IsEmpty && box.Left-cluster.Right>Math.Max(12,box.Height)){
                                        Classify(marks,String.Join("",words),cluster);words.Clear();cluster=Rectangle.Empty;
                                    }
                                    words.Add(word.Text);cluster=cluster.IsEmpty?box:Rectangle.Union(cluster,box);
                                    bounds=bounds.IsEmpty?box:Rectangle.Union(bounds,box);
                                }
                                if(!cluster.IsEmpty)Classify(marks,String.Join("",words),cluster);
                                if(!bounds.IsEmpty)Classify(marks,line.Text,bounds);
                            }
                            return marks;
                        }finally{if(operation.Status!=AsyncStatus.Started)operation.Close();}
                    }
                }
            }
        }
        private static Point Center(Rectangle r){return new Point(r.Left+r.Width/2,r.Top+r.Height/2);}
        internal static bool AccountVisible(Rectangle box,string expected)
        {
            if(box.IsEmpty || expected.Length==0)return false;
            using(var raw=new Bitmap(box.Width,box.Height,PixelFormat.Format32bppArgb))
            using(var writer=new DataWriter()){
                using(var g=Graphics.FromImage(raw))g.CopyFromScreen(box.Location,Point.Empty,box.Size);
                using(var scaled=new Bitmap(raw,raw.Width*3,raw.Height*3)){
                    var r=new Rectangle(0,0,scaled.Width,scaled.Height);
                    var data=scaled.LockBits(r,ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
                    var bytes=new byte[r.Width*r.Height*4];
                    try{Marshal.Copy(data.Scan0,bytes,0,bytes.Length);writer.WriteBytes(bytes);}
                    finally{scaled.UnlockBits(data);Array.Clear(bytes,0,bytes.Length);}
                    using(var frame=SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(),BitmapPixelFormat.Bgra8,r.Width,r.Height,BitmapAlphaMode.Ignore)){
                        var engine=OcrEngine.TryCreateFromUserProfileLanguages();if(engine==null)return false;
                        var op=engine.RecognizeAsync(frame);
                        try{
                            while(op.Status==AsyncStatus.Started)Thread.Sleep(15);
                            // Equality stays local and is the only information returned.
                            return op.GetResults().Lines.Any(l=>l.Text.Trim()==expected ||
                                (!expected.Any(Char.IsWhiteSpace) && String.Concat(l.Words.Select(w=>w.Text))==expected));
                        }finally{op.Close();}
                    }
                }
            }
        }
        private static bool Similar(Color a,Color b)
        {return Math.Abs(a.R-b.R)<15 && Math.Abs(a.G-b.G)<15 && Math.Abs(a.B-b.B)<15;}
        private static List<Rectangle> Boxes(Bitmap b,Rectangle submit)
        {
            var list=new List<Rectangle>();int x=Center(submit).X;
            if(x<2 || x>=b.Width-2)return list;
            int first=Math.Max(0,submit.Top-Math.Min(280,b.Height/2));
            for(int y=first;y<submit.Top-7;y++){
                var c=b.GetPixel(x,y);int l=x,r=x;
                while(l>0 && x-l<330 && Similar(b.GetPixel(l-1,y),c))l--;
                while(r+1<b.Width && r-x<330 && Similar(b.GetPixel(r+1,y),c))r++;
                int w=r-l+1;
                if(w<90 || w>650 || l<2 || r>=b.Width-2 || Math.Abs((l+r)/2-x)>w/3)continue;
                // Sample inside both edges, outside the text and caret. A label or a busy
                // wallpaper cannot by itself establish two rectangular text inputs.
                int top=y,bottom=y;
                for(;top>first && y-top<76;top--)
                    if(!Similar(b.GetPixel(l+4,top-1),c) || !Similar(b.GetPixel(r-4,top-1),c))break;
                for(;bottom<submit.Top-2 && bottom-y<76;bottom++)
                    if(!Similar(b.GetPixel(l+4,bottom+1),c) || !Similar(b.GetPixel(r-4,bottom+1),c))break;
                int height=bottom-top+1;
                if(height<18 || height>77 || w<height*2.6)continue;
                var box=new Rectangle(l,top,w,height);
                if(list.Any(o=>o.IntersectsWith(box)))continue;
                list.Add(box);y=bottom;
            }
            return list;
        }
        private static Plan FindPair(Bitmap image,Marks m,Rectangle client,Point pointer)
        {
            if(m==null || (!m.Login && (m.Passwords.Count!=1 || m.Remember.Count!=1)) || m.OtherFlow || m.Passwords.Count>1 || m.Users.Count>1)return null;
            var plans=new List<Plan>();
            var anchors=new List<Rectangle>(m.Submit);
            if(anchors.Count==0)anchors.Add(new Rectangle(Center(m.Passwords[0]).X,m.Remember[0].Bottom+3,1,1));
            foreach(var submit in anchors){
                var boxes=Boxes(image,submit);
                foreach(var u in boxes)foreach(var p in boxes){
                    int gap=p.Top-u.Bottom;
                    if(gap<1 || gap>u.Height*1.25 || Math.Abs(u.Width-p.Width)>u.Width*.12 ||
                        Math.Abs(u.Left-p.Left)>9 || Math.Abs(u.Height-p.Height)>9 || p.Bottom>=submit.Top)continue;
                    bool passText=m.Passwords.Any(r=>p.Contains(Center(r)));
                    bool remember=m.Remember.Any(r=>r.Top>=p.Bottom-2 && r.Bottom<submit.Top && r.Left>=p.Left-10 && r.Left<p.Right);
                    var up=Center(u);var pp=Center(p);
                    var userBox=u;userBox.Offset(client.Location);var passBox=p;passBox.Offset(client.Location);
                    bool pointed=m.Login && (userBox.Contains(pointer) || passBox.Contains(pointer)) && submit.Top-p.Bottom<p.Height*3;
                    if(!passText && !remember && !pointed)continue;
                    up.Offset(client.Location);pp.Offset(client.Location);
                    plans.Add(new Plan{Client=client,User=up,Password=pp,UserBox=userBox,PasswordBox=passBox});
                }
            }
            if(plans.Count==1)return plans[0];
            if(plans.Count>1 || m.Passwords.Count!=1)return null;
            var pass=Center(m.Passwords[0]);var user=m.Users.Count==1?Center(m.Users[0]):new Point(pointer.X-client.Left,pointer.Y-client.Top);
            int dy=pass.Y-user.Y;
            if(dy<17 || dy>Math.Min(180,client.Height/3) || Math.Abs(pass.X-user.X)>Math.Min(195,client.Width/3))return null;
            user.Offset(client.Location);pass.Offset(client.Location);
            return client.Contains(user) && client.Contains(pass)?new Plan{Client=client,User=user,Password=pass}:null;
        }
        private static bool Near(Rectangle first,Rectangle second)
        {
            return Math.Abs(first.Left-second.Left)<=3 && Math.Abs(first.Top-second.Top)<=3 &&
                Math.Abs(first.Right-second.Right)<=3 && Math.Abs(first.Bottom-second.Bottom)<=3;
        }
        internal static Plan Locate(QuickTarget target,Point pointer,Plan approved=null)
        {
            target.ValidateRoot();var root=target.Root;var client=Client(root);
            if(target.IsBrowser || QuickTarget.GetForegroundWindow()!=root || client.Width<150 || client.Height<90 ||
                client.Width>OcrEngine.MaxImageDimension || client.Height>OcrEngine.MaxImageDimension ||
                (long)client.Width*client.Height>12000000)return null;
            using(var screen=new Bitmap(client.Width,client.Height,PixelFormat.Format32bppArgb)){
                using(var g=Graphics.FromImage(screen))g.CopyFromScreen(client.Location,Point.Empty,client.Size);
                if(QuickTarget.GetForegroundWindow()!=root)return null;
                var marks=Labels(screen,()=>QuickTarget.GetForegroundWindow()==root);
                if(Client(root)!=client || QuickTarget.GetForegroundWindow()!=root)return null;
                var fresh=FindPair(screen,marks,client,pointer);
                if(approved==null || approved.Client!=client || marks==null || marks.OtherFlow)return fresh;
                if(fresh!=null && Near(fresh.UserBox,approved.UserBox) && Near(fresh.PasswordBox,approved.PasswordBox))return approved;
                // Activation may hide a placeholder. Check both outlines again and require the
                // password caption to still belong to the originally approved pair.
                var p=approved.PasswordBox;p.Offset(-client.Left,-client.Top);
                var u=approved.UserBox;u.Offset(-client.Left,-client.Top);
                var caption=marks.Remember.FirstOrDefault(r=>r.Left>=p.Left-10 && r.Left<p.Right && r.Top>=p.Bottom-2 && r.Top<p.Bottom+p.Height*2);
                if(caption.IsEmpty)return fresh;
                var shapes=Boxes(screen,new Rectangle(Center(p).X,caption.Bottom+3,1,1));
                return shapes.Any(box=>Near(box,u)) && shapes.Any(box=>Near(box,p))?approved:fresh;
            }
        }
    }
}
