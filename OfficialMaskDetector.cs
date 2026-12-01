using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;

namespace WplaceColorWatch
{
    // The official mask draws an inset square on #F8F4F0 in each unfinished cell.
    // At 100% opacity a completed cell can have exactly the same RGB as the inset.
    internal sealed class OfficialMaskDetector
    {
        private readonly byte[] pixels;
        private readonly int stride;
        private readonly Rectangle rect;
        private static readonly int Background = Rgb(PaletteColorMatcher.BlendBackground);
        private static readonly HashSet<int> PaintColors = new(PaletteColorMatcher.Colors.Select(Rgb));
        private sealed record Marker(Point Center, int Width, BgrColor Paint);

        private OfficialMaskDetector(byte[] pixels, int stride, Rectangle rect)
        {
            this.pixels = pixels;
            this.stride = stride;
            this.rect = rect;
        }

        internal static Dictionary<BgrColor, List<Point>> Detect(byte[] pixels, int stride, Rectangle rect,
            PaletteColorMatcher matcher, int tolerance, IReadOnlyCollection<BgrColor> allowedColors,
            OrthogonalPolygon? polygon, CancellationToken token)
        {
            var result = new Dictionary<BgrColor, List<Point>>();
            token.ThrowIfCancellationRequested();
            if (matcher.Opacity == 0 || allowedColors.Count == 0 || rect.Width < 3 || rect.Height < 3)
                return result;

            var image = new OfficialMaskDetector(pixels, stride, rect);
            var allowed = new HashSet<BgrColor>(allowedColors);
            var markers = new List<Marker>();
            for (int y = 1; y < rect.Height - 1; y++)
            {
                token.ThrowIfCancellationRequested();
                int x = 0;
                while (x < rect.Width)
                {
                    if (image.At(x, y) == Background) { x++; continue; }
                    int left = x++;
                    while (x < rect.Width && image.At(x, y) != Background) x++;
                    if (left == 0 || x == rect.Width) continue;
                    var marker = image.ReadSquare(left, y, x - left, matcher, tolerance, polygon);
                    if (marker != null) markers.Add(marker);
                }
            }
            if (markers.Count == 0) return result;

            int markerSpacing = EstimateMarkerSpacing(markers, rect.Size, token);
            int pitch = markerSpacing > 0 ? markerSpacing : image.EstimatePaintedCellWidth(polygon, token);
            foreach (var marker in markers)
            {
                token.ThrowIfCancellationRequested();
                if (!allowed.Contains(marker.Paint)) continue;
                if (pitch > 0 && !IsInsetWidth(marker.Width, pitch))
                {
                    // On a nearly finished canvas, a run of one paint can span several cells.
                    // A single remaining inset may still have both of its own cell edges visible.
                    if (markerSpacing > 0 || marker.Width > pitch * 0.76 + 0.5 ||
                        !image.HasLocalCellEdges(marker, polygon)) continue;
                }
                if (!result.TryGetValue(marker.Paint, out var points)) result[marker.Paint] = points = new List<Point>();
                points.Add(marker.Center);
            }
            return result;
        }

        private Marker? ReadSquare(int left, int top, int width, PaletteColorMatcher matcher, int tolerance,
            OrthogonalPolygon? polygon)
        {
            int cx = left + width / 2;
            if (At(cx, top - 1) != Background) return null;
            int bottom = top + 1;
            while (bottom < rect.Height && bottom - top <= width + 2 && At(cx, bottom) != Background)
                bottom++;
            int height = bottom - top;
            if (bottom >= rect.Height || Math.Abs(height - width) > 2 || At(cx, bottom) != Background) return null;

            int cy = top + height / 2;
            var sample = ColorAt(cx, cy);
            bool matched = matcher.Opacity == 100
                ? matcher.TryMatch(sample, tolerance, out var color)
                : matcher.TryMatchOverlay(sample, out color);
            if (!matched || !IsFramedSquare(new Rectangle(left, top, width, height), sample, polygon)) return null;
            return new Marker(new Point(rect.X + cx, rect.Y + cy), width, color);
        }

        private static int Rgb(BgrColor c) => c.B | c.G << 8 | c.R << 16;
        private int At(int x, int y) => BitConverter.ToInt32(pixels, y * stride + x * 4) & 0xffffff;

        private BgrColor ColorAt(int x, int y)
        {
            int i = y * stride + x * 4;
            return new BgrColor(pixels[i], pixels[i + 1], pixels[i + 2]);
        }

        private bool IsFramedSquare(Rectangle bounds, BgrColor center, OrthogonalPolygon? polygon)
        {
            // Official centers cover about 60% of the cell. Check a band within the
            // visible margin, allowing for a one-pixel difference at fractional zoom.
            int margin = Math.Max(1, Math.Min(bounds.Width, bounds.Height) / 5);
            var frame = Rectangle.Inflate(bounds, margin, margin);
            if (frame.Left < 0 || frame.Top < 0 || frame.Right > rect.Width || frame.Bottom > rect.Height)
                return false;
            for (int y = frame.Top; y < frame.Bottom; y++)
            for (int x = frame.Left; x < frame.Right; x++)
            {
                if (polygon != null && !polygon.Contains(x + rect.Left, y + rect.Top)) return false;
                bool inSquare = bounds.Contains(x, y);
                bool ink = At(x, y) != Background;
                if (ink != inSquare)
                {
                    // A faint diagonal map line can touch an outer corner. Keep all
                    // four sides strict, including the pixels directly next to the inset.
                    bool corner = (x < bounds.Left || x >= bounds.Right) && (y < bounds.Top || y >= bounds.Bottom);
                    if (!corner || ColorAt(x, y).MaxDiff(PaletteColorMatcher.BlendBackground) > 8) return false;
                }
                // Edge pixels may be antialiased. The actual paint is sampled inside.
                if (x > bounds.Left && x < bounds.Right - 1 && y > bounds.Top && y < bounds.Bottom - 1 &&
                    ColorAt(x, y).MaxDiff(center) > 2) return false;
            }
            return true;
        }

        // At fractional zoom both the inset and the on-screen pitch can round by a pixel.
        private static bool IsInsetWidth(int width, int pitch) =>
            width >= pitch * 0.45 - 1 && width <= pitch * 0.76 + 0.5;

        private bool HasLocalCellEdges(Marker marker, OrthogonalPolygon? polygon)
        {
            int y = marker.Center.Y - rect.Y;
            int start = marker.Center.X - rect.X - marker.Width / 2;
            int end = start + marker.Width;
            int left = start - 1, right = end;
            while (left >= 0 && At(left, y) == Background) left--;
            while (right < rect.Width && At(right, y) == Background) right++;
            if (left < 0 || right >= rect.Width || !IsInsetWidth(marker.Width, right - left - 1)) return false;
            if (Math.Abs((start - 1 - left) - (right - end)) > 2) return false;
            return PaintColors.Contains(At(left, y)) && PaintColors.Contains(At(right, y)) &&
                RowInsideSelection(polygon, left, right, y);
        }

        private bool RowInsideSelection(OrthogonalPolygon? polygon, int left, int right, int y)
        {
            if (polygon == null) return true;
            for (int x = left; x <= right; x++)
                if (!polygon.Contains(rect.Left + x, rect.Top + y)) return false;
            return true;
        }

        private static int EstimateMarkerSpacing(List<Marker> markers, Size size, CancellationToken token)
        {
            // On a mostly unfinished canvas, even a full painted cell may be isolated
            // by blank borders. Neighboring inset centers still expose the grid pitch.
            var counts = new int[Math.Max(size.Width, size.Height) + 1];
            void CountNeighbors(bool horizontal)
            {
                foreach (var line in markers.GroupBy(m => horizontal ? m.Center.Y : m.Center.X))
                {
                    token.ThrowIfCancellationRequested();
                    Marker? last = null;
                    foreach (var m in line.OrderBy(m => horizontal ? m.Center.X : m.Center.Y))
                    {
                        if (last != null)
                        {
                            int distance = horizontal ? m.Center.X - last.Center.X : m.Center.Y - last.Center.Y;
                            if (IsInsetWidth(Math.Min(last.Width, m.Width), distance) &&
                                Math.Max(last.Width, m.Width) <= distance + 1)
                                counts[distance]++;
                        }
                        last = m;
                    }
                }
            }
            CountNeighbors(true);
            CountNeighbors(false);
            return MostFrequentPitch(counts);
        }

        // Measure the common width of solid paint runs touching another paint color.
        // Adjacent mask centers are separated by the canvas background and cannot
        // contribute their smaller widths. If no cell scale is visible, use the frame.
        private int EstimatePaintedCellWidth(OrthogonalPolygon? polygon, CancellationToken token)
        {
            var counts = new int[rect.Width + 1];
            for (int y = 0; y < rect.Height; y += 3)
            {
                token.ThrowIfCancellationRequested();
                int left = 0;
                int paint = At(0, y);
                int previous = -1;
                for (int x = 1; x < rect.Width; x++)
                {
                    int next = At(x, y);
                    if (next == paint) continue;
                    int length = x - left;
                    if (left > 0 && length >= 3 && PaintColors.Contains(paint) &&
                        (PaintColors.Contains(previous) || PaintColors.Contains(next)) &&
                        RowInsideSelection(polygon, left - 1, x, y))
                        counts[length]++;
                    previous = paint;
                    paint = next;
                    left = x;
                }
            }
            return MostFrequentPitch(counts);
        }

        private static int MostFrequentPitch(int[] counts)
        {
            // A fractional pitch (e.g. 18.6) rasterizes to two adjacent run lengths.
            int best = 0, votes = 2;
            for (int size = 3; size < counts.Length - 1; size++)
            {
                int support = counts[size] + counts[size + 1];
                if (support <= votes) continue;
                votes = support;
                best = counts[size] >= counts[size + 1] ? size : size + 1;
            }
            return best;
        }
    }
}
