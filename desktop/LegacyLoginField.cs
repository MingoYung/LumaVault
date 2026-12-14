using System;
using System.Drawing;
using System.Runtime.InteropServices;
using Accessibility;

namespace LumaVault.Desktop
{
    // Some custom editors expose MSAA but no writable UI Automation ValuePattern.
    internal sealed class LegacyLoginField
    {
        [DllImport("oleacc.dll")] private static extern int AccessibleObjectFromPoint(Point pt,out IAccessible item,[MarshalAs(UnmanagedType.Struct)] out object child);
        [DllImport("oleacc.dll")] private static extern int WindowFromAccessibleObject(IAccessible item,out IntPtr window);
        private readonly IAccessible item;
        private readonly object child;
        private LegacyLoginField(IAccessible item,object child){this.item=item;this.child=child;}
        internal static LegacyLoginField Find(IntPtr root,Rectangle box,Point point,bool password)
        {
            if(box.IsEmpty || !box.Contains(point) || QuickTarget.GetForegroundWindow()!=root ||
                QuickTarget.GetAncestor(QuickTarget.WindowFromPoint(point),2)!=root)return null;
            try{
                IAccessible item;object child;IntPtr hwnd;
                if(AccessibleObjectFromPoint(point,out item,out child)!=0 || item==null || !(child is int) ||
                    WindowFromAccessibleObject(item,out hwnd)!=0 || hwnd==IntPtr.Zero || QuickTarget.GetAncestor(hwnd,2)!=root)return null;
                int left,top,width,height;item.accLocation(out left,out top,out width,out height,child);
                var bounds=new Rectangle(left,top,width,height);box.Inflate(5,5);
                var state=(System.Windows.Forms.AccessibleStates)Convert.ToInt32(item.get_accState(child));
                const System.Windows.Forms.AccessibleStates denied=System.Windows.Forms.AccessibleStates.Unavailable|System.Windows.Forms.AccessibleStates.ReadOnly|
                    System.Windows.Forms.AccessibleStates.Invisible|System.Windows.Forms.AccessibleStates.Offscreen;
                if(Convert.ToInt32(item.get_accRole(child))!=(int)System.Windows.Forms.AccessibleRole.Text ||
                    (state&denied)!=0 || (state&System.Windows.Forms.AccessibleStates.Focused)==0 ||
                    ((state&System.Windows.Forms.AccessibleStates.Protected)!=0)!=password || !box.Contains(bounds) || !bounds.Contains(point))return null;
                return new LegacyLoginField(item,child);
            }catch(COMException){return null;}catch(InvalidCastException){return null;}catch(ArgumentException){return null;}
        }
        internal void Write(string value){item.set_accValue(child,value);}
        internal bool AccountIs(string expected){return String.Equals(item.get_accValue(child),expected,StringComparison.Ordinal);}
    }
}
