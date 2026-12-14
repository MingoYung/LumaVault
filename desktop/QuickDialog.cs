using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LumaVault.Desktop
{
    internal sealed class QuickChoice
    {
        public string id {get;set;} public string name {get;set;} public string revision {get;set;}
        public string[] labels {get;set;} public string kind {get;set;}
        public string site {get;set;}
        public string brand {get;set;}
        public string[] origins {get;set;}
        public string[] targets {get;set;}
        public string[] fieldTargets {get;set;}
        public override string ToString() { return name; }
    }
    internal sealed class QuickReply
    {
        public string ticket {get;set;} public QuickChoice[] items {get;set;} public string id {get;set;}
        public string value {get;set;} public string error {get;set;} public bool locked {get;set;}
        public string account {get;set;} public bool matched {get;set;}
        public int userIndex {get;set;} public int passwordIndex {get;set;}
        public bool aiReady {get;set;} public string[] aliases {get;set;} public string receipt {get;set;}
    }

    internal sealed class QuickDialog : Form
    {
        private readonly TableLayoutPanel layout=new TableLayoutPanel { Dock=DockStyle.Fill, AutoSize=true, ColumnCount=1 };
        private readonly TextBox name=new TextBox(), account=new TextBox(), secret=new TextBox { UseSystemPasswordChar=true };
        private readonly ComboBox field=new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList };
        private readonly ListBox items=new ListBox { IntegralHeight=false, Height=104 };
        private readonly Label status=new Label { AutoSize=true, ForeColor=Color.FromArgb(144,50,70), MaximumSize=new Size(415,0), AccessibleRole=AccessibleRole.Alert };
        private readonly Button submit=new Button();
        private readonly QuickTarget target;
        private readonly QuickReply menu;
        private readonly bool saving;
        private readonly Func<object,Task<QuickReply>> call;
        private bool pending;
        internal string SavedId;
        internal bool Organize;
        internal bool Filled;
        internal QuickDialog(QuickTarget target,QuickReply menu,bool saving,Func<object,Task<QuickReply>> call)
        {
            this.target=target; this.menu=menu; this.saving=saving; this.call=call;
            Text=saving?"保存新账号密码":"填充已存凭据";
            Font=new Font("Microsoft YaHei UI",10); BackColor=Color.FromArgb(249,247,252);
            ForeColor=Color.FromArgb(45,38,63); Padding=new Padding(20,14,20,16);
            FormBorderStyle=FormBorderStyle.FixedDialog; MaximizeBox=MinimizeBox=false; ShowInTaskbar=false; TopMost=true;
            StartPosition=FormStartPosition.CenterScreen; AutoSize=true; AutoSizeMode=AutoSizeMode.GrowAndShrink;
            AutoScaleMode=AutoScaleMode.Dpi; AutoScaleDimensions=new SizeF(96,96);
            layout.MinimumSize=new Size(365,0); Controls.Add(layout);
            Add(new Label{Text=Text,AutoSize=true,Font=new Font(Font.FontFamily,16,FontStyle.Bold)});
            Add(new Label{Text="目标应用  ·  "+target.App,AutoSize=true,ForeColor=Color.FromArgb(98,86,117)});
            if(saving)
            {
                Input("凭据名称",name); name.MaxLength=120; Input("账号",account); account.MaxLength=320;
                if(!target.Password)
                {
                    var use=new LinkLabel{Text="带入刚才输入框中的账号",AutoSize=true,LinkColor=Color.FromArgb(94,70,151)};
                    use.LinkClicked+=(s,e)=>{try{account.Text=target.ImportAccount();status.Text="";}catch{status.Text="无法从此输入框带入账号，可以在上方填写。";}}; Add(use);
                }
                Input("密码",secret); secret.MaxLength=8192;
                Input("保存后",field);
                field.Items.AddRange(new object[]{"返回原应用","填入刚才的输入框 · 账号","填入刚才的输入框 · 密码","用 AI 整理这条凭据"});
                field.SelectedIndex=target.Password ? 2 : 0;
            }
            else
            {
                Input("按名称查找",name); Input("选择凭据",items); Input("要填入的字段",field);
                items.SelectedIndexChanged+=(s,e)=>Fields(); name.TextChanged+=(s,e)=>Filter(); Filter();
                items.DoubleClick+=(s,e)=>{if(items.SelectedItem!=null) submit.PerformClick();};
            }
            Add(status);
            var buttons=new FlowLayoutPanel { AutoSize=true,FlowDirection=FlowDirection.RightToLeft,Dock=DockStyle.Fill,WrapContents=false };
            var cancel=new Button {Text="取消",DialogResult=DialogResult.Cancel,AutoSize=true,FlatStyle=FlatStyle.System};
            submit.Text=saving?"保存凭据":"填入此处"; submit.AutoSize=true; submit.BackColor=Color.FromArgb(99,77,161);
            submit.ForeColor=Color.White; submit.FlatStyle=FlatStyle.Flat; submit.FlatAppearance.BorderSize=0;
            submit.Padding=new Padding(9,2,9,2); cancel.Padding=new Padding(5,2,5,2);
            buttons.Controls.Add(submit);buttons.Controls.Add(cancel); Add(buttons); AcceptButton=submit; CancelButton=cancel;
            submit.Click+=async (s,e)=>await Commit();
            FormClosing+=(s,e)=>{if(pending)e.Cancel=true;};
            Shown+=(s,e)=>{Activate();name.Focus();};
        }
        private void Add(Control c)
        {
            c.Margin=new Padding(2,3,2,3); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.Controls.Add(c,0,layout.RowCount++);
        }
        private void Input(string label, Control c)
        {
            Add(new Label{Text=label,AutoSize=true}); c.AccessibleName=label; c.Dock=DockStyle.Fill; Add(c);
        }
        private void Filter()
        {
            string query=name.Text.Trim();
            items.Items.Clear();
            foreach(var entry in (menu.items??new QuickChoice[0]).Where(x=>x.name.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0)
                     .OrderByDescending(x=>x.name.IndexOf(target.App,StringComparison.OrdinalIgnoreCase)>=0).ThenBy(x=>x.name))
                items.Items.Add(entry);
            if(items.Items.Count>0)items.SelectedIndex=0;else Fields();
            submit.Enabled=items.Items.Count>0;
            status.Text=items.Items.Count==0?(query.Length==0?"保险库里还没有凭据。":"没有匹配的凭据。"):"";
        }
        private void Fields()
        {
            field.Items.Clear(); var entry=items.SelectedItem as QuickChoice;
            if(entry==null || entry.labels==null || entry.labels.Length==0)return;
            field.Items.AddRange(entry.labels); int prefer=Array.IndexOf(entry.labels,target.Password?"密码":"账号");
            field.SelectedIndex=Math.Max(0,prefer);
        }
        private async Task Commit()
        {
            if(pending)return;
            if(saving && (String.IsNullOrWhiteSpace(name.Text) || String.IsNullOrWhiteSpace(secret.Text) ||
                (field.SelectedIndex==1 && String.IsNullOrWhiteSpace(account.Text))))
            {status.Text="请填写名称、密码，以及你要填入的账号。";return;}
            var entry=items.SelectedItem as QuickChoice;
            if(!saving && (entry==null || field.SelectedItem==null))return;
            submit.Enabled=false; pending=true; string value=null; bool done=false;
            try
            {
                if(saving)
                {
                    var result=await call(new {action="save-new",ticket=menu.ticket,name=name.Text,account=account.Text,secret=secret.Text});
                    if(result.error!=null) {status.Text=result.error;return;}
                    SavedId=result.id; Organize=field.SelectedIndex==3;
                    value=field.SelectedIndex==1 ? account.Text : field.SelectedIndex==2 ? secret.Text : null;
                    secret.Clear(); account.Clear();
                }
                else
                {
                    var result=await call(new {action="fill-one",ticket=menu.ticket,id=entry.id,revision=entry.revision,label=(string)field.SelectedItem});
                    if(result.error!=null) {status.Text=result.error;return;}
                    value=result.value;
                }
                if(value!=null)
                {
                    // Uncover the original control before UI Automation checks its visibility.
                    Opacity=0; TopMost=false; target.RestoreFocus();
                    try {await Task.Run(()=>target.Fill(value));Filled=true;}
                    catch {
                        Opacity=1; TopMost=true; Activate();
                        status.Text=SavedId==null?"原输入框已变化，或应用拒绝了填充。请回到目标输入框重新右键。":"凭据已保存。原输入框已变化或拒绝填充，请重新右键选择。";
                        submit.Visible=false; var close=(Button)CancelButton; close.Text="关闭"; AcceptButton=close; close.Focus();
                        return;
                    }
                }
                done=true;
            }
            catch {status.Text="保险库连接中断，请关闭后重试。";}
            finally {value=null; pending=false;submit.Enabled=true;if(done){DialogResult=DialogResult.OK;Close();}}
        }
    }
}
