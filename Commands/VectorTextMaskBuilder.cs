using System;
using System.Collections.Generic;

namespace NCadSkill.Commands
{
    /// <summary>
    /// Small independent 2D path/fill representation used by the vector-text POC.
    /// FillGroup combines Hatch boundary loops using even-odd parity.
    /// </summary>
    internal sealed class VectorPath2d
    {
        public readonly List<VectorPoint2d> Points;
        public readonly bool Closed;
        public readonly int? FillGroup;

        public VectorPath2d(IEnumerable<VectorPoint2d> points, bool closed, int? fillGroup = null)
        {
            Points = new List<VectorPoint2d>(points ?? throw new ArgumentNullException(nameof(points)));
            Closed = closed;
            FillGroup = fillGroup;
        }
    }

    internal struct VectorPoint2d
    {
        public readonly double X;
        public readonly double Y;

        public VectorPoint2d(double x, double y)
        {
            X = x;
            Y = y;
        }
    }

    internal sealed class VectorMask
    {
        private readonly bool[,] _pixels;
        private readonly double _minX;
        private readonly double _minY;
        private readonly double _scale;
        private readonly double _offsetX;
        private readonly double _offsetBottom;
        private int _inkCount;

        public int Width { get; }
        public int Height { get; }
        public int InkCount => _inkCount;

        internal VectorMask(int width, int height, double minX, double minY,
            double scale, double offsetX, double offsetBottom)
        {
            Width = width;
            Height = height;
            _minX = minX;
            _minY = minY;
            _scale = scale;
            _offsetX = offsetX;
            _offsetBottom = offsetBottom;
            _pixels = new bool[height, width];
        }

        public bool IsInkAtPixel(int x, int y)
        {
            return x >= 0 && x < Width && y >= 0 && y < Height && _pixels[y, x];
        }

        public bool IsInkAtWorld(double x, double y)
        {
            int px;
            int py;
            WorldToPixel(x, y, out px, out py);
            return IsInkAtPixel(px, py);
        }

        internal void WorldToPixel(double x, double y, out int px, out int py)
        {
            px = (int)Math.Round(_offsetX + (x - _minX) * _scale);
            py = Height - 1 - (int)Math.Round(_offsetBottom + (y - _minY) * _scale);
        }

        internal void PixelToWorld(int px, int py, out double x, out double y)
        {
            x = _minX + (px - _offsetX) / _scale;
            y = _minY + (Height - 1 - py - _offsetBottom) / _scale;
        }

        internal void SetInk(int x, int y)
        {
            if (x < 0 || x >= Width || y < 0 || y >= Height || _pixels[y, x]) return;
            _pixels[y, x] = true;
            _inkCount++;
        }

        /// <summary>
        /// Morphological dilation with a square structuring element of radius r: every ink
        /// pixel gains all neighbours within r. Used before column-projection segmentation
        /// (s17 fix for the s16 structural defect: 1-px raster strokes leave blank gaps of
        /// up to ~4 px between adjacent cell columns, tearing one glyph into several runs;
        /// dilation by r bridges gaps of up to 2r px). Full closing (dilate+erode) was
        /// rejected empirically: erosion re-opens the gaps because the strokes are 1 px wide.
        /// Classification still samples the original mask; out-of-range pixels are ignored.
        /// Returns a new mask; the source is not modified.
        /// </summary>
        internal VectorMask MorphDilate(int radius)
        {
            if (radius <= 0) return this;
            var dilated = new VectorMask(Width, Height, _minX, _minY, _scale, _offsetX, _offsetBottom);
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    if (!_pixels[y, x]) continue;
                    for (int dy = -radius; dy <= radius; dy++)
                    {
                        int ny = y + dy;
                        if (ny < 0 || ny >= Height) continue;
                        for (int dx = -radius; dx <= radius; dx++)
                        {
                            int nx = x + dx;
                            if (nx >= 0 && nx < Width) dilated._pixels[ny, nx] = true;
                        }
                    }
                }
            }
            int inkCount = 0;
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                    if (dilated._pixels[y, x]) inkCount++;
            dilated._inkCount = inkCount;
            return dilated;
        }
    }

    /// <summary>
    /// Converts normalized candidate paths to a fixed-resolution binary mask.
    /// This is the geometry-only base stage; it does not classify glyphs or mutate CAD entities.
    /// </summary>
    internal static class VectorTextMaskBuilder
    {
        private const double MinSpan = 0.000001;
        private const int DefaultWidth = 24;
        private const int DefaultHeight = 32;
        private const int Padding = 2;

        public static VectorMask Build(IList<VectorPath2d> paths,
            int width = DefaultWidth, int height = DefaultHeight)
        {
            if (width < 4 || height < 4)
                throw new ArgumentOutOfRangeException(nameof(width), "Mask dimensions must be at least 4x4.");
            if (paths == null) throw new ArgumentNullException(nameof(paths));

            var validPaths = new List<VectorPath2d>();
            double minX = double.PositiveInfinity;
            double minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity;
            double maxY = double.NegativeInfinity;
            foreach (VectorPath2d path in paths)
            {
                if (path == null || path.Points.Count == 0) continue;
                bool hasFinitePoint = false;
                foreach (VectorPoint2d point in path.Points)
                {
                    if (double.IsNaN(point.X) || double.IsInfinity(point.X) ||
                        double.IsNaN(point.Y) || double.IsInfinity(point.Y)) continue;
                    hasFinitePoint = true;
                    minX = Math.Min(minX, point.X);
                    minY = Math.Min(minY, point.Y);
                    maxX = Math.Max(maxX, point.X);
                    maxY = Math.Max(maxY, point.Y);
                }
                if (hasFinitePoint) validPaths.Add(path);
            }

            if (validPaths.Count == 0)
                return new VectorMask(width, height, 0, 0, 1, 0, 0);

            double spanX = Math.Max(maxX - minX, MinSpan);
            double spanY = Math.Max(maxY - minY, MinSpan);
            double availableX = width - 1 - 2 * Padding;
            double availableY = height - 1 - 2 * Padding;
            double scale = Math.Min(availableX / spanX, availableY / spanY);
            double offsetX = (width - 1 - spanX * scale) / 2.0;
            double offsetBottom = (height - 1 - spanY * scale) / 2.0;
            var mask = new VectorMask(width, height, minX, minY, scale, offsetX, offsetBottom);

            // Filled loops belonging to the same source hatch use even-odd parity,
            // preserving holes such as the counters in O/0/A while keeping separate hatches independent.
            var fills = new Dictionary<int, List<VectorPath2d>>();
            foreach (VectorPath2d path in validPaths)
            {
                if (!path.Closed || !path.FillGroup.HasValue || path.Points.Count < 3) continue;
                List<VectorPath2d> group;
                if (!fills.TryGetValue(path.FillGroup.Value, out group!))
                {
                    group = new List<VectorPath2d>();
                    fills.Add(path.FillGroup.Value, group);
                }
                group.Add(path);
            }
            foreach (KeyValuePair<int, List<VectorPath2d>> fill in fills)
            {
                for (int py = 0; py < height; py++)
                {
                    for (int px = 0; px < width; px++)
                    {
                        double worldX;
                        double worldY;
                        mask.PixelToWorld(px, py, out worldX, out worldY);
                        int intersections = 0;
                        foreach (VectorPath2d polygon in fill.Value)
                            if (PointInPolygon(worldX, worldY, polygon.Points)) intersections++;
                        if ((intersections & 1) != 0) mask.SetInk(px, py);
                    }
                }
            }

            // Always retain path edges as strokes, whether open linework or a filled boundary.
            foreach (VectorPath2d path in validPaths)
            {
                if (path.Points.Count == 1)
                {
                    int px;
                    int py;
                    mask.WorldToPixel(path.Points[0].X, path.Points[0].Y, out px, out py);
                    mask.SetInk(px, py);
                    continue;
                }
                for (int i = 1; i < path.Points.Count; i++)
                    DrawSegment(mask, path.Points[i - 1], path.Points[i]);
                if (path.Closed && path.Points.Count > 2)
                    DrawSegment(mask, path.Points[path.Points.Count - 1], path.Points[0]);
            }
            return mask;
        }

        public static bool RunSyntheticFixtures(out string result)
        {
            var line = new VectorPath2d(new[]
            {
                new VectorPoint2d(0, 0), new VectorPoint2d(10, 0)
            }, false);
            VectorMask lineMask = Build(new[] { line });
            if (lineMask.InkCount == 0 || !lineMask.IsInkAtWorld(5, 0))
            {
                result = "line-stroke=FAIL";
                return false;
            }

            const int hatchGroup = 7;
            var outer = new VectorPath2d(new[]
            {
                new VectorPoint2d(0, 0), new VectorPoint2d(10, 0),
                new VectorPoint2d(10, 10), new VectorPoint2d(0, 10)
            }, true, hatchGroup);
            var hole = new VectorPath2d(new[]
            {
                new VectorPoint2d(3, 3), new VectorPoint2d(7, 3),
                new VectorPoint2d(7, 7), new VectorPoint2d(3, 7)
            }, true, hatchGroup);
            VectorMask hatchMask = Build(new[] { outer, hole });
            if (!hatchMask.IsInkAtWorld(1, 1) || hatchMask.IsInkAtWorld(5, 5) ||
                !hatchMask.IsInkAtWorld(5, 1))
            {
                result = "hatch-even-odd=FAIL";
                return false;
            }

            result = "line-stroke=PASS; hatch-outer-fill=PASS; hatch-inner-hole=PASS; " +
                "mask=" + hatchMask.Width + "x" + hatchMask.Height + "; ink=" + hatchMask.InkCount;
            return true;
        }

        private static bool PointInPolygon(double x, double y, IList<VectorPoint2d> points)
        {
            bool inside = false;
            int previous = points.Count - 1;
            for (int current = 0; current < points.Count; current++)
            {
                VectorPoint2d a = points[current];
                VectorPoint2d b = points[previous];
                if ((a.Y > y) != (b.Y > y) &&
                    x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X)
                    inside = !inside;
                previous = current;
            }
            return inside;
        }

        private static void DrawSegment(VectorMask mask, VectorPoint2d start, VectorPoint2d end)
        {
            int x0;
            int y0;
            int x1;
            int y1;
            mask.WorldToPixel(start.X, start.Y, out x0, out y0);
            mask.WorldToPixel(end.X, end.Y, out x1, out y1);
            int dx = Math.Abs(x1 - x0);
            int sx = x0 < x1 ? 1 : -1;
            int dy = -Math.Abs(y1 - y0);
            int sy = y0 < y1 ? 1 : -1;
            int error = dx + dy;
            while (true)
            {
                mask.SetInk(x0, y0);
                if (x0 == x1 && y0 == y1) break;
                int twice = 2 * error;
                if (twice >= dy) { error += dy; x0 += sx; }
                if (twice <= dx) { error += dx; y0 += sy; }
            }
        }
    }
}
