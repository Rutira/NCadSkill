using System;
using System.Collections.Generic;
using HostMgd.ApplicationServices;
using Teigha.DatabaseServices;
using Teigha.Runtime;
using Application = HostMgd.ApplicationServices.Application;

namespace NCadSkill.Commands
{
    /// <summary>Read-only entity/path/mask census for the vector-text POC.</summary>
    public static class VectorEntityDiagnosticCommands
    {
        public const string CommandName = "NCS_VECTOR_TEXT_GEOMETRY_DIAG";

        [CommandMethod(CommandName)]
        public static void RunDiagnostic()
        {
            Diagnostics.Write(CommandName + ": вызов");
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null || document.Database == null)
            {
                Diagnostics.Write(CommandName + ": нет активного документа/базы данных");
                return;
            }

            try
            {
                DiagnosticTotals totals = ScanModelSpace(document.Database);
                string summary = totals.ToSummary();
                Diagnostics.Write(CommandName + ": PASS; " + summary);
                document.Editor.WriteMessage("\n" + CommandName + ": PASS; " + summary + "\n");
            }
            catch (System.Exception ex)
            {
                Diagnostics.Write(CommandName + ": ERROR: " + ex);
                document.Editor.WriteMessage("\n" + CommandName + ": ERROR: " + ex.Message + "\n");
            }
        }

        private static DiagnosticTotals ScanModelSpace(Database database)
        {
            var totals = new DiagnosticTotals();
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var blockTable = transaction.GetObject(database.BlockTableId, OpenMode.ForRead) as BlockTable;
                if (blockTable == null) throw new InvalidOperationException("Нет BlockTable.");
                ObjectId modelSpaceId = blockTable[BlockTableRecord.ModelSpace];
                var modelSpace = transaction.GetObject(modelSpaceId, OpenMode.ForRead) as BlockTableRecord;
                if (modelSpace == null) throw new InvalidOperationException("Нет ModelSpace.");

                foreach (ObjectId entityId in modelSpace)
                {
                    var entity = transaction.GetObject(entityId, OpenMode.ForRead) as Entity;
                    if (entity == null) continue;
                    totals.EntitiesVisited++;
                    string kind = GetKind(entity);
                    if (kind == "other") { totals.Unsupported++; continue; }
                    Increment(totals.ByType, kind);

                    try
                    {
                        VectorEntityGeometry? geometry = VectorEntityPathExtractor.TryExtract(entity);
                        if (geometry == null || geometry.Paths.Count == 0)
                        {
                            totals.ExtractionEmpty++;
                            continue;
                        }
                        totals.EntitiesExtracted++;
                        totals.Paths += geometry.Paths.Count;
                        if (kind == "hatch") totals.HatchLoopsExtracted += geometry.Paths.Count;

                        VectorMask mask = VectorTextMaskBuilder.Build(geometry.Paths);
                        totals.Masks++;
                        totals.InkPixels += mask.InkCount;
                        try
                        {
                            Extents3d extents = entity.GeometricExtents;
                            double width = Math.Abs(extents.MaxPoint.X - extents.MinPoint.X);
                            double height = Math.Abs(extents.MaxPoint.Y - extents.MinPoint.Y);
                            double maxDimension = Math.Max(width, height);
                            double minDimension = Math.Min(width, height);
                            double aspect = minDimension <= 0.000001 ? double.PositiveInfinity : maxDimension / minDimension;
                            if (maxDimension <= 2.0) totals.BboxMax2++;
                            if (maxDimension <= 5.0) totals.BboxMax5++;
                            if (maxDimension <= 10.0) totals.BboxMax10++;
                            if (maxDimension > 0 && maxDimension <= 10.0 && aspect <= 12.0 && mask.InkCount > 0)
                                totals.SmallCandidates++;
                        }
                        catch
                        {
                            totals.ExtentsUnavailable++;
                        }
                    }
                    catch
                    {
                        totals.ExtractionErrors++;
                    }
                }
                transaction.Commit();
            }
            return totals;
        }

        private static string GetKind(Entity entity)
        {
            if (entity is Line) return "line";
            if (entity is Polyline) return "polyline";
            if (entity is Hatch) return "hatch";
            if (entity is Solid) return "solid";
            if (entity is Arc) return "arc";
            if (entity is Circle) return "circle";
            if (entity is Ellipse) return "ellipse";
            if (entity is Spline) return "spline";
            return "other";
        }

        private static void Increment(Dictionary<string, int> counts, string key)
        {
            int current;
            counts.TryGetValue(key, out current);
            counts[key] = current + 1;
        }

        private sealed class DiagnosticTotals
        {
            public int EntitiesVisited;
            public int EntitiesExtracted;
            public int Unsupported;
            public int ExtractionEmpty;
            public int ExtractionErrors;
            public int ExtentsUnavailable;
            public int Paths;
            public int HatchLoopsExtracted;
            public int Masks;
            public int InkPixels;
            public int BboxMax2;
            public int BboxMax5;
            public int BboxMax10;
            public int SmallCandidates;
            public readonly Dictionary<string, int> ByType = new Dictionary<string, int>(StringComparer.Ordinal);

            public string ToSummary()
            {
                var typeCounts = new List<string>();
                foreach (KeyValuePair<string, int> item in ByType)
                    typeCounts.Add(item.Key + "=" + item.Value);
                return "entities=" + EntitiesVisited + ", types=" + string.Join(";", typeCounts.ToArray()) +
                    ", extracted=" + EntitiesExtracted + ", paths=" + Paths + ", hatchLoops=" + HatchLoopsExtracted +
                    ", masks=" + Masks + ", inkPixels=" + InkPixels + ", bbox<=2=" + BboxMax2 +
                    ", bbox<=5=" + BboxMax5 + ", bbox<=10=" + BboxMax10 + ", coarseSmallCandidates=" + SmallCandidates +
                    ", unsupported=" + Unsupported + ", empty=" + ExtractionEmpty + ", extractionErrors=" + ExtractionErrors +
                    ", extentsUnavailable=" + ExtentsUnavailable;
            }
        }
    }
}
