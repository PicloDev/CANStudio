using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CanStudio.Models;
using CanStudio.Services;

namespace CanStudio.Controls;

public sealed class CurvePlotSurface : FrameworkElement
{
    public const double LiveWindowSeconds = 10.0;
    public const double LiveWindowPoints = 200.0;

    private IReadOnlyList<CurveSeriesData> _series = [];
    private double _xMin;
    private double _xMax = LiveWindowSeconds;
    private double _yMin = -1;
    private double _yMax = 1;
    private bool _autoY = true;
    private bool _usePointAxis;
    private Point? _hoverPoint;
    private bool _isPanning;
    private Point _panStartScreen;
    private double _panStartXMin;
    private double _panStartXMax;
    private double _panStartYMin;
    private double _panStartYMax;
    private readonly List<RenderedSeries> _rendered = [];
    private bool _darkMode;

    private sealed record RenderedSeries(CurveSeriesData Data, Color Color, double[] X, double[] Y);

    public event Action<double, double>? ViewRangeChangedManually;

    public double XMin => _xMin;
    public double XMax => _xMax;
    public bool AutoY { get => _autoY; set { _autoY = value; InvalidateVisual(); } }

    public CurvePlotSurface()
    {
        ClipToBounds = true;
        Cursor = Cursors.Cross;
        Focusable = true;
    }

    public void SetTheme(bool darkMode)
    {
        _darkMode = darkMode;
        InvalidateVisual();
    }

    public void SetData(IReadOnlyList<CurveSeriesData> series, double xMin, double xMax, bool usePointAxis = false)
    {
        _series = series;
        _usePointAxis = usePointAxis;
        _xMin = xMin;
        _xMax = Math.Max(xMin + (usePointAxis ? 1.0 : 0.05), xMax);
        InvalidateVisual();
    }

    public void ResetYRange()
    {
        _autoY = true;
        InvalidateVisual();
    }

    private double _lastLeftMargin = 32;

    private Rect GetPlotRect(double leftMargin = -1)
    {
        var left = leftMargin > 0 ? leftMargin : _lastLeftMargin;
        const double right = 14;
        const double top = 12;
        const double bottom = 34;
        return new Rect(
            left,
            top,
            Math.Max(10, ActualWidth - left - right),
            Math.Max(10, ActualHeight - top - bottom));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var bg = _darkMode ? Color.FromRgb(17, 23, 32) : Colors.White;
        var gridColor = _darkMode ? Color.FromArgb(40, 200, 215, 240) : Color.FromArgb(32, 23, 32, 51);
        var axisColor = _darkMode ? Color.FromRgb(75, 92, 118) : Color.FromRgb(195, 203, 216);
        var textColor = _darkMode ? Color.FromRgb(170, 181, 198) : Color.FromRgb(95, 107, 125);
        var titleColor = _darkMode ? Color.FromRgb(226, 232, 240) : Color.FromRgb(23, 32, 51);

        var bgBrush = FrozenBrush(bg);
        dc.DrawRectangle(bgBrush, null, new Rect(0, 0, ActualWidth, ActualHeight));

        var plotRect = GetPlotRect();
        if (plotRect.Width < 20 || plotRect.Height < 20) return;

        var limit = Math.Clamp((int)plotRect.Width, 320, 1600);
        _rendered.Clear();

        var dataYMin = double.PositiveInfinity;
        var dataYMax = double.NegativeInfinity;

        for (var i = 0; i < _series.Count; i++)
        {
            var s = _series[i];
            if (!s.Config.Enabled || !s.IsValid || s.Count == 0) continue;
            var xData = s.GetXAxis(_usePointAxis);
            var startIdx = CurveParserService.LowerBound(xData, _xMin);
            var endIdx = CurveParserService.UpperBound(xData, _xMax);
            if (startIdx > 0) startIdx--;
            if (endIdx < s.Count) endIdx++;
            var count = Math.Max(0, endIdx - startIdx);
            if (count == 0) continue;

            var (dx, dy) = CurveParserService.Downsample(xData, s.Values, startIdx, count, limit);
            if (dx.Length == 0) continue;

            for (var j = 0; j < dy.Length; j++)
            {
                var v = dy[j];
                if (v < dataYMin) dataYMin = v;
                if (v > dataYMax) dataYMax = v;
            }

            var color = ParseColor(s.Config.ColorHex);
            _rendered.Add(new RenderedSeries(s, color, dx, dy));
        }

        if (_autoY)
        {
            if (double.IsFinite(dataYMin) && double.IsFinite(dataYMax))
            {
                var span = dataYMax - dataYMin;
                if (span < 1e-9)
                {
                    var pad = Math.Max(1.0, Math.Abs(dataYMin) * 0.1);
                    _yMin = dataYMin - pad;
                    _yMax = dataYMax + pad;
                }
                else
                {
                    var pad = span * 0.08;
                    _yMin = dataYMin - pad;
                    _yMax = dataYMax + pad;
                }
            }
            else
            {
                _yMin = -1;
                _yMax = 1;
            }
        }

        var typeface = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var gridPen = FrozenPen(gridColor, 1);
        var axisPen = FrozenPen(axisColor, 1);
        var textBrush = FrozenBrush(textColor);

        // 根据 Y 轴刻度文字实际宽度动态计算左边距，消除多余空白
        var yTicks = ComputeTicks(_yMin, _yMax, Math.Max(3, (int)(plotRect.Height / 50)));
        var yLabels = new List<(double Value, FormattedText Text)>(yTicks.Count);
        var maxLabelWidth = 0.0;
        foreach (var tick in yTicks)
        {
            var ft = new FormattedText(FormatAxisNumber(tick), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10.5, textBrush, dpi);
            yLabels.Add((tick, ft));
            if (ft.Width > maxLabelWidth) maxLabelWidth = ft.Width;
        }
        var dynamicLeft = Math.Clamp(Math.Ceiling(maxLabelWidth) + 12, 24, 68);
        _lastLeftMargin = dynamicLeft;
        plotRect = GetPlotRect(dynamicLeft);

        // X 网格与刻度
        var xTicks = ComputeTicks(_xMin, _xMax, Math.Max(3, (int)(plotRect.Width / 95)));
        foreach (var tick in xTicks)
        {
            var sx = DataToScreenX(tick, plotRect);
            if (sx < plotRect.Left - 0.5 || sx > plotRect.Right + 0.5) continue;
            dc.DrawLine(gridPen, new Point(sx, plotRect.Top), new Point(sx, plotRect.Bottom));
            var label = FormatAxisNumber(tick);
            var ft = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10.5, textBrush, dpi);
            dc.DrawText(ft, new Point(sx - ft.Width / 2, plotRect.Bottom + 4));
        }

        // Y 网格与刻度
        foreach (var (tick, ft) in yLabels)
        {
            var sy = DataToScreenY(tick, plotRect);
            if (sy < plotRect.Top - 0.5 || sy > plotRect.Bottom + 0.5) continue;
            dc.DrawLine(gridPen, new Point(plotRect.Left, sy), new Point(plotRect.Right, sy));
            dc.DrawText(ft, new Point(plotRect.Left - ft.Width - 5, sy - ft.Height / 2));
        }

        // 坐标轴边框与标题
        dc.DrawRectangle(null, axisPen, plotRect);
        var xTitleText = _usePointAxis ? "采样点数" : "采样时间 (s)";
        var xTitle = new FormattedText(xTitleText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 10.5, textBrush, dpi);
        dc.DrawText(xTitle, new Point(plotRect.Left + (plotRect.Width - xTitle.Width) / 2, plotRect.Bottom + 19));

        // 绘制曲线
        var clipGeo = new RectangleGeometry(plotRect);
        clipGeo.Freeze();
        dc.PushClip(clipGeo);
        for (var i = 0; i < _rendered.Count; i++)
        {
            var rs = _rendered[i];
            var pen = FrozenPen(rs.Color, 2.0, PenLineJoin.Round);
            if (rs.X.Length == 1)
            {
                var px = DataToScreenX(rs.X[0], plotRect);
                var py = DataToScreenY(rs.Y[0], plotRect);
                dc.DrawEllipse(FrozenBrush(rs.Color), null, new Point(px, py), 3, 3);
                continue;
            }
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(DataToScreenX(rs.X[0], plotRect), DataToScreenY(rs.Y[0], plotRect)), false, false);
                for (var j = 1; j < rs.X.Length; j++)
                    ctx.LineTo(new Point(DataToScreenX(rs.X[j], plotRect), DataToScreenY(rs.Y[j], plotRect)), true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(null, pen, geo);
        }
        dc.Pop();

        // 空状态提示
        if (_rendered.Count == 0)
        {
            var hint = _series.Count == 0
                ? "点击上方「+ 添加曲线」后显示实时波形"
                : "等待匹配的 CAN 帧数据…";
            var ft = new FormattedText(hint, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 12.5, textBrush, dpi);
            dc.DrawText(ft, new Point(plotRect.Left + (plotRect.Width - ft.Width) / 2, plotRect.Top + (plotRect.Height - ft.Height) / 2));
        }

        // 左上角图例（与 JLinkWatch addLegend 类似）
        DrawLegend(dc, plotRect, typeface, dpi, titleColor);

        // 悬停最近点标记与提示框（参考 JLinkWatch update_curve_hover）
        if (_hoverPoint.HasValue && plotRect.Contains(_hoverPoint.Value) && _rendered.Count > 0)
            DrawHover(dc, plotRect, _hoverPoint.Value, typeface, dpi);
    }

    private void DrawLegend(DrawingContext dc, Rect plotRect, Typeface typeface, double dpi, Color titleColor)
    {
        var active = _series.Where(s => s.Config.Enabled && s.IsValid).ToList();
        if (active.Count == 0) return;

        var items = new List<(Color Color, FormattedText Text)>(active.Count);
        double maxWidth = 0;
        double totalHeight = 6;
        var brush = new SolidColorBrush(titleColor);
        foreach (var s in active)
        {
            var label = string.IsNullOrWhiteSpace(s.Config.Name) ? $"0x{s.Rule.Id:X} [{s.Config.ByteRange}]" : s.Config.Name;
            if (s.Count > 0) label += $"  {s.Config.LatestValueText}";
            var ft = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 11, brush, dpi);
            items.Add((ParseColor(s.Config.ColorHex), ft));
            maxWidth = Math.Max(maxWidth, ft.Width);
            totalHeight += Math.Max(16, ft.Height + 3);
        }

        var box = new Rect(plotRect.Left + 10, plotRect.Top + 10, Math.Min(plotRect.Width - 20, maxWidth + 34), totalHeight + 4);
        var bg = _darkMode ? Color.FromArgb(205, 20, 26, 35) : Color.FromArgb(220, 255, 255, 255);
        var border = _darkMode ? Color.FromArgb(140, 58, 70, 90) : Color.FromArgb(140, 203, 213, 225);
        dc.DrawRoundedRectangle(new SolidColorBrush(bg), new Pen(new SolidColorBrush(border), 1), box, 5, 5);

        var y = box.Top + 5;
        foreach (var (color, ft) in items)
        {
            var lineY = y + ft.Height / 2;
            dc.DrawLine(new Pen(new SolidColorBrush(color), 2.5), new Point(box.Left + 8, lineY), new Point(box.Left + 22, lineY));
            dc.DrawText(ft, new Point(box.Left + 28, y));
            y += Math.Max(16, ft.Height + 3);
        }
    }

    private void DrawHover(DrawingContext dc, Rect plotRect, Point mouse, Typeface typeface, double dpi)
    {
        const double radiusSq = 144; // 12px 半径
        var bestDist = radiusSq;
        (double X, double Y, Point Screen, Color Color, CurveSeriesData Data)? hit = null;

        for (var i = 0; i < _rendered.Count; i++)
        {
            var rs = _rendered[i];
            var n = rs.X.Length;
            for (var j = 0; j < n; j++)
            {
                var ax = DataToScreenX(rs.X[j], plotRect);
                var ay = DataToScreenY(rs.Y[j], plotRect);
                if (j + 1 < n)
                {
                    var bx = DataToScreenX(rs.X[j + 1], plotRect);
                    var by = DataToScreenY(rs.Y[j + 1], plotRect);
                    var dx = bx - ax;
                    var dy = by - ay;
                    var lenSq = dx * dx + dy * dy;
                    var t = lenSq > 1e-6 ? Math.Clamp(((mouse.X - ax) * dx + (mouse.Y - ay) * dy) / lenSq, 0, 1) : 0;
                    var projX = ax + t * dx;
                    var projY = ay + t * dy;
                    var distSq = (projX - mouse.X) * (projX - mouse.X) + (projY - mouse.Y) * (projY - mouse.Y);
                    if (distSq <= bestDist)
                    {
                        var sampleIdx = t <= 0.5 ? j : j + 1;
                        var sx = DataToScreenX(rs.X[sampleIdx], plotRect);
                        var sy = DataToScreenY(rs.Y[sampleIdx], plotRect);
                        hit = (rs.X[sampleIdx], rs.Y[sampleIdx], new Point(sx, sy), rs.Color, rs.Data);
                        bestDist = distSq;
                    }
                }
                else
                {
                    var distSq = (ax - mouse.X) * (ax - mouse.X) + (ay - mouse.Y) * (ay - mouse.Y);
                    if (distSq <= bestDist)
                    {
                        hit = (rs.X[j], rs.Y[j], new Point(ax, ay), rs.Color, rs.Data);
                        bestDist = distSq;
                    }
                }
            }
        }

        if (hit is null) return;

        var h = hit.Value;
        var guidePen = new Pen(new SolidColorBrush(Color.FromArgb(110, 148, 163, 184)), 1) { DashStyle = DashStyles.Dash };
        dc.DrawLine(guidePen, new Point(h.Screen.X, plotRect.Top), new Point(h.Screen.X, plotRect.Bottom));
        dc.DrawEllipse(new SolidColorBrush(h.Color), new Pen(Brushes.White, 1.8), h.Screen, 4.5, 4.5);

        var name = string.IsNullOrWhiteSpace(h.Data.Config.Name) ? $"0x{h.Data.Rule.Id:X}" : h.Data.Config.Name;
        var valueStr = CurveParserService.FormatValue(h.Y, h.Data.Rule.IsFloat);
        var xStr = _usePointAxis ? $"#{h.X:F0}" : $"{h.X:F3}s";
        var label = $"{name}: {valueStr}  ({xStr})";
        var ft = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 11, Brushes.White, dpi);
        var padX = 8.0;
        var padY = 4.0;
        var w = ft.Width + padX * 2;
        var ht = ft.Height + padY * 2;
        var left = h.Screen.X + 12 + w > plotRect.Right;
        var below = h.Screen.Y - 12 - ht < plotRect.Top;
        var tx = left ? h.Screen.X - 12 - w : h.Screen.X + 12;
        var ty = below ? h.Screen.Y + 12 : h.Screen.Y - 12 - ht;
        var tipRect = new Rect(tx, ty, w, ht);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(30, 41, 59)), new Pen(new SolidColorBrush(h.Color), 1), tipRect, 4, 4);
        dc.DrawText(ft, new Point(tx + padX, ty + padY));
    }

    private double DataToScreenX(double x, Rect r) => r.Left + (x - _xMin) / Math.Max(1e-9, _xMax - _xMin) * r.Width;
    private double DataToScreenY(double y, Rect r) => r.Bottom - (y - _yMin) / Math.Max(1e-9, _yMax - _yMin) * r.Height;
    private double ScreenToDataX(double sx, Rect r) => _xMin + (sx - r.Left) / Math.Max(1e-9, r.Width) * (_xMax - _xMin);
    private double ScreenToDataY(double sy, Rect r) => _yMin + (r.Bottom - sy) / Math.Max(1e-9, r.Height) * (_yMax - _yMin);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var pos = e.GetPosition(this);
        var plotRect = GetPlotRect();
        if (_isPanning && e.LeftButton == MouseButtonState.Pressed)
        {
            var dx = (pos.X - _panStartScreen.X) / Math.Max(1, plotRect.Width) * (_panStartXMax - _panStartXMin);
            var dy = (pos.Y - _panStartScreen.Y) / Math.Max(1, plotRect.Height) * (_panStartYMax - _panStartYMin);
            _xMin = _panStartXMin - dx;
            _xMax = _panStartXMax - dx;
            if (!_autoY)
            {
                _yMin = _panStartYMin + dy;
                _yMax = _panStartYMax + dy;
            }
            ViewRangeChangedManually?.Invoke(_xMin, _xMax);
            InvalidateVisual();
            return;
        }
        _hoverPoint = plotRect.Contains(pos) ? pos : null;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hoverPoint = null;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(this);
        if (!GetPlotRect().Contains(pos)) return;
        _isPanning = true;
        _panStartScreen = pos;
        _panStartXMin = _xMin;
        _panStartXMax = _xMax;
        _panStartYMin = _yMin;
        _panStartYMax = _yMax;
        CaptureMouse();
        Cursor = Cursors.SizeAll;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_isPanning) return;
        _isPanning = false;
        ReleaseMouseCapture();
        Cursor = Cursors.Cross;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var pos = e.GetPosition(this);
        var plotRect = GetPlotRect();
        if (!plotRect.Contains(pos)) return;

        var factor = e.Delta > 0 ? 0.8 : 1.25;
        var anchorX = ScreenToDataX(pos.X, plotRect);
        var newXMin = anchorX - (anchorX - _xMin) * factor;
        var newXMax = anchorX + (_xMax - anchorX) * factor;
        if (newXMax - newXMin < 0.05) return;

        _xMin = Math.Max(0, newXMin);
        _xMax = Math.Max(_xMin + 0.05, newXMax);

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            _autoY = false;
            var anchorY = ScreenToDataY(pos.Y, plotRect);
            _yMin = anchorY - (anchorY - _yMin) * factor;
            _yMax = anchorY + (_yMax - anchorY) * factor;
        }

        ViewRangeChangedManually?.Invoke(_xMin, _xMax);
        InvalidateVisual();
    }

    internal static SolidColorBrush FrozenBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    internal static Pen FrozenPen(Color color, double thickness, PenLineJoin join = PenLineJoin.Miter)
    {
        var p = new Pen(FrozenBrush(color), thickness) { LineJoin = join };
        p.Freeze();
        return p;
    }

    internal static Color ParseColor(string? hex)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex))
                return (Color)ColorConverter.ConvertFromString(hex);
        }
        catch { }
        return Color.FromRgb(37, 99, 235);
    }

    private static List<double> ComputeTicks(double min, double max, int targetCount)
    {
        var ticks = new List<double>();
        var range = max - min;
        if (!double.IsFinite(range) || range <= 0) return ticks;
        var roughStep = range / Math.Max(1, targetCount);
        var pow10 = Math.Pow(10, Math.Floor(Math.Log10(roughStep)));
        var fraction = roughStep / pow10;
        var niceFraction = fraction switch
        {
            <= 1 => 1,
            <= 2 => 2,
            <= 5 => 5,
            _ => 10
        };
        var step = niceFraction * pow10;
        var start = Math.Ceiling(min / step) * step;
        for (var v = start; v <= max + step * 0.001 && ticks.Count < 32; v += step)
            ticks.Add(Math.Abs(v) < step * 1e-9 ? 0 : v);
        return ticks;
    }

    private static string FormatAxisNumber(double value)
    {
        if (Math.Abs(value) < 1e-9) return "0";
        if (Math.Abs(value) >= 1_000_000 || Math.Abs(value) < 0.001)
            return value.ToString("G4", CultureInfo.InvariantCulture);
        if (Math.Abs(value - Math.Round(value)) < 1e-6)
            return ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture);
        return value.ToString("G5", CultureInfo.InvariantCulture);
    }
}

public sealed class CurveTimelineSurface : FrameworkElement
{
    private IReadOnlyList<CurveSeriesData> _series = [];
    private double _totalStart;
    private double _totalEnd = CurvePlotSurface.LiveWindowSeconds;
    private double _regionStart;
    private double _regionEnd = CurvePlotSurface.LiveWindowSeconds;
    private bool _darkMode;
    private bool _usePointAxis;

    private enum DragMode { None, Move, ResizeLeft, ResizeRight }
    private DragMode _dragMode;
    private Point _dragStartPoint;
    private double _dragStartRegionA;
    private double _dragStartRegionB;

    public event Action<double, double>? RegionChanged;

    public CurveTimelineSurface()
    {
        ClipToBounds = true;
        Height = 54;
        Cursor = Cursors.Hand;
    }

    public void SetTheme(bool darkMode)
    {
        _darkMode = darkMode;
        InvalidateVisual();
    }

    public void SetState(IReadOnlyList<CurveSeriesData> series, double totalStart, double totalEnd, double regionStart, double regionEnd, bool usePointAxis = false)
    {
        _series = series;
        _usePointAxis = usePointAxis;
        _totalStart = totalStart;
        _totalEnd = Math.Max(totalStart + (usePointAxis ? 1.0 : 0.1), totalEnd);
        _regionStart = regionStart;
        _regionEnd = Math.Max(regionStart + (usePointAxis ? 1.0 : 0.05), regionEnd);
        InvalidateVisual();
    }

    private Rect GetInnerRect() => new(14, 4, Math.Max(10, ActualWidth - 28), Math.Max(10, ActualHeight - 24));

    protected override void OnRender(DrawingContext dc)
    {
        var bg = _darkMode ? Color.FromRgb(17, 23, 32) : Color.FromRgb(248, 250, 252);
        var border = _darkMode ? Color.FromRgb(58, 70, 90) : Color.FromRgb(211, 217, 227);
        var textColor = _darkMode ? Color.FromRgb(170, 181, 198) : Color.FromRgb(105, 115, 134);

        dc.DrawRectangle(CurvePlotSurface.FrozenBrush(bg), null, new Rect(0, 0, ActualWidth, ActualHeight));
        var inner = GetInnerRect();
        if (inner.Width < 10 || inner.Height < 6) return;

        dc.DrawRectangle(null, CurvePlotSurface.FrozenPen(border, 1), inner);

        // 计算全局 Y 范围
        var yMin = double.PositiveInfinity;
        var yMax = double.NegativeInfinity;
        var active = new List<CurveSeriesData>(_series.Count);
        foreach (var s in _series)
        {
            if (!s.Config.Enabled || !s.IsValid || s.Count == 0) continue;
            active.Add(s);
            for (var i = 0; i < s.Count; i++)
            {
                var v = s.Values[i];
                if (v < yMin) yMin = v;
                if (v > yMax) yMax = v;
            }
        }

        if (active.Count > 0 && double.IsFinite(yMin) && double.IsFinite(yMax))
        {
            if (Math.Abs(yMax - yMin) < 1e-9) { yMin -= 1; yMax += 1; }
            var ySpan = yMax - yMin;
            var pad = ySpan * 0.08;
            yMin -= pad;
            yMax += pad;
            ySpan = yMax - yMin;

            var miniClip = new RectangleGeometry(inner);
            miniClip.Freeze();
            dc.PushClip(miniClip);

            var pixelWidth = Math.Max(1, (int)Math.Ceiling(inner.Width));
            foreach (var s in active)
            {
                var color = CurvePlotSurface.ParseColor(s.Config.ColorHex);
                var xData = s.GetXAxis(_usePointAxis);
                var n = s.Count;
                if (n <= pixelWidth)
                {
                    if (n < 2) continue;
                    var pen = CurvePlotSurface.FrozenPen(color, 1.1, PenLineJoin.Round);
                    var geo = new StreamGeometry();
                    using (var ctx = geo.Open())
                    {
                        ctx.BeginFigure(new Point(TimeToX(xData[0], inner), inner.Bottom - (s.Values[0] - yMin) / ySpan * inner.Height), false, false);
                        for (var i = 1; i < n; i++)
                            ctx.LineTo(new Point(TimeToX(xData[i], inner), inner.Bottom - (s.Values[i] - yMin) / ySpan * inner.Height), true, false);
                    }
                    geo.Freeze();
                    dc.DrawGeometry(null, pen, geo);
                }
                else
                {
                    // 高密度信号按像素列绘制包络（min~max 竖条），避免缩略图锯齿混叠
                    var binMin = new double[pixelWidth];
                    var binMax = new double[pixelWidth];
                    var binHas = new bool[pixelWidth];
                    var tSpan = Math.Max(1e-9, _totalEnd - _totalStart);

                    for (var i = 0; i < n; i++)
                    {
                        var px = (int)((xData[i] - _totalStart) / tSpan * (pixelWidth - 1));
                        if (px < 0 || px >= pixelWidth) continue;
                        var v = s.Values[i];
                        if (!binHas[px])
                        {
                            binHas[px] = true;
                            binMin[px] = v;
                            binMax[px] = v;
                        }
                        else
                        {
                            if (v < binMin[px]) binMin[px] = v;
                            if (v > binMax[px]) binMax[px] = v;
                        }
                    }

                    var lineColor = Color.FromArgb(200, color.R, color.G, color.B);
                    var envPen = CurvePlotSurface.FrozenPen(lineColor, 1.0);
                    var fillBrush = CurvePlotSurface.FrozenBrush(Color.FromArgb(70, color.R, color.G, color.B));
                    var geo = new StreamGeometry();
                    var hasOpenFigure = false;
                    var anyPrev = false;
                    var prevX = 0.0;
                    var prevMidY = 0.0;
                    using (var ctx = geo.Open())
                    {
                        for (var px = 0; px < pixelWidth; px++)
                        {
                            if (!binHas[px]) continue;
                            var sx = inner.Left + px;
                            var syTop = inner.Bottom - (binMax[px] - yMin) / ySpan * inner.Height;
                            var syBot = inner.Bottom - (binMin[px] - yMin) / ySpan * inner.Height;
                            var mid = (syTop + syBot) / 2;
                            if (syBot - syTop < 1.0)
                            {
                                if (!hasOpenFigure)
                                {
                                    ctx.BeginFigure(new Point(sx, mid), false, false);
                                    hasOpenFigure = true;
                                }
                                else
                                {
                                    ctx.LineTo(new Point(sx, mid), true, false);
                                }
                            }
                            else
                            {
                                if (anyPrev && px - prevX <= 3)
                                {
                                    if (!hasOpenFigure)
                                        ctx.BeginFigure(new Point(prevX, prevMidY), false, false);
                                    ctx.LineTo(new Point(sx, mid), true, false);
                                }
                                else
                                {
                                    ctx.BeginFigure(new Point(sx, mid), false, false);
                                }
                                hasOpenFigure = true;
                                dc.DrawRectangle(fillBrush, null, new Rect(sx - 0.5, syTop, 1.0, Math.Max(1.0, syBot - syTop)));
                            }
                            prevX = sx;
                            prevMidY = mid;
                            anyPrev = true;
                        }
                    }
                    geo.Freeze();
                    dc.DrawGeometry(null, envPen, geo);
                }
            }
            dc.Pop();
        }

        // 选区覆盖层（参考 JLinkWatch LinearRegionItem）
        var rx1 = Math.Clamp(TimeToX(_regionStart, inner), inner.Left, inner.Right);
        var rx2 = Math.Clamp(TimeToX(_regionEnd, inner), inner.Left, inner.Right);
        if (rx2 - rx1 < 4) rx2 = Math.Min(inner.Right, rx1 + 4);
        var regionRect = new Rect(rx1, inner.Top, Math.Max(4, rx2 - rx1), inner.Height);
        dc.DrawRectangle(
            CurvePlotSurface.FrozenBrush(Color.FromArgb(40, 37, 99, 235)),
            CurvePlotSurface.FrozenPen(Color.FromRgb(147, 180, 250), 1.5),
            regionRect);

        // 时间范围文字
        var typeface = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var brush = CurvePlotSurface.FrozenBrush(textColor);
        var startLabel = _usePointAxis ? $"{_totalStart:F0}点" : $"{_totalStart:F1}s";
        var endLabel = _usePointAxis ? $"{_totalEnd:F0}点" : $"{_totalEnd:F1}s";
        var startFt = new FormattedText(startLabel, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 9.5, brush, dpi);
        var endFt = new FormattedText(endLabel, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 9.5, brush, dpi);
        dc.DrawText(startFt, new Point(inner.Left, inner.Bottom + 3));
        dc.DrawText(endFt, new Point(inner.Right - endFt.Width, inner.Bottom + 3));
    }

    private double TimeToX(double t, Rect r) => r.Left + (t - _totalStart) / Math.Max(1e-9, _totalEnd - _totalStart) * r.Width;
    private double XToTime(double x, Rect r) => _totalStart + Math.Clamp((x - r.Left) / Math.Max(1e-9, r.Width), 0, 1) * (_totalEnd - _totalStart);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(this);
        var inner = GetInnerRect();
        if (!inner.Contains(pos)) return;

        var rx1 = TimeToX(_regionStart, inner);
        var rx2 = TimeToX(_regionEnd, inner);
        _dragStartPoint = pos;
        _dragStartRegionA = _regionStart;
        _dragStartRegionB = _regionEnd;

        if (Math.Abs(pos.X - rx1) <= 6) _dragMode = DragMode.ResizeLeft;
        else if (Math.Abs(pos.X - rx2) <= 6) _dragMode = DragMode.ResizeRight;
        else if (pos.X >= rx1 && pos.X <= rx2) _dragMode = DragMode.Move;
        else
        {
            var center = XToTime(pos.X, inner);
            var half = (_regionEnd - _regionStart) / 2;
            var a = Math.Max(_totalStart, center - half);
            var b = Math.Min(_totalEnd, a + half * 2);
            if (b - a < half * 2) a = Math.Max(_totalStart, b - half * 2);
            _regionStart = a;
            _regionEnd = b;
            _dragStartRegionA = a;
            _dragStartRegionB = b;
            _dragMode = DragMode.Move;
            RegionChanged?.Invoke(_regionStart, _regionEnd);
            InvalidateVisual();
        }
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var pos = e.GetPosition(this);
        var inner = GetInnerRect();
        if (_dragMode == DragMode.None)
        {
            var rx1 = TimeToX(_regionStart, inner);
            var rx2 = TimeToX(_regionEnd, inner);
            if (Math.Abs(pos.X - rx1) <= 6 || Math.Abs(pos.X - rx2) <= 6) Cursor = Cursors.SizeWE;
            else if (pos.X >= rx1 && pos.X <= rx2) Cursor = Cursors.SizeAll;
            else Cursor = Cursors.Hand;
            return;
        }

        var dt = (pos.X - _dragStartPoint.X) / Math.Max(1, inner.Width) * (_totalEnd - _totalStart);
        var span = _dragStartRegionB - _dragStartRegionA;
        if (_dragMode == DragMode.Move)
        {
            var a = Math.Clamp(_dragStartRegionA + dt, _totalStart, Math.Max(_totalStart, _totalEnd - span));
            _regionStart = a;
            _regionEnd = a + span;
        }
        else if (_dragMode == DragMode.ResizeLeft)
        {
            _regionStart = Math.Clamp(_dragStartRegionA + dt, _totalStart, _dragStartRegionB - 0.05);
        }
        else if (_dragMode == DragMode.ResizeRight)
        {
            _regionEnd = Math.Clamp(_dragStartRegionB + dt, _dragStartRegionA + 0.05, _totalEnd);
        }

        RegionChanged?.Invoke(_regionStart, _regionEnd);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_dragMode == DragMode.None) return;
        _dragMode = DragMode.None;
        ReleaseMouseCapture();
    }
}
