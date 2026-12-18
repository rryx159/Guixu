using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using DesktopOrganizer.Core;

namespace DesktopOrganizer.Windows;

[StructLayout(LayoutKind.Sequential)]
internal struct Point32
{
    internal int X, Y;
    internal readonly Pixel Value => new(X,Y);
}

[StructLayout(LayoutKind.Sequential)]
internal struct Rect32
{
    internal int Left, Top, Right, Bottom;
    internal readonly Bounds Value => new(Left, Top, Right, Bottom);
}

[StructLayout(LayoutKind.Sequential)]
internal struct MonitorInfo
{
    internal int Size;
    internal Rect32 Monitor, Work;
    internal uint Flags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct HandleInfo
{
    internal uint Attributes, CreatedLow, CreatedHigh, AccessLow, AccessHigh,
        WriteLow, WriteHigh, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
}

internal static class Native
{
    [DllImport("user32.dll")] internal static extern nint MonitorFromPoint(Point32 location, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    internal static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("shcore.dll", PreserveSig = false)]
    internal static extern void GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll")] internal static extern bool ClientToScreen(nint hwnd, ref Point32 point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern nint FindWindowEx(nint parent, nint after, string cls, string? name);
    [DllImport("user32.dll")] internal static extern nint GetAncestor(nint window,uint flags);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(nint hwnd);
    [DllImport("shell32.dll", PreserveSig = false)]
    internal static extern void SHGetNameFromIDList(nint pidl, uint format,
        [MarshalAs(UnmanagedType.LPWStr)] out string name);

    // Open existing metadata only. Never follow links, request data access,
    // create a missing entry, or deny Explorer a concurrent rename/delete.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share,
        nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out HandleInfo info);

    internal static bool TryGetIdentity(string path, out HandleInfo info)
    {
        const uint OpenExisting = 3, BackupSemantics = 0x02000000,
            OpenReparsePoint = 0x00200000, OpenNoRecall = 0x00100000;
        info = default;
        using var handle = CreateFileW(path, 0, 7, 0, OpenExisting,
            BackupSemantics | OpenReparsePoint | OpenNoRecall, 0);
        return !handle.IsInvalid && GetFileInformationByHandle(handle, out info)
            && (info.IndexHigh | info.IndexLow) != 0;
    }
}

// Parameterless placeholders are never called. Keep the SDK's exact vtable order.
[ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IShellWindows
{
    void Count(); void Item(); void NewEnum(); void Register(); void RegisterPending();
    void Revoke(); void OnNavigate(); void OnActivated();
    [PreserveSig] int FindWindowSW(ref object location, ref object? root, int kind,
        out int hwnd, int options, [MarshalAs(UnmanagedType.IDispatch)] out object? result);
}

[ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellServices
{
    void QueryService(ref Guid sid, ref Guid iid, out IShellBrowser browser);
}

[ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellBrowser
{
    void GetWindow(); void ContextSensitiveHelp(); void InsertMenusSB(); void SetMenuSB();
    void RemoveMenusSB(); void SetStatusTextSB(); void EnableModelessSB();
    void TranslateAcceleratorSB(); void BrowseObject(); void GetViewStateStream();
    void GetControlWindow(); void SendControlMsg();
    void QueryActiveShellView(out IShellView view);
}

[ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellView
{
    void GetWindow(out nint hwnd);
}

[ComImport, Guid("000214F2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IEnumIDList
{
    [PreserveSig] int Next(uint count, out nint pidl, out uint fetched);
}

[ComImport, Guid("1AF3A467-214F-4298-908E-06B03E0B39F9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFolderView2
{
    void GetCurrentViewMode(); void SetCurrentViewMode(); void GetFolder(); void Item(); void ItemCount();
    void Items(uint flags, ref Guid iid, out IEnumIDList items);
    void GetSelectionMarkedItem(); void GetFocusedItem();
    [PreserveSig] int GetItemPosition(nint pidl, out Point32 point);
    void GetSpacing(out Point32 size);
    void GetDefaultSpacing();
    [PreserveSig] int GetAutoArrange();
    void SelectItem();
    [PreserveSig] int SelectAndPositionItems(uint count,
        [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] nint[] pidls,
        [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] Point32[] positions, uint flags);
    void SetGroupBy(); void GetGroupBy(); void SetViewProperty(); void GetViewProperty();
    void SetTileViewProperties(); void SetExtendedTileViewProperties(); void SetText();
    void SetCurrentFolderFlags();
    void GetCurrentFolderFlags(out uint flags);
    void GetSortColumnCount(); void SetSortColumns(); void GetSortColumns(); void GetItem();
    void GetVisibleItem(); void GetSelectedItem(); void GetSelection(); void GetSelectionState();
    void InvokeVerbOnSelection(); void SetViewModeAndIconSize();
    [PreserveSig] int GetViewModeAndIconSize(out int mode, out int size);
}
