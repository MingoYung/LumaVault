using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LumaVault.Desktop
{
    internal sealed partial class VaultWindow
    {
        private void SetAgentLoginWindow(AgentRequest item, QuickTarget window)
        {
            if (window != null && (!window.IsWeGame || (item.label != "密码" && item.label != "账号和密码"))) window = null;
            agentLoginWindow = window;
            agentNotice.ShowClientLogin(window != null);
        }

        private void OpenAgentClientLogin()
        {
            var item = agentRequest;
            var window = agentLoginWindow;
            if (item == null || window == null || agentWriting || !window.IsWeGame) return;
            try
            {
                CheckAgentWindow(item, window);
                EndAgentFill(item, "client_action_required");
                tray.ShowBalloonTip(4000, "请在 WeGame 中扫码", "点登录窗下方的「QQ 扫码登录」，再用手机 QQ 扫码。", ToolTipIcon.Info);
            }
            catch (InvalidOperationException)
            {
                if (agentNotice != null) agentNotice.UpdateState(false, false, "请切回刚才的 WeGame 登录窗口。");
            }
        }

        private void CheckAgentWindow(AgentRequest item, QuickTarget window)
        {
            window.ValidateRoot();
            if (!AgentLive(item) || QuickTarget.GetForegroundWindow() != window.Root || window.IsBrowser ||
                !String.Equals(item.destination, window.App + ".exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException();
        }

        private async Task FillOpaqueTarget(AgentRequest item, QuickTarget window, bool locate)
        {
            QuickReply secret = null;
            string state = "cancelled";
            try
            {
                CheckAgentWindow(item, window);
                agentNotice.Hide();
                if (locate)
                {
                    var pointer = Cursor.Position;
                    var plan = await Task.Run(() => LoginVision.Locate(window, pointer));
                    CheckAgentWindow(item, window);
                    int route = plan == null ? 0 : await Task.Run(() => {
                        try { window.CheckVisualLogin(plan); return 1; }
                        catch (InvalidOperationException) {
                            try { return window.VisiblePasteTargets(plan) ? 2 : 0; }
                            catch (InvalidOperationException) { return 0; }
                        }
                    });
                    CheckAgentWindow(item, window);
                    if (route == 0)
                    {
                        agentOfferPaste = true;
                        agentNotice.UpdateState(true, false, "程序未能验证两栏。你可以分别点选并粘贴。", "手动粘贴");
                        agentNotice.Show();
                        state = null; return;
                    }
                    secret = await QuickCall(new { action = "agent-fill-take", ticket = item.ticket, destination = item.destination });
                    CheckAgentWindow(item, window);
                    if (secret.error != null || String.IsNullOrEmpty(secret.account) || String.IsNullOrEmpty(secret.value) ||
                        secret.account.Any(Char.IsControl) || secret.value.Any(Char.IsControl)) { state = "failed"; return; }
                    state = "unconfirmed";
                    await Task.Run(() => {
                        if (route == 1) window.WriteVisualLogin(plan, secret.account, secret.value);
                        else window.WriteMarkedLogin(plan, secret.account, secret.value);
                    });
                    state = "filled"; return;
                }
                string single = item.label == "账号和密码" ? null : item.label;
                using (var guide = new GuidedLogin(window, null, async requested => {
                    CheckAgentWindow(item, window);
                    if (secret == null)
                        secret = await QuickCall(new { action = "agent-fill-take", ticket = item.ticket, destination = item.destination });
                    CheckAgentWindow(item, window);
                    if (secret.error != null) throw new InvalidOperationException();
                    string value = single == null && requested == "账号" ? secret.account : secret.value;
                    if (String.IsNullOrEmpty(value) || value.Any(Char.IsControl)) throw new InvalidOperationException();
                    return value;
                }, value => { CheckAgentWindow(item, window); temporaryCopy.Write(Handle, value); }, temporaryCopy.Clear, single))
                {
                    agentGuide = guide;
                    await guide.Run();
                    agentGuide = null;
                    // Custom-drawn controls do not acknowledge an owner-driven paste.
                    if (secret != null && secret.error == null) state = "unconfirmed";
                }
            }
            finally
            {
                if (secret != null) { secret.account = secret.value = null; }
                if (state != null) EndAgentFill(item, state);
            }
        }
    }
}
