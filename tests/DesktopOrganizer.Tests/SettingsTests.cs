using DesktopOrganizer.Core;

internal static class SettingsTests
{
    private static bool Invalid(Action action)
    {
        try { action(); return false; } catch (ArgumentException) { return true; }
    }

    public static void Run(Action<string,Func<bool>> test)
    {
        var preset = OrganizerSettings.Preset(Split.Columns);
        var four = OrganizerSettings.Preset(Split.Four);
        test("分区预设覆盖工作区且无重叠", () => Enum.GetValues<Split>().All(split =>
        {
            var config = OrganizerSettings.Preset(split);
            config.Planner();
            return config.Zones.Count(z => z.IsFallback) == 0 &&
                config.Zones.Sum(z => (z.Area.Right-z.Area.Left)*(z.Area.Bottom-z.Area.Top)) == 1;
        }));
        test("满屏框选创建分区，保留原规则", () =>
        {
            var created = preset.Add(new(.0,.0,.5,.25));
            created.Planner();
            return created.Zones.Length == 3 && created.Zones[0].Area.Top == .25 &&
                created.Zones[0].Categories.Contains(FileCategory.Document);
        });
        test("框选跨区、移动重叠、越界和过小都被拒绝", () =>
            Invalid(() => preset.Add(new(.4,.2,.6,.8))) &&
            Invalid(() => preset.SetArea(0,new(.2,0,.8,1))) &&
            Invalid(() => preset.SetArea(0,new(-.1,0,.4,1))) &&
            Invalid(() => preset.SetArea(0,new(0,0,.01,.9))));
        test("空白处新建并删除，不影响原区", () =>
        {
            var smaller = preset.SetArea(0,new(0,0,.4,1));
            return smaller.Add(new(.4,0,.5,1)).Remove(2).Zones.SequenceEqual(smaller.Zones);
        });
        test("其他区可关闭或删除，最后一个普通分区保留", () =>
            preset.SetFallback(1,true).Remove(1).Zones.Length==1 &&
            !preset.SetFallback(0,true).SetFallback(0,false).Zones.Any(z=>z.IsFallback) &&
            Invalid(() => preset.Remove(1).Remove(0)));
        test("类型可转移但不能重复分配", () =>
        {
            var changed = four.Assign(0,FileCategory.Image,true);
            return changed.Zones.Count(z => z.Categories.Contains(FileCategory.Image)) == 1 &&
                changed.Zones[0].Categories.Contains(FileCategory.Image) &&
                !changed.Zones[1].Categories.Contains(FileCategory.Image);
        });
        var file = new DesktopIcon("a",new(100,100),IconKind.File,".txt") { Name = "示例.txt" };
        var frame = new DesktopFrame(new(new(0,0,1200,800),new(0,0,1200,760),default,new(100,100),144,false,true),[file]);
        string ZoneOf(OrganizerSettings settings) => settings.Planner().Plan(frame).Rows.Single().Zone;
        test("移除内置后缀保留原位，重新添加后恢复", () =>
        {
            var removed = preset.Suffix(0,"TXT",false);
            return ZoneOf(removed) == "保留原位" && !removed.Suffixes(0).Contains(".txt") &&
                   ZoneOf(removed.Suffix(0,".TXT",true)) == "文档区";
        });
        test("手动后缀优先且只有一个分区生效", () =>
        {
            var moved = four.Suffix(1,"TXT",true).Suffix(2,".txt",true);
            return moved.Zones.Count(z=>z.Extensions.Contains(".txt"))==1 &&
                !moved.Suffixes(0).Contains(".txt") && ZoneOf(moved) == "快捷方式区";
        });
        test("保存后重开，分区比例、类型和后缀一致，拒绝非法覆盖", () =>
        {
            var dir = Path.Combine(Path.GetTempPath(),"Organizer-settings",Guid.NewGuid().ToString("N"));
            var disk = new SettingsStore(dir);
            var config = four.Suffix(1,".txt",true).Suffix(0,".pdf",false)
                .Assign(2,FileCategory.Audio,true).SetArea(0,new(.1,0,.45,.35));
            disk.Save(config);
            var bad = config with { Zones = config.Zones.SetItem(3,config.Zones[0]) };
            if (!Invalid(() => disk.Save(bad))) return false;
            var again = new SettingsStore(dir).Load();
            return SettingsStore.Encode(again)==SettingsStore.Encode(config) && ZoneOf(again) == "图片区";
        });
        test("不允许重复名称或含斜杠的后缀", () =>
            Invalid(() => (preset with { Zones=preset.Zones.SetItem(0,preset.Zones[0] with { Name="文件夹区" }) }).Planner()) &&
            Invalid(() => preset.Suffix(0,"a/b",true)));
    }
}
