using System.Diagnostics;
using DesktopOrganizer.Core;

internal static class BackupTests
{
    private static readonly DesktopGeometry G = new(new(0,0,1920,1080), new(0,0,1920,1040),
        new(-1920,0), new(100,100), 144, false, true);
    private static readonly DesktopIcon A = new("a", new(10,10), IconKind.File);
    private static readonly DesktopIcon B = new("b", new(110,10), IconKind.File);
    private static readonly DesktopIcon S = new("sys", new(210,10), IconKind.System);
    private static readonly DesktopFrame Start = new(G, [A,B,S]);
    private static readonly Pixel P = new(510,510), Q = new(710,710);
    private static readonly Dictionary<string,Pixel> Two = new() { ["a"] = P, ["b"] = Q };
    private static string Temp(string run) => Path.Combine(Path.GetTempPath(), "DesktopOrganizer-tests", run);

    private sealed class FakeDesktop : IDesktopPositioner
    {
        public DesktopFrame Frame = Start;
        public int Calls;
        public Action? AfterOne;
        public bool Ignore;
        public DesktopFrame Read() => Frame;
        public void Position(Func<DesktopFrame, IReadOnlyDictionary<string,Pixel>> prepare)
        {
            var plan = prepare(Frame);
            foreach (var (id, target) in plan)
            {
                Calls++;
                if (!Ignore)
                    Frame = Frame with { Icons = [.. Frame.Icons.Select(i => i.Id == id ? i with { Position = target } : i)] };
                AfterOne?.Invoke();
            }
        }
    }

    private sealed class FailingStore(LayoutStore store, int fail) : ILayoutStore
    {
        public IDisposable Lock() => store.Lock();
        public LayoutState Load() => store.Load();
        public void Save(LayoutState s)
        {
            if (--fail == 0) throw new IOException("模拟磁盘写入失败");
            store.Save(s);
        }
    }

    private static bool Stops(Action a)
    {
        try { a(); return false; }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException
            or System.Text.Json.JsonException) { return true; }
    }
    public static int Interrupt(string run)
    {
        var desktop = new FakeDesktop();
        desktop.AfterOne = () => Environment.Exit(73);
        new LayoutEngine(desktop, new LayoutStore(Temp(run))).Arrange(Start, Two);
        return 1;
    }

    public static void Run(Action<string, Func<bool>> test)
    {
        void Case(string name, Func<FakeDesktop, LayoutEngine, LayoutStore, string, bool> check)
        {
            test(name, () =>
            {
                var run = Guid.NewGuid().ToString("N");
                var store = new LayoutStore(Temp(run));
                var desktop = new FakeDesktop();
                return check(desktop, new LayoutEngine(desktop, store), store, run);
            });
        }

        Case("最近五次按顺序跨重启撤销，无变化和失败不挤占历史",(d,e,s,run)=>
        {
            Pixel Point(int step)=>new(310+100*step,10);
            for (int i=1;i<=7;i++)
                if (e.Arrange(d.Frame,new Dictionary<string,Pixel>{{"a",Point(i)}}).Changed!=1 ||
                    e.Status().UndoCount!=Math.Min(5,i)) return false;
            if (e.Arrange(d.Frame,new Dictionary<string,Pixel>{{"a",Point(7)}}).Changed!=0) return false;
            d.AfterOne=()=>throw new IOException();
            if (!Stops(()=>e.Arrange(d.Frame,Two)) || !e.Status().Interrupted) return false;
            d.AfterOne=null;
            if (e.Undo().Changed!=1 || e.Status().UndoCount!=5) return false;
            for (int i=6;i>=2;i--)
            {
                var next=new LayoutEngine(d,new LayoutStore(Temp(run)),ordered:true);
                if (next.Undo().Changed!=1 || d.Frame.Icons[0].Position!=Point(i) || next.Status().UndoCount!=i-2) return false;
            }
            return Stops(()=>e.Undo());
        });
        Case("存档恢复先备份，可再撤销，固定名单、缺失和新增受保护",(d,e,s,run)=>
        {
            var library=new LayoutLibrary(Temp(run));
            var c=new DesktopIcon("c",new(310,10),IconKind.Folder);
            var item=library.Capture("办公",Start with { Icons=[A,B,c,S] });
            library.SetPins(library.Pins(),library.Pins().Add(B.Id));
            var newcomer=new DesktopIcon("n",new(810,10),IconKind.File);
            d.Frame=library.Protect(Start with {Icons=[A with {Position=P},B with {Position=Q},S,newcomer]});
            var before=d.Frame;
            var preview=new LayoutLibrary(Temp(run)).All().Single().Preview(before);
            if (preview.Missing!=1 || preview.Added!=1 || preview.Locked!=2 || preview.Targets.Count!=1 ||
                preview.Targets[A.Id]!=A.Position || e.Arrange(preview.Frame,preview.Targets).Changed!=1) return false;
            if (d.Frame.Icons[1].Position!=Q || !d.Frame.Icons.Contains(newcomer) || e.Undo().Changed!=1) return false;
            return d.Frame.Icons.SequenceEqual(before.Icons) && library.All().Single().Name==item.Name;
        });
        Case("固定名单在撤销旧记录时仍生效，且覆盖手动指定的定位请求",(d,e,s,run)=>
        {
            e.Arrange(Start,Two);
            d.Frame=d.Frame with {Icons=[A with {Position=P,IsPinned=true},B with {Position=Q},S]};
            return e.Undo().Changed==1 && d.Frame.Icons[0].Position==P &&
                e.Arrange(d.Frame,new Dictionary<string,Pixel>{{"a",A.Position},{"b",P}}).Changed==0;
        });
        Case("系统应用在旧版备份撤销和中断恢复中保持现位，动画只移动普通图标",(d,e,s,run)=>
        {
            var old=Start with {Icons=[A with {Extension=".lnk"},B,S]};
            var saved=new LayoutBackup(DateTimeOffset.Now,old,System.Collections.Immutable.ImmutableDictionary.CreateRange(Two));
            foreach (var state in new[]{new LayoutState(Last:saved),new LayoutState(Pending:saved)})
            {
                using (s.Lock()) s.Save(state);
                d.Frame=old with {Icons=[old.Icons[0] with {Kind=IconKind.System,Position=P},B with {Position=Q},S]};
                var animated=new List<string>();
                var result=new LayoutEngine(d,s,ordered:true).Undo(null,rows=>animated.AddRange(rows.Select(r=>r.Icon.Id)));
                if (result.Changed!=1 || d.Frame.Icons[0].Position!=P || d.Frame.Icons[1]!=B ||
                    !animated.SequenceEqual(["b"])) return false;
            }
            return d.Calls==2;
        });
        Case("系统图标始终保留整格，关闭对齐后仍禁止遮挡",(d,e,s,run)=>
        {
            d.Frame=Start with {Geometry=G with {AlignToGrid=false}};
            var result=e.Arrange(d.Frame,new Dictionary<string,Pixel> {["a"]=new(212,12),["sys"]=P,["b"]=Q});
            return result.Changed==1 && d.Calls==1 && d.Frame.Icons[0]==A && d.Frame.Icons[2]==S &&
                s.Load().Last!.Targets.Keys.SequenceEqual(["b"]);
        });
        Case("整理前快捷方式变成系统应用，连同其位置一起保护",(d,e,s,run)=>
        {
            d.Frame=Start with {Icons=[A with {Kind=IconKind.System,Extension=".lnk"},B,S]};
            var result=new LayoutEngine(d,s,ordered:true).Arrange(Start,
                new Dictionary<string,Pixel> {["a"]=P,["b"]=A.Position});
            return result.Changed==0 && d.Calls==0 && s.Load().Restorable==null;
        });
        Case("同一次整理既右移又补位，重启后一次撤销恢复全部图标", (d,e,s,run)=>
        {
            var f=Start with { Icons=[A with {Extension=".txt"}, B with {Extension=".lnk"}, S] };
            d.Frame=f;
            var settings=OrganizerSettings.Preset(Split.Columns).Assign(1,FileCategory.Document,true);
            var plan=settings.Planner().Plan(f);
            var engine=new LayoutEngine(d,s,ordered:true);
            if (plan.Targets.Count!=2 || plan.Targets[B.Id]!=A.Position ||
                engine.Arrange(f,plan.Targets).Changed!=2 || d.Frame.Icons[2]!=S) return false;
            var restored=new LayoutEngine(d,new LayoutStore(Temp(run)),ordered:true).Undo();
            return restored.Changed==2 && d.Frame.Icons.SequenceEqual(f.Icons);
        });
        Case("预演后手动移出分区的图标不被拉回", (d,e,s,run)=>
        {
            d.Frame=Start with { Icons=[A with {Position=new(1410,510)},B,S] };
            var result=new LayoutEngine(d,s,ordered:true).Arrange(Start,Two);
            return result.Blocked==1 && result.Changed==1 && d.Frame.Icons[0].Position==new Pixel(1410,510) &&
                d.Frame.Icons[1].Position==Q && e.Status().Last!.Targets.Count==1;
        });
        Case("动画在备份后、定位前触发，撤销起止方向正确",(d,e,s,run)=>
        {
            var engine=new LayoutEngine(d,s,ordered:true);
            var targets=new Dictionary<string,Pixel>{[A.Id]=P};
            bool outbound=false,back=false;
            var moved=engine.Arrange(Start,targets,batch=>{
                outbound=s.Load().Pending!=null && d.Calls==0 && batch.Length==1 &&
                    batch[0].Icon.Position==A.Position && batch[0].Target==P;
            });
            var restored=engine.Undo(beforeBatch:batch=>{
                back=s.Load().Undoing && d.Calls==1 && batch.Length==1 &&
                    batch[0].Icon.Position==P && batch[0].Target==A.Position;
            });
            return outbound && back && moved.Changed==1 && restored.Changed==1 &&
                d.Calls==2 && d.Frame.Icons.SequenceEqual(Start.Icons);
        });
        Case("动画期间手动拖走的图标不被拉回",(d,e,s,run)=>
        {
            var result=new LayoutEngine(d,s,ordered:true).Arrange(Start,new Dictionary<string,Pixel>{[A.Id]=P},
                beforeBatch:batch=>d.Frame=Start with { Icons=[A with {Position=Q},B,S] });
            return d.Calls==0 && result.Blocked==1 && d.Frame.Icons[0].Position==Q &&
                e.Status().Restorable==null;
        });
        Case("动画故障不阻断定位与撤销",(d,e,s,run)=>
        {
            var engine=new LayoutEngine(d,s,ordered:true);
            void Fail(PlanRow[] batch) => throw new InvalidOperationException("模拟动画不可用");
            return engine.Arrange(Start,Two,Fail).Changed==2 && engine.Undo(beforeBatch:Fail).Changed==2 &&
                d.Frame.Icons.SequenceEqual(Start.Icons);
        });
        Case("备份写入失败时没有定位调用", (d, e, s, _) =>
            Stops(() => new LayoutEngine(d,new FailingStore(s,1)).Arrange(Start,Two)) &&
            d.Calls == 0 && e.Status().Restorable == null);
        Case("校验损坏的备份不能覆盖", (d,e,s,run) =>
        {
            e.Arrange(Start, Two);
            string path = Path.Combine(Temp(run), "layout-v1.json");
            var corrupt = File.ReadAllText(path).Replace("510","520");
            File.WriteAllText(path,corrupt);
            return Stops(() => e.Undo()) && Stops(() => e.Arrange(d.Frame, Two)) &&
                d.Calls == 2 && File.ReadAllText(path) == corrupt;
        });
        Case("写入新备份失败保留上一份", (d,e,s,_) =>
        {
            e.Arrange(Start, Two);
            var saved = e.Status().Last!.Created;
            return Stops(() => new LayoutEngine(d,new FailingStore(s,1)).Arrange(d.Frame,
                new Dictionary<string,Pixel> { ["a"] = A.Position })) && e.Status().Last!.Created == saved &&
                e.Undo().Changed == 2 && d.Frame.Icons.SequenceEqual(Start.Icons);
        });
        Case("跨实例撤销并且不能重复撤销", (d,e,s,run) =>
        {
            e.Arrange(Start,Two);
            var fresh = new LayoutEngine(d,new LayoutStore(Temp(run)));
            return fresh.Undo().Changed == 2 && d.Frame.Icons.SequenceEqual(Start.Icons) &&
                Stops(() => fresh.Undo()) && e.Status().Restorable == null;
        });
        Case("无移动不覆盖有用备份", (d,e,s,_) =>
        {
            e.Arrange(Start,Two);
            var old = e.Status().Last!.Created;
            return e.Arrange(d.Frame,Two).Changed == 0 && e.Status().Last!.Created == old &&
                e.Undo().Changed == 2;
        });
        Case("部分移动失败先恢复中断操作再撤销上次", (d,e,s,_) =>
        {
            e.Arrange(Start,Two);
            var old = e.Status().Last!.Created;
            d.AfterOne = () => throw new IOException();
            if (!Stops(() => e.Arrange(d.Frame,new Dictionary<string,Pixel>
                { ["a"]=A.Position, ["b"]=B.Position }))) return false;
            d.AfterOne = null;
            return e.Status().Pending != null && e.Status().Last!.Created == old &&
                Stops(() => e.Arrange(d.Frame,Two)) && e.Undo().Changed == 1 &&
                e.Status().Last!.Created == old && e.Undo().Changed == 2 && d.Frame.Icons.SequenceEqual(Start.Icons);
        });
        Case("独立进程模拟移动第一项后直接退出，重启后恢复", (d,e,s,run) =>
        {
            using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!,
                "--interrupt-simulation " + run) { UseShellExecute = false, CreateNoWindow = true })!;
            process.WaitForExit();
            d.Frame = Start with { Icons = [A with { Position = P }, B, S] };
            return process.ExitCode == 73 && e.Status().Interrupted && e.Undo().Changed == 1 &&
                d.Frame.Icons.SequenceEqual(Start.Icons);
        });
        Case("写入成功标记失败后可恢复", (d,e,s,_) =>
            Stops(() => new LayoutEngine(d,new FailingStore(s,2)).Arrange(Start,Two)) &&
            e.Status().Interrupted && e.Undo().Changed == 2 && d.Frame.Icons.SequenceEqual(Start.Icons));
        Case("撤销中断后仅恢复剩余项目", (d,e,s,_) =>
        {
            e.Arrange(Start,Two);
            d.AfterOne = () => throw new IOException();
            if (!Stops(() => e.Undo())) return false;
            d.AfterOne = null;
            return e.Status().Undoing && e.Undo().Changed == 1 && d.Frame.Icons.SequenceEqual(Start.Icons);
        });
        Case("坐标未生效不发布成功备份", (d,e,s,_) =>
        {
            d.Ignore = true;
            return Stops(() => e.Arrange(Start,Two)) && e.Status().Last == null && e.Status().Interrupted &&
                e.Undo().Changed == 0 && !e.Status().Interrupted;
        });
        Case("分辨率或缩放变化时禁止撤销并保留备份", (d,e,s,_) =>
        {
            e.Arrange(Start,Two);
            foreach (var g in new[]{G with { Dpi=96 }, G with { Primary=new(0,0,1280,720) }})
            {
                d.Frame = d.Frame with { Geometry = g };
                if (!Stops(() => e.Undo()) || e.Status().Last == null || d.Calls != 2 ||
                    LayoutEngine.Warning(G,g)?.Contains("备份时") != true) return false;
            }
            d.Frame = d.Frame with { Geometry = G };
            return e.Undo().Changed == 2;
        });
        Case("新增不动、消失跳过、其余恢复", (d,e,s,_) =>
        {
            e.Arrange(Start,Two);
            var added = A with { Id = "new" };
            d.Frame = Start with { Icons = [added, B with { Position = Q }, S] };
            var r = e.Undo();
            return r.Changed == 1 && r.Review.Missing.SequenceEqual(["a"]) &&
                r.Review.Added.SequenceEqual(["new"]) && d.Frame.Icons.SequenceEqual([added,B,S]);
        });
        Case("新增图标占原位时部分恢复并保留重试", (d,e,s,_) =>
        {
            e.Arrange(Start,Two);
            d.Frame = d.Frame with { Icons = [.. d.Frame.Icons, A with { Id="occupied" }] };
            var r = e.Undo();
            if (r.Blocked != 1 || r.Changed != 1 || !e.Status().Interrupted) return false;
            d.Frame = d.Frame with { Icons = d.Frame.Icons.RemoveAt(3) };
            return e.Undo().Changed == 1 && d.Frame.Icons.SequenceEqual(Start.Icons);
        });
        Case("自动排列开启禁止任何移动", (d,e,s,_) =>
        {
            d.Frame = Start with { Geometry = G with { AutoArrange = true } };
            return Stops(() => e.Arrange(Start, Two)) && d.Calls == 0;
        });
        Case("系统项、屏幕外和被保护的位置不可用", (d,e,s,_) =>
            e.Arrange(Start, new Dictionary<string,Pixel>
                { ["a"]=new(-1,100), ["b"]=S.Position, ["sys"]=Q }).Changed == 0 && d.Calls == 0);
        Case("批量互换时释放双方原位", (d,e,s,_) =>
            e.Arrange(Start, new Dictionary<string,Pixel> { ["a"]=B.Position, ["b"]=A.Position }).Changed == 2 &&
            e.Undo().Changed == 2 && d.Frame.Icons.SequenceEqual(Start.Icons));
        Case("阻止并发写入同一备份", (d,e,s,_) =>
        {
            using var locked = s.Lock();
            return Stops(() => e.Arrange(Start, Two)) && d.Calls == 0;
        });
        Case("读回时单项不可核实仍保留中断备份", (d,e,s,_) =>
        {
            d.AfterOne = () => d.Frame = d.Frame with { Icons = [B, S], SkippedDuringRead = 1 };
            if (!Stops(() => e.Arrange(Start, new Dictionary<string,Pixel> { ["a"]=P })) ||
                !e.Status().Interrupted) return false;
            d.AfterOne = null;
            d.Frame = Start with { Icons = [A with { Position = P }, B, S] };
            return e.Undo().Changed == 1 && d.Frame.Icons.SequenceEqual(Start.Icons);
        });
        Case("定位请求发出后项目消失不妨碍撤销其余项目", (d,e,s,_) =>
        {
            d.AfterOne = () => d.Frame = d.Frame with { Icons = [.. d.Frame.Icons.Where(i => i.Id != "a")] };
            var r = e.Arrange(Start,Two);
            d.AfterOne = null;
            return r.Changed == 1 && r.Review.Missing.SequenceEqual(["a"]) &&
                e.Undo().Changed == 1 && d.Frame.Icons.SequenceEqual([B,S]);
        });
        Case("旧窗口不会撤销后来提交的新布局", (d,e,s,_) =>
        {
            e.Arrange(Start,Two);
            return Stops(() => e.Undo(DateTimeOffset.MinValue)) && e.Status().Last != null && d.Calls == 2;
        });
        Case("设置窗口的有序整理可换位、重复执行并还原", (d,e,s,_) =>
        {
            var engine = new LayoutEngine(d,s,ordered:true);
            var swap = new Dictionary<string,Pixel> { ["a"]=B.Position, ["b"]=A.Position };
            var first = engine.Arrange(Start,swap);
            var stamp = engine.Status().Last!.Created;
            return first.Changed == 2 && engine.Arrange(d.Read(),swap).Changed == 0 &&
                engine.Status().Last!.Created == stamp && engine.Undo().Changed == 2 &&
                d.Frame.Icons.SequenceEqual(Start.Icons);
        });
        Case("有序整理中途失败可恢复已移动的部分", (d,e,s,_) =>
        {
            var engine = new LayoutEngine(d,s,ordered:true);
            d.AfterOne = () => throw new IOException();
            if (!Stops(() => engine.Arrange(Start,Two)) || !engine.Status().Interrupted) return false;
            d.AfterOne = null;
            return engine.Undo().Changed == 1 && d.Frame.Icons.SequenceEqual(Start.Icons);
        });
        Case("有序整理期间新增图标占位，不推开新图标", (d,e,s,_) =>
        {
            var engine = new LayoutEngine(d,s,ordered:true);
            var added = A with { Id="new", Position=Q };
            d.AfterOne = () => d.Frame = d.Frame with { Icons = [..d.Frame.Icons,added] };
            var r = engine.Arrange(Start,Two);
            return r.Blocked == 1 && r.Changed == 1 && r.Review.Added.Length == 1 &&
                d.Frame.Icons.Contains(added) && d.Frame.Icons.Contains(B);
        });
    }
}
