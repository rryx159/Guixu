using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using DesktopOrganizer.Core;

namespace DesktopOrganizer.Windows;

// A temporary, input-transparent layer immediately above Explorer's icon host.
// Never reparent Explorer windows or change the z-order/styles of other applications.
internal sealed class DesktopOverlay : Window
{
    private const int ExStyle=-20;
    private const long ClickThrough=0x20,ToolWindow=0x80,NoActivate=0x08000000,AlwaysOnTop=8;
    private const uint Previous=3,Next=2;
    private const uint KeepInactive=0x10,KeepOwner=0x200;
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd,uint command);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] private static extern nint ReadStyle(nint hwnd,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")] private static extern nint WriteStyle(nint hwnd,int index,nint style);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int w,int h,uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd,out Rect32 rect);

    internal DesktopOverlay(MotionPanel panel,DesktopGeometry geometry)
    {
        WindowStyle=WindowStyle.None;
        AllowsTransparency=true;
        Background=Brushes.Transparent;
        ResizeMode=ResizeMode.NoResize;
        ShowInTaskbar=false;
        ShowActivated=false;
        Focusable=false;
        IsHitTestVisible=false;
        WindowStartupLocation=WindowStartupLocation.Manual;
        var area=geometry.WorkArea;
        double scale=96.0/geometry.Dpi;
        Left=area.Left*scale;
        Top=area.Top*scale;
        Width=(area.Right-area.Left)*scale;
        Height=(area.Bottom-area.Top)*scale;
        Content=panel;
    }

    private const long Passive=ClickThrough|ToolWindow|NoActivate;
    internal static void MakePassive(nint hwnd) =>
        WriteStyle(hwnd,ExStyle,(nint)((long)ReadStyle(hwnd,ExStyle)|Passive));

    internal void Open(IconScene scene)
    {
        var host=scene.DesktopHost;
        if (host==0 || !Native.IsWindowVisible(host)) throw new InvalidOperationException("桌面暂不可用。");
        var hwnd=new WindowInteropHelper(this).EnsureHandle();
        MakePassive(hwnd);
        Show();
        // The canvas is still empty here. Do not draw until it is below ordinary windows.
        var above=GetWindow(host,Previous);
        if (above==hwnd) above=GetWindow(hwnd,Previous);
        if (above!=0 && ((long)ReadStyle(above,ExStyle)&AlwaysOnTop)!=0) above=0;
        var a=scene.Frame.Geometry.WorkArea;
        if (!SetWindowPos(hwnd,above,a.Left,a.Top,a.Right-a.Left,a.Bottom-a.Top,KeepInactive|KeepOwner) ||
            GetWindow(hwnd,Next)!=host || !GetWindowRect(hwnd,out var rect) || rect.Value!=a ||
            ((long)ReadStyle(hwnd,ExStyle)&(Passive|AlwaysOnTop))!=Passive)
            throw new InvalidOperationException("无法在桌面图标上方显示动画。");
    }

    internal void Dismiss()
    {
        Content=null;
        Close();
    }
}
