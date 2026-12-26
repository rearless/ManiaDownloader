using System.Windows.Shapes;
namespace Mania;

public partial class MainView
{
    void DrawCharts()
    {
        if (tab!=7 || player==null || !player.Modes.TryGetValue(playerKeys,out var rating)) return;
        var strengths = showMsd ? rating.Msd : rating.Patterns;
        var axes = strengths.Where(p=>p.Key is not ("Overall" or "EtternaOverall")).ToArray();
        var chartSwitch = Row(Toggle("键型",!showMsd,()=>{showMsd=false;DrawCharts();}),
            Toggle("MSD",showMsd,()=>{showMsd=true;DrawCharts();}).Space(5));
        var chart = Col(Dock(T("个人实力",15,Light,true),chartSwitch));
        chart.Children.Add(Radar(axes));
        var absent = axes.Where(x=>x.Value==null).Select(x=>x.Key).ToArray();
        string note = absent.Length>0 ? "未提供  ·  "+string.Join(" / ",absent) :
            showMsd ? string.Join("     ",strengths.Where(p=>p.Key is "Overall" or "EtternaOverall").Select(p=>$"{p.Key}  {p.Value?.ToString("0.00")??"—"}")) :
                "按当前键数的键型评分绘制";
        chart.Children.Add(Centered(note,11.3).Tip(note));
        var trend = Col();
        var options = new[] {HistoryOverall}.Concat((historyPoints ?? []).SelectMany(p=>p.Ratings.Keys)
            .Where(s=>s!="Overall").Distinct(StringComparer.OrdinalIgnoreCase).Order()).ToArray();
        if(!options.Contains(playerAxis)) playerAxis=options[0];
        var axis = Choice(playerAxis,options,a=>{playerAxis=a;DrawCharts();});
        trend.Children.Add(Dock(T("实力变化",15,Light,true),axis));
        var graph = new Grid { Height=234 };
        trend.Children.Add(graph);
        var pts = (historyPoints ?? []).Select(p=>(time:p.Time,value:playerAxis==HistoryOverall?p.Overall:p.Ratings.GetValueOrDefault(playerAxis)))
            .Where(p=>p.value.HasValue).Select(p=>(p.time,value:p.value!.Value)).ToArray();
        bool different = playerAxis==HistoryOverall && pts.Length>0 && rating.Overall is double now &&
            Math.Round(now,2)!=Math.Round(pts[^1].value,2);
        var details=Centered($"近 90 天   ·   {pts.Length} 个记录点" + (different ? "   ·   历史记录与当前评分有差异" : ""),11.5);
        if (pts.Length==0)
        {
            graph.Children.Add(Centered(trendError!=""?trendError:historyPoints==null?"正在读取实力记录…":"近 90 天暂无此项记录"));
            if (trendError!="" || historyPoints==null) details.Text="近 90 天";
        }
        else
        {
            double last = pts[^1].value, diff=last-pts[0].value;
            var change = T(pts.Length>1 ? diff.ToString("+0.00;-0.00;0.00")+"   区间变化" : "单次记录",12,diff<0?Pink:Green,true);
            graph.Children.Add(Row(T(last.ToString("0.00"),22,Light,true), T("最后记录",11.5,Muted).Space(7,5), change.Space(12,5)).Space(2,5));
            ((FrameworkElement)graph.Children[0]).VerticalAlignment = VerticalAlignment.Top;
            graph.Children.Add(Trend(pts,details).Space(0,39,0,0));
        }
        trend.Children.Add(details);
        var cells = new System.Windows.Controls.Primitives.UniformGrid { Rows=1,Columns=2 };
        cells.Children.Add(Box(chart,Ui.Panel,16,11).Space(0,0,6));
        cells.Children.Add(Box(trend,Ui.Panel,16,11).Space(6));
        plotHost.Content=cells;
    }
    static void Place(Canvas c,FrameworkElement element,double x,double y,double anchor=.5)
    {
        element.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        Canvas.SetLeft(element,Math.Clamp(x-element.DesiredSize.Width*anchor,0,Math.Max(0,c.Width-element.DesiredSize.Width)));
        Canvas.SetTop(element,y-element.DesiredSize.Height/2);
        c.Children.Add(element);
    }
    static FrameworkElement Radar(KeyValuePair<string,double?>[] values)
    {
        var axes=values.Where(x=>x.Value.HasValue).ToArray();
        var c = new Canvas{Width=448,Height=234};
        var box = new Viewbox { Child=c,Height=234,Stretch=Stretch.Uniform };
        if(axes.Length<3)
        {
            if(axes.Length==0) Place(c,T("暂无此项评分",13,Muted),224,117);
            for(int i=0;i<axes.Length;i++)
                Place(c,T($"{Chart.Canon(axes[i].Key)}     {axes[i].Value:0.00}",16,Light,true),224,97+i*38);
            return box;
        }
        double max = Math.Max(1,Math.Ceiling(axes.Max(p=>p.Value!.Value)/2)*2);
        Point PointAt(int i,double r)
        {
            var angle=2*Math.PI*i/axes.Length-Math.PI/2;
            return new Point(224+r*Math.Cos(angle),117+r*Math.Sin(angle));
        }
        var idx=Enumerable.Range(0,axes.Length).ToArray();
        for(int ring=4;ring>0;ring--)
        {
            var polygon = new Polygon { Points=new(idx.Select(i=>PointAt(i,ring*19.5))),
                Stroke=B(ring==4?"#595568":"#413E50"),StrokeThickness=1,Fill=ring==4?B("#302D3D"):null };
            c.Children.Add(polygon);
        }
        foreach(int i in idx)
        {
            var p=PointAt(i,78);
            c.Children.Add(new Line{X1=224,Y1=117,X2=p.X,Y2=p.Y,Stroke=B("#494355")});
        }
        var points=new PointCollection(idx.Select(i=>PointAt(i,Math.Clamp(axes[i].Value!.Value/max,0,1)*78)));
        c.Children.Add(new Polygon {Points=points,Stroke=B(Pink),StrokeThickness=2,
            Fill=new LinearGradientBrush(B("#72FF74AC").Color,B("#23587EFA").Color,90)});
        foreach(int i in idx)
        {
            var vertex=points[i];
            var label=Chart.Canon(axes[i].Key);
            var raw=$"{axes[i].Key}   {axes[i].Value:0.00}   /   {max:0.##}";
            Place(c,new Ellipse{Fill=B(Pink),Stroke=B(Ui.Panel),StrokeThickness=1,Width=7,Height=7,ToolTip=raw},vertex.X,vertex.Y);
            var position=PointAt(i,101);
            var text=Col(Centered(label,12.5,Light),Centered(axes[i].Value!.Value.ToString("0.00"),12,Pink)).Tip(raw);
            double anchor=position.X>250?0:position.X<198?1:.5;
            Place(c,text,position.X,position.Y,anchor);
        }
        return box;
    }
    static FrameworkElement Trend((DateTimeOffset time,double value)[] points,TextBlock details)
    {
        const double left=54,right=430,top=15,bottom=158;
        var c = new Canvas { Width=448,Height=190,Background=Brushes.Transparent };
        double max=points.Max(p=>p.value),min=points.Min(p=>p.value);
        double gap=Math.Max(.025,(max-min)*.13);
        min-=gap;
        max+=gap;
        var first=points[0].time;
        double duration=(points[^1].time-first).TotalSeconds;
        for(int i=0;i<=4;i++)
        {
            double y=top+(bottom-top)*i/4;
            c.Children.Add(new Line{X1=left,X2=right,Y1=y,Y2=y,Stroke=B("#433F51"),StrokeDashArray=new(){3,4}});
            Place(c,T((max-(max-min)*i/4).ToString("0.00"),11.5,Muted),left-9,y,1);
        }
        var line = new PointCollection(points.Select(p=>new Point(
            duration>0 ? left+(right-left)*(p.time-first).TotalSeconds/duration : (left+right)/2,
            bottom-(bottom-top)*(p.value-min)/(max-min))));
        var area=new PointCollection(line) {new(line[^1].X,bottom),new(line[0].X,bottom)};
        c.Children.Add(new Polygon{Points=area,Fill=new LinearGradientBrush(B("#67FF74AC").Color,B("#03FF74AC").Color,90)});
        c.Children.Add(new Polyline{Points=line,Stroke=B(Pink),StrokeThickness=2,StrokeLineJoin=PenLineJoin.Round});
        if(duration>0)
        {
            int divisions=duration<86400?2:3;
            for(int i=0;i<=divisions;i++)
            {
                var d=first.AddSeconds(duration*i/divisions);
                Place(c,T(d.ToString(duration<86400?"HH:mm":"MM/dd"),11.5,Muted),left+(right-left)*i/divisions,176);
            }
        }
        else Place(c,T(first.ToString("MM/dd"),12,Muted),line[0].X,176);
        var cursor=new Line{Y1=top,Y2=bottom,Stroke=B("#99889B"),Visibility=Visibility.Hidden};
        var dot=new Ellipse{Width=9,Height=9,Fill=B(Pink),Stroke=B(Light),StrokeThickness=1.5};
        c.Children.Add(cursor);
        Place(c,dot,line[^1].X,line[^1].Y);
        string initial=details.Text;
        void FocusPoint(int index,bool active)
        {
            var p=line[index];
            Canvas.SetLeft(dot,p.X-4.5); Canvas.SetTop(dot,p.Y-4.5);
            cursor.X1=cursor.X2=p.X;
            cursor.Visibility=active?Visibility.Visible:Visibility.Hidden;
            details.Text=active?$"{points[index].time:yyyy-MM-dd HH:mm}    ·    {points[index].value:0.00}":initial;
            details.Foreground=B(active?Light:Muted);
        }
        c.MouseMove+=(_,e)=>
        {
            double x=e.GetPosition(c).X;
            int lo=0,hi=line.Count-1;
            while(lo<hi)
            {
                int mid=(lo+hi)/2;
                if(x>(line[mid].X+line[mid+1].X)/2) lo=mid+1; else hi=mid;
            }
            FocusPoint(lo,true);
        };
        c.MouseLeave+=(_,_)=>FocusPoint(line.Count-1,false);
        return new Viewbox{Child=c,Stretch=Stretch.Uniform};
    }
}
