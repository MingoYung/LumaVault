using System;
using System.Drawing;
using System.Windows.Forms;

namespace LumaVault.Desktop
{
    // Two click-through labels, painted over the real client. No copy of its contents.
    internal sealed class LoginGuide : Form
    {
        private readonly LoginVision.Plan plan;
        internal LoginGuide(LoginVision.Plan positions)
        {
            plan=positions;FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;TopMost=true;
            StartPosition=FormStartPosition.Manual;Bounds=plan.Client;BackColor=TransparencyKey=Color.Fuchsia;
        }
        protected override bool ShowWithoutActivation {get{return true;}}
        protected override CreateParams CreateParams{
            get{var p=base.CreateParams;p.ExStyle|=0x08000000|0x00000020|0x00000080;return p;}
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Mark(e.Graphics,plan.UserBox,"① 账号");Mark(e.Graphics,plan.PasswordBox,"② 密码");
        }
        private void Mark(Graphics g,Rectangle box,string caption)
        {
            box.Offset(-plan.Client.Left,-plan.Client.Top);box.Inflate(2,2);
            using(var pen=new Pen(Color.FromArgb(122,88,180),2))g.DrawRectangle(pen,box);
            using(var font=new Font("Microsoft YaHei UI",9,FontStyle.Bold)){
                var size=TextRenderer.MeasureText(caption,font);var tag=new Rectangle(Math.Max(0,box.Left-size.Width-8),box.Top,size.Width+6,Math.Max(size.Height+4,box.Height));
                using(var brush=new SolidBrush(Color.FromArgb(91,65,134)))g.FillRectangle(brush,tag);
                TextRenderer.DrawText(g,caption,font,tag,Color.White,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
            }
        }
    }
}
