using System;
using System.Collections.Generic;

namespace Nmea.Diagnostics;

internal readonly record struct Sample(double Time, double Value, bool Gap = false);

// Bounded circular storage. No allocations on insert, including invalid samples.
internal sealed class SampleHistory(int capacity)
{
    private readonly Sample[] points = new Sample[capacity];
    private int head;
    internal int Count { get; private set; }
    internal long Evicted { get; private set; }
    internal Sample this[int i] => points[(head + i) % points.Length];

    // Last eight display samples. A blank separates runs even when a missed
    // deadline was detected between two otherwise valid observations.
    internal string Sparkline()
    {
        const string bars = "▁▂▃▄▅▆▇█";
        int start = Math.Max(0,Count - 8);
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        for (int i = start; i < Count; ++i)
        {
            double v = this[i].Value;
            if (!double.IsFinite(v)) continue;
            min = Math.Min(min,v);
            max = Math.Max(max,v);
        }
        if (min > max) return "—";
        Span<char> text = stackalloc char[16];
        int n = 0;
        for (int i = start; i < Count; ++i)
        {
            Sample p = this[i];
            if (p.Gap && n > 0 && text[n-1] != ' ') text[n++] = ' ';
            if (double.IsFinite(p.Value))
                text[n++] = bars[min == max ? 3 : (int)Math.Round((p.Value-min)/(max-min)*7)];
        }
        return new string(text[..n]);
    }
    internal void Append(Sample next)
    {
        if (Count > 0 && this[Count-1].Time > next.Time) throw new ArgumentOutOfRangeException(nameof(next));
        if (Count == points.Length)
        {
            head = (head + 1) % points.Length;
            Count--;
            Evicted++;
        }
        points[(head+Count++) % points.Length] = next;
    }

    private int Lower(double time)
    {
        int lo = 0, hi = Count;
        while (lo < hi)
        {
            int mid = lo + (hi-lo)/2;
            if (this[mid].Time < time) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    internal Sample? Nearest(double time)
    {
        if (Count == 0 || time < this[0].Time || time > this[Count-1].Time) return null;
        int i = Lower(time);
        while (i+1 < Count && this[i+1].Time == time) i++;
        if (i > 0 && time < this[i].Time)
        {
            if (this[i].Gap) return null;
            if (time-this[i-1].Time < this[i].Time-time) i--;
        }
        return double.IsFinite(this[i].Value) ? this[i] : null;
    }

    // One first/min/max/last set per pixel in original order. Break the line on
    // both sides of any bucket containing invalid values instead of bridging loss.
    internal IReadOnlyList<Sample> Reduce(double from, double to, int width)
    {
        if (width < 1 || to <= from) return [];
        var output = new List<Sample>(Math.Min(Count,4 * width));
        Span<int> keep = stackalloc int[4];
        bool breakNext = false;
        int i = Lower(from);
        while (i < Count && this[i].Time <= to)
        {
            int pixel = Math.Min(width-1,(int)((this[i].Time-from)/(to-from)*width));
            double end = from + (to-from)*(pixel+1)/width;
            int first = -1, min = -1, max = -1, last = -1;
            bool discontinuity = false;
            do
            {
                Sample p = this[i];
                bool valid = double.IsFinite(p.Value);
                discontinuity |= p.Gap || !valid;
                if (valid)
                {
                    if (first < 0) first = i;
                    if (min < 0 || p.Value < this[min].Value) min = i;
                    if (max < 0 || p.Value > this[max].Value) max = i;
                    last = i;
                }
                i++;
            } while (i < Count && this[i].Time <= to && (this[i].Time < end || pixel == width-1));
            if (first < 0) { breakNext = true; continue; }
            keep[0]=first; keep[1]=Math.Min(min,max); keep[2]=Math.Max(min,max); keep[3]=last;
            int previous = -1;
            foreach (int index in keep)
            {
                if (index == previous) continue;
                previous = index;
                output.Add(this[index] with { Gap = breakNext || discontinuity });
                breakNext = false;
            }
            breakNext = discontinuity && !double.IsFinite(this[i-1].Value);
        }
        return output;
    }
}
