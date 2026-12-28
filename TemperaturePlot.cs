using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace ProbeCast;

public sealed class TemperaturePlot : Control
{
    public static readonly StyledProperty<PlotModel> PlotProperty =
        AvaloniaProperty.Register<TemperaturePlot, PlotModel>(nameof(Plot), PlotModel.Empty);
    public static readonly StyledProperty<bool> ShowAmbientProperty =
        AvaloniaProperty.Register<TemperaturePlot, bool>(nameof(ShowAmbient), true);
    public static readonly StyledProperty<string> EmptyTextProperty =
        AvaloniaProperty.Register<TemperaturePlot, string>(nameof(EmptyText), "Waiting for readings");

    private static readonly IBrush GridBrush = new SolidColorBrush(Color.Parse("#212B3A"));
    private static readonly IBrush AxisText = new SolidColorBrush(Color.Parse("#A7B1C1"));
    private static readonly IBrush TooltipBackground = new SolidColorBrush(Color.Parse("#17202D"));
    private static readonly IBrush TooltipText = new SolidColorBrush(Color.Parse("#EAF0F7"));
    private static readonly IPen GridLine = new Pen(GridBrush);
    private static readonly Typeface LabelTypeface = Typeface.Default;
    private const double MinimumGapThresholdSeconds = 45;
    private Point? _pointer;

    static TemperaturePlot() => AffectsRender<TemperaturePlot>(PlotProperty, ShowAmbientProperty, EmptyTextProperty);

    public PlotModel Plot { get => GetValue(PlotProperty); set => SetValue(PlotProperty, value); }
    public bool ShowAmbient { get => GetValue(ShowAmbientProperty); set => SetValue(ShowAmbientProperty, value); }
    public string EmptyText { get => GetValue(EmptyTextProperty); set => SetValue(EmptyTextProperty, value); }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var area = new Rect(49, 17, Math.Max(0, Bounds.Width - 67), Math.Max(0, Bounds.Height - 50));
        if (area.Width < 1 || area.Height < 1)
            return;

        // A transparent fill keeps pointer tracking active in empty space between plot lines.
        context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));

        var series = Plot.Series;
        var scale = GetTemperatureScale(Plot, ShowAmbient);
        double timeSpan = Math.Max(1, (Plot.End - Plot.Start).TotalMilliseconds);
        double ToX(DateTimeOffset time) => area.Left + (time - Plot.Start).TotalMilliseconds / timeSpan * area.Width;
        double ToY(double value) => area.Bottom - (value - scale.Low) / (scale.High - scale.Low) * area.Height;
        DrawGrid(context, area, scale);

        using (context.PushClip(area))
        {
            if (scale.HasValues)
                DrawTargets(context, area, ToY);

            foreach (var item in series)
            {
                DrawSeries(context, item, ToX, ToY, ambient: false);
                if (ShowAmbient)
                    DrawSeries(context, item, ToX, ToY, ambient: true);
            }
        }

        if (scale.HasValues && _pointer is { } pointer && area.Contains(pointer))
            DrawHover(context, area, pointer, timeSpan);

        if (!scale.HasValues)
        {
            var text = Text(EmptyText, AxisText, 14);
            context.DrawText(text, new Point(area.Center.X - text.Width / 2, area.Center.Y - text.Height / 2));
        }
    }

    private void DrawTargets(DrawingContext context, Rect area, Func<double, double> toY)
    {
        var labels = new List<Rect>();
        foreach (var target in Plot.Targets)
        {
            if (target.Ambient && !ShowAmbient)
                continue;

            var brush = new SolidColorBrush(target.Color);
            if (target.Band is { Low: { } low, High: { } high })
                context.FillRectangle(new SolidColorBrush(target.Color, 0.11),
                    new Rect(new Point(area.Left, toY(high)), new Point(area.Right, toY(low))));

            string name = target.Ambient ? "Ambient" : "Internal";
            DrawEdge(target.Band.Low, "low");
            DrawEdge(target.Band.High, "high");

            void DrawEdge(double? edge, string label)
            {
                if (edge is not { } value)
                    return;

                double y = toY(value);
                context.DrawLine(new Pen(brush, 1, target.Ambient ? DashStyle.Dash : null),
                    new Point(area.Left, y), new Point(area.Right, y));
                var text = Text($"{name} {label} {value:0.#}°", brush);
                var box = new Rect(target.Ambient ? area.Right - text.Width - 6 : area.Left + 6,
                    label == "high" ? y - text.Height - 1 : y + 1, text.Width, text.Height);
                if (labels.Any(box.Intersects))
                    return;

                labels.Add(box);
                context.DrawText(text, box.Position);
            }
        }
    }

    private void DrawGrid(DrawingContext context, Rect area, TemperatureScale scale)
    {
        for (double value = scale.Low; value <= scale.High + 0.01; value += scale.Step)
        {
            double y = area.Bottom - (value - scale.Low) / (scale.High - scale.Low) * area.Height;
            context.DrawLine(GridLine, new Point(area.Left, y), new Point(area.Right, y));
            var text = Text($"{value:F0}°", AxisText);
            context.DrawText(text, new Point(area.Left - text.Width - 9, y - text.Height / 2));
        }

        if (!scale.HasValues)
            return;

        int intervals = (int)Math.Clamp(area.Width / 120, 2, 7);
        for (int index = 0; index <= intervals; index++)
        {
            double fraction = index / (double)intervals;
            var time = (Plot.Start + (Plot.End - Plot.Start) * fraction).ToLocalTime();
            double x = area.Left + fraction * area.Width;
            string format = Plot.End - Plot.Start < TimeSpan.FromMinutes(4) ? "h:mm:ss"
                : Plot.End - Plot.Start < TimeSpan.FromDays(1) ? "h:mm tt" : "MMM d h:mm tt";
            var text = Text(time.ToString(format), AxisText);
            double left = Math.Clamp(x - text.Width / 2, 0, Math.Max(0, Bounds.Width - text.Width));
            context.DrawText(text, new Point(left, area.Bottom + 9));
        }
    }

    private static void DrawSeries(DrawingContext context, ProbeSeries series,
        Func<DateTimeOffset, double> toX, Func<double, double> toY, bool ambient)
    {
        var path = new StreamGeometry();
        var isolated = new List<Point>();
        using (var penPath = path.Open())
        {
            ProbeSample? previous = null;
            Point? singlePoint = null;
            foreach (var sample in series.Samples)
            {
                double? celsius = ambient ? sample.Temperatures.Ambient : sample.Temperatures.Food;
                if (celsius is null)
                {
                    if (singlePoint is { } marker)
                        isolated.Add(marker);
                    if (previous is not null)
                        penPath.EndFigure(isClosed: false);
                    singlePoint = null;
                    previous = null;
                    continue;
                }

                var point = new Point(toX(sample.Timestamp), toY(ProbeTemperatures.ToFahrenheit(celsius.Value)));
                if (previous is null || IsPlotGap(previous, sample))
                {
                    if (singlePoint is { } marker)
                        isolated.Add(marker);
                    if (previous is not null)
                        penPath.EndFigure(isClosed: false);
                    singlePoint = point;
                    penPath.BeginFigure(point, isFilled: false);
                }
                else
                {
                    penPath.LineTo(point);
                    singlePoint = null;
                }
                previous = sample;
            }

            if (singlePoint is { } endMarker)
                isolated.Add(endMarker);
            if (previous is not null)
                penPath.EndFigure(isClosed: false);
        }

        var pen = new Pen(series.Brush, ambient ? 1.5 : 2.2, ambient ? DashStyle.Dash : null);
        context.DrawGeometry(null, pen, path);
        foreach (var point in isolated)
            context.DrawEllipse(series.Brush, null, point, 3, 3);
    }

    private static bool IsPlotGap(ProbeSample previous, ProbeSample current)
    {
        int interval = Math.Max(previous.PollIntervalSeconds, current.PollIntervalSeconds);
        double threshold = Math.Max(MinimumGapThresholdSeconds, interval * 1.5);
        return (current.Timestamp - previous.Timestamp).TotalSeconds > threshold;
    }

    private void DrawHover(DrawingContext context, Rect area, Point pointer, double timeSpan)
    {
        double fraction = (pointer.X - area.Left) / area.Width;
        var time = Plot.Start.AddMilliseconds(fraction * timeSpan);
        var maximumDistance = TimeSpan.FromMilliseconds(Math.Clamp(timeSpan / area.Width * 12, 5000, 45000));
        var lines = new List<FormattedText> { Text(time.ToLocalTime().ToString("MMM d  h:mm:ss tt"), TooltipText) };

        foreach (var series in Plot.Series)
        {
            var sample = NearestSample(series.Samples, time);
            if ((sample.Timestamp - time).Duration() > maximumDistance)
                continue;

            string details = FormatHover(sample.Temperatures.Food, "internal");
            if (ShowAmbient)
                details += FormatHover(sample.Temperatures.Ambient, "ambient");
            if (details.Length > 0)
                lines.Add(Text(series.Name + details, series.Brush));
        }

        if (lines.Count == 1)
            return;

        context.DrawLine(new Pen(AxisText, 1, DashStyle.Dash), new Point(pointer.X, area.Top), new Point(pointer.X, area.Bottom));
        double width = lines.Max(text => text.Width) + 22;
        double height = lines.Sum(text => text.Height + 4) + 13;
        double left = pointer.X + width + 16 < area.Right ? pointer.X + 12 : Math.Max(area.Left, pointer.X - width - 12);
        var box = new Rect(left, area.Top + 9, width, height);
        context.DrawRectangle(TooltipBackground, GridLine, box, 7, 7);

        double y = box.Top + 8;
        foreach (var line in lines)
        {
            context.DrawText(line, new Point(box.Left + 11, y));
            y += line.Height + 4;
        }
    }

    private static ProbeSample NearestSample(IReadOnlyList<ProbeSample> samples, DateTimeOffset time)
    {
        int low = 0;
        int high = samples.Count - 1;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (samples[middle].Timestamp < time)
                low = middle + 1;
            else
                high = middle;
        }

        return low > 0 && (time - samples[low - 1].Timestamp).Duration() < (samples[low].Timestamp - time).Duration()
            ? samples[low - 1]
            : samples[low];
    }

    private static string FormatHover(double? celsius, string label) => celsius is { } value
        ? $"  ·  {ProbeTemperatures.ToFahrenheit(value):F1}° {label}"
        : "";

    private static TemperatureScale GetTemperatureScale(PlotModel plot, bool ambient)
    {
        double min = double.PositiveInfinity;
        double max = double.NegativeInfinity;
        foreach (var line in plot.Series)
        {
            foreach (var sample in line.Samples)
            {
                Include(sample.Temperatures.Food);
                if (ambient)
                    Include(sample.Temperatures.Ambient);
            }
        }

        if (!double.IsFinite(min))
            return new TemperatureScale(0, 300, 75, false);

        foreach (var target in plot.Targets.Where(target => ambient || !target.Ambient))
        {
            min = Math.Min(min, target.Band.Low ?? min);
            max = Math.Max(max, target.Band.Low ?? max);
            min = Math.Min(min, target.Band.High ?? min);
            max = Math.Max(max, target.Band.High ?? max);
        }

        double ideal = Math.Max(25, max - min + 12) / 5;
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(ideal)));
        double multiple = ideal / magnitude;
        double step = magnitude * (multiple <= 1 ? 1 : multiple <= 2 ? 2 : multiple <= 5 ? 5 : 10);
        return new TemperatureScale(Math.Floor((min - step * 0.4) / step) * step,
            Math.Ceiling((max + step * 0.4) / step) * step, step, true);

        void Include(double? celsius)
        {
            if (celsius is not { } value)
                return;

            double fahrenheit = ProbeTemperatures.ToFahrenheit(value);
            min = Math.Min(min, fahrenheit);
            max = Math.Max(max, fahrenheit);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _pointer = e.GetPosition(this);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _pointer = null;
        InvalidateVisual();
    }

    private static FormattedText Text(string value, IBrush brush, double size = 11) =>
        new(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, LabelTypeface, size, brush);

    private readonly record struct TemperatureScale(double Low, double High, double Step, bool HasValues);
}
