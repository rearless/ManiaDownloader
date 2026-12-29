namespace Mania;

// Selection handles live entirely in WPF. The renderer only receives the edited positions.
internal sealed class ReplayEditor : FrameworkElement
{
    internal readonly List<ReplayRegion> Regions = [];
    internal ReplayPart Selected { get; private set; }
    internal DockPanel Toolbar { get; }
    readonly Action<ReplayPart, ReplayPlacement?> change;
    readonly IReadOnlyDictionary<ReplayPart, string> labels;
    readonly Button picker, reset, resetAll;
    readonly TextBlock name = T("选择元素", 13, Light, true);
    readonly TextBlock info = T("", 12, Muted);
    ReplayPart hover;
    (ReplayRegion Region, Point Start, Vector Corner)? drag;
    ReplayRegion Current => Regions.Find(r => r.Part == Selected);

    internal ReplayEditor(IReadOnlyDictionary<ReplayPart, string> labels, Action<ReplayPart, ReplayPlacement?> change)
    {
        this.change = change;
        this.labels = labels;
        Focusable = true;
        ClipToBounds = true;
        System.Windows.Automation.AutomationProperties.SetName(this, "拖动调整回放画面");
        picker = Btn("", Pick).Tip("元素重叠或太小时，可从这里选中");
        picker.Width = 119;
        picker.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        picker.Content = Dock(name, I("\uE70D", 13));
        reset = Flat("复位", () => change(Selected, null)).Tip("恢复选中元素的自动位置和大小");
        resetAll = Flat("全部复位", () => change(ReplayPart.None, null)).Tip("还原所有位置和大小，保留勾选状态");
        Toolbar = Dock(info.Space(10), Row(reset, resetAll), picker);
    }

    void Pick()
    {
        var menu = new ContextMenu { PlacementTarget = picker, Background = B(Ui.Panel), BorderBrush = B(Line),
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var region in Regions.OrderBy(r => r.Part))
        {
            var part = region.Part;
            var item = new MenuItem { Header = labels[part], Foreground = B(Light), Background = B(Ui.Panel),
                Padding = M(8, 5, 8, 5), IsChecked = part == Selected };
            item.Click += (_, _) => { Select(part); Focus(); };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    void Select(ReplayPart part)
    {
        Selected = part;
        UpdateSelection();
    }

    void UpdateSelection()
    {
        var r = Current;
        Selected = r.Part;
        name.Text = Selected == ReplayPart.None ? "选择元素" : labels[Selected];
        info.Text = Selected == ReplayPart.None ? "拖动定位，拖角或滚轮缩放" :
            $"X {r.Position.X:0}   Y {r.Position.Y:0}    {r.Position.Scale:P0}";
        reset.IsEnabled = Selected != ReplayPart.None && positions.ContainsKey(Selected);
        InvalidateVisual();
    }

    IReadOnlyDictionary<ReplayPart, ReplayPlacement> positions = new Dictionary<ReplayPart, ReplayPlacement>();
    internal void Refresh(ReplayPresentation settings)
    {
        positions = settings.Positions;
        picker.IsEnabled = Regions.Count > 0;
        resetAll.IsEnabled = positions.Count != 0;
        UpdateSelection();
    }

    double Unit => Math.Min(ActualWidth / 1280, ActualHeight / 720);
    Point Origin => new((ActualWidth - 1280 * Unit) / 2, (ActualHeight - 720 * Unit) / 2);

    internal Rect Bounds(ReplayRegion r)
    {
        double w = r.Width * r.Position.Scale, h = r.Height * r.Position.Scale;
        return new Rect(Origin.X + (r.Position.X - w / 2) * Unit, Origin.Y + (r.Position.Y - h / 2) * Unit,
            w * Unit, h * Unit);
    }

    static readonly Vector[] corners = [new(-1, -1), new(1, -1), new(-1, 1), new(1, 1)];
    static Point Corner(Rect box, Vector dir) => new(dir.X < 0 ? box.Left : box.Right, dir.Y < 0 ? box.Top : box.Bottom);
    static Cursor Pointer(Vector corner) => corner == default ? Cursors.SizeAll :
        corner.X == corner.Y ? Cursors.SizeNWSE : Cursors.SizeNESW;

    (ReplayRegion Region, Vector Corner) Hit(Point point)
    {
        if (Unit <= 0 || !new Rect(Origin, new Size(1280 * Unit, 720 * Unit)).Contains(point)) return default;
        if (Selected != ReplayPart.None)
        {
            var current = Current;
            var box = Bounds(current);
            foreach (var corner in corners)
            {
                var d = point - Corner(box, corner);
                if (Math.Abs(d.X) <= Math.Min(6, box.Width * .35) && Math.Abs(d.Y) <= 6) return (current, corner);
            }
            // A selected small layer remains reachable even if another one completely covers it.
            if (Selected is not (ReplayPart.Track or ReplayPart.Background) && box.Contains(point)) return (current, default);
        }
        for (int i = Regions.Count - 1; i >= 0; i--)
            if (Bounds(Regions[i]).Contains(point)) return (Regions[i], default);
        return default;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        foreach (var region in Regions)
        {
            bool selected = region.Part == Selected;
            if (!selected && region.Part != hover) continue;
            var box = Bounds(region);
            var border = new Pen(selected ? B(Pink) : Brushes.White, selected ? 1.7 : 1);
            dc.DrawRectangle(null, new Pen(B("#95000000"), 3), box);
            dc.DrawRectangle(null, border, box);
            if (!selected) continue;
            foreach (var dir in corners)
            {
                var p = Corner(box, dir);
                dc.DrawRoundedRectangle(Brushes.White, border, new Rect(p.X - 3.5, p.Y - 3.5, 7, 7), 1.5, 1.5);
            }
        }
    }

    void Apply(ReplayRegion r, double x, double y, double scale)
    {
        scale = Math.Clamp(scale, .25, 5);
        // Allow the playfield or background to bleed off the edges. Keep small readouts in view.
        double Limit(double center, double size, double span)
        {
            double pad = r.Part is ReplayPart.Track or ReplayPart.Background || size * scale > span ? 0 : size * scale / 2;
            return Math.Clamp(center, pad, span - pad);
        }
        var position = new ReplayPlacement((float)Limit(x, r.Width, 1280), (float)Limit(y, r.Height, 720), (float)scale);
        if (position != Current.Position) change(r.Part, position);
    }

    internal bool BeginDrag(Point point)
    {
        var hit = Hit(point);
        Select(hit.Region.Part);
        if (Selected == ReplayPart.None) return false;
        drag = (hit.Region, point, hit.Corner);
        Cursor = Pointer(hit.Corner);
        return true;
    }

    internal void DragTo(Point point)
    {
        if (drag is not { } start || Unit <= 0) return;
        var delta = (point - start.Start) / Unit;
        var r = start.Region;
        var p = r.Position;
        if (start.Corner == default)
            Apply(r, p.X + delta.X, p.Y + delta.Y, p.Scale);
        else
        {
            // Project the pointer onto the diagonal, keeping the opposite corner fixed.
            var diagonal = new Vector(start.Corner.X * r.Width, start.Corner.Y * r.Height);
            double scale = Math.Clamp(p.Scale + delta * diagonal / diagonal.LengthSquared, .25, 5);
            var shift = diagonal * ((scale - p.Scale) / 2);
            Apply(r, p.X + shift.X, p.Y + shift.Y, scale);
        }
    }

    internal void EndDrag() => drag = null;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (BeginDrag(e.GetPosition(this)) && !CaptureMouse()) EndDrag();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var point = e.GetPosition(this);
        if (drag != null) { DragTo(point); return; }
        var hit = Hit(point);
        Cursor = hit.Region.Part == ReplayPart.None ? Cursors.Arrow : Pointer(hit.Corner);
        if (hover == hit.Region.Part) return;
        hover = hit.Region.Part;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        hover = ReplayPart.None;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (drag == null) return;
        DragTo(e.GetPosition(this));
        EndDrag();
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => EndDrag();

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var r = Hit(e.GetPosition(this)).Region;
        if (r.Part == ReplayPart.None || drag != null) return;
        Select(r.Part);
        Focus();
        Apply(r, r.Position.X, r.Position.Y, r.Position.Scale + .05 * e.Delta / 120);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Selected == ReplayPart.None || drag != null) return;
        int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        var r = Current;
        var p = r.Position;
        switch (e.Key)
        {
            case Key.Left: Apply(r, p.X - step, p.Y, p.Scale); break;
            case Key.Right: Apply(r, p.X + step, p.Y, p.Scale); break;
            case Key.Up: Apply(r, p.X, p.Y - step, p.Scale); break;
            case Key.Down: Apply(r, p.X, p.Y + step, p.Scale); break;
            case Key.Add or Key.OemPlus: Apply(r, p.X, p.Y, p.Scale + .05); break;
            case Key.Subtract or Key.OemMinus: Apply(r, p.X, p.Y, p.Scale - .05); break;
            case Key.Home: change(Selected, null); break;
            default: return;
        }
        e.Handled = true;
    }
}
