using DesktopOrganizer.Core;

if (args is ["--interrupt-simulation", var run] && Guid.TryParseExact(run, "N", out _))
    return BackupTests.Interrupt(run);

var g = new DesktopGeometry(new(0, 0, 2560, 1600), new(0, 0, 2560, 1528),
    new(-1920, -120), new(115, 147), 144, false, true);
DesktopFrame Frame(params DesktopIcon[] icons) => new(g, [.. icons]);
var a = new DesktopIcon("a", new(21, 2), IconKind.File, ".txt");
var b = new DesktopIcon("b", new(21, 149), IconKind.Folder);
var c = new DesktopIcon("c", new(136, 2), IconKind.File, ".txt");
var start = Frame(a, b);
int passed = 0, failed = 0;

void Test(string name, Func<bool> check)
{
    try
    {
        if (!check()) throw new Exception("结果不符合预期");
        Console.WriteLine($"通过  {name}");
        passed++;
    }
    catch (Exception e)
    {
        Console.Error.WriteLine($"失败  {name}  {e.Message}");
        failed++;
    }
}

Test("主屏左上与右下边界", () => g.Primary.Contains(new(0, 0)) &&
    g.Primary.Contains(new(2559, 1599)) && !g.Primary.Contains(new(2560, 0)) &&
    !g.Primary.Contains(new(1, 1600)) && !g.Primary.Contains(new(-1, 0)) &&
    !g.WorkArea.Contains(new(0, 1528)));
Test("负坐标副屏和高 DPI 下物理坐标往返", () =>
    g.ToScreen(new(1941, 122)) == a.Position && g.ToView(a.Position) == new Pixel(1941, 122));
Test("系统命名空间不能当作本地文件", () =>
    !IconIdentity.IsFilesystemPath("::{00000000-0000-0000-0000-000000000000}") &&
    IconIdentity.IsFilesystemPath(@"C:\Desktop\a.txt") && IconIdentity.IsFilesystemPath(@"\\host\share\b"));
Test("系统、身份不明及副屏图标均保留", () =>
{
    var all = Frame(a, b with { Kind = IconKind.System }, c with { Kind = IconKind.Unverified },
        new DesktopIcon("d", new(-10, 10), IconKind.File));
    var r = new IconTracking(all).Review(all);
    return r.Eligible.SequenceEqual([a]) && r.Reserved.Length == 3;
});
Test("仅枚举顺序变化时不误报", () =>
{
    var r = new IconTracking(start).Review(Frame(b, a));
    return r.Added.IsEmpty && r.Missing.IsEmpty && r.Eligible.Length == 2;
});
Test("新增项保留原位且作为占位项", () =>
{
    var r = new IconTracking(start).Review(Frame(a, b, c));
    return r.Added.SequenceEqual(["c"]) && r.Reserved.SequenceEqual([c]) && r.Eligible.Length == 2;
});
Test("消失项提示并跳过，其他图标仍可用", () =>
{
    var r = new IconTracking(start).Review(Frame(b));
    return r.Missing.SequenceEqual(["a"]) && r.Summary.Contains("消失 1") &&
        r.Eligible.SequenceEqual([b]) && r.BlockReason == null;
});
Test("总数相同也能识别一增一减", () =>
{
    var r = new IconTracking(start).Review(Frame(b, c));
    return r.Added.SequenceEqual(["c"]) && r.Missing.SequenceEqual(["a"]) && r.Eligible.SequenceEqual([b]);
});
Test("同路径换文件后不继承旧身份", () =>
{
    const string path = @"C:\Desktop\a.txt";
    var old = a with { Id = IconIdentity.File(path, 1, 2, 3) };
    var replacement = a with { Id = IconIdentity.File(path, 1, 4, 3) };
    var r = new IconTracking(Frame(old, b)).Review(Frame(replacement, b));
    return r.Reserved.SequenceEqual([replacement]) && r.Eligible.SequenceEqual([b]) &&
        old.Id != IconIdentity.File(path, 1, 2, 4) && old.Id != IconIdentity.File(path, 2, 2, 3);
});
Test("撤销匹配使用保存时的集合和当前坐标", () =>
{
    var now = b with { Position = new(346, 896) };
    var r = new IconTracking(start).Review(Frame(c, now));
    return r.Eligible.SequenceEqual([now]) && r.Reserved.SequenceEqual([c]) && r.Missing.Length == 1;
});
Test("操作期间多次复核不重复计数，消失后重现也不再纳入", () =>
{
    var t = new IconTracking(start);
    t.Review(Frame(b, c));
    t.Review(Frame(b, c));
    var r = t.Review(Frame(a, b, c));
    return r.Added.Length == 1 && r.Missing.Length == 1 && r.Eligible.SequenceEqual([b]);
});
Test("移动到副屏后不再纳入", () =>
{
    var t = new IconTracking(start);
    var r = t.Review(Frame(a with { Position = new(-500, 0) }, b));
    return r.Eligible.SequenceEqual([b]) && r.Missing.IsEmpty && t.Review(start).Eligible.SequenceEqual([b]);
});
Test("单项读取失效不阻断其余项", () =>
{
    var r = new IconTracking(start).Review(Frame(a) with { SkippedDuringRead = 1 });
    return r.Unreadable == 1 && r.BlockReason == null && r.Eligible.SequenceEqual([a]);
});
Test("重复身份不误选", () =>
{
    var r = new IconTracking(start).Review(Frame(a, a, b));
    return r.Eligible.SequenceEqual([b]) && r.Reserved.Length == 2;
});
Test("全部消失与空桌面均不报错", () =>
{
    var r = new IconTracking(start).Review(Frame());
    return r.Missing.Length == 2 && r.BlockReason == null && new IconTracking(Frame()).Review(start).Eligible.IsEmpty;
});
Test("自动排列开启时提示并阻止调整", () =>
{
    var r = new IconTracking(start).Review(start with { Geometry = g with { AutoArrange = true } });
    return r.BlockReason?.Contains("自动排列") == true && r.Eligible.IsEmpty;
});
Test("缩放或网格变化时不用旧坐标", () =>
    new IconTracking(start).Review(start with { Geometry = g with { Dpi = 96 } }).Eligible.IsEmpty &&
    new IconTracking(start).Review(start with { Geometry = g with { AlignToGrid = false } }).Eligible.IsEmpty);
BackupTests.Run(Test);
PlannerTests.Run(Test);
SettingsTests.Run(Test);
ColorTests.Run(Test);
AutoTests.Run(Test);
LibraryTests.Run(Test);
Console.WriteLine($"{passed} 项通过，{failed} 项失败");
return failed == 0 ? 0 : 1;
