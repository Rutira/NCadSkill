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
                        totals.Geometry.Add(geometry);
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
            totals.Grouping = VectorEntityCandidateGrouper.Group(totals.Geometry, 5.0);
            totals.TextClassification = VectorCandidateTextRecognizer.Diagnose(totals.Grouping);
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
            public readonly List<VectorEntityGeometry> Geometry = new List<VectorEntityGeometry>();
            public VectorEntityGroupingResult? Grouping;
            public VectorCandidateClassificationSummary? TextClassification;
            public readonly Dictionary<string, int> ByType = new Dictionary<string, int>(StringComparer.Ordinal);

            public string ToSummary()
            {
                var typeCounts = new List<string>();
                foreach (KeyValuePair<string, int> item in ByType)
                    typeCounts.Add(item.Key + "=" + item.Value);
                VectorEntityGroupingResult grouping = Grouping ?? new VectorEntityGroupingResult();
                int singletonComponents = grouping.Components.Count - grouping.MultiEntityComponents;
                int pairs = 0;
                int groups3To4 = 0;
                int groups5To8 = 0;
                int groups9To16 = 0;
                int groupsOver16 = 0;
                foreach (VectorTextComponent component in grouping.Components)
                {
                    int size = component.Entities.Count;
                    if (size == 2) pairs++;
                    else if (size >= 3 && size <= 4) groups3To4++;
                    else if (size >= 5 && size <= 8) groups5To8++;
                    else if (size >= 9 && size <= 16) groups9To16++;
                    else if (size > 16) groupsOver16++;
                }
                string scaleText = grouping.EstimatedScale.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                string gapText = grouping.JoinGap.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                VectorCandidateClassificationSummary textClassification = TextClassification ?? new VectorCandidateClassificationSummary();
                return "entities=" + EntitiesVisited + ", types=" + string.Join(";", typeCounts.ToArray()) +
                    ", extracted=" + EntitiesExtracted + ", paths=" + Paths + ", hatchLoops=" + HatchLoopsExtracted +
                    ", masks=" + Masks + ", inkPixels=" + InkPixels + ", bbox<=2=" + BboxMax2 +
                    ", bbox<=5=" + BboxMax5 + ", bbox<=10=" + BboxMax10 + ", coarseSmallCandidates=" + SmallCandidates +
                    ", groupingScale=" + scaleText + ", joinGap=" + gapText + ", groupCandidates=" + grouping.CandidateEntities +
                    ", components=" + grouping.Components.Count + ", singletonComponents=" + singletonComponents +
                    ", multiEntityComponents=" + grouping.MultiEntityComponents + ", pairs=" + pairs +
                    ", groups3to4=" + groups3To4 + ", groups5to8=" + groups5To8 +
                    ", groups9to16=" + groups9To16 + ", groupsOver16=" + groupsOver16 +
                    ", largestGroup=" + grouping.LargestComponent + ", skippedGroupEntities=" + grouping.SkippedEntities +
                    ", unsupported=" + Unsupported + ", empty=" + ExtractionEmpty + ", extractionErrors=" + ExtractionErrors +
                    ", extentsUnavailable=" + ExtentsUnavailable + ", " + textClassification.ToSummary();
            }
        }
    }
}
