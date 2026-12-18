using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DesktopOrganizer.Core;
using Shape = System.Windows.Shapes.Path;

namespace DesktopOrganizer.Windows;

public partial class SettingsWindow
{
    private static readonly (string Line,string Fill,string Text)[] ColorsByZone =
    [
        ("#3469EE","#E8F0FF","#1948AD"), ("#138B78","#E4F7F2","#08685B"),
        ("#8861D9","#F2EDFF","#6238AD"), ("#CC7818","#FFF3DF","#99510C"),
        ("#CC568A","#FDEAF4","#9F3263"), ("#2A86A9","#E4F6FB","#135F80")
    ];
    internal static (string Line,string Fill,string Text) Palette(int i) => ColorsByZone[i % ColorsByZone.Length];

    [Flags] private enum Drag { None=0, Left=1, Top=2, Right=4, Bottom=8, Move=16, Draw=32 }
    private bool drawing;
    private Drag mode;
    private Point origin;
    private OrganizerSettings? candidate;
    private bool moved;
    private double aspect = 1.68;
    private void FitBoard(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width < 1 || e.NewSize.Height < 1) return;
        Board.Width = Math.Min(e.NewSize.Width,e.NewSize.Height * aspect);
        Board.Height = Board.Width/aspect;
        CancelDrag();
    }
    private void GuideText() => Guide.Text = drawing
        ? "在空白或单个分区内拖出矩形。原分区保留最大的剩余矩形。按 Esc 取消。"
        : "拖动边框调整大小，拖动中间移动分区。在空白处拖动可新建分区。";

    private void AddClick(object sender, RoutedEventArgs e)
    {
        if (!FinishSuffix()) return;
        drawing = !drawing;
        GuideText();
        Board.Cursor = drawing ? Cursors.Cross : Cursors.Arrow;
        Board.Focus();
    }

    private void DrawBoard(OrganizerSettings model,int active)
    {
        Board.Children.Clear();
        for (int i=0; i<model.Zones.Length; ++i)
        {
            var zone = model.Zones[i];
            var (line, fill, text) = Palette(i);
            var box = Box(zone.Area);
            var focus = i == active;
            var panel = new Grid { Width=box.Width, Height=box.Height, ClipToBounds=true, IsHitTestVisible=false };
            Canvas.SetLeft(panel,box.X);
            Canvas.SetTop(panel,box.Y);
            var border = new Border { CornerRadius=new(11), Margin=new(3),
                Background=Ink(fill), BorderBrush=Ink(line),
                BorderThickness=new(focus ? 2.6 : 1.1) };
            panel.Children.Add(border);
            var content = new StackPanel { VerticalAlignment=VerticalAlignment.Center, HorizontalAlignment=HorizontalAlignment.Center,
                MaxWidth=Math.Max(30,box.Width-20) };
            if (box.Height >= 136 && box.Width >= 95)
            {
                var symbol = zone.IsFallback ? "M2 7V5Q2 3 4 3H11L14 6H26Q28 6 28 8V23Q28 25 26 25H4Q2 25 2 23Z M2 10H28"
                    : zone.Categories.FirstOrDefault() switch
                    {
                        FileCategory.Image => "M2 2H28V26H2Z M2 20L10 12 17 19 21 15 28 22 M18 8A2 2 0 1 0 22 8A2 2 0 1 0 18 8",
                        FileCategory.Shortcut => "M12 4H3V27H26V18 M16 2H28V14 M28 2L12 18",
                        FileCategory.Folder => "M2 9V6Q2 4 4 4H12L15 7H26Q28 7 28 9V23Q28 26 25 26H5Q2 26 2 23Z M2 11H28",
                        FileCategory.Video => "M2 5H21V25H2Z M21 12L29 7V23L21 18Z",
                        FileCategory.Audio => "M11 22V6L26 3V19 M11 22A4 4 0 1 1 3 22A4 4 0 1 1 11 22 M26 19A4 4 0 1 1 18 19A4 4 0 1 1 26 19 M11 11L26 8",
                        FileCategory.Archive => "M2 4H28V10H2Z M4 10V26H26V10 M12 15H18",
                        _ => "M5 1H19L26 8V29H5Z M19 1V9H26 M10 15H21 M10 21H18"
                    };
                content.Children.Add(new Border { Width=54,Height=54,CornerRadius=new(15),Background=Brushes.White,
                    HorizontalAlignment=HorizontalAlignment.Center,Margin=new(0,0,0,12),
                    Child = new Shape { Data=Geometry.Parse(symbol), Stroke=Ink(line),StrokeThickness=2.1,
                        StrokeLineJoin=PenLineJoin.Round,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center } });
            }
            content.Children.Add(new TextBlock { Text=zone.Name.Length == 0 ? "未命名" : zone.Name + (zone.IsFallback ? " · 收纳其他" : ""),
                FontWeight=FontWeights.SemiBold, FontSize=box.Width < 150 || box.Height < 90 ? 14 : 19, Foreground=Ink(text),
                TextAlignment=TextAlignment.Center, TextTrimming=TextTrimming.CharacterEllipsis });
            var types = zone.Categories.Select(c=>Labels[(int)c]).ToList();
            types.AddRange(zone.Extensions);
            if (zone.IsFallback) types.Add("未分配的类型");
            if (box.Height > 88 && box.Width > 130)
                content.Children.Add(new TextBlock { Text=types.Count == 0 ? "请选择文件类型" : string.Join("、",types),
                    Foreground=Ink(text), FontSize=13, Margin=new(0,6,0,0), TextAlignment=TextAlignment.Center,
                    TextTrimming=TextTrimming.CharacterEllipsis });
            panel.Children.Add(content);
            if (focus)
            {
                foreach (double x in new[]{0,.5,1d})
                foreach (double y in new[]{0,.5,1d})
                {
                    if (x == .5 && y == .5) continue;
                    panel.Children.Add(new Border { Width=10,Height=10,Background=Brushes.White,
                        BorderBrush=Ink(line),BorderThickness=new(2),CornerRadius=new(3),
                        HorizontalAlignment=x == 0 ? HorizontalAlignment.Left : x==1 ? HorizontalAlignment.Right : HorizontalAlignment.Center,
                        VerticalAlignment=y==0 ? VerticalAlignment.Top : y==1 ? VerticalAlignment.Bottom : VerticalAlignment.Center });
                }
            }
            Board.Children.Add(panel);
        }
    }

    private Rect Box(Proportions p) => new(p.Left*Board.Width,p.Top*Board.Height,
        (p.Right-p.Left)*Board.Width,(p.Bottom-p.Top)*Board.Height);

    private (int Index,Drag Kind) Hit(Point p)
    {
        if (drawing) return (-1,Drag.Draw);
        for (int i=0;i<draft.Zones.Length;i++)
        {
            var box = Box(draft.Zones[i].Area);
            if (!box.Contains(p)) continue;
            double w = Math.Min(10,box.Width/3), h = Math.Min(10,box.Height/3);
            var kind = p.X-box.Left < w ? Drag.Left : box.Right-p.X < w ? Drag.Right : Drag.None;
            kind |= p.Y-box.Top < h ? Drag.Top : box.Bottom-p.Y < h ? Drag.Bottom : Drag.None;
            return (i,kind == Drag.None ? Drag.Move : kind);
        }
        return (-1,Drag.Draw);
    }

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        if (!BeginDrag(e.GetPosition(Board))) return;
        Board.Focus();
        if (!Board.CaptureMouse()) CancelDrag();
        e.Handled = true;
    }

    internal bool BeginDrag(Point position)
    {
        if (!FinishSuffix()) return false;
        origin = position;
        var hit = Hit(origin);
        mode = hit.Kind;
        if (hit.Index >= 0 && hit.Index != selected) { selected=hit.Index; ShowZone(); }
        candidate=null;
        moved=false;
        return true;
    }

    private double Snap(double value, bool horizontal)
    {
        var edges = draft.Zones.SelectMany(z => horizontal ?
            new[] { z.Area.Left,z.Area.Right } : new[] { z.Area.Top,z.Area.Bottom });
        var snap = Math.Clamp(Math.Round(value,2),0,1);
        return edges.Append(0).Append(1).FirstOrDefault(v => Math.Abs(v-snap) < .011,snap);
    }

    private OrganizerSettings DragTo(Point point)
    {
        double X(double x) => Snap(x/Board.Width,true);
        double Y(double y) => Snap(y/Board.Height,false);
        if (mode == Drag.Draw)
            return draft.Add(new(X(Math.Min(point.X,origin.X)),Y(Math.Min(point.Y,origin.Y)),
                X(Math.Max(point.X,origin.X)),Y(Math.Max(point.Y,origin.Y))));
        var r = Current.Area;
        if (mode == Drag.Move)
        {
            var dx = Math.Clamp(Math.Round((point.X-origin.X)/Board.Width,2),-r.Left,1-r.Right);
            var dy = Math.Clamp(Math.Round((point.Y-origin.Y)/Board.Height,2),-r.Top,1-r.Bottom);
            return draft.SetArea(selected,new(Math.Round(r.Left+dx,4),Math.Round(r.Top+dy,4),
                Math.Round(r.Right+dx,4),Math.Round(r.Bottom+dy,4)));
        }
        var target = new Proportions(mode.HasFlag(Drag.Left) ? X(point.X) : r.Left,
            mode.HasFlag(Drag.Top) ? Y(point.Y) : r.Top,
            mode.HasFlag(Drag.Right) ? X(point.X) : r.Right,
            mode.HasFlag(Drag.Bottom) ? Y(point.Y) : r.Bottom);
        var updated = draft;
        if (mode is Drag.Left or Drag.Top or Drag.Right or Drag.Bottom)
        {
            // Move a shared divider in one gesture. Corner handles can create whitespace.
            var changes = draft.Zones.Select(z =>
            {
                var q = z.Area;
                if (q.Top == r.Top && q.Bottom == r.Bottom)
                {
                    if (mode == Drag.Right && q.Left == r.Right) q = q with { Left=target.Right };
                    if (mode == Drag.Left && q.Right == r.Left) q = q with { Right=target.Left };
                }
                if (q.Left == r.Left && q.Right == r.Right)
                {
                    if (mode == Drag.Bottom && q.Top == r.Bottom) q = q with { Top=target.Bottom };
                    if (mode == Drag.Top && q.Bottom == r.Top) q = q with { Bottom=target.Top };
                }
                return z with { Area=q };
            });
            updated = draft with { Zones = [..changes] };
        }
        updated = updated.SetArea(selected,target);
        for (int i=0;i<updated.Zones.Length;i++)
            if (!updated.Fits(updated.Zones[i].Area,i)) throw new ArgumentException("相邻分区太小或发生重叠。");
        return updated;
    }

    private void ContinueDrag(object sender,MouseEventArgs e)
    {
        var p = e.GetPosition(Board);
        if (!Board.IsMouseCaptured)
        {
            Board.Cursor = Hit(p).Kind switch
            {
                Drag.Draw => Cursors.Cross, Drag.Move => Cursors.SizeAll,
                Drag.Left or Drag.Right => Cursors.SizeWE, Drag.Top or Drag.Bottom => Cursors.SizeNS,
                (Drag.Top | Drag.Left) or (Drag.Bottom | Drag.Right) => Cursors.SizeNWSE,
                _ => Cursors.SizeNESW
            };
            return;
        }
        UpdateDrag(p);
    }

    private void UpdateDrag(Point p)
    {
        if (!moved && (p-origin).Length < 4) return;
        moved = true;
        try
        {
            candidate = DragTo(p);
            DrawBoard(candidate,mode == Drag.Draw ? candidate.Zones.Length-1 : selected);
            Guide.Text = "松开鼠标完成编辑，按 Esc 取消。";
        }
        catch (ArgumentException ex)
        {
            candidate = null;
            DrawBoard(draft,selected);
            Guide.Text = ex.Message;
        }
    }

    private void EndDrag(object sender,MouseButtonEventArgs e)
    {
        if (!Board.IsMouseCaptured) return;
        FinishDrag(e.GetPosition(Board));
    }

    internal void FinishDrag(Point p)
    {
        if (mode == Drag.None) return;
        UpdateDrag(p);
        var proposed = candidate;
        var add = mode == Drag.Draw;
        bool invalid = moved && proposed == null;
        string reason = Guide.Text;
        mode = Drag.None;
        Board.ReleaseMouseCapture();
        if (proposed != null) Change(proposed,add ? proposed.Zones.Length-1 : selected);
        else { GuideText(); if (invalid) Notify(reason,true); }
    }

    private void LostDrag(object sender,MouseEventArgs e)
    {
        if (mode != Drag.None) CancelDrag();
    }

    private void CancelDrag()
    {
        mode = Drag.None;
        drawing = false;
        candidate = null;
        Board.ReleaseMouseCapture();
        DrawBoard(draft,selected);
        GuideText();
    }
}
