using System;
using System.Linq;
using System.Threading.Tasks;

namespace LumaVault.Desktop
{
    // One owner gesture, one recipient, one private menu ticket. A failed
    // write is never replayed automatically, even if only the account changed.
    internal sealed class InstantFill
    {
        private readonly Func<object,Task<QuickReply>> call;
        private readonly Func<bool> active;
        private readonly QuickReply menu;
        private readonly QuickTarget.Layout form;
        private readonly string binding;
        private readonly FillBadge badge;
        private QuickTarget.AgentFields fields;
        private string label;
        private LoginVision.Plan visual;
        private bool marked;
        internal string[] Aliases;
        internal bool Consumed;
        internal string Reason = "请手动选择凭据。";
        internal QuickChoice Continued;

        internal InstantFill(QuickTarget.Layout layout, QuickReply options, Func<object,Task<QuickReply>> send, Func<bool> stillActive, FillBadge indicator=null)
        {
            form = layout;
            binding = layout.LoginBinding ?? "";
            menu = options;
            call = send;
            active = stillActive;
            badge = indicator;
        }

        private async Task<QuickChoice> Identify(QuickChoice continuation, bool rememberedOnly)
        {
            if (continuation != null) return continuation;
            var choices = LoginChoices.Best(menu.items, form, binding);
            if (rememberedOnly)
                return choices.Length == 1 && LoginChoices.Remembered(choices[0],binding) ? choices[0] : null;
            if (choices.Length == 0 && menu.aiReady)
            {
                string product = LoginChoices.Service(form);
                if (!String.IsNullOrEmpty(product) && active())
                {
                    var result = await call(new { action = "login-aliases", ticket = menu.ticket, service = product });
                    if (result.error == null && result.aliases != null)
                    {
                        Aliases = result.aliases;
                        choices = LoginChoices.Best(menu.items, form, binding, Aliases);
                    }
                }
            }
            if (choices.Length != 1)
            {
                Reason = choices.Length > 1 ? "找到多个匹配项，请选择一条。" : "没有找到对应的凭据。";
                return null;
            }
            if (!await Task.Run(() => LoginChoices.Established(choices[0], form, binding)))
            {
                Reason = "首次使用，请核对目标和凭据。";
                return null;
            }
            return choices[0];
        }

        private async Task<bool> FindFields(QuickChoice entry, bool rememberedOnly, bool continuing)
        {
            var focus = form.Focused;
            Reason = "无法核实这个输入框，请手动选择。";
            if (form.RequiresFieldConfirmation || form.SensitiveFlow || (focus != null && focus.Excluded)) return false;
            if (continuing && (focus == null || !focus.Target.Password || focus.Has("key"))) return false;
            string keyField = LoginChoices.KeyField(form);
            if (keyField != null)
            {
                if (rememberedOnly || !entry.labels.Contains(keyField)) return false;
                label = keyField;
            }
            else if (entry.kind == "password")
            {
                int user, password;
                bool pair = form.OwnerPair(out user, out password);
                if (!pair && !rememberedOnly && !continuing && menu.aiReady && focus != null &&
                    form.Slots.Count >= 2 && form.Slots.Count(s=>s.Target.Password) == 1 &&
                    !form.Slots.Any(s=>s.Has("key") || s.Has("otp") || s.Has("other")) &&
                    form.Slots.Count(s=>s.Has("account")) <= 1 && active())
                {
                    var hints = form.Slots.Select(s=>new { masked = s.Target.Password, hints = s.Hints }).ToArray();
                    var result = await call(new { action = "match-login", ticket = menu.ticket, fields = hints });
                    user = result.userIndex;
                    password = result.passwordIndex;
                    pair = result.matched && user >= 0 && password >= 0 && user != password &&
                        user < hints.Length && password < hints.Length && !hints[user].masked && hints[password].masked &&
                        (form.FocusIndex == user || form.FocusIndex == password) &&
                        !form.Slots[user].Excluded && !form.Slots[password].Excluded;
                }
                if (pair && !continuing && entry.labels.Contains("账号"))
                {
                    label = "账号和密码";
                    fields = new QuickTarget.AgentFields { Focus = form.Active, Origin = form.Origin,
                        First = form.Slots[user].Target, Second = form.Slots[password].Target };
                    return true;
                }
                if (focus == null || (rememberedOnly && !continuing) ||
                    (!continuing && form.Slots.Count==1 && !form.Active.IsBrowser &&
                        !focus.Has("key") && (form.Active.IsWeGame || focus.Hints.Length==0)))
                    return await FindVisualPair(entry);
                label = continuing ? "密码" : LoginChoices.SingleField(form);
                if (label == null || !entry.labels.Contains(label)) return false;
            }
            else return false;
            fields = new QuickTarget.AgentFields { Focus = form.Active, Origin = form.Origin, First = form.Active };
            return true;
        }

        private async Task<bool> FindVisualPair(QuickChoice entry)
        {
            if (form.Active.IsBrowser || !entry.labels.Contains("账号") || !active()) return false;
            bool learned = LoginChoices.Remembered(entry,binding) && entry.targets.Any(t=>t.StartsWith("pos:"));
            // Before any first-use native detection, Identify must have verified
            // the signed product. Position-only recovery still requires a saved plan.
            if (!learned && (badge==null || LoginChoices.Remembered(entry,binding) ||
                !await Task.Run(()=>LoginPublisher.Recognized(form.Active)))) return false;
            if (badge!=null && active()) { badge.Hide(); await Task.Delay(65); }
            if(!active())return false;
            var plan = await Task.Run(()=>LoginVision.Locate(form.Active, form.Pointer));
            if (plan == null || !active() || plan.UserBox.IsEmpty || plan.PasswordBox.IsEmpty ||
                (learned && !entry.targets.Contains(LoginChoices.PositionBinding(binding,plan)))) return false;
            bool standard = await Task.Run(() => {
                try { form.Active.CheckVisualLogin(plan); return true; }
                catch (InvalidOperationException) { return false; }
            });
            if (!standard && (!learned || !active() || !await Task.Run(()=>form.Active.VisiblePasteTargets(plan)))) return false;
            marked = !standard;
            visual = plan;
            label = "账号和密码";
            return true;
        }

        private void Verify()
        {
            if (!active()) throw new InvalidOperationException();
            if (fields != null)
            {
                fields.Verify();
                foreach(var slot in form.Slots)
                    if ((slot.Target==fields.First || slot.Target==fields.Second || slot==form.Focused) &&
                        !slot.StillCompatible()) throw new InvalidOperationException();
            }
            else if (visual == null || LoginVision.Client(form.Active.Root) != visual.Client)
                throw new InvalidOperationException();
        }
        internal async Task<bool> TryFill(QuickChoice continuation, bool rememberedOnly)
        {
            try
            {
                if (!active()) return false;
                if (form.SensitiveFlow || (form.Focused!=null && form.Focused.Excluded))
                {
                    Reason = "这不是普通登录栏，已暂停自动填入。";
                    return false;
                }
                if (form.RequiresFieldConfirmation)
                {
                    Reason = "请确认鼠标所在的输入框。";
                    if (rememberedOnly || badge==null || !await Task.Run(()=>
                        form.Active.FocusPointedEditor(form.Pointer,form.Origin)) || !active()) return false;
                    form.RequiresFieldConfirmation=false;
                }
                var entry = await Identify(continuation, rememberedOnly);
                if (entry == null || !active() || !await FindFields(entry,rememberedOnly,continuation!=null)) return false;
                await Task.Run((Action)Verify);
                if (!active()) return false;
                bool pair = label == "账号和密码";
                var reply = await call(new { action = pair ? "fill-login" : "fill-one", ticket = menu.ticket,
                    id = entry.id, revision = entry.revision, label = label });
                try
                {
                    if (reply.error != null) { Reason = reply.error; return false; }
                    Consumed = true;
                    if (!active() || String.IsNullOrEmpty(reply.value) || (pair && String.IsNullOrEmpty(reply.account))) return false;
                    await Task.Run(() => {
                        Verify();
                        if (visual != null)
                        {
                            if (marked) form.Active.WriteMarkedLogin(visual,reply.account,reply.value);
                            else form.Active.WriteVisualLogin(visual,reply.account,reply.value);
                        }
                        else if (pair)
                        {
                            fields.First.Fill(reply.account);
                            if (!active()) throw new InvalidOperationException();
                            fields.Second.CheckOrigin(fields.Origin);
                            fields.Second.CheckWritable();
                            // Chromium may move focus to the account field on SetValue,
                            // even when the shortcut started in the password field.
                            if (!active() || (!fields.First.IsCurrentFocus() && !fields.Second.IsCurrentFocus()))
                                throw new InvalidOperationException();
                            fields.Second.Fill(reply.value);
                        }
                        else fields.First.Fill(reply.value);
                    });
                    if (label == "账号" && entry.labels.Contains("密码")) Continued = entry;
                    return true;
                }
                finally { reply.account = reply.value = null; }
            }
            catch (Exception)
            {
                Reason = Consumed ? "请核对已填写的内容，再选择需要补填的栏位。" : "目标已变化，或暂时无法识别。";
                return false;
            }
            finally
            {
                if (badge!=null && active() && !badge.IsVisible) badge.Show();
            }
        }
    }
}
