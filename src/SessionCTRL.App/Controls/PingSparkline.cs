using System.Windows;
using System.Windows.Media;
using SessionCTRL.Core.Networking;

namespace SessionCTRL.App.Controls;

/// <summary>
/// Compact latency history strip for a Ping monitor target: one bar per recent ping (newest on the right),
/// taller bars mean higher latency, failed pings are short red bars. Draws directly via OnRender so it stays
/// cheap with dozens of targets updating every second.
/// </summary>
public sealed class PingSparkline : FrameworkElement
{
    public static readonly DependencyProperty SamplesProperty = DependencyProperty.Register(
        nameof(Samples), typeof(IReadOnlyList<PingSample>), typeof(PingSparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CapacityProperty = DependencyProperty.Register(
        nameof(Capacity), typeof(int), typeof(PingSparkline),
        new FrameworkPropertyMetadata(PingTargetTracker.HistoryLimit, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty OnlineBrushProperty = DependencyProperty.Register(
        nameof(OnlineBrush), typeof(Brush), typeof(PingSparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty OfflineBrushProperty = DependencyProperty.Register(
        nameof(OfflineBrush), typeof(Brush), typeof(PingSparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IdleBrushProperty = DependencyProperty.Register(
        nameof(IdleBrush), typeof(Brush), typeof(PingSparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<PingSample>? Samples { get => (IReadOnlyList<PingSample>?)GetValue(SamplesProperty); set => SetValue(SamplesProperty, value); }
    public int Capacity { get => (int)GetValue(CapacityProperty); set => SetValue(CapacityProperty, value); }
    public Brush? OnlineBrush { get => (Brush?)GetValue(OnlineBrushProperty); set => SetValue(OnlineBrushProperty, value); }
    public Brush? OfflineBrush { get => (Brush?)GetValue(OfflineBrushProperty); set => SetValue(OfflineBrushProperty, value); }
    public Brush? IdleBrush { get => (Brush?)GetValue(IdleBrushProperty); set => SetValue(IdleBrushProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 1 || height <= 1) return;

        var capacity = Math.Max(1, Capacity);
        var online = OnlineBrush ?? TryFindResource("Brush.Success") as Brush ?? Brushes.SeaGreen;
        var offline = OfflineBrush ?? TryFindResource("Brush.Danger") as Brush ?? Brushes.IndianRed;

        // faint baseline showing the history window
        var idle = IdleBrush ?? TryFindResource("Brush.Border") as Brush;
        if (idle != null)
        {
            idle = idle.Clone();
            idle.Opacity = 0.55;
            idle.Freeze();
            dc.DrawRoundedRectangle(idle, null, new Rect(0, height - 1, width, 1), 0.5, 0.5);
        }

        var samples = Samples;
        if (samples == null || samples.Count == 0) return;

        var maxLatency = 25.0;
        for (var i = 0; i < samples.Count; i++)
            if (samples[i].Success && samples[i].LatencyMs > maxLatency) maxLatency = samples[i].LatencyMs;

        var slot = width / capacity;
        var gap = Math.Min(2.0, slot * 0.28);
        var barWidth = Math.Max(1.0, slot - gap);
        var count = Math.Min(samples.Count, capacity);
        var start = samples.Count - count;
        var firstSlot = capacity - count;
        var radius = Math.Min(2.0, barWidth / 2);

        for (var i = 0; i < count; i++)
        {
            var sample = samples[start + i];
            var x = (firstSlot + i) * slot + gap / 2;
            double barHeight;
            Brush brush;
            if (sample.Success)
            {
                var ratio = Math.Clamp(sample.LatencyMs / maxLatency, 0.07, 1.0);
                barHeight = 9 + ratio * Math.Max(1, height - 11);
                brush = online;
            }
            else
            {
                barHeight = Math.Max(4, height * 0.34);
                brush = offline;
            }
            dc.DrawRoundedRectangle(brush, null, new Rect(x, height - barHeight, barWidth, barHeight), radius, radius);
        }
    }
}
