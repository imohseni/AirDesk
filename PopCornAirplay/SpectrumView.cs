using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace PopCornAirplay;

// The receiver supplies twelve frequency bands from decoded audio.
public sealed class SpectrumView : FrameworkElement
{
    private readonly double[] target = new double[12], current = new double[12];
    private long lastSample, lastFrame;
    private const int BarCount = 36;
    private readonly SolidColorBrush[] fills = new SolidColorBrush[BarCount], glows = new SolidColorBrush[BarCount];
    public SpectrumView()
    {
        for (int i = 0; i < BarCount; i++) {
            double t = i / (double)(BarCount - 1);
            byte r = (byte)(91 + 87*t), g = (byte)(232 - 85*t), b = (byte)(204 + 48*t);
            fills[i] = new SolidColorBrush(Color.FromRgb(r, g, b));
            glows[i] = new SolidColorBrush(Color.FromArgb(45, r, g, b));
            fills[i].Freeze(); glows[i].Freeze();
        }
        Loaded += (_, _) => CompositionTarget.Rendering += RenderFrame;
        Unloaded += (_, _) => { CompositionTarget.Rendering -= RenderFrame; lastFrame = 0; };
        IsHitTestVisible = false;
    }
    public void SetBands(string[] values)
    {
        if (values.Length != 12) return;
        for (int i = 0; i < 12; i++)
            if (int.TryParse(values[i], out int n)) target[i] = Math.Clamp(n / 100.0, 0, 1);
        lastSample = Stopwatch.GetTimestamp();
    }
    private void RenderFrame(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        double dt = lastFrame == 0 ? 1 / 60.0 : Math.Min(.1, Stopwatch.GetElapsedTime(lastFrame, now).TotalSeconds);
        lastFrame = now;
        bool fresh = lastSample != 0 && Stopwatch.GetElapsedTime(lastSample, now).TotalSeconds < .4;
        bool moving = false;
        for (int i = 0; i < 12; i++) {
            double goal = fresh ? target[i] : 0;
            current[i] += (goal - current[i]) * (1 - Math.Exp(-dt * (goal > current[i] ? 18 : 7)));
            if (Math.Abs(goal - current[i]) > .001) moving = true;
        }
        if (moving || fresh) InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        double cell = ActualWidth / BarCount, width = Math.Max(1.5, cell * .60);
        for (int i = 0; i < BarCount; i++) {
            double p = i * 11.0 / (BarCount - 1);
            int lo = (int)p, hi = Math.Min(11, lo + 1);
            double level = current[lo] + (current[hi] - current[lo]) * (p - lo);
            double h = Math.Max(3, level * (ActualHeight - 5));
            double x = i * cell + (cell - width) / 2, y = ActualHeight - h;
            dc.DrawRoundedRectangle(glows[i], null, new Rect(x - .6, y - .6, width + 1.2, h + .6), width / 2, width / 2);
            dc.DrawRoundedRectangle(fills[i], null, new Rect(x, y, width, h), width / 2, width / 2);
        }
    }
}
