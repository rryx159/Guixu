using DesktopOrganizer.Core;

internal static class ColorTests
{
    private static IconTone? Analyze(Func<int,int,uint> argb,bool link=false)
    {
        var pixels=new byte[32*32*4];
        for (int y=0;y<32;y++)
        for (int x=0;x<32;x++)
            BitConverter.TryWriteBytes(pixels.AsSpan(4*(32*y+x)),argb(x,y));
        return ColorAnalysis.Dominant(pixels,32,32,link);
    }

    private static DesktopFrame Frame(int width,int height, params DesktopIcon[] icons)
    {
        var area=new Bounds(0,0,width,height);
        return new(new(area,area,default,new(100,100),144,false,true),[..icons]);
    }

    public static void Run(Action<string,Func<bool>> test)
    {
        uint[] rgb=[0xffff0020,0xffff8800,0xffffe000,0xff00aa33,0xff3366ff,0xff9b26ff,0xff949494];
        test("七种颜色和黑白灰识别",()=>rgb.Select(c=>Analyze((_,_)=>c)!.Value)
            .SequenceEqual(Enum.GetValues<IconTone>()) &&
            Analyze((_,_)=>0xff000000)==IconTone.Neutral && Analyze((_,_)=>0xffffffff)==IconTone.Neutral);
        test("不计透明背景、阴影和快捷方式箭头",()=>
            Analyze((_,_)=>0x15ff0000)==null &&
            Analyze((x,y)=>x<12 && y>=20 ? rgb[0] : x==17 ? rgb[3] : 0x00ff0000,true)==IconTone.Green);
        test("两侧角落的蓝黄盾牌不改变主色",()=>new[]{0,20}.All(left=>
            Analyze((x,y)=>x>=left && x<left+12 && y>=20 ? rgb[x%2==0 ? 2 : 4] :
                x==15 ? rgb[0] : 0)==IconTone.Red));
        var split=OrganizerSettings.Preset(Split.Columns) with { Mode=SortMode.ByColor };
        var settings=split.Remove(1).SetArea(0,new(0,0,1,1));
        DesktopIcon a=new("a",new(200,0),IconKind.File,".txt"){Name="文件10"};
        DesktopIcon b=new("b",new(100,0),IconKind.File,".lnk"){Name="文件2",FromPublicDesktop=true};
        DesktopIcon c=new("c",new(100,100),IconKind.Folder){Name="文件夹"};
        DesktopIcon sys=new("s",default,IconKind.System);
        var colors=new Dictionary<string,IconTone?> { ["a"]=IconTone.Red,["b"]=IconTone.Red,["c"]=IconTone.Blue };
        LayoutPlan Plan(DesktopFrame f) => ColorPlanner.Plan(f,settings,colors,new Dictionary<string,IconTone>());
        test("蓝色优先、同色按类型上下排，系统图标保留，再次预演不变",()=>
        {
            var f=Frame(300,400,a,b,c,sys);
            var p=Plan(f);
            return p.Rows.Select(r=>r.Icon.Id).SequenceEqual(["c","a","b","s"]) &&
                p.Rows.Select(r=>r.Target).SequenceEqual([new(100,0),new(100,100),new(200,0),default(Pixel)]) &&
                p.Warnings.IsEmpty && !Plan(p.Simulate(f)).Moves.Any();
        });
        test("系统应用忽略手动改色，不参与换位，也不让相邻图标覆盖它",()=>{
            var system=sys with {Extension=".lnk",Name="改过名称",FromPublicDesktop=true};
            var f=Frame(400,400,a,b with {Position=new(20,20)},c,system);
            f=f with {Geometry=f.Geometry with {AlignToGrid=false}};
            var plan=ColorPlanner.Plan(f,settings,colors,new Dictionary<string,IconTone>{{"s",IconTone.Blue}});
            return plan.Rows.Single(r=>r.Icon.Id=="s").Status==Placement.System &&
                !plan.Targets.ContainsKey("s") && !plan.Targets.ContainsKey("b") &&
                plan.Targets.Values.All(p=>!f.Geometry.SameSlot(p,system.Position));
        });
        test("单列换色正常连续排列",()=>
        {
            var p=Plan(Frame(100,400,a with { Position=new(0,0) }, b with { Position=new(0,200) },
                c with { Position=new(0,100) }));
            return p.Warnings.IsEmpty && p.Rows[2].Target==new Pixel(0,200);
        });
        test("现有位置即使不够一整格也不新增位置",()=>
        {
            var p=Plan(Frame(250,100,a,b,c with { Position=default }));
            return p.Rows.Select(r=>r.Target).SequenceEqual([new Pixel(0,0),new(100,0),new(200,0)]) &&
                p.Warnings.IsEmpty;
        });
        test("只选公共桌面快捷方式，保留未选类型与系统图标",()=>
        {
            var p=ColorPlanner.Plan(Frame(300,300,a,b,c,sys),settings with { ColorTypes=[FileCategory.Shortcut] },
                colors,new Dictionary<string,IconTone>());
            return p.Rows.Count(r=>r.Status==Placement.Excluded)==2 && !p.Moves.Any() && p.Rows.Single(r=>r.Icon.Id=="b").Target==b.Position;
        });
        test("未识别的图像保留，手动设置后参与排序",()=>
        {
            var f=Frame(300,300,a,b,c with { Id="d" });
            var p=ColorPlanner.Plan(f,settings,colors,new Dictionary<string,IconTone> { ["d"]=IconTone.Purple,["a"]=IconTone.Neutral });
            return Plan(f).Rows.Last().Status==Placement.Unverified &&
                p.Rows.Select(r=>r.Zone).SequenceEqual(["红","紫","黑白灰"]);
        });
        test("按顺序分七组，关闭全部筛选不移动",()=>
        {
            var f=Frame(800,200,[..Enumerable.Range(0,7).Select(i=>a with { Id=i.ToString(),Position=new(i*100,0) })]);
            var tones=f.Icons.ToDictionary(i=>i.Id,i=>(IconTone?)(6-int.Parse(i.Id)));
            var manual=new Dictionary<string,IconTone>();
            var p=ColorPlanner.Plan(f,settings,tones,manual);
            return p.Rows.Select(r=>r.Zone).SequenceEqual(["蓝","红","橙","黄","绿","紫","黑白灰"]) &&
                p.Rows.Select(r=>r.Target).SequenceEqual(Enumerable.Range(0,7).Select(i=>new Pixel(i*100,0))) &&
                !ColorPlanner.Plan(f,settings with { ColorTypes=[] },tones,manual).Moves.Any();
        });
        test("同色同类型按名称自然排序，手动改蓝后优先，紧跟下一色",()=>
        {
            var d=a with { Id="d",Name="文件2",Position=new(0,100) };
            var p=ColorPlanner.Plan(Frame(300,400,a,b,c,d),settings,colors,
                new Dictionary<string,IconTone>{["d"]=IconTone.Blue,["a"]=IconTone.Blue});
            return p.Rows.Select(r=>r.Icon.Id).SequenceEqual(["d","a","c","b"]) &&
                p.Rows.Select(r=>r.Target).SequenceEqual([new Pixel(0,100),new(100,0),new(100,100),new(200,0)]);
        });
        test("左右各自从蓝色开始，右侧贴边、留空不变，副屏和系统图标不动",()=>
        {
            var f=Frame(1200,600,sys,a,b,c,
                a with {Id="right-red",Position=new(1100,0)},b with {Id="right-blue",Position=new(900,400)},
                c with {Id="other",Position=new(-200,0)});
            var manual=new Dictionary<string,IconTone> {["right-red"]=IconTone.Red,["right-blue"]=IconTone.Blue};
            var plan=ColorPlanner.Plan(f,split,colors,manual);
            return plan.Targets["right-blue"]==new Pixel(1100,0) && plan.Targets["right-red"]==new Pixel(900,400) &&
                plan.Targets["c"]==new Pixel(100,0) && !plan.Targets.ContainsKey("other") && !plan.Targets.ContainsKey("s") &&
                !ColorPlanner.Plan(plan.Simulate(f),split,colors,manual).Moves.Any();
        });
        test("未划分的两侧也不互换，重叠图标跳过",()=>
        {
            var gap=split.SetArea(0,new(0,0,.2,1)).SetArea(1,new(.8,0,1,1));
            var f=Frame(1000,500,a with {Position=new(300,0)}, c with {Position=new(700,0)}, b,sys,
                b with {Id="duplicate",Position=b.Position});
            var p=ColorPlanner.Plan(f,gap,colors,new Dictionary<string,IconTone>{["duplicate"]=IconTone.Green});
            return !p.Moves.Any() && p.Warnings.Length==1;
        });
        test("模拟当前两侧布局，分区内交换且二次整理零移动",()=>
        {
            var layout=split.SetArea(0,new(0,0,.23,1)).SetArea(1,new(.81,0,1,1));
            var f=Frame(2560,1528,[..Enumerable.Range(0,45).Select(i=>a with {Id=i.ToString(),
                Position=i<33 ? new(21+i/10*115,2+i%10*147) : new(2436-(i-33)/10*115,2+(i-33)%10*147)})]);
            f=f with {Geometry=f.Geometry with {Spacing=new(115,147)}};
            var tones=f.Icons.ToDictionary(i=>i.Id,i=>(IconTone?)(int.Parse(i.Id)%7));
            var manual=new Dictionary<string,IconTone>();
            var p=ColorPlanner.Plan(f,layout,tones,manual);
            return p.Moves.Any() && p.Rows.All(r=>(r.Icon.Position.X>2000)==(r.Target.X>2000)) &&
                p.Rows.Select(r=>r.Target).ToHashSet().SetEquals(f.Icons.Select(i=>i.Position)) &&
                !ColorPlanner.Plan(p.Simulate(f),layout,tones,manual).Moves.Any();
        });
        test("颜色修正立即保存，支持恢复自动",()=>
        {
            var path=Path.Combine(Path.GetTempPath(),"Organizer-colors",Guid.NewGuid().ToString("N"));
            new ColorChoices(path).Set("a",IconTone.Orange);
            return new ColorChoices(path).Load()["a"]==IconTone.Orange &&
                new ColorChoices(path).Set("a",null).Count==0 && new ColorChoices(path).Load().Count==0;
        });
        test("读取旧版分区，保存模式和筛选不覆盖旧文件",()=>
        {
            var path=Path.Combine(Path.GetTempPath(),"Organizer-colors",Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            var legacy=Path.Combine(path,"settings-v1.json");
            var value=System.Text.Json.JsonSerializer.Serialize(new { split.Zones,split.Excluded });
            File.WriteAllText(legacy,value);
            var disk=new SettingsStore(path);
            var original=disk.Load();
            disk.Save(settings with { ColorTypes=[FileCategory.Document] });
            var read=new SettingsStore(path).Load();
            return original.Mode==SortMode.ByType && original.ColorTypes.SequenceEqual([FileCategory.Document,FileCategory.Folder]) && read.Mode==SortMode.ByColor &&
                read.ColorTypes.SequenceEqual([FileCategory.Document]) && File.ReadAllText(legacy)==value;
        });
    }
}
