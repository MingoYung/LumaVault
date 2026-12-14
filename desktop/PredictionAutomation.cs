using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace LumaVault.Desktop
{
    internal static class PredictionAutomation
    {
        // The managed UIA assembly does not register UIA_AriaPropertiesPropertyId.
        // The interfaces below declare only the leading methods from UIAutomationClient.h.
        [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface AutomationClient
        {
            int CompareElements(AutomationNode first, AutomationNode second);
            int CompareRuntimeIds(IntPtr first, IntPtr second);
            AutomationNode GetRootElement();
            AutomationNode ElementFromHandle(IntPtr hwnd);
            AutomationNode ElementFromPoint(Point point);
            AutomationNode GetFocusedElement();
        }

        [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface AutomationNode
        {
            void SetFocus();
            [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType=VarEnum.VT_I4)]
            int[] GetRuntimeId();
            AutomationNode FindFirst(int scope, IntPtr condition);
            IntPtr FindAll(int scope, IntPtr condition);
            AutomationNode FindFirstBuildCache(int scope, IntPtr condition, IntPtr cache);
            IntPtr FindAllBuildCache(int scope, IntPtr condition, IntPtr cache);
            AutomationNode BuildUpdatedCache(IntPtr cache);
            [return: MarshalAs(UnmanagedType.Struct)]
            object GetCurrentPropertyValue(int property);
        }

        internal static bool IsMultiline(AutomationElement field)
        {
            var client = (AutomationClient)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("ff48dba4-60ef-4201-aa87-54103eef594e")));
            AutomationNode node = null;
            try
            {
                node = client.GetFocusedElement();
                if (node == null || !node.GetRuntimeId().SequenceEqual(field.GetRuntimeId())) return false;
                string attributes = node.GetCurrentPropertyValue(30102) as string;
                return Regex.IsMatch(attributes ?? "", @"(?:^|;)\s*multiline=true(?:;|$)", RegexOptions.IgnoreCase);
            }
            finally
            {
                if (node != null) Marshal.ReleaseComObject(node);
                Marshal.ReleaseComObject(client);
            }
        }
    }
}
