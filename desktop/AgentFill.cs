using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LumaVault.Desktop
{
    internal sealed partial class VaultWindow
    {
        public sealed class AgentRequest
        {
            public string ticket { get; set; }
            public string name { get; set; }
            public string label { get; set; }
            public string destination { get; set; }
            public string binding { get; set; }
            public int expiresIn { get; set; }
            public bool automatic { get; set; }
            public string[] knownTargets { get; set; }
        }
        private AgentRequest agentRequest;
        private AgentFillNotice agentNotice;
        private QuickTarget.AgentFields agentTarget;
        private QuickTarget agentOpaque;
        private QuickTarget agentLoginWindow;
        private bool agentOfferPaste;
        private GuidedLogin agentGuide;
        private readonly Stopwatch agentAge = new Stopwatch();
        private readonly Timer agentTimer = new Timer { Interval = 400 };
        private bool agentProbing, agentWriting;
        private static readonly byte[] AgentPurpose = Encoding.UTF8.GetBytes("LumaVault/confirmed-fields/v1");
        private string agentRulesPath;
        private string[] agentRules = new string[0];

        private string[] ReadAgentRules()
        {
            try
            {
                if (agentRulesPath == null || !File.Exists(agentRulesPath) ||
                    new FileInfo(agentRulesPath).Length > 12000) return new string[0];
                byte[] data = File.ReadAllBytes(agentRulesPath);
                return Encoding.ASCII.GetString(ProtectedData.Unprotect(data, AgentPurpose, DataProtectionScope.CurrentUser))
                    .Split(new[] {'\n'}, StringSplitOptions.RemoveEmptyEntries);
            }
            catch (Exception) { return new string[0]; }
        }
        private bool RememberAgentRule(string rule)
        {
            if (String.IsNullOrEmpty(rule) || agentRulesPath == null) return false;
            string temp = agentRulesPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var rules = agentRules.Where(s => s != rule).ToList();
                rules.Add(rule);
                var keep = rules.Skip(Math.Max(0, rules.Count - 128)).ToArray();
                File.WriteAllBytes(temp, ProtectedData.Protect(
                    Encoding.ASCII.GetBytes(String.Join("\n", keep)), AgentPurpose, DataProtectionScope.CurrentUser));
                if (File.Exists(agentRulesPath)) File.Replace(temp, agentRulesPath, null);
                else File.Move(temp, agentRulesPath);
                agentRules = keep;
                return true;
            }
            catch (Exception) { return false; }
            finally { try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
        private void StartAgentFill()
        {
            string input = Environment.GetEnvironmentVariable("LUMA_INPUT_DIR");
            if (!String.IsNullOrEmpty(input))
            {
                agentRulesPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(input)), "agent-fields.dpapi");
                agentRules = ReadAgentRules();
            }
            agentTimer.Tick += (s,e) => ScanAgentTarget(false);
            trayMenu.Items.Insert(trayMenu.Items.Count - 2, new ToolStripMenuItem("清除 AI 代填许可", null, (s,e) => {
                try {
                    if (agentRulesPath != null) File.Delete(agentRulesPath);
                    agentRules = new string[0];
                    tray.ShowBalloonTip(2200, "已清除代填许可", "下次代填时会再次询问。", ToolTipIcon.Info);
                } catch (Exception) { tray.ShowBalloonTip(2200, "未能清除代填许可", "请重新打开保险库后再试。", ToolTipIcon.Warning); }
            }));
        }
        private void ReceiveAgentFill(string frame)
        {
            AgentRequest item;
            try {
                if (frame.Length > 8192) return;
                item = wire.Deserialize<AgentRequest>(Encoding.UTF8.GetString(Convert.FromBase64String(frame)));
                if (item == null || String.IsNullOrEmpty(item.ticket) || String.IsNullOrEmpty(item.name) ||
                    String.IsNullOrEmpty(item.label) || String.IsNullOrEmpty(item.destination) ||
                    item.expiresIn < 1 || item.expiresIn > 180) return;
            } catch (Exception) { return; }
            if (quickMenu == null || quickMenu.Busy || pending != PendingRequest.None || agentRequest != null)
            {
                SendAgentFinish(item, "failed"); return;
            }
            agentRequest = item;
            quickMenu.Busy = true;
            agentAge.Restart();
            agentNotice = new AgentFillNotice(item.name, item.label, item.destination,
                () => ScanAgentTarget(true), () => EndAgentFill(item, "cancelled"), OpenAgentClientLogin);
            agentNotice.UpdateState(false, false, "点一下目标程序里要填的输入框。");
            if (!item.automatic) agentNotice.Show();
            agentTimer.Start();
            ScanAgentTarget(false);
        }
        private bool AgentLive(AgentRequest item)
        {
            return item == agentRequest && !closing && !failed && pending == PendingRequest.None &&
                agentAge.Elapsed.TotalSeconds < item.expiresIn;
        }
        private void ResetAgentFill()
        {
            agentTimer.Stop(); agentAge.Reset();
            bool wasActive = agentRequest != null;
            agentRequest = null;
            if (agentGuide != null) { var guide = agentGuide; agentGuide = null; guide.Dispose(); }
            if (agentNotice != null) { agentNotice.Dispose(); agentNotice = null; }
            if (wasActive && quickMenu != null) quickMenu.Busy = false;
            agentTarget = null; agentOpaque = null; agentOfferPaste = false;
            agentLoginWindow = null;
        }
        private void SendAgentFinish(AgentRequest item, string state)
        {
            // Finishing has no return payload. A separate frame avoids competing
            // with the single outstanding private quick-call reply.
            try
            {
                var data = Convert.ToBase64String(Encoding.UTF8.GetBytes(wire.Serialize(
                    new { action = "agent-fill-finish", ticket = item.ticket, state = state })));
                Console.Out.WriteLine("agent-finish " + data); Console.Out.Flush();
            }
            catch (IOException) { }
        }
        private void EndAgentFill(AgentRequest item, string state)
        {
            if (item == null || agentRequest != item) return;
            ResetAgentFill(); SendAgentFinish(item, state);
        }
        private async void ScanAgentTarget(bool approve, bool automatic = false)
        {
            var item = agentRequest;
            if (item == null || agentWriting) return;
            if (!AgentLive(item)) { EndAgentFill(item, "cancelled"); return; }
            if (agentProbing && !approve) return;
            var root = QuickTarget.GetForegroundWindow();
            var previous = agentTarget;
            if (agentNotice != null && root == agentNotice.Handle)
            {
                // Some assistive controls activate their parent when toggled.
                // Resume only the owner's previous target, and only on approval.
                if (!approve || automatic) return;
                var selected = previous == null ? agentOpaque : previous.Focus;
                if (selected == null) return;
                selected.RestoreFocus();
                root = QuickTarget.GetForegroundWindow();
                if (root != selected.Root) return;
            }
            if (!approve) agentProbing = true;
            else agentWriting = true;
            try
            {
                var candidate = await Task.Run(() =>
                {
                    if (!approve && previous != null && previous.Focus.Root == root)
                    {
                        try { previous.Verify(); return previous; } catch (Exception) { }
                    }
                    return QuickTarget.AgentDestination(root, item.destination, item.label, item.binding);
                });
                if (!AgentLive(item) || (agentWriting && !approve)) return;
                if (approve && previous != null && (candidate == null || !candidate.Matches(previous))) candidate = null;
                if (candidate == null)
                {
                    var prior = agentOpaque;
                    var opaque = await Task.Run(() => QuickTarget.OpaqueAgentWindow(root, item.destination, item.label));
                    if (!AgentLive(item) || (agentWriting && !approve)) return;
                    if (prior == null || !prior.SameDestination(opaque)) agentOfferPaste = false;
                    agentOpaque = opaque;
                    if (opaque != null)
                    {
                        agentTarget = null;
                        SetAgentLoginWindow(item, opaque);
                        bool locate = item.label == "账号和密码" && !agentOfferPaste;
                        string guidance = locate ? "将核对这个窗口的账号栏和密码栏，再分别填写。" :
                            "选中原窗口的栏位后粘贴，会临时使用剪贴板。";
                        if (!locate && opaque.IsWeGame && (item.label == "账号和密码" || item.label == "密码"))
                            guidance = "密码框未接受粘贴时，点登录窗下方的「QQ 扫码登录」。";
                        agentNotice.UpdateState(true, false, guidance, locate ? "一键填入" : "手动粘贴");
                        if (!agentNotice.Visible) agentNotice.Show();
                        if (approve && previous == null && prior != null && prior.SameDestination(opaque))
                            await FillOpaqueTarget(item, opaque, locate);
                        return;
                    }
                }
                agentOpaque = null; agentOfferPaste = false;
                agentTarget = candidate;
                SetAgentLoginWindow(item, candidate == null ? null : candidate.Focus);
                bool ready = candidate != null, canRemember = ready && !String.IsNullOrEmpty(candidate.Binding);
                string hint = ready ? (shortcutActive ? "确认后填入，也可以按 " + Chord(shortcutKey) + "。" : "已选中目标输入框，点击确认填入。")
                    : "点一下目标程序里要填的输入框。";
                if (ready && !canRemember && !candidate.First.Password && candidate.Second == null && item.label != "账号")
                    hint = "这个输入框会显示明文，确认后填入。";
                bool sameSelection = previous != null && candidate != null && candidate.Matches(previous);
                if (!sameSelection) agentNotice.UpdateState(false, false, hint);
                agentNotice.UpdateState(ready, canRemember, hint);
                bool remembered = canRemember && agentRules.Contains(candidate.Binding);
                bool policyAllows = canRemember && item.automatic &&
                    (candidate.Focus.IsBrowser || (item.knownTargets ?? new string[0]).Contains(candidate.TargetBinding));
                if (!ready || ((!approve || automatic) && !remembered && !policyAllows))
                {
                    if (!agentNotice.Visible) agentNotice.Show();
                    return;
                }
                // For a stored permission always re-resolve field metadata on this invocation.
                if (!approve) { ScanAgentTarget(true, true); return; }
                agentWriting = true;
                bool save = !automatic && canRemember && agentNotice.Remember;
                candidate.Verify();
                var reply = await QuickCall(new { action = "agent-fill-take", ticket = item.ticket, destination = item.destination });
                string state = "failed";
                try
                {
                    if (!AgentLive(item) || reply.error != null || String.IsNullOrEmpty(reply.value) ||
                        reply.value.Any(Char.IsControl) || (candidate.Second != null &&
                        (String.IsNullOrEmpty(reply.account) || reply.account.Any(Char.IsControl)))) return;
                    candidate.Verify();
                    if (candidate.Second == null) candidate.First.Fill(reply.value);
                    else
                    {
                        candidate.First.Fill(reply.account); state = "unconfirmed"; candidate.Verify();
                        candidate.Second.Fill(reply.value);
                    }
                    state = "filled";
                    if (save && !remembered && !RememberAgentRule(candidate.Binding))
                        tray.ShowBalloonTip(2000, "已填入", "本次未保存自动代填许可。", ToolTipIcon.Info);
                }
                finally { reply.value = reply.account = null; EndAgentFill(item, state); }
            }
            catch (Exception) { if (approve) EndAgentFill(item, "failed"); }
            finally { if (approve) agentWriting = false; else agentProbing = false; }
        }
    }
}
