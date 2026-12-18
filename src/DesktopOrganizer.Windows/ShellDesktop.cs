using System.Collections.Immutable;
using System.IO;
using System.Runtime.InteropServices;
using DesktopOrganizer.Core;

namespace DesktopOrganizer.Windows;

internal sealed class ShellDesktop : IDesktopPositioner, IIconReader
{
    private static readonly string CommonDesktop =
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

    public bool PositionsTogether => true;
    private static readonly LayoutLibrary Library=new(Program.StoragePath);
    public DesktopFrame Read() => Visit(null);

    public IconScene ReadImages()
    {
        var images = new Dictionary<string,IconPicture>();
        nint host=0;
        int pixels=0;
        var frame = Visit(null,images,(list,size) => { host=Native.GetAncestor(list,2); pixels=size; });
        return new(frame,images,host,pixels);
    }

    public void Position(Func<DesktopFrame, IReadOnlyDictionary<string, Pixel>> prepare)
    {
        Visit(prepare);
    }

    private static DesktopFrame Visit(Func<DesktopFrame, IReadOnlyDictionary<string, Pixel>>? prepare,
        Dictionary<string,IconPicture>? images = null, Action<nint,int>? imageInfo = null)
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException("桌面读取需要 STA 线程。");

        // Own each COM result once. IShellView and IFolderView2 share the same RCW.
        var owned = new Stack<object>();
        var handles = new List<nint>();
        try
        {
            var windows = (IShellWindows)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"), true)!)!;
            owned.Push(windows);
            object location = 0;
            object? root = null;
            int hr = windows.FindWindowSW(ref location, ref root, 8, out _, 1, out object? desktop);
            Marshal.ThrowExceptionForHR(hr);
            if (desktop == null) throw new InvalidOperationException("没有找到当前会话的桌面。");
            owned.Push(desktop);
            var sid = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
            var browserId = typeof(IShellBrowser).GUID;
            ((IShellServices)desktop).QueryService(ref sid, ref browserId, out var browser);
            owned.Push(browser);
            browser.QueryActiveShellView(out var shellView);
            owned.Push(shellView);
            shellView.GetWindow(out var hwnd);
            var list = Native.FindWindowEx(hwnd, 0, "SysListView32", null);
            if (list == 0 || !Native.IsWindowVisible(list))
                throw new InvalidOperationException("桌面图标当前不可见，请检查资源管理器。");

            var view = (IFolderView2)shellView;
            var geometry = ReadGeometry(view, list);
            var enumId = typeof(IEnumIDList).GUID;
            view.Items(2, ref enumId, out var entries); // SVGIO_ALLVIEW
            owned.Push(entries);
            var icons = ImmutableArray.CreateBuilder<DesktopIcon>();
            int skipped = 0;
            while (true)
            {
                int next = entries.Next(1, out var pidl, out uint fetched);
                try
                {
                    Marshal.ThrowExceptionForHR(next);
                    if (next == 1 && fetched == 0) break;
                    if (fetched != 1 || pidl == 0) throw new InvalidOperationException("桌面枚举返回异常。");
                    // A stale PIDL affects only its own entry. Never fall back to a mutable list index.
                    if (view.GetItemPosition(pidl, out var point) != 0) { skipped++; continue; }
                    try { icons.Add(Describe(pidl, geometry.ToScreen(point.Value))); }
                    catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or ArgumentException)
                    {
                        icons.Add(new DesktopIcon("", geometry.ToScreen(point.Value), IconKind.Unverified));
                        skipped++;
                    }
                    handles.Add(pidl);
                    pidl = 0;
                }
                finally { Marshal.FreeCoTaskMem(pidl); }
            }
            if (ReadGeometry(view, list) != geometry)
                throw new InvalidOperationException("读取期间显示参数发生变化，请重试。");
            var frame = Library.Protect(new DesktopFrame(geometry, icons.ToImmutable(), skipped));
            if (images != null)
            {
                int size = view.GetViewModeAndIconSize(out _,out int dip) == 0 && dip > 0 ? dip : 48;
                int pixels=Math.Clamp((int)(size*geometry.Dpi/96),16,256);
                imageInfo?.Invoke(list,pixels);
                var source = new ShellImages(pixels);
                for (int i=0; i<frame.Icons.Length; ++i)
                {
                    var icon = frame.Icons[i];
                    if (icon.Id.Length != 0 && geometry.Primary.Contains(icon.Position))
                        images[icon.Id] = source.Read(handles[i],icon);
                }
            }
            if (prepare != null)
            {
                var targets = prepare(frame);
                if (targets.Count != 0)
                    Apply(view, list, frame, handles, targets);
            }
            return frame;
        }
        finally
        {
            foreach (var ptr in handles) Marshal.FreeCoTaskMem(ptr);
            while (owned.TryPop(out object? rcw)) Marshal.ReleaseComObject(rcw);
        }
    }

    private static void Apply(IFolderView2 view, nint list, DesktopFrame frame, List<nint> handles,
        IReadOnlyDictionary<string, Pixel> targets)
    {
        const uint PositionOnly = 0x80;
        var g = frame.Geometry;
        var items = new List<nint>();
        var points = new List<Point32>();
        var indices=Enumerable.Range(0,frame.Icons.Length)
            .Where(i=>targets.ContainsKey(frame.Icons[i].Id)).ToDictionary(i=>frame.Icons[i].Id);
        foreach (var (id,p) in targets)
        {
            if (!indices.TryGetValue(id,out int i)) continue;
            var original = frame.Icons[i];
            if (!original.IsMovable(g) || !g.WorkArea.Contains(p) || !g.Primary.Contains(p))
                throw new InvalidOperationException("定位请求包含不安全的图标或位置。");
            if (view.GetItemPosition(handles[i], out var now) != 0) continue;
            DesktopIcon fresh;
            try { fresh = Describe(handles[i], g.ToScreen(now.Value)); }
            catch (Exception e) when (e is IOException or COMException or UnauthorizedAccessException) { continue; }
            if (fresh.Kind==IconKind.System)
                throw new InvalidOperationException("图标已变为系统应用，已暂停本批整理。");
            if (fresh.Id != original.Id || !fresh.IsMovable(g)) continue;
            if (fresh.Position != original.Position)
                throw new InvalidOperationException("定位前图标已被移动，已暂停。");
            var target = g.ToView(p);
            items.Add(handles[i]);
            points.Add(new Point32 { X = target.X, Y = target.Y });
        }
        if (items.Count == 0) return;
        // A user can drag a protected icon between the planning and positioning calls.
        // Recheck its slot before giving Explorer the batch, including during undo.
        for (int i=0; i<frame.Icons.Length; i++)
        {
            if (!frame.Icons[i].IsProtected) continue;
            if (view.GetItemPosition(handles[i],out var current)!=0) continue;
            if (points.Any(p=>g.SameSlot(p.Value,current.Value)))
                throw new InvalidOperationException("系统图标位置发生变化，已暂停本批整理。");
        }
        if (ReadGeometry(view, list) != g || g.AutoArrange)
            throw new InvalidOperationException("显示或排列状态改变，未请求定位。");
        int hr = view.SelectAndPositionItems((uint)items.Count, items.ToArray(), points.ToArray(), PositionOnly);
        if (hr != 0) throw new COMException("资源管理器未完成图标定位，已保留恢复记录。", hr);
        // Explorer can finish asynchronously. Stop waiting as soon as the requested
        // view coordinates are visible. LayoutEngine still validates a fresh snapshot.
        long deadline=Environment.TickCount64+450;
        while (Environment.TickCount64<deadline)
        {
            bool ready=true;
            for (int i=0;i<items.Count;i++)
            {
                if (view.GetItemPosition(items[i],out var actual)==0 && actual.Value!=points[i].Value)
                { ready=false; break; }
            }
            if (ready) break;
            Thread.Sleep(15);
        }
    }

    private static DesktopGeometry ReadGeometry(IFolderView2 view, nint list)
    {
        var origin = new Point32();
        var monitor = Native.MonitorFromPoint(default, 1);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !Native.GetMonitorInfo(monitor, ref info) ||
            (info.Flags & 1) == 0 || !Native.ClientToScreen(list, ref origin))
            throw new InvalidOperationException("无法确定主屏范围或桌面坐标原点。");
        Native.GetDpiForMonitor(monitor, 0, out uint dpi, out _);
        view.GetSpacing(out var spacing);
        view.GetCurrentFolderFlags(out var flags);
        int auto = view.GetAutoArrange();
        if (auto is not (0 or 1) || dpi == 0 || spacing.X <= 0 || spacing.Y <= 0)
            throw new InvalidOperationException("无法确认缩放、图标间距或排列状态。");
        return new(info.Monitor.Value, info.Work.Value, origin.Value, spacing.Value,
            dpi, auto == 0 || (flags & 1) != 0, (flags & 4) != 0);
    }

    private static DesktopIcon Describe(nint pidl, Pixel position)
    {
        // Desktop is the Shell namespace root. Identify the desktop item itself.
        Native.SHGetNameFromIDList(pidl, 0x80028000, out string path);
        if (string.IsNullOrEmpty(path)) return new("", position, IconKind.Unverified);
        if (!IconIdentity.IsFilesystemPath(path))
        {
            string label;
            try { Native.SHGetNameFromIDList(pidl, 0, out label); }
            catch (COMException) { label = "系统图标"; }
            return new(IconIdentity.Anonymous(path), position, IconKind.System) { Name = label };
        }
        // Shell parsing paths include the real extension even when Explorer hides it.
        string name = Path.GetFileName(path);
        bool shared = CommonDesktop.Length > 0 &&
            string.Equals(Path.GetDirectoryName(path), CommonDesktop, StringComparison.OrdinalIgnoreCase);
        if (!Native.TryGetIdentity(path, out var info))
            return new(IconIdentity.Anonymous(path), position, IconKind.Unverified)
                { Name = name, FromPublicDesktop = shared };
        string id = IconIdentity.File(path, info.Volume, ((ulong)info.IndexHigh << 32) | info.IndexLow,
            ((ulong)info.CreatedHigh << 32) | info.CreatedLow);
        bool folder = (info.Attributes & (uint)FileAttributes.Directory) != 0;
        if (folder) return new(id, position, IconKind.Folder) { Name = name, FromPublicDesktop = shared };
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".lnk" or ".url" or ".website")
        {
            var kind=SystemShortcuts.Read(pidl);
            return new(id,position,kind,ext) { Name=name, FromPublicDesktop=shared };
        }
        const FileAttributes excluded = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint;
        bool regular = ((FileAttributes)info.Attributes & excluded) == 0 &&
            ext!=".appref-ms";
        return new(id, position, IconKind.File, ext, regular) { Name = name, FromPublicDesktop = shared };
    }

}
