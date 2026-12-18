using DesktopOrganizer.Core;
using static DesktopOrganizer.Core.FileCategory;

internal static class AutoTests
{
    public static void Run(Action<string,Func<bool>> test)
    {
        var geometry=new DesktopGeometry(new(0,0,2560,1600),new(0,0,2560,1528),default,new(115,147),144,false,true);
        DesktopIcon Item(int i,string suffix=".txt") => new(i.ToString(),new(21+115*(i/10),2+147*(i%10)),
            suffix=="" ? IconKind.Folder : IconKind.File,suffix){Name="项目"+i};
        var frame=new DesktopFrame(geometry,[..Enumerable.Range(0,33).Select(i=>Item(i,i<30 ? ".txt" : ""))]);
        var settings=OrganizerSettings.Preset(Split.Columns) with { CompactLeft=false };
        FileCategory[] both=[Document,Folder];
        static double Area(Zone zone) => (zone.Area.Right-zone.Area.Left)*(zone.Area.Bottom-zone.Area.Top);
        static bool Rejected(Action action)
        {
            try { action(); return false; }
            catch (ArgumentException) { return true; }
        }

        test("系统应用不参与分区、后缀、收纳、移出、补位及自动规划",()=>{
            var pinned=Item(5,".lnk") with {Kind=IconKind.System,Name="工具",FromPublicDesktop=true};
            var f=frame with {Icons=[..frame.Icons.Where(i=>i.Id!="5"),pinned,Item(40,".lnk")]};
            var custom=settings.Assign(1,Shortcut,true).Suffix(0,"lnk",true);
            var all=AutoPartitioner.Generate(f,custom,Enum.GetValues<FileCategory>());
            return all.Loads.Sum(z=>z.Count)==f.Icons.Length-1 &&
                new[]{settings with {CompactLeft=true}, settings with {MoveOutsiders=true},settings.SetFallback(1,true),
                    custom,all.Settings}.All(s=>{
                        var plan=s.Planner().Plan(f);
                        return plan.Rows.Single(r=>r.Icon==pinned).Status==Placement.System &&
                            !plan.Targets.ContainsKey(pinned.Id) &&
                            plan.Targets.Values.All(p=>!geometry.SameSlot(p,pinned.Position));
                    });
        });
        test("自动规划按数量加权，左右贴边且保留中间空白",()=>{
            var p=AutoPartitioner.Generate(frame,settings,both);
            var z=p.Settings.Zones;
            return p.Loads.Select(l=>l.Count).SequenceEqual([30,3]) && p.Loads.All(l=>l.Count<=l.Capacity) &&
                z[0].Area.Left==0 && z[1].Area.Right==1 && z[0].Area.Right<z[1].Area.Left && Area(z[0])>5*Area(z[1]);
        });
        test("自动规划铺满工作区，八类不重叠，空类别预留位置",()=>{
            var p=AutoPartitioner.Generate(frame,settings,Enum.GetValues<FileCategory>(),fillScreen:true);
            return p.Loads.Count(l=>l.Count==0 && l.Capacity>0)==6 &&
                Math.Abs(p.Settings.Zones.Sum(Area)-1)<1e-8 && p.Preview.Warnings.IsEmpty;
        });
        test("自动规划保持多类型组、扩展名及用户开关，也可拆分",()=>{
            var s=settings.Assign(1,Image,true).Suffix(0,".pdf",false).Suffix(1,".md",true) with {AnimateMoves=false};
            var f=frame with {Icons=[..frame.Icons,Item(33,".pdf"),Item(34,".jpg"),Item(35,".md")]};
            var p=AutoPartitioner.Generate(f,s,[],keepGroups:true);
            var split=AutoPartitioner.Generate(f,s,[Document,Image,Folder]);
            return p.Loads.Select(x=>x.Count).SequenceEqual([30,5]) && !p.Settings.AnimateMoves &&
                !p.Settings.CompactLeft && p.Preview.Rows.Single(r=>r.Icon.Id=="33").Status==Placement.Excluded &&
                split.Settings.Zones.Single(z=>z.Extensions.Contains(".md")).Name==s.Zones[1].Name &&
                split.Loads.Sum(x=>x.Count)==35 && split.Settings.Zones.All(z=>z.Categories.Length<=1);
        });
        test("自动规划只在原有其他区启用时收纳未勾选类型",()=>{
            var p=AutoPartitioner.Generate(frame,settings.SetFallback(1,true),[Document]);
            return p.Settings.Zones.Single(z=>z.IsFallback).Categories.IsEmpty && p.Loads[1].Count==3 &&
                AutoPartitioner.Generate(frame,settings,[Document]).Loads.Single().Count==30;
        });
        test("自动规划避让固定项、重复身份、系统和副屏，正确处理 150% 网格偏移",()=>{
            var f=frame with { Icons=[..frame.Icons,Item(40,".lnk"),Item(41) with { Kind=IconKind.System },
                Item(42) with { Position=new(-5,2) }, Item(43),Item(44) with {Id="43"}] };
            var p=AutoPartitioner.Generate(f,settings,both);
            return p.Loads.Sum(l=>l.Count)==33 && p.Preview.Rows.Where(r=>int.Parse(r.Icon.Id)>=40).All(r=>!r.Moves) &&
                p.Preview.Moves.All(r=>r.Target.X%115==21 && r.Target.Y%147==2 &&
                    p.Settings.Zones.Single(z=>z.Name==r.Zone).Area.Resolve(geometry.WorkArea).Contains(r.Target)) &&
                p.Settings.Planner().Plan(p.Preview.Simulate(f)).Targets.Count==0;
        });
        test("自动规划占满网格仍可交换，保留未参与者的格子",()=>{
            var f=new DesktopFrame(geometry with { WorkArea=new(0,0,400,100),Spacing=new(100,100) },
                [Item(0,"") with {Position=new(0,0)},Item(1,".lnk") with {Position=new(100,0)},
                 Item(2) with {Position=new(200,0)},Item(3) with {Position=new(300,0)}]);
            var p=AutoPartitioner.Generate(f,settings,both);
            return p.Loads.Sum(l=>l.Capacity)==3 && p.Preview.Warnings.IsEmpty &&
                p.Preview.Targets["0"]==new Pixel(300,0) && !p.Preview.Targets.ContainsKey("1");
        });
        test("自动规划容量不足保留原位并提示，太小无法分区时拒绝",()=>{
            var f=frame with { Geometry=geometry with { WorkArea=new(0,0,200,100),Spacing=new(100,100),AlignToGrid=false } };
            var p=AutoPartitioner.Generate(f,settings,both);
            return p.Preview.Rows.Count(r=>r.Status==Placement.Full && !r.Moves)>=31 && !p.Preview.Warnings.IsEmpty &&
                Rejected(()=>AutoPartitioner.Generate(f,settings,[Document,Folder,Image]));
        });
        test("自动规划没有选择或没有匹配时不生成空方案",()=>
            Rejected(()=>AutoPartitioner.Generate(frame,settings,[])) &&
            Rejected(()=>AutoPartitioner.Generate(frame,settings,[Image])) &&
            Rejected(()=>AutoPartitioner.Generate(frame with {Icons=[]},settings,both)));
        test("自动规划未对齐网格时从右边缘计算被占位置",()=>{
            var f=new DesktopFrame(geometry with { WorkArea=new(0,0,450,100),Spacing=new(100,100),AlignToGrid=false },
                [Item(0,"") with {Position=new(0,0)}, Item(1,".lnk") with {Position=new(250,0)},
                 Item(2,"") with {Position=new(100,0)}]);
            var p=AutoPartitioner.Generate(f,settings,[Folder]);
            return p.Loads[0].Capacity>=2 && p.Preview.Warnings.IsEmpty &&
                p.Preview.Rows.All(r=>r.Icon.Id=="1" ? !r.Moves : Math.Abs(r.Target.X-250)>=100);
        });
        test("自动规划超宽主屏上的所有分区覆盖可用面积",()=>{
            var f=frame with {Geometry=geometry with {Primary=new(0,0,7680,4320),WorkArea=new(0,64,7680,4320)}};
            var p=AutoPartitioner.Generate(f,settings,Enum.GetValues<FileCategory>(),fillScreen:true);
            return Math.Abs(p.Settings.Zones.Sum(Area)-1)<1e-8 && p.Loads.All(l=>l.Count<=l.Capacity);
        });
        test("自动规划结果不受读取顺序影响，保存后重新加载一致",()=>{
            var p=AutoPartitioner.Generate(frame,settings,both);
            var reverse=AutoPartitioner.Generate(frame with {Icons=[..frame.Icons.Reverse()]},settings,both.Reverse());
            var store=new SettingsStore(Path.Combine(Path.GetTempPath(),"Organizer-auto",Guid.NewGuid().ToString("N")));
            store.Save(p.Settings);
            return SettingsStore.Encode(store.Load())==SettingsStore.Encode(reverse.Settings);
        });
    }
}
