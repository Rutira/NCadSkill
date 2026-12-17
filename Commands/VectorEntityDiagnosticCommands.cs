using System;
using System.Collections.Generic;
using System.Text;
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

        /// <summary>
        /// s18: per-component detail diagnostic for ground-truth measurement on real
        /// geometry (agents/verify-s18-*.md). Same read-only scan as CommandName, but
        /// logs one line per grouping component: outcome, world bounds, classifier
        /// text/confidence and per-run glyph distances/margins. Diagnostics only:
        /// no DBText/MText creation, no geometry erasure.
        /// </summary>
        public const string DetailCommandName = "NCS_VECTOR_TEXT_GEOMETRY_DETAIL";
        private const int MaxDetailLines = 4000;
        private const int MaxRunsPerDetailLine = 12;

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

        [CommandMethod(DetailCommandName)]
        public static void RunDiagnosticDetail()
        {
            Diagnostics.Write(DetailCommandName + ": вызов");
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null || document.Database == null)
            {
                Diagnostics.Write(DetailCommandName + ": нет активного документа/базы данных");
                return;
            }

            try
            {
                DiagnosticTotals totals = CollectGeometry(document.Database);
                totals.Grouping = VectorEntityCandidateGrouper.Group(totals.Geometry, 5.0);

                var invariant = System.Globalization.CultureInfo.InvariantCulture;
                int logged = 0;
                int overCap = 0;
                int accepted = 0;
                int rejected = 0;
                int skippedShape = 0;
                int emptyMasks = 0;
                foreach (VectorTextComponent component in totals.Grouping.Components)
                {
                    if (logged >= MaxDetailLines)
                    {
                        overCap++;
                        continue;
                    }
                    VectorComponentClassification classification = VectorCandidateTextRecognizer.ClassifyComponent(
                        component.Paths, component.Bounds, component.Entities.Count);
                    switch (classification.Outcome)
                    {
                        case VectorComponentOutcome.Accepted: accepted++; break;
                        case VectorComponentOutcome.Rejected: rejected++; break;
                        case VectorComponentOutcome.SkippedShape: skippedShape++; break;
                        case VectorComponentOutcome.EmptyMask: emptyMasks++; break;
                    }
                    Diagnostics.Write(DetailCommandName + "|" + BuildDetailLine(logged, component, classification));
                    logged++;
                }

                string summary = "PASS; entities=" + totals.EntitiesVisited.ToString(invariant) +
                    ", components=" + totals.Grouping.Components.Count.ToString(invariant) +
                    ", logged=" + logged.ToString(invariant) + ", overCap=" + overCap.ToString(invariant) +
                    ", accepted=" + accepted.ToString(invariant) + ", rejected=" + rejected.ToString(invariant) +
                    ", skippedShape=" + skippedShape.ToString(invariant) +
                    ", emptyMasks=" + emptyMasks.ToString(invariant);
                Diagnostics.Write(DetailCommandName + ": " + summary);
                document.Editor.WriteMessage("\n" + DetailCommandName + ": " + summary + "\n");
            }
            catch (System.Exception ex)
            {
                Diagnostics.Write(DetailCommandName + ": ERROR: " + ex);
                document.Editor.WriteMessage("\n" + DetailCommandName + ": ERROR: " + ex.Message + "\n");
            }
        }

        private static string BuildDetailLine(int index, VectorTextComponent component,
            VectorComponentClassification classification)
        {
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            VectorBounds2d bounds = component.Bounds;
            double width = bounds.Width;
            double height = bounds.Height;
            double aspect = height <= 0.000001 ? double.PositiveInfinity : width / height;
            var builder = new StringBuilder();
            builder.Append("idx=").Append(index.ToString(invariant));
            builder.Append("|outcome=").Append(classification.Outcome.ToString());
            builder.Append("|bounds=").Append(FmtInvariant(bounds.MinX)).Append(',')
                .Append(FmtInvariant(bounds.MinY)).Append(',')
                .Append(FmtInvariant(bounds.MaxX)).Append(',')
                .Append(FmtInvariant(bounds.MaxY));
            builder.Append("|ent=").Append(component.Entities.Count.ToString(invariant));
            builder.Append("|maxdim=").Append(FmtInvariant(bounds.MaxDimension));
            builder.Append("|aspect=").Append(double.IsInfinity(aspect) ? "inf" : FmtInvariant(aspect));

            VectorGlyphWordMatch? match = classification.Match;
            if (classification.Outcome == VectorComponentOutcome.SkippedShape)
            {
                builder.Append("|skip=").Append(
                    VectorCandidateTextRecognizer.DescribeShapeSkip(component.Entities.Count, width, height));
            }
            if (match != null)
            {
                builder.Append("|text=").Append(match.Text.Replace('|', '/'));
                builder.Append("|acc=").Append(match.Accepted ? "1" : "0");
                builder.Append("|conf=").Append(FmtInvariant(match.MeanConfidence));
                builder.Append("|accG=").Append(match.AcceptedGlyphCount.ToString(invariant))
                    .Append('/').Append(match.GlyphCount.ToString(invariant));
                var runs = new List<string>();
                int runLimit = Math.Min(MaxRunsPerDetailLine, match.RunMatches.Count);
                for (int i = 0; i < runLimit; i++)
                {
                    VectorGlyphMatch run = match.RunMatches[i];
                    runs.Add(run.Symbol + "," + FmtInvariant(run.Distance) + "," +
                        FmtInvariant(run.Margin) + "," + (run.Accepted ? "1" : "0"));
                }
                builder.Append("|runs=").Append(string.Join(";", runs.ToArray()));
                if (match.RunMatches.Count > runLimit)
                    builder.Append("|runsOver=").Append((match.RunMatches.Count - runLimit).ToString(invariant));
            }
            else if (classification.Outcome == VectorComponentOutcome.EmptyMask && classification.Mask != null)
            {
                builder.Append("|ink=").Append(classification.Mask.InkCount.ToString(invariant));
            }
            return builder.ToString();
        }

        private static string FmtInvariant(double value)
        {
            return value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static DiagnosticTotals ScanModelSpace(Database database)
        {
            DiagnosticTotals totals = CollectGeometry(database);
            totals.Grouping = VectorEntityCandidateGrouper.Group(totals.Geometry, 5.0);
            totals.TextClassification = VectorCandidateTextRecognizer.Diagnose(totals.Grouping);
            return totals;
        }

        private static DiagnosticTotals CollectGeometry(Database database)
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
