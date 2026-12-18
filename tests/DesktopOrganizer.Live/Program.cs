using System.Diagnostics;
using System.IO;
using System.Text;
using DesktopOrganizer.Core;
using DesktopOrganizer.Windows;

namespace DesktopOrganizer.Live;

internal static class LiveTest
{
    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args is ["--overlay-check"]) return WindowCheck.CheckOverlay();
        if (args is ["--window-check"]) return WindowCheck.Run();
        if (args is ["--quick-check"]) return WindowCheck.CheckQuick();
        if (args is ["--system-check"])
        {
            var reader=new ShellDesktop();
            var before=reader.Read();
            var scene=reader.ReadImages();
            var pinned=before.PrimaryIcons.Where(i=>i.Kind==IconKind.System).ToArray();
            var options=new SettingsStore(Program.StoragePath).Load();
            var all=Enum.GetValues<FileCategory>();
            var colors=scene.Pictures.ToDictionary(p=>p.Key,p=>p.Value.Detected);
            var manual=pinned.ToDictionary(i=>i.Id,i=>IconTone.Blue);
            var settings=options with {ColorTypes=[..all],Mode=SortMode.ByType};
            var plans=new[] {
                settings.Planner().Plan(before),
                (settings with {CompactLeft=true,MoveOutsiders=true}).Planner().Plan(before),
                settings.SetFallback(0,true).Planner().Plan(before),
                AutoPartitioner.Generate(before,settings,all).Preview,
                ColorPlanner.Plan(scene.Frame,settings,colors,manual)
            };
            var g=before.Geometry;
            var after=reader.Read();
            int same=before.Icons.Intersect(after.Icons).Intersect(scene.Frame.Icons).Count();
            bool ok=plans.All(p=>pinned.All(i=>p.Rows.Any(r=>r.Icon==i && r.Status==Placement.System && !r.Moves)
                && p.Targets.Values.All(t=>!g.SameSlot(i.Position,t))));
            Console.WriteLine($"固定 {pinned.Length} 个，"+string.Join("、",pinned.Select(i=>i.Name)));
            Console.WriteLine($"可整理的普通快捷方式 {before.PrimaryIcons.Count(i=>i.IsMovable(g) && FileClassifier.Default.Classify(i)==FileCategory.Shortcut)} 个，待确认 {before.PrimaryIcons.Count(i=>i.Kind==IconKind.Unverified)} 个。");
            Console.WriteLine($"五种预演均未移动或占用系统图标位置 {ok}，三次读取相同 {same}/{before.Icons.Length}。");
            return ok && same==before.Icons.Length && same==scene.Frame.Icons.Length && same==after.Icons.Length ? 0 : 1;
        }
        if (args is ["--auto-check"])
        {
            var reader=new ShellDesktop();
            var before=reader.Read();
            var source=new SettingsStore(Program.StoragePath).Load() with { Mode=SortMode.ByType };
            var selected=source.Zones.SelectMany(z=>z.Categories).Distinct().ToArray();
            bool ok=true;
            foreach (var option in new[]{"默认","保留分组","全部类型"})
            {
                var timer=Stopwatch.StartNew();
                var proposal=AutoPartitioner.Generate(before,source,
                    option=="全部类型" ? Enum.GetValues<FileCategory>() : selected, option=="保留分组");
                var plan=proposal.Preview;
                timer.Stop();
                var again=proposal.Settings.Planner().Plan(plan.Simulate(before));
                Console.WriteLine($"{option}，{timer.ElapsedMilliseconds} 毫秒，预计移动 {plan.Targets.Count}，其中左侧补位 {plan.Moves.Count(r=>r.Status==Placement.CompactLeft)}，放不下 {plan.Rows.Count(r=>r.Status==Placement.Full)}，模拟再次整理移动 {again.Targets.Count}。");
                Console.WriteLine(string.Join("，",proposal.Loads.Select(z=>$"{z.Name} {z.Count}/{z.Capacity}")));
                ok &= again.Targets.Count==0 && plan.Moves.All(r=>r.Icon.IsMovable(before.Geometry));
            }
            var after=reader.Read();
            int same=before.Icons.Intersect(after.Icons).Count();
            Console.WriteLine($"检查前后身份和位置相同 {same}/{before.Icons.Length}。");
            return ok && same==before.Icons.Length && same==after.Icons.Length ? 0 : 1;
        }
        if (args is ["--region-check"])
        {
            var reader=new ShellDesktop();
            var initial=reader.Read();
            var store=new SettingsStore(Program.StoragePath);
            var settings=store.Load();
            var choices=store.Choices.Load();
            var scene=reader.ReadImages();
            var detected=scene.Pictures.ToDictionary(p=>p.Key,p=>p.Value.Detected);
            var work=initial.Geometry.WorkArea;
            var zones=settings.Zones.Select(z=>z.Area.Resolve(work)).ToArray();
            int Region(Pixel point) => Array.FindIndex(zones,z=>z.Contains(point));
            bool Check(string name,DesktopFrame frame)
            {
                var plan=ColorPlanner.Plan(frame,settings,detected,choices);
                var simulated=plan.Simulate(frame);
                int next=ColorPlanner.Plan(simulated,settings,detected,choices).Targets.Count;
                int crossed=plan.Moves.Count(r=>Region(r.Target)!=Region(r.Icon.Position));
                var positions=frame.Icons.Select(i=>i.Position).ToHashSet();
                bool kept=positions.SetEquals(simulated.Icons.Select(i=>i.Position));
                Console.WriteLine($"{name}，预计换位 {plan.Targets.Count}，跨区 {crossed}，原位置集合保留 {kept}，再次整理 {next}。");
                return crossed==0 && kept && next==0;
            }
            bool ok=Check("当前桌面",scene.Frame);
            var saved=new LayoutStore(Program.StoragePath).Load().Restorable;
            if (saved!=null && saved.Before.Geometry==initial.Geometry)
            {
                var old=saved.Before.Icons.Where(i=>saved.Targets.ContainsKey(i.Id)).ToDictionary(i=>i.Id,i=>i.Position);
                int match=scene.Frame.Icons.Count(i=>saved.Targets.TryGetValue(i.Id,out var target) && target==i.Position);
                var prior=scene.Frame with { Icons=[..scene.Frame.Icons.Select(i=>old.TryGetValue(i.Id,out var p) ? i with { Position=p } : i)] };
                var right=zones.MaxBy(z=>z.Left);
                Console.WriteLine($"备份中目标位置与当前一致 {match}/{old.Count}，右侧分区当前 {scene.Frame.Icons.Count(i=>right.Contains(i.Position))}，模拟恢复后 {prior.Icons.Count(i=>right.Contains(i.Position))}。");
                ok &= Check("仅在内存中恢复旧布局后",prior);
            }
            var after=reader.Read();
            int equal=initial.Icons.Intersect(after.Icons).Count();
            Console.WriteLine($"检查前后相同 {equal}/{initial.Icons.Length}");
            return ok && equal==initial.Icons.Length && equal==after.Icons.Length ? 0 : 1;
        }
        if (args is ["--compact-check"])
        {
            var reader=new ShellDesktop();
            var before=reader.Read();
            var loaded=new SettingsStore(Program.StoragePath).Load();
            var planner=(loaded with {CompactLeft=true}).Planner();
            var plan=planner.Plan(before);
            var simulated=plan.Simulate(before);
            var second=planner.Plan(simulated);
            var noCompact=(loaded with {CompactLeft=false}).Planner().Plan(before);
            var after=reader.Read();
            int count=plan.Moves.Count(r=>r.Status==Placement.CompactLeft);
            int same=before.Icons.Intersect(after.Icons).Count();
            Console.WriteLine($"开启补位预计移动 {plan.Targets.Count}，其中左侧补位 {count}，关闭后预计移动 {noCompact.Targets.Count}。");
            Console.WriteLine($"模拟再次整理移动 {second.Targets.Count}，桌面前后相同 {same}/{before.Icons.Length}。");
            return second.Targets.Count==0 && same==before.Icons.Length && same==after.Icons.Length &&
                plan.Moves.All(r=>r.Icon.IsMovable(before.Geometry)) &&
                simulated.PrimaryIcons.Select(i=>i.Position).Distinct().Count()==before.PrimaryIcons.Count() ? 0 : 1;
        }
        if (args is ["--rules-check"])
        {
            var reader=new ShellDesktop();
            var before=reader.Read();
            var loaded=new SettingsStore(Program.StoragePath).Load();
            var selected=loaded with {
                MoveOutsiders=false, CompactLeft=false,
                Zones=[..loaded.Zones.Select(z=>z with { Categories=[], IsFallback=false })]
            };
            selected=selected.Assign(0,FileCategory.Document,true)
                .Assign(selected.Zones.Length-1,FileCategory.Folder,true);
            var typePlan=selected.Planner().Plan(before);
            var scene=reader.ReadImages();
            var colors=selected with { Mode=SortMode.ByColor, ColorTypes=[FileCategory.Document,FileCategory.Folder] };
            var detected=scene.Pictures.ToDictionary(x=>x.Key,x=>x.Value.Detected);
            var colorPlan=ColorPlanner.Plan(scene.Frame,colors,detected,new Dictionary<string,IconTone>());
            var after=reader.Read();
            Console.WriteLine($"分区 {loaded.Zones.Length}，收纳其他 {loaded.Zones.Any(z=>z.IsFallback)}，移出 {loaded.MoveOutsiders}");
            foreach (var plan in new[] { typePlan,colorPlan })
            {
                var allowed=plan.Moves.All(r=>r.Category is FileCategory.Document or FileCategory.Folder);
                Console.WriteLine($"预计移动 {plan.Moves.Count()}，其中快捷方式 {plan.Moves.Count(r=>r.Category==FileCategory.Shortcut)}，受保护的快捷方式 {plan.Rows.Count(r=>r.Category==FileCategory.Shortcut && !r.Moves)}");
                if (!allowed) return 1;
            }
            var equal=before.Icons.Intersect(after.Icons).Count();
            Console.WriteLine($"图标位置和身份不变 {equal}/{before.Icons.Length}");
            return equal==before.Icons.Length && equal==after.Icons.Length ? 0 : 1;
        }
        if (args is ["--color-check"])
        {
            var reader = new ShellDesktop();
            var initial = reader.Read();
            var scene = SettingsWindow.Sta(reader.ReadImages).GetAwaiter().GetResult();
            foreach (var picture in scene.Pictures.Values)
            {
                if (picture.Image is not { } bitmap) continue;
                if (!bitmap.IsFrozen || bitmap.PixelWidth < 1) throw new InvalidOperationException("图像不能用于预演。");
            }
            var detected = scene.Pictures.ToDictionary(p=>p.Key,p=>p.Value.Detected);
            var settings = OrganizerSettings.Preset(Split.Columns) with { Mode=SortMode.ByColor };
            var plan = ColorPlanner.Plan(scene.Frame,settings,detected,new Dictionary<string,IconTone>());
            var simulated = ColorPlanner.Plan(plan.Simulate(scene.Frame),settings,detected,new Dictionary<string,IconTone>());
            var after = reader.Read();
            var included=plan.Rows.Where(r=>r.Status is Placement.InPlace or Placement.Reorder).ToArray();
            Console.WriteLine($"主屏 {scene.Frame.PrimaryIcons.Count()}，取得图像 {scene.Pictures.Count(p=>p.Value.Image!=null)}，可分类 {included.Length}");
            foreach (var g in included.GroupBy(r=>r.Zone)) Console.WriteLine($"{g.Key} {g.Count()}");
            Console.WriteLine($"预演移动 {plan.Targets.Count}，模拟第二次 {simulated.Targets.Count}，预演提示 {string.Join(" ",plan.Warnings)}");
            var equal=initial.Icons.Intersect(after.Icons).Count();
            Console.WriteLine($"检查前后相同 {equal}/{initial.Icons.Length}");
            return equal==initial.Icons.Length && equal==after.Icons.Length && simulated.Targets.Count==0 ? 0 : 1;
        }
        Console.WriteLine("请指定检查方式，例如 --window-check 或 --quick-check。");
        return 2;
    }
}
