using System;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace LumaVault.Desktop
{
    internal sealed partial class QuickTarget
    {
        internal sealed class AgentFields
        {
            internal QuickTarget Focus, First, Second;
            internal string Origin, Binding, TargetBinding;

            internal void Verify()
            {
                if (GetForegroundWindow() != Focus.Root || !Focus.IsCurrentFocus())
                    throw new InvalidOperationException();
                First.CheckWritable();
                First.CheckOrigin(Origin);
                if (Second != null) { Second.CheckWritable(); Second.CheckOrigin(Origin); }
            }

            internal bool Matches(AgentFields other)
            {
                return other != null && Origin == other.Origin && Focus.SameDestination(other.Focus)
                    && Focus.SameField(other.Focus) && First.SameField(other.First)
                    && (Second == null ? other.Second == null : other.Second != null && Second.SameField(other.Second));
            }
        }

        internal bool IsCurrentFocus()
        {
            using (var process = Process.GetProcessById((int)pid))
            {
                var actual = Bound(AutomationElement.FocusedElement, Root, process);
                if (actual != null) return SameField(actual);
                uint owner;
                var gui = new ThreadGui { size = System.Runtime.InteropServices.Marshal.SizeOf(typeof(ThreadGui)) };
                return edit != IntPtr.Zero && GetGUIThreadInfo(GetWindowThreadProcessId(Root, out owner), ref gui)
                    && gui.focus == edit;
            }
        }

        private string StableFieldId()
        {
            var control = element ?? (edit == IntPtr.Zero ? null : AutomationElement.FromHandle(edit));
            if (control == null) return "";
            string id = control.Current.AutomationId;
            // Numeric window handles and UIA runtime IDs change when the app restarts.
            return Regex.IsMatch(id ?? "", @"\A(?=.{1,100}\z)(?=.*[A-Za-z_])[\w.:-]+\z") ? id : "";
        }

        internal static AgentFields AgentDestination(IntPtr root, string required, string label, string grant)
        {
            if (root == IntPtr.Zero || GetForegroundWindow() != root) return null;
            try
            {
                using (var process = Process.GetProcessById((int)Pid(root)))
                {
                    bool web = BrowserProcess(process.ProcessName);
                    if (web != required.StartsWith("https://", StringComparison.Ordinal) ||
                        (!web && !String.Equals(process.ProcessName + ".exe", required, StringComparison.OrdinalIgnoreCase))) return null;
                }
                var window = WindowLayout(root);
                if (window == null) return null;
                var layout = FocusedLayout(window);
                if (layout.FocusIndex < 0 || !layout.Active.HasField ||
                    (layout.Active.IsBrowser && !String.Equals(required, layout.Origin, StringComparison.OrdinalIgnoreCase))) return null;
                var slot = layout.Slots[layout.FocusIndex];
                if (slot.Excluded) return null;
                var result = new AgentFields { Focus = layout.Active, First = layout.Active, Origin = layout.Origin };
                bool memorable = false;
                if (label == "账号和密码")
                {
                    int user, pass;
                    if (!layout.Pair(out user, out pass)) return null;
                    result.First = layout.Slots[user].Target;
                    result.Second = layout.Slots[pass].Target;
                    memorable = true;
                }
                else if (label == "密码")
                {
                    if (!slot.Target.Password || slot.Has("key")) return null;
                    memorable = true;
                }
                else if (label == "账号")
                {
                    if (slot.Target.Password || slot.Has("key")) return null;
                    memorable = slot.Has("account");
                }
                else
                {
                    if (slot.Has("account") || (slot.Has("password") && !slot.Has("key"))) return null;
                    // Anonymous or custom fields may be explicitly selected once. Only an
                    // identified key slot can earn a lasting permission.
                    memorable = label == "API Key" && LoginChoices.KeyField(layout) == label;
                }
                result.Verify();
                if (memorable && Regex.IsMatch(grant ?? "", @"\A[0-9a-f]{64}\z"))
                {
                    string id = result.First.StableFieldId();
                    string second = result.Second == null ? "-" : result.Second.StableFieldId();
                    if (id.Length > 0 && second.Length > 0)
                    {
                        string target = LoginChoices.Binding(layout);
                        if (target.Length > 0)
                        {
                            result.TargetBinding = target;
                            using (var sha = SHA256.Create())
                                result.Binding = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(
                                    String.Join("\n", grant, target, required, id, second)))).Replace("-", "");
                        }
                    }
                }
                return result;
            }
            catch (Exception) { return null; }
        }

        internal static QuickTarget OpaqueAgentWindow(IntPtr root, string destination, string label)
        {
            if (destination.StartsWith("https://", StringComparison.Ordinal) || root == IntPtr.Zero) return null;
            try
            {
                using (var process = Process.GetProcessById((int)Pid(root)))
                    if (BrowserProcess(process.ProcessName) ||
                        !String.Equals(process.ProcessName + ".exe", destination, StringComparison.OrdinalIgnoreCase)) return null;
                var window = WindowLayout(root);
                if (window == null) return null;
                var layout = FocusedLayout(window);
                if (layout.FocusIndex < 0) return window.Active;
                var slot = layout.Slots[layout.FocusIndex];
                return label == "账号和密码" && (slot.Target.Password || slot.Has("account")) &&
                    !slot.Hints.Any(s => s == "otp" || s == "search" || s == "new" || s == "confirm" || s == "key")
                    ? window.Active : null;
            }
            catch (Exception) { return null; }
        }
    }
}
