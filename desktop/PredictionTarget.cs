using System;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace LumaVault.Desktop
{
    internal sealed partial class QuickTarget
    {
        internal sealed class PredictionTarget
        {
            internal QuickTarget Target;
            internal string Scope;
            internal string Text;
            internal string Code;
            internal byte[] Signature;
        }

        private static bool SamePredictionField(AutomationElement field, IntPtr root)
        {
            var focused = AutomationElement.FocusedElement;
            return root == GetForegroundWindow() && focused != null && Automation.Compare(field, focused);
        }

        internal static bool PredictionStillCurrent(PredictionTarget prediction, bool checkOrigin)
        {
            var target = prediction.Target;
            if (!SamePredictionField(target.element, target.Root) || target.element.Current.IsPassword ||
                (checkOrigin && target.IsBrowser && prediction.Scope != "web:" + target.ReadOrigin())) return false;
            string prefix = ReadPredictionPrefix(target.element, target.Root, prediction.Code, false);
            return prefix != null && Signature(prefix).SequenceEqual(prediction.Signature);
        }

        internal static PredictionTarget CapturePrediction(IntPtr root, string app, string[] allowed, string code)
        {
            if (root == IntPtr.Zero || root != GetForegroundWindow() || Pid(root) == OwnPid) return null;
            using (var process = Process.GetProcessById((int)Pid(root)))
            {
                if (!process.ProcessName.Equals(app, StringComparison.OrdinalIgnoreCase)) return null;
                bool browser = BrowserProcess(app);
                if (!allowed.Contains(browser ? "@web" : app)) return null;
                var field = AutomationElement.FocusedElement;
                int[] document;
                if (field == null || field.Current.IsPassword || !field.Current.IsEnabled || field.Current.IsOffscreen ||
                    !SameTree(field, root, out document) || PublicHints(field).Length != 0) return null;
                var type = field.Current.ControlType;
                if (type != ControlType.Edit && type != ControlType.Document) return null;
                var handle = new IntPtr(field.Current.NativeWindowHandle);
                if (handle != IntPtr.Zero && handle != root && StandardEdit(Class(handle)) &&
                    ((GetStyle(handle, -16).ToInt64() & 4) == 0 || ProtectedEdit(handle))) return null;
                object value;
                if (field.TryGetCurrentPattern(ValuePattern.Pattern, out value) && ((ValuePattern)value).Current.IsReadOnly) return null;

                var target = new QuickTarget(root, process, IntPtr.Zero, field, document, false);
                string scope = "app:" + app;
                if (browser)
                {
                    if (type != ControlType.Edit || document == null || !PredictionAutomation.IsMultiline(field)) return null;
                    string origin = target.ReadOrigin();
                    if (!origin.StartsWith("https://", StringComparison.Ordinal) || !allowed.Contains(origin)) return null;
                    scope = "web:" + origin;
                }
                if (!SamePredictionField(field, root)) return null;
                string captured = ReadPredictionPrefix(field, root, code, type == ControlType.Document);
                if (String.IsNullOrWhiteSpace(captured)) return null;
                return new PredictionTarget { Target = target, Scope = scope, Text = captured, Code = code, Signature = Signature(captured) };
            }
        }

        private static byte[] Signature(string prefix)
        {
            using (var hash = SHA256.Create()) return hash.ComputeHash(Encoding.UTF8.GetBytes(prefix));
        }

        private static string ReadPredictionPrefix(AutomationElement field, IntPtr root, string code, bool editableDocument)
        {
            object pattern;
            if (!field.TryGetCurrentPattern(TextPattern.Pattern, out pattern)) return null;
            var textPattern = (TextPattern)pattern;
            var selection = textPattern.GetSelection();
            if (selection == null || selection.Length != 1) return null;
            var caret = selection[0];
            if (caret.CompareEndpoints(TextPatternRangeEndpoint.Start, caret, TextPatternRangeEndpoint.End) != 0) return null;
            if (editableDocument && !Object.Equals(caret.GetAttributeValue(TextPattern.IsReadOnlyAttribute), false)) return null;
            var fieldRange = textPattern.DocumentRange;
            if (fieldRange == null || caret.CompareEndpoints(TextPatternRangeEndpoint.Start, fieldRange, TextPatternRangeEndpoint.Start) < 0 ||
                caret.CompareEndpoints(TextPatternRangeEndpoint.End, fieldRange, TextPatternRangeEndpoint.End) > 0) return null;
            var prefix = caret.Clone();
            prefix.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -1500);
            if (prefix.CompareEndpoints(TextPatternRangeEndpoint.Start, fieldRange, TextPatternRangeEndpoint.Start) < 0)
                prefix.MoveEndpointByRange(TextPatternRangeEndpoint.Start, fieldRange, TextPatternRangeEndpoint.Start);
            var captured = prefix.GetText(1750);
            if (!SamePredictionField(field, root)) return null;
            // Some providers include the inline pinyin preedit in the range.
            if (code.Length != 0)
            {
                string trim = Regex.Escape(code.Replace("'", ""));
                var suffix = @"(?<![a-z])" + String.Join(@"[ '\u2019]*", trim.Select(c => c.ToString())) + "$";
                captured = Regex.Replace(captured, suffix, "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            return captured;
        }
    }
}
