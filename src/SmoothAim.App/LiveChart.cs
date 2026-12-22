using System.Globalization;
using System.Windows;
using System.Windows.Media;
using SmoothAim.Core;

namespace SmoothAim.App;

/// <summary>Gráfico em tempo real: movimento original (cinzento) vs filtrado (cor de destaque).</summary>
public sealed class LiveChart : FrameworkElement
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(
        nameof(Data), typeof(ChartData), typeof(LiveChart), new PropertyMetadata(null, (d, e) => ((LiveChart)d).OnData((ChartData?)e.OldValue, (ChartData?)e.NewValue)));

    public ChartData? Data { get => (ChartData?)GetValue(DataProperty); set => SetValue(DataProperty, value); }

    private double _scale = 10;
    private static readonly Pen RawPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x8A, 0x94, 0xA8)), 1.4));
    private static readonly Pen FiltPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x5B, 0x8C, 0xFF)), 2.0));
    private static readonly Pen GridPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x1E, 0x26, 0x38)), 1));

    private static Pen Frozen(Pen p) { p.LineJoin = PenLineJoin.Round; p.Freeze(); return p; }

    private void OnData(ChartData? o, ChartData? n)
    {
        if (o != null) o.Updated -= Redraw;
        if (n != null) n.Updated += Redraw;
    }

    private void Redraw() => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x09, 0x0C, 0x14)), null, new Rect(0, 0, w, h), 8, 8);
        for (int i = 1; i < 4; i++) dc.DrawLine(GridPen, new Point(0, h * i / 4), new Point(w, h * i / 4));
        var data = Data;
        if (data == null || w < 10 || h < 10) return;

        int n = ChartData.Capacity;
        double max = 1;
        for (int i = 0; i < n; i++) { var p = data.At(i); max = Math.Max(max, Math.Max(p.Raw, p.Filtered)); }
        _scale = max > _scale ? max : _scale * 0.97 + max * 0.03;   // escala suave
        double sc = (h - 10) / (_scale * 1.1);

        DrawSeries(dc, data, n, w, h, sc, RawPen, raw: true);
        DrawSeries(dc, data, n, w, h, sc, FiltPen, raw: false);

        var label = new FormattedText($"{_scale:0} contagens / amostra", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 11, new SolidColorBrush(Color.FromRgb(0x6B, 0x75, 0x8C)), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(label, new Point(8, 4));
    }

    private static void DrawSeries(DrawingContext dc, ChartData data, int n, double w, double h, double sc, Pen pen, bool raw)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            for (int i = 0; i < n; i++)
            {
                var p = data.At(i);
                double v = raw ? p.Raw : p.Filtered;
                var pt = new Point(w * i / (n - 1), h - 5 - v * sc);
                if (i == 0) ctx.BeginFigure(pt, false, false); else ctx.LineTo(pt, true, true);
            }
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }
}
