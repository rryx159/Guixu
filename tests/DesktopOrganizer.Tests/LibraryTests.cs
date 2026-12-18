using DesktopOrganizer.Core;
using System.Text.Json;
using System.Security.Cryptography;

internal static class LibraryTests
{
    public static void Run(Action<string,Func<bool>> test)
    {
        string Temp()=>Path.Combine(Path.GetTempPath(),"Guixu-tests",Guid.NewGuid().ToString("N"));
        var work=new Bounds(0,0,1920,1080);
        var g=new DesktopGeometry(work,work,default,new(100,100),144,false,true);
        var a=new DesktopIcon("a",new(0,0),IconKind.File,".txt"){Name="秘密文档"};
        var b=new DesktopIcon("b",new(100,0),IconKind.File,".lnk");
        var sys=new DesktopIcon("sys",new(200,0),IconKind.System);
        var frame=new DesktopFrame(g,[a,b,sys]);
        bool Refuses(Action act)
        {
            try { act(); return false; }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or InvalidDataException or JsonException)
            { return true; }
        }

        test("单条旧备份可直接升级五次撤销",()=>{
            var root=Temp();
            Directory.CreateDirectory(root);
            var data=JsonSerializer.SerializeToElement(new {Last=new {Created=DateTimeOffset.Now,Before=frame,
                Targets=new Dictionary<string,Pixel>{{"a",new(300,0)}}},Pending=(object?)null,Undoing=false});
            var envelope=new {Version=1,Hash=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data))),Data=data};
            File.WriteAllBytes(Path.Combine(root,"layout-v1.json"),JsonSerializer.SerializeToUtf8Bytes(envelope));
            return new LayoutStore(root).Load().UndoCount==1;
        });
        test("固定名单持久化，两种模式、补位、收纳、移出及自动规划都避开它",()=>{
            var root=Temp();
            var lib=new LayoutLibrary(root);
            lib.SetPins(lib.Pins(),lib.Pins().Add("a"));
            var f=new LayoutLibrary(root).Protect(frame);
            var settings=OrganizerSettings.Preset(Split.Columns).Assign(0,FileCategory.Shortcut,true);
            var auto=AutoPartitioner.Generate(f,settings,Enum.GetValues<FileCategory>());
            LayoutPlan[] plans=[settings.Planner().Plan(f),settings.SetFallback(1,true).Planner().Plan(f),
                (settings with {MoveOutsiders=true}).Planner().Plan(f),auto.Preview,
                ColorPlanner.Plan(f,settings,new Dictionary<string,IconTone?>{{"b",IconTone.Red}},
                    new Dictionary<string,IconTone>{{"a",IconTone.Blue}})];
            lib.SetPins(lib.Pins(),lib.Pins().Clear());
            return auto.Loads.Sum(l=>l.Count)==1 && plans.All(p=>p.Rows.Single(r=>r.Icon.Id=="a").Status==Placement.Pinned &&
                p.Targets.Values.All(t=>!g.SameSlot(a.Position,t))) && !lib.Protect(frame).Icons[0].IsPinned;
        });
        test("固定名单过期或损坏不会按空名单继续",()=>{
            var root=Temp();
            var lib=new LayoutLibrary(root);
            var old=lib.Pins();
            lib.SetPins(old,old.Add("a"));
            if (!Refuses(()=>lib.SetPins(old,old.Add("b")))) return false;
            File.WriteAllText(Path.Combine(root,"pins-v1.json"),"{}");
            return Refuses(()=>lib.Protect(frame));
        });
        test("命名存档支持多套、同名保护和单独删除，不记录文件名",()=>{
            var root=Temp();
            var lib=new LayoutLibrary(root);
            var first=lib.Capture("  工作  ",frame);
            var second=lib.Capture("游戏",frame);
            if (lib.All().Length!=2 || !Refuses(()=>lib.Capture("工作",frame)) ||
                !Refuses(()=>lib.Capture(" ",frame)) || !Refuses(()=>lib.Capture("异常",frame with {SkippedDuringRead=1}))) return false;
            var json=File.ReadAllText(Path.Combine(root,"archives-v1.json"));
            lib.Remove(first);
            return lib.All().Single().Name==second.Name && !json.Contains("\"Name\":\"秘密") &&
                !json.Contains("\"Extension\"") && Refuses(()=>lib.Remove(first));
        });
        test("存档恢复避开新增图标和连锁占位，显示变化时保留存档",()=>{
            var lib=new LayoutLibrary(Temp());
            var item=lib.Capture("游戏",frame);
            var now=new DesktopFrame(g,[a with {Position=b.Position},b with {Position=new(300,0)},sys,
                new("extra",a.Position,IconKind.Folder)]);
            var p=item.Preview(now);
            var resize=item.Preview(now with {Geometry=g with {Dpi=96}});
            return p.Blocked==2 && p.Added==1 && p.Targets.Count==0 && resize.Warning!=null &&
                resize.Targets.Count==0 && lib.All().Length==1;
        });
    }
}
