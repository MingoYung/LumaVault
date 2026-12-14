using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace LumaVault.Desktop
{
    internal sealed class FillPicker : Window
    {
        private const string Both="账号和密码";
        private readonly Border sheet;
        private readonly Func<object,Task<QuickReply>> call;
        private readonly Action<string> copy;
        private readonly Action clearCopy;
        private LoginVision.Plan marked;
        private bool offerGuided;
        private LoginGuide guide;
        private string place,binding="";
        private readonly System.Drawing.Point anchor;
        private readonly TextBox search,newName,newAccount;
        private readonly PasswordBox newSecret;
        private readonly ListBox entries;
        private readonly TextBlock status;
        private readonly Button apply,secondary,manual;
        private QuickTarget.Layout form;
        private QuickReply menu;
        private int accountIndex=-1,passwordIndex=-1;
        private string choice,after="返回",preferId,preferField;
        private bool busy,saving,copyOnly,closed;
        private bool forceCopy,rebuilding,choosing;
        private QuickChoice[] recommended=new QuickChoice[0];
        private string[] cloudNames;
        private IntPtr hwnd;
        internal string PendingTicket,SavedId;
        internal bool Organize,WasCopied;
        internal QuickChoice ContinuedEntry;
        internal QuickTarget Destination { get { return form.Active; } }
        internal string DestinationOrigin { get { return form.Origin; } }
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr target);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
        private T Part<T>(string name) where T:FrameworkElement {return (T)sheet.FindName(name);}
        private static Visibility Show(bool yes){return yes?Visibility.Visible:Visibility.Collapsed;}
        private static string AppLabel(string app)
        {
            switch(app.ToLowerInvariant()){
                case "msedge":return "Microsoft Edge";case "chrome":return "Google Chrome";case "firefox":return "Firefox";
                case "wegame":case "tgp_daemon":case "wegameclient":return "WeGame";
                case "steam":case "steamwebhelper":return "Steam";case "pwsh":return "PowerShell";case "ego":return "ego lite";
                default:return app;
            }
        }
        internal FillPicker(QuickTarget.Layout layout,System.Drawing.Point pointer,QuickReply options,
            Func<object,Task<QuickReply>> send,Action<string> write,Action clear,bool startSaving,QuickChoice preferred,
            string[] aliases,string reason)
        {
            form=layout;anchor=pointer;menu=options;PendingTicket=menu.ticket;call=send;copy=write;clearCopy=clear;
            cloudNames=aliases;
            if(preferred!=null){preferId=preferred.id;preferField="密码";}
            Title="Luma Vault · 随手填";WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;
            ShowInTaskbar=false;ShowActivated=true;Topmost=true;WindowStartupLocation=WindowStartupLocation.Manual;
            FontFamily=new FontFamily("Microsoft YaHei UI, Segoe UI");FontSize=13;UseLayoutRounding=true;
            SizeToContent=SizeToContent.Height;AllowsTransparency=true;Background=Brushes.Transparent;
            var area=System.Windows.Forms.Screen.FromPoint(anchor).WorkingArea;
            double scale=1;
            try{scale=Math.Max(1.0,GetDpiForWindow(layout.Active.Root)/96.0);}catch(EntryPointNotFoundException){}
            Width=Math.Min(346,Math.Max(200,area.Width/scale-12));MaxHeight=Math.Max(160,area.Height/scale-14);
            int estimatedHeight=(int)(220*scale);
            Left=Math.Max(area.Left+4,Math.Min(anchor.X+12,area.Right-Width*scale-4))/scale;
            Top=Math.Max(area.Top+4,anchor.Y+14+estimatedHeight<=area.Bottom-4?anchor.Y+14:anchor.Y-estimatedHeight-12)/scale;
            using(var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("LumaVault.FillPicker.xaml"))
                sheet=(Border)XamlReader.Load(resource);
            Content=sheet;
            var explanation=Part<TextBlock>("explanation");
            explanation.Text=reason;
            explanation.Visibility=Show(!String.IsNullOrWhiteSpace(reason));
            search=Part<TextBox>("search");newName=Part<TextBox>("newName");newAccount=Part<TextBox>("newAccount");newSecret=Part<PasswordBox>("newSecret");
            entries=Part<ListBox>("entries");status=Part<TextBlock>("status");apply=Part<Button>("apply");secondary=Part<Button>("secondary");
            manual=Part<Button>("manual");
            search.TextChanged+=(s,e)=>{choosing=true;Filter();};entries.SelectionChanged+=(s,e)=>{if(!rebuilding){choosing=true;preferField=null;Fields();}};
            entries.MouseDoubleClick+=async(s,e)=>{if(ItemsControl.ContainerFromElement(entries,e.OriginalSource as DependencyObject)!=null)await Submit();};
            apply.Click+=async(s,e)=>await Submit();secondary.Click+=async(s,e)=>await TurnPage(!saving);
            manual.Click+=(s,e)=>{forceCopy=!forceCopy;copyOnly=forceCopy || !form.Active.HasField;Fields();};
            Part<Button>("dismiss").Click+=(s,e)=>Close();
            Part<Button>("import").Click+=(s,e)=>{
                try{newAccount.Text=form.Active.ImportAccount();SetNote("已带入当前输入框中的账号。");}
                catch{SetNote("无法带入账号，可以在上方输入。",true);}
            };
            newName.TextChanged+=(s,e)=>Buttons();newSecret.PasswordChanged+=(s,e)=>Buttons();
            PreviewKeyDown+=OnKey;Closing+=(s,e)=>{if(busy)e.Cancel=true;};
            Closed+=(s,e)=>{closed=true;CloseGuide();newSecret.Clear();newAccount.Clear();};
            SourceInitialized+=(s,e)=>hwnd=new WindowInteropHelper(this).Handle;
            Loaded+=(s,e)=>{
                Place();Activate();Keyboard.Focus(saving?newName:search);
                if(SystemParameters.ClientAreaAnimation){
                    var reveal=new DoubleAnimation(.75,1,TimeSpan.FromMilliseconds(140)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};
                    sheet.BeginAnimation(OpacityProperty,reveal);
                }
            };
            SizeChanged+=(s,e)=>{
                var size=e.NewSize;
                sheet.Clip=new RectangleGeometry(new Rect(size),15,15);
                if(IsLoaded)Place();
            };
            copyOnly=!form.Active.HasField;form.OwnerPair(out accountIndex,out passwordIndex);
            UpdateDestination();if(startSaving)ShowPage(true);
        }
        private void Place()
        {
            if(hwnd==IntPtr.Zero)return;
            var screen=System.Windows.Forms.Screen.FromPoint(anchor).WorkingArea;
            var source=PresentationSource.FromVisual(this);
            double scale=source==null?1:source.CompositionTarget.TransformToDevice.M11;
            int w=(int)Math.Ceiling(ActualWidth*scale),h=(int)Math.Ceiling(ActualHeight*scale);
            int x=Math.Max(screen.Left+4,Math.Min(anchor.X+12,screen.Right-w-4));
            int y=anchor.Y+14;
            if(y+h>screen.Bottom-4)y=Math.Max(screen.Top+4,Math.Min(screen.Bottom-h-4,anchor.Y-h-12));
            if(marked!=null){
                int beside=marked.UserBox.Right+12;
                if(beside+w<=screen.Right-4)x=beside;
                else if(marked.UserBox.Left-w-75>=screen.Left)x=marked.UserBox.Left-w-75;
                else y=Math.Max(screen.Top+4,Math.Min(marked.UserBox.Top-h-8,screen.Bottom-h-4));
            }
            SetWindowPos(hwnd,IntPtr.Zero,x,y,0,0,0x15);
        }
        private void OnKey(object sender,KeyEventArgs e)
        {
            if(e.Key==Key.Escape){e.Handled=true;if(!busy)Close();return;}
            if(busy)return;
            if(saving){
                if(e.Key==Key.Enter && Part<StackPanel>("savePage").IsKeyboardFocusWithin && apply.IsEnabled){
                    e.Handled=true;apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                return;
            }
            if((search.IsKeyboardFocusWithin || entries.IsKeyboardFocusWithin) && (e.Key==Key.Down || e.Key==Key.Up)){
                e.Handled=true;
                if(entries.Items.Count>0){
                    entries.SelectedIndex=Math.Max(0,Math.Min(entries.Items.Count-1,entries.SelectedIndex+(e.Key==Key.Down?1:-1)));
                    entries.ScrollIntoView(entries.SelectedItem);
                }
            }
            if(e.Key==Key.Enter && (search.IsKeyboardFocusWithin || entries.IsKeyboardFocusWithin || Part<WrapPanel>("fields").IsKeyboardFocusWithin)){
                e.Handled=true;if(apply.IsEnabled)apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
        }
        private void UpdateDestination()
        {
            place=String.IsNullOrEmpty(form.Origin)?AppLabel(form.Active.App):new Uri(form.Origin).Authority;
            Part<TextBlock>("destination").Text=place;Part<TextBlock>("destination").ToolTip=place;
            binding=form.LoginBinding??"";
            recommended=LoginChoices.Best(menu.items,form,binding,cloudNames);Filter();
        }
        private bool CouldLocate()
        {
            return !forceCopy && !form.Active.IsBrowser && (!form.Active.HasField || form.Slots.Count<=1);
        }
        private void Filter()
        {
            var previous=choosing?entries.SelectedItem as QuickChoice:null;
            var list=(menu.items??new QuickChoice[0]).Where(i=>i.name.IndexOf(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0)
                .OrderByDescending(i=>recommended.Any(c=>c.id==i.id))
                .ThenByDescending(i=>i.kind=="password").ThenBy(i=>i.name).ToArray();
            Part<TextBlock>("placeholder").Visibility=Show(search.Text.Length==0);
            rebuilding=true;
            try{
                entries.ItemsSource=list;
                var selected=list.FirstOrDefault(i=>previous!=null && i.id==previous.id)??list.FirstOrDefault(i=>i.id==preferId);
                if(selected==null){
                    if(search.Text.Trim().Length>0 || (list.Length==1 && list[0].kind!="password"))selected=list.FirstOrDefault();
                    else if(recommended.Length==1)selected=list.FirstOrDefault(i=>i.id==recommended[0].id);
                }
                entries.SelectedItem=selected;
            }finally{rebuilding=false;}
            entries.Visibility=Show(list.Length>0);
            var empty=Part<TextBlock>("empty");empty.Visibility=Show(list.Length==0);
            empty.Text=search.Text.Length>0?"没有找到“"+search.Text.Trim()+"”":"还没有保存凭据";
            empty.TextTrimming=TextTrimming.CharacterEllipsis;
            Fields();
        }
        private void Chip(WrapPanel panel,string value,string group,bool selected,Action<string> take)
        {
            var text=new TextBlock{Text=value,MaxWidth=Math.Max(140,Width-65),TextTrimming=TextTrimming.CharacterEllipsis};
            var radio=new RadioButton{Content=text,ToolTip=value,GroupName=group,Style=(Style)sheet.FindResource("segment")};
            // Inherit the selected/disabled ink from the radio template.
            text.SetBinding(TextBlock.ForegroundProperty,new System.Windows.Data.Binding("Foreground"){Source=radio});
            AutomationProperties.SetName(radio,value);radio.Checked+=(s,e)=>take(value);panel.Children.Add(radio);radio.IsChecked=selected;
        }
        private void SetNote(string text,bool error=false)
        {
            status.Text=text;status.Visibility=Show(!String.IsNullOrEmpty(text));
            status.Foreground=error?new SolidColorBrush(Color.FromRgb(255,173,172)):(Brush)sheet.FindResource("Muted");
        }
        private void Progress(bool show)
        {
            var bar=Part<ProgressBar>("progress");bar.Visibility=Show(show);bar.IsIndeterminate=show && SystemParameters.ClientAreaAnimation;
            if(!bar.IsIndeterminate)bar.Value=50;
        }
        private void Fields()
        {
            CloseGuide();
            if(saving)return;
            var entry=entries.SelectedItem as QuickChoice;
            string[] labels=entry==null || entry.labels==null?new string[0]:entry.labels;
            bool login=entry!=null && entry.kind=="password" && labels.Contains("账号");
            bool known=!forceCopy && accountIndex>=0 && passwordIndex>=0;
            bool pair=login && !forceCopy && (known || CouldLocate() || (!copyOnly && menu.aiReady && form.Slots.Count>=2));
            var panel=Part<WrapPanel>("fields");panel.Children.Clear();choice=null;
            var choices=pair?new[]{Both}.Concat(labels).ToArray():labels;
            string want=LoginChoices.SingleField(form)??(pair?Both:(form.Active.Password?"密码":"账号"));
            if(entry!=null && entry.id==preferId && labels.Contains(preferField))want=preferField;
            if(!choices.Contains(want))want=choices.FirstOrDefault();
            foreach(string label in choices)Chip(panel,label,"Fill",label==want,v=>{
                if(marked!=null || offerGuided)CloseGuide();
                choice=v;
                var remember=Part<CheckBox>("remember");
                remember.IsChecked=false;
                bool one=!copyOnly && entry!=null && entry.kind!="custom" && choice==LoginChoices.SingleField(form);
                remember.Content=one?"下次点钥匙时填入这个字段":"下次在这里按快捷键直接填";
                remember.Visibility=Show(binding!="" && (one || (known || CouldLocate()) && login && choice==Both));
                Buttons();
            });
            if(choices.Length==0)Part<CheckBox>("remember").Visibility=Visibility.Collapsed;
            Part<StackPanel>("fieldArea").Visibility=Show(labels.Length>0);
            Part<TextBlock>("fieldHeading").Text=forceCopy?"复制内容":"填入内容";
            manual.Visibility=Show(!form.Active.IsBrowser && (login || forceCopy) && !known);
            manual.Content=forceCopy?"返回智能填入":"手动复制";
            if(forceCopy)SetNote("复制后按 Ctrl+V 粘贴，30 秒后自动清除。");
            else if(entry==null)SetNote("");
            else if(!copyOnly && choice!=Both)SetNote("只填入刚才选中的输入框。");
            else if(pair && known)SetNote("");
            else if(pair && CouldLocate())SetNote("将在本机识别登录框，核对位置后分栏填入。");
            else if(pair)SetNote("AI 会核对栏位用途，再分别填入。");
            else if(copyOnly)SetNote("可复制这个字段，回到输入框按 Ctrl+V。");
            else SetNote("将填入你刚才选中的输入框。");
            Buttons();
        }
        private void Buttons()
        {
            string caption=saving?"保存账号":offerGuided?"开始分栏粘贴":marked!=null?"确认位置并填入":choice==Both?"一键填入":
                copyOnly && choice!=null?"复制"+choice:"填入";
            Part<TextBlock>("applyText").Text=caption;AutomationProperties.SetName(apply,caption);apply.ToolTip=caption;
            bool ready=choice!=null;
            if(saving){using(var value=newSecret.SecurePassword)ready=!String.IsNullOrWhiteSpace(newName.Text) && value.Length>0;}
            apply.IsEnabled=!busy && ready;
            secondary.IsEnabled=manual.IsEnabled=!busy;
            Part<StackPanel>("fillPage").IsEnabled=Part<StackPanel>("savePage").IsEnabled=!busy;
            Part<Button>("dismiss").IsEnabled=!busy;
        }
        private void SaveChoices()
        {
            var panel=Part<WrapPanel>("afterSave");panel.Children.Clear();
            bool has=form.Active.HasField && !copyOnly;
            Part<Button>("import").Visibility=Show(has && !form.Active.Password);
            after="返回";
            foreach(string item in (has?new[]{"返回","填账号","填密码","AI 整理"}:new[]{"返回","AI 整理"}))
                Chip(panel,item,"After",item=="返回",v=>after=v);
        }
        private void ShowPage(bool save)
        {
            CloseGuide();
            saving=save;Part<StackPanel>("savePage").Visibility=Show(save);Part<StackPanel>("fillPage").Visibility=Show(!save);
            Part<TextBlock>("heading").Text=save?"保存新账号":"选择凭据";
            Part<TextBlock>("secondaryGlyph").Text=save?"‹":"+";
            Part<TextBlock>("secondaryText").Text=save?"返回填入":"保存新账号";
            AutomationProperties.SetName(secondary,save?"返回填入":"保存新账号");
            if(save){
                SaveChoices();Progress(false);manual.Visibility=Part<CheckBox>("remember").Visibility=Visibility.Collapsed;
                SetNote("");newName.Focus();
            }else{newSecret.Clear();UpdateDestination();search.Focus();}
            Buttons();
        }
        private async Task TurnPage(bool save)
        {
            if(busy)return;busy=true;Buttons();
            try{
                var next=await call(new {action=save?"save-menu":"fill-menu"});
                if(next.error!=null){SetNote(next.error,true);return;}
                menu=next;PendingTicket=next.ticket;ShowPage(save);
            }catch{SetNote("无法连接保险库，请重新打开随手填。",true);}
            finally{busy=false;Buttons();if(save==saving && IsActive)Keyboard.Focus(saving?newName:search);}
        }
        private async Task Save()
        {
            if(after=="填账号" && String.IsNullOrWhiteSpace(newAccount.Text)){SetNote("请填写要带回去的账号。",true);return;}
            var reply=await call(new {action="save-new",ticket=PendingTicket,name=newName.Text,account=newAccount.Text,secret=newSecret.Password});
            if(reply.error!=null){SetNote(reply.error,true);return;}
            SavedId=reply.id;PendingTicket=null;Organize=after=="AI 整理";
            if(after=="填账号" || after=="填密码"){
                try{await FocusTarget();form.Active.CheckWritable();form.Active.Fill(after=="填账号"?newAccount.Text:newSecret.Password);}
                catch{Reveal();ShowSavedMessage();return;}
            }
            if(!Organize && QuickTarget.GetForegroundWindow()==hwnd)form.Active.RestoreFocus();
            busy=false;Close();
        }
        private void ShowSavedMessage()
        {
            newSecret.Clear();newAccount.Clear();Part<StackPanel>("savePage").Visibility=Visibility.Collapsed;
            SetNote("账号已保存。目标输入框已变化，请回到对应的输入框重新打开随手填。");
            apply.Visibility=secondary.Visibility=Visibility.Collapsed;
        }
        private async Task FocusTarget()
        {
            form.Active.ValidateRoot();var root=form.Active.Root;var foreground=QuickTarget.GetForegroundWindow();
            if(foreground!=root && foreground!=hwnd)throw new InvalidOperationException();
            Topmost=false;
            if(foreground==root)return;
            form.Active.RestoreFocus();
            // Cross-thread activation completes on the recipient's message loop.
            for(int attempt=0;attempt<16;attempt++){
                foreground=QuickTarget.GetForegroundWindow();
                if(foreground==root)return;
                if(foreground!=hwnd && foreground!=IntPtr.Zero)break;
                await Task.Delay(20);
            }
            throw new InvalidOperationException();
        }
        private void Reveal(){Opacity=1;Topmost=true;Activate();}
        private void CloseGuide(){if(guide!=null){guide.Close();guide.Dispose();guide=null;}marked=null;offerGuided=false;}
        private void OfferGuided(LoginVision.Plan plan)
        {
            Reveal();offerGuided=true;marked=plan;
            Part<CheckBox>("remember").Visibility=Visibility.Collapsed;
            SetNote("点「开始分栏粘贴」，再依次点账号框和密码框。每栏就绪后按 Ctrl+V，会临时替换剪贴板。"+
                (form.Active.IsWeGame?"如果密码框没有出现圆点，点 WeGame 登录窗下方的「扫码登录」。":""));
            if(plan!=null && !plan.UserBox.IsEmpty && !plan.PasswordBox.IsEmpty){
                Place();guide=new LoginGuide(plan);guide.Show();Activate();
            }
        }
        private async Task<string> FetchGuided(QuickChoice entry,string label)
        {
            if(PendingTicket==null){
                var fresh=await call(new {action="fill-menu"});
                PendingTicket=fresh.ticket;
                if(fresh.error!=null || PendingTicket==null)throw new InvalidOperationException();
            }
            var reply=await call(new {action="fill-one",ticket=PendingTicket,id=entry.id,revision=entry.revision,label=label});
            if(reply.error!=null)throw new InvalidOperationException();
            PendingTicket=null;return reply.value;
        }
        private async Task Submit()
        {
            if(busy || !apply.IsEnabled)return;
            if(!saving && entries.SelectedItem==null)return;
            busy=true;Buttons();QuickReply reply=null;bool consumed=false,targetFailure=false,failed=false;string fieldMessage=null;
            try{
                if(QuickTarget.GetForegroundWindow()!=hwnd){SetNote("请回到目标窗口重新打开随手填。",true);return;}
                if(saving){await Save();return;}
                var entry=(QuickChoice)entries.SelectedItem;string label=choice;bool pair=label==Both && !forceCopy && entry.kind=="password";
                bool guided=offerGuided;
                LoginVision.Plan visual=null,approved=marked;CloseGuide();bool positional=false;
                if(pair && guided){
                    targetFailure=true;Opacity=0;await FocusTarget();
                    using(var flow=new GuidedLogin(form.Active,approved,labelToPrepare=>FetchGuided(entry,labelToPrepare),copy,clearCopy))
                        await flow.Run();
                    busy=false;Close();return;
                }
                if(pair && accountIndex<0){
                    if(CouldLocate()){
                        targetFailure=true;Opacity=0;await FocusTarget();await Task.Delay(120);
                        visual=await Task.Run(()=>LoginVision.Locate(form.Active,form.Pointer,approved));
                        if(visual==null){OfferGuided(null);return;}
                        if(approved!=null && visual!=approved){Reveal();SetNote("窗口布局已有变化，请重新识别位置。");return;}
                        bool checkedEditors=await Task.Run(()=>{
                            try{form.Active.CheckVisualLogin(visual);return true;}catch(InvalidOperationException){return false;}
                        });
                        if(!checkedEditors){
                            bool canPaste=await Task.Run(()=>{
                                try{return form.Active.VisiblePasteTargets(visual);}catch(InvalidOperationException){return false;}
                            });
                            if(!canPaste){
                                OfferGuided(visual);return;
                            }
                            if(approved==null || approved.Client!=visual.Client || approved.UserBox!=visual.UserBox || approved.PasswordBox!=visual.PasswordBox){
                                marked=visual;Reveal();Place();guide=new LoginGuide(marked);guide.Show();Activate();
                                Part<CheckBox>("remember").Visibility=Show(binding.Length>0);
                                SetNote("请看原窗口上的 ① 账号、② 密码。位置正确即可确认，Luma 会在本机粘贴。");return;
                            }
                            positional=true;
                        }
                    }else{
                        Progress(true);SetNote("AI 正在核对账号栏和密码栏…");
                        var result=await call(new {action="match-login",ticket=PendingTicket,fields=form.Slots.Select(s=>new {masked=s.Target.Password,hints=s.Hints}).ToArray()});
                        if(result.error!=null){SetNote(result.error,true);return;}
                        int u=result.userIndex,p=result.passwordIndex;
                        if(!result.matched || u<0 || p<0 || u==p || u>=form.Slots.Count || p>=form.Slots.Count ||
                            (form.FocusIndex!=u && form.FocusIndex!=p) || form.Slots[u].Target.Password || !form.Slots[p].Target.Password){
                            SetNote("AI 无法唯一确定这两个栏位，请选单个字段。");return;
                        }
                        accountIndex=u;passwordIndex=p;
                    }
                }
                targetFailure=true;form.Active.ValidateRoot();
                form.Active.CheckOrigin(form.Origin);
                if(pair && visual==null){form.Slots[accountIndex].Target.CheckWritable();form.Slots[passwordIndex].Target.CheckWritable();}
                else if(visual==null && !copyOnly)form.Active.CheckWritable();
                targetFailure=false;
                string geometry=visual==null?"":LoginChoices.PositionBinding(binding,visual);
                var rememberBox=Part<CheckBox>("remember");
                bool opted=rememberBox.IsChecked==true && rememberBox.IsVisible && binding.Length>0;
                bool remember=pair && (visual==null || geometry.Length>0) && opted;
                bool rememberField=opted && !pair && !copyOnly && label==LoginChoices.SingleField(form);
                reply=await call(new {action=pair?"fill-login":"fill-one",ticket=PendingTicket,id=entry.id,revision=entry.revision,label=label,
                    rememberTarget=remember?binding:null,rememberLayout=remember?geometry:null,rememberField=rememberField?binding:null});
                if(reply.error!=null){if(visual!=null)Reveal();SetNote(reply.error,true);return;}
                consumed=true;PendingTicket=null;targetFailure=true;
                if(visual==null)await FocusTarget();
                form.Active.CheckOrigin(form.Origin);
                if(positional){
                    await Task.Run(()=>form.Active.WriteMarkedLogin(visual,reply.account,reply.value));
                }else if(visual!=null){await Task.Run(()=>form.Active.WriteVisualLogin(visual,reply.account,reply.value));}
                else if(copyOnly){copy(reply.value);WasCopied=true;}
                else if(pair){
                    var u=form.Slots[accountIndex].Target;var p=form.Slots[passwordIndex].Target;
                    u.CheckWritable();p.CheckWritable();u.Fill(reply.account);
                    if(QuickTarget.GetForegroundWindow()!=form.Active.Root)throw new InvalidOperationException();
                    p.CheckOrigin(form.Origin);p.CheckWritable();p.Fill(reply.value);
                }else{form.Active.Fill(reply.value);}
                if(!pair && label=="账号" && entry.labels.Contains("密码"))ContinuedEntry=entry;
                if(reply.receipt!=null){reply.value=reply.account=null;await call(new {action="remember-login",receipt=reply.receipt});}
                busy=false;Close();
            }catch(LoginFieldChanged issue){failed=true;fieldMessage=issue.Message;}
            catch{failed=true;}
            finally{
                if(reply!=null){reply.value=null;reply.account=null;}
                if(!failed){busy=false;if(!closed){Progress(false);Buttons();}}
            }
            if(!failed || closed)return;
            try{
                Reveal();
                if(consumed && !saving){
                    var fresh=await call(new {action="fill-menu"});
                    if(fresh.error!=null || fresh.ticket==null)throw new InvalidOperationException();
                    menu=fresh;PendingTicket=menu.ticket;Filter();
                }
                if(targetFailure && !saving && choice==Both && !form.Active.IsBrowser){
                    OfferGuided(null);
                }else if(targetFailure && !saving){
                    manual.Visibility=Visibility.Visible;manual.Content="手动复制";
                    SetNote(fieldMessage??(forceCopy?"暂时无法复制。请确认原窗口仍然打开后再试。":"未能核实输入框或完整填入。请重新定位，或选择手动复制。"),true);
                }else SetNote("保险库连接中断，请重新打开随手填。",true);
            }catch{SetNote("请关闭面板，重新打开随手填。",true);apply.Visibility=Visibility.Collapsed;}
            finally{busy=false;if(!closed)Buttons();}
        }
    }
}
