using System;
using System.Collections.Generic;

namespace NCadSkill.Commands
{
    internal struct VectorBounds2d
    {
        public readonly double MinX;
        public readonly double MinY;
        public readonly double MaxX;
        public readonly double MaxY;
        public double Width => MaxX - MinX;
        public double Height => MaxY - MinY;
        public double MaxDimension => Math.Max(Width, Height);
        public double CenterX => (MinX + MaxX) / 2.0;
        public double CenterY => (MinY + MaxY) / 2.0;

        public VectorBounds2d(double minX, double minY, double maxX, double maxY)
        {
            MinX = minX;
            MinY = minY;
            MaxX = maxX;
            MaxY = maxY;
        }

        public VectorBounds2d Include(VectorBounds2d other)
        {
            return new VectorBounds2d(Math.Min(MinX, other.MinX), Math.Min(MinY, other.MinY),
                Math.Max(MaxX, other.MaxX), Math.Max(MaxY, other.MaxY));
        }
    }

    internal sealed class VectorTextComponent
    {
        public readonly List<VectorEntityGeometry> Entities = new List<VectorEntityGeometry>();
        public readonly List<VectorPath2d> Paths = new List<VectorPath2d>();
        public VectorBounds2d Bounds;

        internal void Add(VectorEntityGeometry geometry, VectorBounds2d bounds)
        {
            if (Entities.Count == 0) Bounds = bounds;
            else Bounds = Bounds.Include(bounds);
            Entities.Add(geometry);
            Paths.AddRange(geometry.Paths);
        }
    }

    internal sealed class VectorEntityGroupingResult
    {
        public readonly List<VectorTextComponent> Components = new List<VectorTextComponent>();
        public int InputEntities;
        public int CandidateEntities;
        public int SkippedEntities;
        public int MultiEntityComponents;
        public int LargestComponent;
        public double EstimatedScale;
        public double JoinGap;
    }

    /// <summary>
    /// Scale-aware spatial grouping for connected/splittable character candidates.
    /// It never changes source entities and deliberately does not label text yet.
    /// </summary>
    internal static class VectorEntityCandidateGrouper
    {
        private const double MinEntitySize = 0.01;
        private const double GapFactor = 0.18;
        private const double MinimumGap = 0.05;
        private const double MaximumGap = 0.50;
        private const double MinimumCellSize = 0.50;

        private sealed class Candidate
        {
            public VectorEntityGeometry Geometry = null!;
            public VectorBounds2d Bounds;
        }

        private struct CellKey : IEquatable<CellKey>
        {
            public readonly int X;
            public readonly int Y;
            public CellKey(int x, int y) { X = x; Y = y; }
            public bool Equals(CellKey other) { return X == other.X && Y == other.Y; }
            public override bool Equals(object? obj) { return obj is CellKey other && Equals(other); }
            public override int GetHashCode() { unchecked { return (X * 397) ^ Y; } }
        }

        public static VectorEntityGroupingResult Group(IList<VectorEntityGeometry> geometries,
            double maxEntityDimension = 5.0)
        {
            if (geometries == null) throw new ArgumentNullException(nameof(geometries));
            if (maxEntityDimension <= MinEntitySize)
                throw new ArgumentOutOfRangeException(nameof(maxEntityDimension));

            var result = new VectorEntityGroupingResult { InputEntities = geometries.Count };
            var candidates = new List<Candidate>();
            var scales = new List<double>();
            foreach (VectorEntityGeometry geometry in geometries)
            {
                VectorBounds2d bounds;
                if (!TryGetBounds(geometry, out bounds) || bounds.MaxDimension < MinEntitySize ||
                    bounds.MaxDimension > maxEntityDimension)
                {
                    result.SkippedEntities++;
                    continue;
                }
                candidates.Add(new Candidate { Geometry = geometry, Bounds = bounds });
                scales.Add(bounds.MaxDimension);
            }
            result.CandidateEntities = candidates.Count;
            if (candidates.Count == 0) return result;

            scales.Sort();
            result.EstimatedScale = scales[(int)Math.Floor((scales.Count - 1) * 0.75)];
            result.JoinGap = Math.Max(MinimumGap, Math.Min(MaximumGap, result.EstimatedScale * GapFactor));
            double cellSize = Math.Max(MinimumCellSize, result.EstimatedScale);
            var cells = new Dictionary<CellKey, List<int>>();
            var union = new DisjointSet(candidates.Count);
            int radiusLimit = Math.Max(1, (int)Math.Ceiling(
                (maxEntityDimension + result.JoinGap) / cellSize) + 1);

            for (int i = 0; i < candidates.Count; i++)
            {
                VectorBounds2d bounds = candidates[i].Bounds;
                int centerCellX = FloorToCell(bounds.CenterX, cellSize);
                int centerCellY = FloorToCell(bounds.CenterY, cellSize);
                for (int dx = -radiusLimit; dx <= radiusLimit; dx++)
                {
                    for (int dy = -radiusLimit; dy <= radiusLimit; dy++)
                    {
                        List<int>? nearby;
                        if (!cells.TryGetValue(new CellKey(centerCellX + dx, centerCellY + dy), out nearby))
                            continue;
                        foreach (int previous in nearby)
                            if (BoundsWithinGap(bounds, candidates[previous].Bounds, result.JoinGap))
                                union.Join(i, previous);
                    }
                }
                var key = new CellKey(centerCellX, centerCellY);
                List<int>? bucket;
                if (!cells.TryGetValue(key, out bucket))
                {
                    bucket = new List<int>();
                    cells.Add(key, bucket);
                }
                bucket.Add(i);
            }

            var rootToComponent = new Dictionary<int, VectorTextComponent>();
            for (int i = 0; i < candidates.Count; i++)
            {
                int root = union.Find(i);
                VectorTextComponent? component;
                if (!rootToComponent.TryGetValue(root, out component))
                {
                    component = new VectorTextComponent();
                    rootToComponent.Add(root, component);
                    result.Components.Add(component);
                }
                component.Add(candidates[i].Geometry, candidates[i].Bounds);
            }
            foreach (VectorTextComponent component in result.Components)
            {
                if (component.Entities.Count > 1) result.MultiEntityComponents++;
                result.LargestComponent = Math.Max(result.LargestComponent, component.Entities.Count);
            }
            return result;
        }

        public static bool RunSyntheticFixtures(out string result)
        {
            var geometries = new List<VectorEntityGeometry>
            {
                MakeLine(0.0, 0.0, 0.0, 4.0),
                MakeLine(0.25, 1.0, 0.25, 4.0),
                MakeLine(20.0, 0.0, 20.0, 4.0),
                MakeLine(40.0, 0.0, 60.0, 0.0)
            };
            VectorEntityGroupingResult grouped = Group(geometries, 5.0);
            if (grouped.CandidateEntities != 3 || grouped.SkippedEntities != 1 ||
                grouped.Components.Count != 2 || grouped.MultiEntityComponents != 1 ||
                grouped.LargestComponent != 2)
            {
                result = "grouping=FAIL; candidates=" + grouped.CandidateEntities +
                    "; skipped=" + grouped.SkippedEntities + "; components=" + grouped.Components.Count +
                    "; multi=" + grouped.MultiEntityComponents + "; largest=" + grouped.LargestComponent;
                return false;
            }
            result = "grouping=PASS; candidates=3; components=2; joined=2; oversized-skipped=1; gap=" +
                grouped.JoinGap.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }

        private static VectorEntityGeometry MakeLine(double x1, double y1, double x2, double y2)
        {
            var path = new VectorPath2d(new[] { new VectorPoint2d(x1, y1), new VectorPoint2d(x2, y2) }, false);
            return new VectorEntityGeometry(default(Teigha.DatabaseServices.ObjectId), "Line",
                new List<VectorPath2d> { path });
        }

        private static bool TryGetBounds(VectorEntityGeometry geometry, out VectorBounds2d bounds)
        {
            double minX = double.PositiveInfinity;
            double minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity;
            double maxY = double.NegativeInfinity;
            foreach (VectorPath2d path in geometry.Paths)
            {
                foreach (VectorPoint2d point in path.Points)
                {
                    if (double.IsNaN(point.X) || double.IsInfinity(point.X) ||
                        double.IsNaN(point.Y) || double.IsInfinity(point.Y)) continue;
                    minX = Math.Min(minX, point.X);
                    minY = Math.Min(minY, point.Y);
                    maxX = Math.Max(maxX, point.X);
                    maxY = Math.Max(maxY, point.Y);
                }
            }
            if (double.IsInfinity(minX) || double.IsInfinity(minY))
            {
                bounds = default(VectorBounds2d);
                return false;
            }
            bounds = new VectorBounds2d(minX, minY, maxX, maxY);
            return true;
        }

        private static bool BoundsWithinGap(VectorBounds2d a, VectorBounds2d b, double gap)
        {
            double dx = Math.Max(0, Math.Max(a.MinX - b.MaxX, b.MinX - a.MaxX));
            double dy = Math.Max(0, Math.Max(a.MinY - b.MaxY, b.MinY - a.MaxY));
            return dx * dx + dy * dy <= gap * gap;
        }

        private static int FloorToCell(double value, double cellSize)
        {
            return (int)Math.Floor(value / cellSize);
        }

        private sealed class DisjointSet
        {
            private readonly int[] _parent;
            private readonly byte[] _rank;
            public DisjointSet(int count)
            {
                _parent = new int[count];
                _rank = new byte[count];
                for (int i = 0; i < count; i++) _parent[i] = i;
            }
            public int Find(int item)
            {
                if (_parent[item] != item) _parent[item] = Find(_parent[item]);
                return _parent[item];
            }
            public void Join(int left, int right)
            {
                int a = Find(left);
                int b = Find(right);
                if (a == b) return;
                if (_rank[a] < _rank[b]) _parent[a] = b;
                else if (_rank[a] > _rank[b]) _parent[b] = a;
                else { _parent[b] = a; _rank[a]++; }
            }
        }
    }
}
