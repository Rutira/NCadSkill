using System;
using System.Collections.Generic;
using Teigha.DatabaseServices;
using Teigha.Geometry;

namespace NCadSkill.Commands
{
    /// <summary>Geometry extracted from one source entity; ObjectId remains available for read-back.</summary>
    internal sealed class VectorEntityGeometry
    {
        public readonly ObjectId SourceId;
        public readonly string SourceType;
        public readonly List<VectorPath2d> Paths;

        public VectorEntityGeometry(ObjectId sourceId, string sourceType, List<VectorPath2d> paths)
        {
            SourceId = sourceId;
            SourceType = sourceType;
            Paths = paths;
        }
    }

    /// <summary>
    /// Converts vector entities to geometry-only paths. No drawing object is modified;
    /// the caller decides whether a candidate is suitable for mask/classifier processing.
    /// </summary>
    internal static class VectorEntityPathExtractor
    {
        private const double BulgeTolerance = 0.0000001;
        private const double PointTolerance = 0.000001;
        private const double ArcStepRadians = Math.PI / 12.0;
        private const int MaxCurveSteps = 96;

        public static VectorEntityGeometry? TryExtract(Entity entity, int? fillGroup = null)
        {
            if (entity == null) return null;
            var paths = new List<VectorPath2d>();
            int group = fillGroup ?? (entity.ObjectId.IsNull
                ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(entity)
                : entity.ObjectId.GetHashCode());

            if (entity is Line line)
            {
                paths.Add(new VectorPath2d(new[]
                {
                    ToVectorPoint(line.StartPoint), ToVectorPoint(line.EndPoint)
                }, false));
            }
            else if (entity is Polyline polyline)
            {
                List<VectorPoint2d> points = SamplePolyline(polyline);
                if (points.Count > 0) paths.Add(new VectorPath2d(points, polyline.Closed));
            }
            else if (entity is Hatch hatch)
            {
                ExtractHatchLoops(hatch, group, paths);
            }
            else if (entity is Solid solid)
            {
                var rawPoints = new List<VectorPoint2d>(4);
                for (short i = 0; i < 4; i++)
                    rawPoints.Add(ToVectorPoint(solid.GetPointAt(i)));
                List<VectorPoint2d> polygon = OrderSolidCorners(rawPoints);
                RemoveAdjacentDuplicates(polygon);
                if (polygon.Count >= 3) paths.Add(new VectorPath2d(polygon, true, group));
            }
            else if (entity is Curve curve)
            {
                List<VectorPoint2d> points = SampleCurve(curve);
                if (points.Count > 1) paths.Add(new VectorPath2d(points, curve.Closed));
            }
            else
            {
                return null;
            }

            return paths.Count == 0 ? null :
                new VectorEntityGeometry(entity.ObjectId, entity.GetType().Name, paths);
        }

        public static bool RunSyntheticFixtures(out string result)
        {
            using (var line = new Line(new Point3d(0, 0, 0), new Point3d(10, 0, 0)))
            {
                VectorEntityGeometry? geometry = TryExtract(line);
                if (geometry == null || geometry.SourceType != "Line" || geometry.Paths.Count != 1 ||
                    geometry.Paths[0].Points.Count != 2 ||
                    !VectorTextMaskBuilder.Build(geometry.Paths).IsInkAtWorld(5, 0))
                {
                    result = "entity-line=FAIL";
                    return false;
                }
            }

            using (var polyline = new Polyline())
            {
                polyline.AddVertexAt(0, new Point2d(0, 0), 1.0, 0, 0);
                polyline.AddVertexAt(1, new Point2d(10, 0), 0.0, 0, 0);
                VectorEntityGeometry? geometry = TryExtract(polyline);
                if (geometry == null || geometry.SourceType != "Polyline" || geometry.Paths.Count != 1 ||
                    geometry.Paths[0].Points.Count < 4)
                {
                    result = "entity-polyline-bulge=FAIL";
                    return false;
                }
            }

            using (var solid = new Solid(new Point3d(0, 0, 0), new Point3d(10, 0, 0),
                new Point3d(0, 10, 0), new Point3d(10, 10, 0)))
            {
                VectorEntityGeometry? geometry = TryExtract(solid);
                if (geometry == null || geometry.SourceType != "Solid" || geometry.Paths.Count != 1 ||
                    !geometry.Paths[0].FillGroup.HasValue ||
                    !VectorTextMaskBuilder.Build(geometry.Paths).IsInkAtWorld(5, 5))
                {
                    result = "entity-solid-fill=FAIL";
                    return false;
                }
            }

            using (var database = new Database(true, true))
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var blockTable = transaction.GetObject(database.BlockTableId, OpenMode.ForRead) as BlockTable;
                if (blockTable == null) { result = "entity-hatch=FAIL:no-block-table"; return false; }
                ObjectId modelSpaceId = blockTable[BlockTableRecord.ModelSpace];
                var modelSpace = transaction.GetObject(modelSpaceId, OpenMode.ForWrite) as BlockTableRecord;
                if (modelSpace == null) { result = "entity-hatch=FAIL:no-modelspace"; return false; }
                var hatch = new Hatch();
                modelSpace.AppendEntity(hatch);
                transaction.AddNewlyCreatedDBObject(hatch, true);
                string patternName = "SOLID";
                hatch.SetHatchPattern(HatchPatternType.PreDefined, patternName);
                var outerPoints = new Point2dCollection();
                var innerPoints = new Point2dCollection();
                var outerBulges = new DoubleCollection();
                var innerBulges = new DoubleCollection();
                AddHatchVertex(outerPoints, outerBulges, 0, 0);
                AddHatchVertex(outerPoints, outerBulges, 10, 0);
                AddHatchVertex(outerPoints, outerBulges, 10, 10);
                AddHatchVertex(outerPoints, outerBulges, 0, 10);
                AddHatchVertex(innerPoints, innerBulges, 3, 3);
                AddHatchVertex(innerPoints, innerBulges, 7, 3);
                AddHatchVertex(innerPoints, innerBulges, 7, 7);
                AddHatchVertex(innerPoints, innerBulges, 3, 7);
                hatch.AppendLoop(HatchLoopTypes.Polyline, outerPoints, outerBulges);
                hatch.AppendLoop(HatchLoopTypes.Polyline, innerPoints, innerBulges);
                hatch.EvaluateHatch(true);
                VectorEntityGeometry? hatchGeometry = TryExtract(hatch);
                if (hatchGeometry == null || hatchGeometry.Paths.Count != 2)
                {
                    result = "entity-hatch=FAIL:loops-not-extracted";
                    return false;
                }
                VectorMask hatchMask = VectorTextMaskBuilder.Build(hatchGeometry.Paths);
                if (!hatchMask.IsInkAtWorld(1, 1) || hatchMask.IsInkAtWorld(5, 5))
                {
                    result = "entity-hatch=FAIL:fill-or-hole";
                    return false;
                }
                transaction.Commit();
            }

            result = "entity-line=PASS; entity-polyline-bulge=PASS; entity-solid-fill=PASS; entity-hatch-loops=PASS";
            return true;
        }

        private static void AddHatchVertex(Point2dCollection vertices, DoubleCollection bulges, double x, double y)
        {
            vertices.Add(new Point2d(x, y));
            bulges.Add(0.0);
        }

        private static List<VectorPoint2d> SamplePolyline(Polyline polyline)
        {
            int vertexCount = polyline.NumberOfVertices;
            var vertices = new List<Point2d>(vertexCount);
            var bulges = new List<double>(vertexCount);
            for (int i = 0; i < vertexCount; i++)
            {
                vertices.Add(polyline.GetPoint2dAt(i));
                bulges.Add(polyline.GetBulgeAt(i));
            }
            return SamplePolylineVertices(vertices, bulges, polyline.Closed);
        }

        private static List<VectorPoint2d> SamplePolylineVertices(
            IList<Point2d> vertices, IList<double> bulges, bool closed)
        {
            int vertexCount = vertices.Count;
            var result = new List<VectorPoint2d>();
            if (vertexCount == 0) return result;
            if (vertexCount == 1)
            {
                result.Add(ToVectorPoint(vertices[0]));
                return result;
            }

            int segmentCount = closed ? vertexCount : vertexCount - 1;
            result.Add(ToVectorPoint(vertices[0]));
            for (int i = 0; i < segmentCount; i++)
            {
                int next = (i + 1) % vertexCount;
                Point2d start = vertices[i];
                Point2d end = vertices[next];
                double bulge = i < bulges.Count ? bulges[i] : 0.0;
                if (Math.Abs(bulge) > BulgeTolerance)
                    AppendBulgeArc(result, start, end, bulge);
                if (i < segmentCount - 1 || !closed)
                    result.Add(ToVectorPoint(end));
            }
            if (closed) RemoveClosingDuplicate(result);
            return result;
        }

        private static void AppendBulgeArc(List<VectorPoint2d> output,
            Point2d start, Point2d end, double bulge)
        {
            double dx = end.X - start.X;
            double dy = end.Y - start.Y;
            double chord = Math.Sqrt(dx * dx + dy * dy);
            if (chord <= PointTolerance) return;
            double sweep = 4.0 * Math.Atan(bulge);
            double offset = chord * (1.0 - bulge * bulge) / (4.0 * bulge);
            double midX = (start.X + end.X) / 2.0;
            double midY = (start.Y + end.Y) / 2.0;
            double centerX = midX - dy / chord * offset;
            double centerY = midY + dx / chord * offset;
            double radius = Math.Sqrt((start.X - centerX) * (start.X - centerX) +
                (start.Y - centerY) * (start.Y - centerY));
            if (radius <= PointTolerance) return;
            double startAngle = Math.Atan2(start.Y - centerY, start.X - centerX);
            int steps = Math.Max(2, Math.Min(MaxCurveSteps,
                (int)Math.Ceiling(Math.Abs(sweep) / ArcStepRadians)));
            for (int step = 1; step < steps; step++)
            {
                double angle = startAngle + sweep * step / steps;
                output.Add(new VectorPoint2d(centerX + radius * Math.Cos(angle),
                    centerY + radius * Math.Sin(angle)));
            }
        }

        private static List<VectorPoint2d> SampleCurve(Curve curve)
        {
            var points = new List<VectorPoint2d>();
            double start = curve.StartParam;
            double end = curve.EndParam;
            if (double.IsNaN(start) || double.IsInfinity(start) ||
                double.IsNaN(end) || double.IsInfinity(end) || Math.Abs(end - start) <= PointTolerance)
                return points;

            int steps = 32;
            if (curve is Circle || curve is Ellipse) steps = 64;
            else if (curve is Arc)
                steps = Math.Max(4, Math.Min(MaxCurveSteps,
                    (int)Math.Ceiling(Math.Abs(end - start) / ArcStepRadians)));
            for (int i = 0; i <= steps; i++)
            {
                double parameter = start + (end - start) * i / steps;
                points.Add(ToVectorPoint(curve.GetPointAtParameter(parameter)));
            }
            RemoveAdjacentDuplicates(points);
            if (curve.Closed) RemoveClosingDuplicate(points);
            return points;
        }

        private static List<VectorPoint2d> OrderSolidCorners(IList<VectorPoint2d> raw)
        {
            if (raw.Count < 4) return new List<VectorPoint2d>(raw);
            var firstOrder = new List<VectorPoint2d> { raw[0], raw[1], raw[2], raw[3] };
            var alternateOrder = new List<VectorPoint2d> { raw[0], raw[1], raw[3], raw[2] };
            return Math.Abs(PolygonDoubleArea(alternateOrder)) > Math.Abs(PolygonDoubleArea(firstOrder))
                ? alternateOrder
                : firstOrder;
        }

        private static double PolygonDoubleArea(IList<VectorPoint2d> points)
        {
            double area = 0;
            for (int i = 0; i < points.Count; i++)
            {
                VectorPoint2d a = points[i];
                VectorPoint2d b = points[(i + 1) % points.Count];
                area += a.X * b.Y - b.X * a.Y;
            }
            return area;
        }

        private static void ExtractHatchLoops(Hatch hatch, int fillGroup, List<VectorPath2d> output)
        {
            for (int loopIndex = 0; loopIndex < hatch.NumberOfLoops; loopIndex++)
            {
                HatchLoop loop = hatch.GetLoopAt(loopIndex);
                var points = new List<VectorPoint2d>();
                if (loop.IsPolyline)
                {
                    try
                    {
                        BulgeVertexCollection vertices = loop.Polyline;
                        var loopPoints = new List<Point2d>(vertices.Count);
                        var bulges = new List<double>(vertices.Count);
                        for (int vertexIndex = 0; vertexIndex < vertices.Count; vertexIndex++)
                        {
                            BulgeVertex vertex = vertices[vertexIndex];
                            loopPoints.Add(vertex.Vertex);
                            bulges.Add(vertex.Bulge);
                        }
                        points = SamplePolylineVertices(loopPoints, bulges, true);
                    }
                    catch
                    {
                        points.Clear();
                    }
                }
                else
                {
                    try
                    {
                        Curve2dCollection curves = loop.Curves;
                        if (curves != null)
                            foreach (Curve2d curve in curves)
                                AppendCurve2dSamples(points, curve);
                    }
                    catch
                    {
                        points.Clear();
                    }
                }
                RemoveAdjacentDuplicates(points);
                RemoveClosingDuplicate(points);
                if (points.Count >= 3)
                    output.Add(new VectorPath2d(points, true, fillGroup));
            }
        }

        private static void AppendCurve2dSamples(List<VectorPoint2d> output, Curve2d curve)
        {
            var samples = new List<VectorPoint2d>();
            if (curve is CircularArc2d circularArc)
            {
                double sweep = DirectedSweep(circularArc.StartAngle, circularArc.EndAngle, circularArc.IsClockWise);
                int steps = ArcStepCount(sweep);
                for (int i = 0; i <= steps; i++)
                {
                    double angle = circularArc.StartAngle + sweep * i / steps;
                    samples.Add(new VectorPoint2d(circularArc.Center.X + circularArc.Radius * Math.Cos(angle),
                        circularArc.Center.Y + circularArc.Radius * Math.Sin(angle)));
                }
            }
            else if (curve is EllipticalArc2d ellipticalArc)
            {
                double sweep = DirectedSweep(ellipticalArc.StartAngle, ellipticalArc.EndAngle, ellipticalArc.IsClockWise);
                int steps = ArcStepCount(sweep);
                Vector2d majorAxis = ellipticalArc.MajorAxis;
                Vector2d minorAxis = ellipticalArc.MinorAxis;
                double majorLength = Math.Sqrt(majorAxis.X * majorAxis.X + majorAxis.Y * majorAxis.Y);
                double minorLength = Math.Sqrt(minorAxis.X * minorAxis.X + minorAxis.Y * minorAxis.Y);
                if (majorLength <= PointTolerance || minorLength <= PointTolerance) return;
                double majorX = majorAxis.X / majorLength * ellipticalArc.MajorRadius;
                double majorY = majorAxis.Y / majorLength * ellipticalArc.MajorRadius;
                double minorX = minorAxis.X / minorLength * ellipticalArc.MinorRadius;
                double minorY = minorAxis.Y / minorLength * ellipticalArc.MinorRadius;
                for (int i = 0; i <= steps; i++)
                {
                    double angle = ellipticalArc.StartAngle + sweep * i / steps;
                    double cosine = Math.Cos(angle);
                    double sine = Math.Sin(angle);
                    samples.Add(new VectorPoint2d(ellipticalArc.Center.X + majorX * cosine + minorX * sine,
                        ellipticalArc.Center.Y + majorY * cosine + minorY * sine));
                }
            }
            else if (curve.HasStartPoint && curve.HasEndPoint)
            {
                samples.Add(ToVectorPoint(curve.StartPoint));
                samples.Add(ToVectorPoint(curve.EndPoint));
            }

            int startIndex = 0;
            if (samples.Count > 0 && output.Count > 0 && SamePoint(output[output.Count - 1], samples[0]))
                startIndex = 1;
            for (int i = startIndex; i < samples.Count; i++)
                output.Add(samples[i]);
        }

        private static double DirectedSweep(double start, double end, bool clockwise)
        {
            double sweep = end - start;
            if (clockwise)
            {
                while (sweep >= 0) sweep -= Math.PI * 2.0;
            }
            else
            {
                while (sweep <= 0) sweep += Math.PI * 2.0;
            }
            if (Math.Abs(sweep) > Math.PI * 2.0) sweep = clockwise ? -Math.PI * 2.0 : Math.PI * 2.0;
            return sweep;
        }

        private static int ArcStepCount(double sweep)
        {
            return Math.Max(2, Math.Min(MaxCurveSteps, (int)Math.Ceiling(Math.Abs(sweep) / ArcStepRadians)));
        }

        private static VectorPoint2d ToVectorPoint(Point3d point)
        {
            return new VectorPoint2d(point.X, point.Y);
        }

        private static VectorPoint2d ToVectorPoint(Point2d point)
        {
            return new VectorPoint2d(point.X, point.Y);
        }

        private static void RemoveAdjacentDuplicates(List<VectorPoint2d> points)
        {
            for (int i = points.Count - 1; i > 0; i--)
                if (SamePoint(points[i - 1], points[i])) points.RemoveAt(i);
        }

        private static void RemoveClosingDuplicate(List<VectorPoint2d> points)
        {
            if (points.Count > 1 && SamePoint(points[0], points[points.Count - 1]))
                points.RemoveAt(points.Count - 1);
        }

        private static bool SamePoint(VectorPoint2d a, VectorPoint2d b)
        {
            return Math.Abs(a.X - b.X) <= PointTolerance && Math.Abs(a.Y - b.Y) <= PointTolerance;
        }

        private static bool SamePoint(VectorPoint2d a, Point2d b)
        {
            return Math.Abs(a.X - b.X) <= PointTolerance && Math.Abs(a.Y - b.Y) <= PointTolerance;
        }
    }
}
