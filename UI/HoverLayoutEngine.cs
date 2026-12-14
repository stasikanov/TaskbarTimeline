using TaskbarTimeline.Models;

namespace TaskbarTimeline.UI;

/// <summary>
/// Computes cluster-aware 1-to-3 row card geometry for the expanded hover timeline
/// and vertical interval subtraction for marker text protection.
/// </summary>
public static class HoverLayoutEngine
{
    public sealed record LayoutInput(TimelineEvent Event, double StartFrac, double EndFrac);

    public sealed record LayoutItem(
        TimelineEvent Event,
        double X,
        double Width,
        int Row,
        int RowCount,
        bool HasOverlap);

    public static List<LayoutItem> ComputeLayout(
        IReadOnlyList<TimelineEvent> events,
        DateTime civilDateInTargetTz,
        TimeZoneInfo tz,
        double canvasWidth,
        double minEventWidthPx,
        bool stackOverlapsInHover = true)
    {
        return AssignOverlapLanes(events, civilDateInTargetTz, tz, canvasWidth, minEventWidthPx, stackOverlapsInHover);
    }

    public static List<LayoutItem> AssignOverlapLanes(
        IReadOnlyList<TimelineEvent> events,
        DateTime civilDateInTargetTz,
        TimeZoneInfo tz,
        double canvasWidth,
        double minEventWidthPx,
        bool stackOverlapsInHover = true)
    {
        if (events.Count == 0 || canvasWidth <= 0)
        {
            return new List<LayoutItem>();
        }

        var inputs = new List<LayoutInput>(events.Count);
        foreach (TimelineEvent ev in events)
        {
            (double startFrac, double endFrac) = ev.GetDayFractionRange(civilDateInTargetTz, tz);
            inputs.Add(new LayoutInput(ev, startFrac, endFrac));
        }

        return ComputeLayout(inputs, canvasWidth, minEventWidthPx, stackOverlapsInHover);
    }

    public static List<LayoutItem> ComputeLayout(
        IReadOnlyList<LayoutInput> inputs,
        double canvasWidth,
        double minEventWidthPx,
        bool stackOverlapsInHover = true)
    {
        var result = new List<LayoutItem>();
        if (inputs.Count == 0 || canvasWidth <= 0)
        {
            return result;
        }

        double clampedMinWidth = Math.Clamp(minEventWidthPx, 1.0, canvasWidth);
        var rects = new List<(TimelineEvent Event, double X, double Right)>(inputs.Count);

        foreach (LayoutInput input in inputs)
        {
            double s = Math.Clamp(input.StartFrac, 0.0, 1.0);
            double e = Math.Clamp(input.EndFrac, s, 1.0);
            double rawX = s * canvasWidth;
            double rawEnd = e * canvasWidth;
            double width = Math.Max(clampedMinWidth, rawEnd - rawX);
            width = Math.Min(width, canvasWidth);
            double x = Math.Min(rawX, Math.Max(0.0, canvasWidth - width));
            double right = Math.Min(canvasWidth, x + width);
            rects.Add((input.Event, x, right));
        }

        rects.Sort((a, b) =>
        {
            int cmp = a.X.CompareTo(b.X);
            if (cmp != 0) return cmp;
            cmp = a.Right.CompareTo(b.Right);
            if (cmp != 0) return cmp;
            return a.Event.Start.CompareTo(b.Event.Start);
        });

        // Group into connected overlapping clusters
        const double epsilon = 0.001;
        int clusterStart = 0;
        double clusterMaxRight = rects[0].Right;

        for (int i = 1; i <= rects.Count; i++)
        {
            bool continuesCluster = i < rects.Count && rects[i].X < clusterMaxRight - epsilon;
            if (continuesCluster)
            {
                if (rects[i].Right > clusterMaxRight)
                {
                    clusterMaxRight = rects[i].Right;
                }
                continue;
            }

            EmitCluster(rects, clusterStart, i - clusterStart, stackOverlapsInHover, result);
            if (i < rects.Count)
            {
                clusterStart = i;
                clusterMaxRight = rects[i].Right;
            }
        }

        return result;
    }

    private static void EmitCluster(
        List<(TimelineEvent Event, double X, double Right)> rects,
        int startIndex,
        int count,
        bool stackOverlapsInHover,
        List<LayoutItem> result)
    {
        if (count == 1)
        {
            var single = rects[startIndex];
            result.Add(new LayoutItem(single.Event, single.X, Math.Max(1.0, single.Right - single.X), Row: 0, RowCount: 1, HasOverlap: false));
            return;
        }

        if (!stackOverlapsInHover)
        {
            for (int i = startIndex; i < startIndex + count; i++)
            {
                var item = rects[i];
                result.Add(new LayoutItem(item.Event, item.X, Math.Max(1.0, item.Right - item.X), Row: 0, RowCount: 1, HasOverlap: true));
            }
            return;
        }

        const int maxLanes = 3;
        const double epsilon = 0.001;
        double[] laneRights = { double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity };
        var assigned = new List<(TimelineEvent Event, double X, double Width, int Row)>(count);
        int maxRowUsed = 0;

        for (int i = startIndex; i < startIndex + count; i++)
        {
            var item = rects[i];
            int chosenLane = -1;
            for (int lane = 0; lane < maxLanes; lane++)
            {
                if (laneRights[lane] <= item.X + epsilon)
                {
                    chosenLane = lane;
                    break;
                }
            }

            if (chosenLane < 0)
            {
                // All 3 lanes busy: pick the lane that frees earliest
                chosenLane = 0;
                for (int lane = 1; lane < maxLanes; lane++)
                {
                    if (laneRights[lane] < laneRights[chosenLane])
                    {
                        chosenLane = lane;
                    }
                }
            }

            laneRights[chosenLane] = Math.Max(laneRights[chosenLane], item.Right);
            if (chosenLane > maxRowUsed)
            {
                maxRowUsed = chosenLane;
            }

            assigned.Add((item.Event, item.X, Math.Max(1.0, item.Right - item.X), chosenLane));
        }

        int rowCount = Math.Clamp(maxRowUsed + 1, 2, maxLanes);
        foreach (var entry in assigned)
        {
            result.Add(new LayoutItem(entry.Event, entry.X, entry.Width, entry.Row, rowCount, HasOverlap: true));
        }
    }

    /// <summary>
    /// Subtracts blocked vertical intervals (e.g. event card bounds) from [rangeTop, rangeBottom]
    /// so vertical markers can render cleanly around cards without crossing card text.
    /// </summary>
    public static List<(double Top, double Bottom)> SubtractVerticalIntervals(
        double rangeTop,
        double rangeBottom,
        IEnumerable<(double Top, double Bottom)> blockedIntervals)
    {
        var result = new List<(double Top, double Bottom)>();
        if (rangeBottom <= rangeTop)
        {
            return result;
        }

        var clamped = new List<(double Top, double Bottom)>();
        foreach ((double t, double b) in blockedIntervals)
        {
            double ct = Math.Max(rangeTop, t);
            double cb = Math.Min(rangeBottom, b);
            if (cb > ct)
            {
                clamped.Add((ct, cb));
            }
        }

        if (clamped.Count == 0)
        {
            result.Add((rangeTop, rangeBottom));
            return result;
        }

        clamped.Sort((a, b) => a.Top.CompareTo(b.Top));

        double cursor = rangeTop;
        foreach ((double bt, double bb) in clamped)
        {
            if (bt > cursor)
            {
                result.Add((cursor, bt));
            }
            if (bb > cursor)
            {
                cursor = bb;
            }
        }

        if (cursor < rangeBottom)
        {
            result.Add((cursor, rangeBottom));
        }

        return result;
    }
}
