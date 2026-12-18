using System.Text.Json;
using DesktopOrganizer.Core;

internal static class PlannerTests
{
    static DesktopIcon Icon(string name, int x, int y, IconKind kind = IconKind.File) =>
        new(name, new(x,y), kind, Path.GetExtension(name)) { Name = name };

    static DesktopFrame Frame(params DesktopIcon[] icons) => new(new(new(0,0,600,400),
        new(0,0,600,300), default, new(100,100), 144, false, true), [..icons]);

    public static void Run(Action<string, Func<bool>> test)
    {
        var planner = new LayoutPlanner(Zone.DocumentsLeft);
        var rules = FileClassifier.Default;
        var doc = Icon("报告.PDF",500,200);
        var img = Icon("Photo.png",0,0);
        var sys = Icon("系统",0,100,IconKind.System);
        test("按真实后缀分类，隐藏的后缀、大小写和多点文件名", () =>
            rules.Classify(doc with { Name = "报告" }) == FileCategory.Document &&
            rules.Classify(Icon("归档.v2.TAR.GZ",0,0)) == FileCategory.Archive &&
            rules.Classify(Icon("图片.jpg.exe",0,0)) == FileCategory.Other);
        test("八种预设分类与文件夹优先", () =>
        {
            var samples = new[] { "d.docx","a.jpg","v.mp4","a.wav","a.zip","a.LNK","f.pdf","README" };
            return samples.Select((name,i) => rules.Classify(Icon(name,0,0,i == 6 ? IconKind.Folder : IconKind.File)))
                .SequenceEqual(Enum.GetValues<FileCategory>());
        });
        test("公共桌面快捷方式不按目标文件归类", () =>
        {
            var shortcut = Icon("文档.pdf.LNK",0,0) with { FromPublicDesktop = true };
            var row = planner.Plan(Frame(shortcut)).Rows.Single();
            return row.Category == FileCategory.Shortcut && row.Target == new Pixel(500,0) && row.Icon.FromPublicDesktop;
        });
        test("自定义后缀增删不影响默认规则", () =>
        {
            var custom = rules.With(" .Py ",FileCategory.Document).Without("pdf");
            return custom.Classify(doc) == FileCategory.Other && rules.Classify(doc) == FileCategory.Document &&
                custom.Classify(Icon("demo.py",0,0)) == FileCategory.Document;
        });
        test("指定后缀分区优先于大类", () =>
        {
            var split = new LayoutPlanner([new Zone("纯文本",new(0,0,0.5,1),[],Extensions:["TXT"]), Zone.DocumentsLeft[1] with { Categories=[FileCategory.Document] }]);
            var result = split.Plan(Frame(doc,Icon("a.txt",400,100)));
            return result.Rows[0].Zone == "纯文本" && result.Rows[1].Icon == doc;
        });
        test("名称自然排序，先向下再向右，跳过系统格", () =>
        {
            var result = planner.Plan(Frame(sys,Icon("文档10.txt",300,0),Icon("文档2.txt",300,100),
                Icon("文档1.txt",300,200),img));
            return result.Rows.Take(3).Select(r => r.Icon.Name).SequenceEqual(["文档1.txt","文档2.txt","文档10.txt"]) &&
                result.Rows.Take(3).Select(r => r.Target).SequenceEqual([new Pixel(0,0),new Pixel(0,200),new Pixel(100,0)]) &&
                result.Rows.Single(r => r.Icon == sys).Target == sys.Position;
        });
        test("已有跨区占位者在新图标之前归位", () =>
        {
            var result = planner.Plan(Frame(doc,img));
            return result.Steps.Length == 2 && result.Steps[0].Single().Icon == img &&
                result.Steps[1].Single().Icon == doc && result.Steps[1].Single().Target == img.Position;
        });
        test("跨区相互占位合并为交换批次", () =>
        {
            var result = planner.Plan(Frame(doc with { Position = new(500,0) },img));
            return result.Steps.Single().Length == 2 && result.Moves.Count() == 2;
        });
        test("同名项目按身份稳定排序，不依赖枚举顺序", () =>
        {
            var other = doc with { Id="different", Position=new(400,0), FromPublicDesktop=true };
            return planner.Plan(Frame(doc,other)).Rows.SequenceEqual(planner.Plan(Frame(other,doc)).Rows);
        });
        test("比例分区和工作区偏移，按现有网格排列不落入任务栏", () =>
        {
            var f = Frame(doc with {Position=new(421,152)},img with {Position=new(21,52)});
            f = f with { Geometry = f.Geometry with { WorkArea = new(0,50,600,350) } };
            return planner.Plan(f).Rows.Select(r=>r.Target).SequenceEqual([new Pixel(21,52),new Pixel(421,52)]);
        });
        test("文档溢出转入其他区，混合后仍按名称排序", () =>
        {
            var all = Enumerable.Range(0,10).Select(i=>Icon($"a{i}.txt",100*(i/3),100*(i%3))).ToList();
            all.Add(Icon("z.jpg",400,200));
            var plan = planner.Plan(Frame([..all]));
            return plan.Rows.Count(r=>r.Overflow)==1 && plan.Rows[9].Target==new Pixel(500,0) &&
                plan.Rows[10].Target==new Pixel(500,100) && plan.Warnings.Length==1;
        });
        test("其他区满后保留原位并重新预留该格", () =>
        {
            var all = Enumerable.Range(0,9).Select(i=>Icon($"b{i}.jpg",300+100*(i/3),100*(i%3))).ToList();
            all.Add(Icon("z.png",0,0));
            all.Add(Icon("a.txt",100,0));
            var frame = Frame([..all]);
            var plan = planner.Plan(frame);
            return plan.Rows.Single(r=>r.Status==Placement.Full).Target == new Pixel(0,0) &&
                plan.Rows[0].Target==new Pixel(0,100) && !planner.Plan(plan.Simulate(frame)).Moves.Any();
        });
        test("副屏、系统项、重复和身份不明项目保护", () =>
        {
            var f = Frame(sys,doc,doc with { Position = new(100,100) },img with {Position=new(-1,0)},
                Icon("unknown",300,0,IconKind.Unverified));
            return !planner.Plan(f).Moves.Any();
        });
        test("空桌面和自动排列警告", () => !planner.Plan(Frame()).Moves.Any() &&
            planner.Plan(Frame(doc) with { Geometry=Frame().Geometry with { AutoArrange = true } }).Warnings.Length==1);
        test("预演名称不会写入备份", () =>
            !JsonSerializer.Serialize(doc with { Name="SecretName.pdf",Id="HASH" }).Contains("SecretName"));
        test("重叠分区拒绝生成计划", () =>
        {
            try
            {
                new LayoutPlanner([Zone.DocumentsLeft[0] with {Area=new(0,0,0.7,1)}, Zone.DocumentsLeft[1]]).Plan(Frame(doc));
                return false;
            }
            catch (ArgumentException) { return true; }
        });
        var selected = OrganizerSettings.Preset(Split.Columns);
        var link=Icon("程序.lnk",0,0) with { FromPublicDesktop=true };
        var folder=Icon("项目",500,100,IconKind.Folder);
        var gap=selected.SetArea(0,new(0,0,1d/3,1)).SetArea(1,new(2d/3,0,1,1));
        test("仅选文档和文件夹，公共快捷方式和图片保持原位且占格",()=>
        {
            var f=Frame(link,img with { Position=new(500,0) },doc,folder with { Position=new(400,100) });
            var p=selected.Planner().Plan(f);
            return p.Moves.Count()==2 && p.Targets[doc.Id]==new Pixel(0,100) &&
                p.Targets[folder.Id]==new Pixel(500,100) && p.Rows.Count(r=>r.Status==Placement.Excluded)==2 &&
                !selected.Planner().Plan(p.Simulate(f)).Moves.Any();
        });
        test("右侧最外列已有正确位置的文件夹不重复移动",()=>
        {
            var plan=selected.Planner().Plan(Frame(img with { Position=new(500,0) },folder));
            return !plan.Moves.Any() && plan.Rows.Single(r=>r.Icon==folder).Status==Placement.InPlace;
        });
        test("手工后缀不能绕开未勾选类型",()=>
            !selected.Suffix(1,"lnk",true).Planner().Plan(Frame(link)).Moves.Any());
        test("开启移出后只处理区内未分配图标，避开分区外已占用的格子",()=>
        {
            var f=Frame(link,sys,img with {Position=new(200,0)});
            var planner=(gap with { MoveOutsiders=true }).Planner();
            var plan=planner.Plan(f);
            return plan.Moves.Single().Status==Placement.MoveOutside &&
                plan.Targets[link.Id]==new Pixel(200,100) && !planner.Plan(plan.Simulate(f)).Moves.Any();
        });
        test("分区外没有空位时不动并提示",()=>
        {
            var plan=(selected with { MoveOutsiders=true }).Planner().Plan(Frame(link));
            return !plan.Moves.Any() && plan.Warnings.Length==1 && plan.Rows.Single().Status==Placement.Full;
        });
        test("仅主动设为其他后才接收未分配类型",()=>
        {
            var f=Frame(link);
            var on=selected.SetFallback(1,true);
            return on.Planner().Plan(f).Targets[link.Id]==new Pixel(500,0) &&
                !on.SetFallback(1,false).Planner().Plan(f).Moves.Any() &&
                !on.Remove(1).Planner().Plan(f).Moves.Any();
        });
        test("文档区放不下时默认不动，开启其他后可溢出",()=>
        {
            var f=Frame([..Enumerable.Range(0,10).Select(i=>Icon($"a{i}.txt",100*(i/3),100*(i%3)))]);
            var off=selected.Planner().Plan(f);
            var on=selected.SetFallback(1,true).Planner().Plan(f);
            return off.Rows.Single(r=>r.Status==Placement.Full).Icon.Id=="a9.txt" && off.Warnings.Length==1 &&
                on.Rows.Count(r=>r.Overflow)==1 && on.Warnings.Length==1;
        });
        test("旧版强制其他区升级为普通分区，保留已选规则，保存后独立加载",()=>
        {
            var dir=Path.Combine(Path.GetTempPath(),"Organizer-v3",Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var legacy=gap.SetFallback(1,true) with { Mode=SortMode.ByColor,ColorTypes=[FileCategory.Folder] };
            var path=Path.Combine(dir,"settings-v2.json");
            File.WriteAllText(path,SettingsStore.Encode(legacy));
            var store=new SettingsStore(dir);
            var migrated=store.Load();
            if (migrated.MoveOutsiders || migrated.Zones.Any(z=>z.IsFallback) || migrated.Mode!=SortMode.ByColor ||
                !migrated.ColorTypes.SequenceEqual([FileCategory.Folder]) || migrated.Planner().Plan(Frame(link)).Moves.Any())
                return false;
            store.Save(migrated.SetFallback(0,true) with {MoveOutsiders=true});
            var again=store.Load();
            return again.MoveOutsiders && again.Zones[0].IsFallback && again.Zones[1].Area==gap.Zones[1].Area &&
                File.ReadAllText(path)==SettingsStore.Encode(legacy);
        });
        test("右侧分区从最外列向左排，保留系统网格和未勾选图标",()=>
        {
            var right=selected.SetArea(0,new(0,0,.23,1)).SetArea(1,new(.81,0,1,1));
            var f=Frame([..Enumerable.Range(0,11).Select(i=>Icon($"文件夹{i}",21+115*(i/10),2+147*(i%10),IconKind.Folder)),
                link with { Position=new(2436,2) }]);
            f=f with { Geometry=new(new(0,0,2560,1600),new(0,0,2560,1528),default,new(115,147),144,false,true) };
            var p=right.Planner().Plan(f);
            return p.Rows[0].Target==new Pixel(2436,149) && p.Rows[8].Target==new Pixel(2436,1325) &&
                p.Rows[9].Target==new Pixel(2321,2) && !p.Targets.ContainsKey(link.Id) &&
                !right.Planner().Plan(p.Simulate(f)).Moves.Any();
        });
        test("关闭对齐时贴右边界，任务栏和工作区偏移不影响",()=>
        {
            var f=Frame(folder,doc);
            f=f with { Geometry=f.Geometry with { WorkArea=new(15,25,590,325), AlignToGrid=false } };
            var p=selected.Planner().Plan(f);
            return p.Rows[0].Target==new Pixel(15,25) && p.Rows[1].Target==new Pixel(490,25);
        });
        var rightOnly=selected.Assign(0,FileCategory.Document,false).Assign(1,FileCategory.Document,true);
        test("右移同时左侧按原顺序向上、向左补位，跳过系统项和右侧未选图标",()=>
        {
            var first=Icon("z.lnk",0,200);
            var second=Icon("a.lnk",200,100);
            var keep=Icon("右侧.lnk",400,0);
            var f=Frame(second,keep,sys,first,doc with {Position=default});
            var p=rightOnly.Planner().Plan(f);
            var after=p.Simulate(f);
            return p.Targets[first.Id]==default && p.Targets[second.Id]==new Pixel(0,200) &&
                p.Targets[doc.Id]==new Pixel(500,0) && p.Targets.Count==3 &&
                p.Rows.Count(r=>r.Status==Placement.CompactLeft)==2 &&
                p.Moves.Select(r=>r.Icon.Id).SequenceEqual([doc.Id,first.Id,second.Id]) &&
                !rightOnly.Planner().Plan(after).Moves.Any();
        });
        test("已完成右侧归位也能单独补左侧旧空位，关闭后恢复不动",()=>
        {
            var f=Frame(link with {Position=new(200,0)},sys,doc with {Position=new(500,0)});
            var enabled=rightOnly.Planner().Plan(f);
            var disabled=(rightOnly with {CompactLeft=false}).Planner().Plan(f);
            return enabled.Moves.Single().Status==Placement.CompactLeft && enabled.Targets[link.Id]==default &&
                !disabled.Moves.Any();
        });
        test("左侧补位保留系统、身份不明、重复身份和副屏原位",()=>
        {
            var f=Frame(sys,Icon("未知",0,0,IconKind.Unverified),img,img with {Position=new(100,0)},
                link with {Position=new(200,0)},Icon("副屏",-100,0));
            var p=rightOnly.Planner().Plan(f);
            return p.Moves.Single().Icon.Id==link.Id && p.Targets[link.Id]==new Pixel(0,200);
        });
        test("左侧补位不占用已分配类型的空分区",()=>
        {
            var f=Frame(link with {Position=new(200,200)});
            return gap.Planner().Plan(f).Targets[link.Id]==new Pixel(200,0);
        });
        test("300 组混合桌面，目标唯一、顺序无冲突、重复整理零移动", () =>
        {
            var random = new Random(123);
            for (int n = 0; n < 300; n++)
            {
                var indices = Enumerable.Range(0,18).OrderBy(_ => random.Next()).Take(random.Next(1,19));
                var f = Frame([..indices.Select((p,i) => Icon($"f{i}." + (random.Next(3)==0?"txt":"png"),
                    p/3*100,p%3*100,random.Next(8)==0?IconKind.System:IconKind.File))]);
                var plan = planner.Plan(f);
                if (plan.Rows.Select(r=>r.Target).Distinct().Count() != f.Icons.Length ||
                    planner.Plan(plan.Simulate(f)).Moves.Any()) return false;
                var used = f.Icons.Select(i => i.Position).ToHashSet();
                foreach (var batch in plan.Steps)
                {
                    foreach (var r in batch) used.Remove(r.Icon.Position);
                    foreach (var r in batch) if (!used.Add(r.Target)) return false;
                }
            }
            return true;
        });
    }
}
