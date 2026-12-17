using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using HostMgd.ApplicationServices;
using Teigha.Runtime;
using Application = HostMgd.ApplicationServices.Application;

namespace NCadSkill.Commands
{
    internal sealed class VectorCorpusFixtureResult
    {
        public string Name = string.Empty;
        public string Expected = string.Empty;
        public string Recognized = string.Empty;
        public string Outcome = string.Empty;
        public double Confidence;
        public bool IsGolden;
        public bool IsGateBoundary;
        public bool Exact;
        /// <summary>Per-run classifier detail (best/second symbol, distance, margin) for DETAIL marker.</summary>
        public string RunDetail = string.Empty;
        /// <summary>Full word match (diagnostics only; null when the component was gate-skipped).</summary>
        public VectorGlyphWordMatch? Match;
    }

    /// <summary>In-memory controlled golden/negative corpus; never reads or changes a drawing.</summary>
    public static class VectorTextCorpusCommands
    {
        public const string CommandName = "NCS_VECTOR_TEXT_CORPUS";

        [CommandMethod(CommandName)]
        public static void RunCorpus()
        {
            List<VectorCorpusFixtureResult> results = RunCorpusFixtures();
            int goldenTotal = 0, goldenExact = 0, goldenAccepted = 0, gateBoundaryTotal = 0, gateBoundaryPassed = 0;
            int negativeTotal = 0, negativeFp = 0, negativeSkip = 0, negativeEmpty = 0, negativeRejected = 0;
            var failed = new List<VectorCorpusFixtureResult>();
            var boundaryResults = new List<VectorCorpusFixtureResult>();
            var negativeFpResults = new List<VectorCorpusFixtureResult>();
            foreach (VectorCorpusFixtureResult result in results)
            {
                if (result.IsGateBoundary)
                {
                    gateBoundaryTotal++;
                    if (result.Outcome == "skipped-shape") gateBoundaryPassed++;
                    else boundaryResults.Add(result);
                }
                else if (result.IsGolden)
                {
                    goldenTotal++;
                    if (result.Outcome == "accepted") goldenAccepted++;
                    if (result.Exact) goldenExact++;
                    else failed.Add(result);
                }
                else
                {
                    negativeTotal++;
                    if (result.Outcome == "accepted")
                    {
                        negativeFp++;
                        negativeFpResults.Add(result);
                    }
                    else if (result.Outcome == "skipped-shape") negativeSkip++;
                    else if (result.Outcome == "empty") negativeEmpty++;
                    else negativeRejected++;
                }
            }

            int tp = goldenExact;
            int fn = goldenTotal - tp;
            int fp = negativeFp;
            double precision = tp + fp == 0 ? 0.0 : (double)tp / (tp + fp);
            double recall = tp + fn == 0 ? 0.0 : (double)tp / (tp + fn);
            double f1 = precision + recall == 0 ? 0.0 : 2.0 * precision * recall / (precision + recall);
            bool pass = goldenExact == goldenTotal && negativeFp == 0 && gateBoundaryPassed == gateBoundaryTotal;
            string failedNames = string.Join(",", failed.ConvertAll(item => item.Name).ToArray());
            string summary = string.Format(CultureInfo.InvariantCulture,
                "{0}: {1}; golden={2}/{3} recall={4:0.000}; goldenExact={5}; goldenAccepted={6}; " +
                "negFP={7}; precision={8:0.000}; recall={9:0.000}; f1={10:0.000}; negSkipShape={11}; negEmpty={12}; negRejected={13}; negative={14}; gateBoundary={15}/{16}; failed={17}",
                CommandName, pass ? "PASS" : "FAIL", goldenExact, goldenTotal,
                goldenTotal == 0 ? 0 : (double)goldenExact / goldenTotal, goldenExact, goldenAccepted,
                negativeFp, precision, recall, f1, negativeSkip, negativeEmpty, negativeRejected, negativeTotal,
                gateBoundaryPassed, gateBoundaryTotal, failedNames);
            Diagnostics.Write(summary);

            var detail = new StringBuilder(CommandName).Append("_DETAIL: golden=").Append(goldenTotal)
                .Append("; exact=").Append(goldenExact).Append("; accepted=").Append(goldenAccepted)
                .Append("; negSkipShape=").Append(negativeSkip).Append("; negEmpty=").Append(negativeEmpty)
                .Append("; negRejected=").Append(negativeRejected).Append("; negFP=").Append(negativeFp)
                .Append("; gateBoundary=").Append(gateBoundaryPassed).Append('/').Append(gateBoundaryTotal);
            foreach (VectorCorpusFixtureResult item in boundaryResults)
                detail.Append("; gateBoundaryFail=").Append(item.Name).Append("[expected=skipped-shape,actual=")
                    .Append(item.Outcome).Append(",recognized=").Append(item.Recognized).Append("]");
            if (negativeFpResults.Count > 0)
            {
                detail.Append("; negFPDetail=");
                for (int i = 0; i < negativeFpResults.Count; i++)
                {
                    if (i > 0) detail.Append('|');
                    VectorCorpusFixtureResult item = negativeFpResults[i];
                    detail.Append(item.Name).Append('[').Append(item.Recognized).Append(',')
                        .Append(item.Confidence.ToString("0.000", CultureInfo.InvariantCulture)).Append(']');
                }
            }
            if (failed.Count > 0)
            {
                detail.Append("; failures=");
                int limit = Math.Min(20, failed.Count);
                for (int i = 0; i < limit; i++)
                {
                    if (i > 0) detail.Append('|');
                    VectorCorpusFixtureResult item = failed[i];
                    detail.Append(item.Name).Append('[').Append(item.Expected).Append('>').Append(item.Recognized)
                        .Append(',').Append(item.Outcome).Append(',').Append(item.Confidence.ToString("0.000", CultureInfo.InvariantCulture));
                    if (!string.IsNullOrEmpty(item.RunDetail))
                        detail.Append(';').Append(item.RunDetail);
                    detail.Append(']');
                }
            }
            Diagnostics.Write(detail.ToString());
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document != null) document.Editor.WriteMessage("\n" + summary + "\n" + detail + "\n");
        }

        internal static List<VectorCorpusFixtureResult> RunCorpusFixtures()
        {
            var results = new List<VectorCorpusFixtureResult>();
            const double baseScale = 2.0 / 3.0;
            // s17: '-' excluded from the golden alphabet (decision, agents/verify-s17-*.md):
            // the 5x7 hyphen prototype has zero height, so its fixture is degenerate
            // (aspect = infinity, skipped-shape by construction), and in the real flow '-'
            // is the most frequent PSEUDO-prediction (horizontal line-art fragments), not a
            // glyph to recognize. The classifier alphabet still contains '-'.
            const string alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
            foreach (char symbol in alphabet)
                AddGolden(results, "glyph-" + symbol, symbol.ToString(), BuildWord(symbol.ToString(), baseScale, false));

            string[] words = { "A1", "12", "P101" };
            foreach (string word in words)
                AddGolden(results, "word-" + word, word, BuildWord(word, baseScale, false));
            foreach (string word in words)
            {
                AddGolden(results, "scale120-" + word, word, BuildWord(word, baseScale * 1.2, false));
                AddGolden(results, "scale075-" + word, word, BuildWord(word, baseScale * 0.75, false));
            }
            AddGolden(results, "jitter-low-A1", "A1", BuildWord("A1", baseScale, true));
            AddGolden(results, "jitter-high-P101", "P101", BuildWord("P101", baseScale, true));

            AddGateBoundary(results, "gate-boundary-P-101", "P-101", BuildWord("P-101", baseScale, false));
            AddGateBoundary(results, "gate-boundary-A1_12", "A1 12", BuildWord("A1 12", baseScale, false));

            AddNegative(results, "arc-single", new[] { Arc(0, 0, 0.65, 0, Math.PI * 0.75) });
            AddNegative(results, "arcs-three", new[] { Arc(0, 0, 0.45, 0.1, Math.PI), Arc(0.9, 0, 0.45, 0.1, Math.PI), Arc(1.8, 0, 0.45, 0.1, Math.PI) });
            AddNegative(results, "circle", new[] { Circle(0, 0, 0.55) });
            AddNegative(results, "ellipse", new[] { Ellipse(0, 0, 0.6, 0.3) });
            AddNegative(results, "large-frame", new[] { Polygon(0, 0, 8, 6) });
            AddNegative(results, "hatch-diagonal", DiagonalHatch());
            AddNegative(results, "arrow", new[] { Segment(0, 0, 2.5, 0), Segment(2.5, 0, 1.9, 0.35), Segment(2.5, 0, 1.9, -0.35) });
            AddNegative(results, "cross", new[] { Segment(0, 0, 1.2, 1.2), Segment(0, 1.2, 1.2, 0) });
            AddNegative(results, "thin-line", new[] { Segment(0, 0, 4.0, 0.01) });
            AddNegative(results, "marker-dot", new[] { Segment(0, 0, 0.005, 0.005) });
            var many = new List<VectorPath2d>();
            for (int i = 0; i < 20; i++) many.Add(Segment(i * 0.04, 0, i * 0.04 + 0.02, 0.04));
            AddNegative(results, "oversized-20-entities", many);
            return results;
        }

        private static void AddGolden(List<VectorCorpusFixtureResult> results, string name, string expected, List<VectorPath2d> paths)
        {
            int glyphCount = CountNonSpaceGlyphs(expected);
            results.Add(Classify(name, expected, true, false, paths, glyphCount));
        }

        private static void AddGateBoundary(List<VectorCorpusFixtureResult> results, string name, string expected, List<VectorPath2d> paths)
        {
            results.Add(Classify(name, expected, false, true, paths, CountNonSpaceGlyphs(expected)));
        }

        private static void AddNegative(List<VectorCorpusFixtureResult> results, string name, IList<VectorPath2d> paths)
        {
            results.Add(Classify(name, "<none>", false, false, paths, paths.Count));
        }

        private static VectorCorpusFixtureResult Classify(string name, string expected, bool golden, bool gateBoundary,
            IList<VectorPath2d> paths, int entityCount)
        {
            VectorBounds2d bounds = Bounds(paths);
            VectorComponentClassification classification = VectorCandidateTextRecognizer.ClassifyComponent(paths, bounds, entityCount);
            VectorGlyphWordMatch? match = classification.Match;
            string outcome;
            switch (classification.Outcome)
            {
                case VectorComponentOutcome.SkippedShape: outcome = "skipped-shape"; break;
                case VectorComponentOutcome.EmptyMask: outcome = "empty"; break;
                case VectorComponentOutcome.Accepted: outcome = "accepted"; break;
                default: outcome = "rejected"; break;
            }
            return new VectorCorpusFixtureResult
            {
                Name = name, Expected = expected, Recognized = match == null ? "" : match.Text,
                Outcome = outcome, Confidence = match == null ? 0.0 : match.MeanConfidence,
                IsGolden = golden, IsGateBoundary = gateBoundary,
                Exact = golden && outcome == "accepted" && match != null && match.Text == expected,
                RunDetail = BuildRunDetail(match),
                Match = match
            };
        }

        /// <summary>
        /// DETAIL expansion (s17): per-run best/second symbol, distance and margin for a word
        /// match; used by the failures section so rejected goldens are diagnosable from the log.
        /// </summary>
        private static string BuildRunDetail(VectorGlyphWordMatch? match)
        {
            if (match == null || match.RunMatches.Count == 0) return string.Empty;
            var builder = new StringBuilder("runs=");
            int limit = Math.Min(8, match.RunMatches.Count);
            for (int i = 0; i < limit; i++)
            {
                if (i > 0) builder.Append('|');
                VectorGlyphMatch run = match.RunMatches[i];
                builder.Append("best=").Append(run.Symbol)
                    .Append(",second=").Append(run.SecondSymbol)
                    .Append(",d=").Append(run.Distance.ToString("0.000", CultureInfo.InvariantCulture))
                    .Append(",m=").Append(run.Margin.ToString("0.000", CultureInfo.InvariantCulture))
                    .Append(run.Accepted ? ",acc" : ",rej");
            }
            if (match.RunMatches.Count > limit) builder.Append("|...");
            return builder.ToString();
        }

        private static List<VectorPath2d> BuildWord(string text, double scale, bool jitter)
        {
            var paths = new List<VectorPath2d>();
            double cursor = 0;
            int glyphIndex = 0;
            foreach (char symbol in text)
            {
                if (symbol == ' ') { cursor += 7.5 * scale; continue; }
                double jitterX = jitter ? ((glyphIndex % 2 == 0) ? 0.13 : -0.17) * scale : 0.0;
                double jitterY = jitter ? ((glyphIndex % 2 == 0) ? -0.11 : 0.16) * scale : 0.0;
                var prototype = new List<VectorPath2d>();
                VectorGlyphClassifier.AppendPrototypePaths(symbol, cursor / scale, prototype);
                foreach (VectorPath2d path in prototype)
                {
                    var points = new List<VectorPoint2d>(path.Points.Count);
                    foreach (VectorPoint2d point in path.Points)
                        points.Add(new VectorPoint2d((point.X + jitterX / scale) * scale,
                            (point.Y + jitterY / scale) * scale));
                    paths.Add(new VectorPath2d(points, path.Closed, path.FillGroup));
                }
                cursor += 6.0 * scale;
                glyphIndex++;
            }
            return paths;
        }

        private static int CountNonSpaceGlyphs(string text)
        {
            int count = 0;
            foreach (char symbol in text) if (symbol != ' ') count++;
            return count;
        }

        private static VectorBounds2d Bounds(IList<VectorPath2d> paths)
        {
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
            foreach (VectorPath2d path in paths)
                foreach (VectorPoint2d point in path.Points)
                {
                    minX = Math.Min(minX, point.X); minY = Math.Min(minY, point.Y);
                    maxX = Math.Max(maxX, point.X); maxY = Math.Max(maxY, point.Y);
                }
            if (double.IsPositiveInfinity(minX)) return new VectorBounds2d(0, 0, 0, 0);
            return new VectorBounds2d(minX, minY, maxX, maxY);
        }

        private static VectorPath2d Segment(double x1, double y1, double x2, double y2)
        { return new VectorPath2d(new[] { new VectorPoint2d(x1, y1), new VectorPoint2d(x2, y2) }, false); }

        private static VectorPath2d Polygon(double x, double y, double width, double height)
        { return new VectorPath2d(new[] { new VectorPoint2d(x, y), new VectorPoint2d(x + width, y), new VectorPoint2d(x + width, y + height), new VectorPoint2d(x, y + height), new VectorPoint2d(x, y) }, true); }

        private static VectorPath2d Arc(double cx, double cy, double radius, double start, double end)
        {
            var points = new List<VectorPoint2d>();
            for (int i = 0; i <= 16; i++)
            {
                double angle = start + (end - start) * i / 16.0;
                points.Add(new VectorPoint2d(cx + radius * Math.Cos(angle), cy + radius * Math.Sin(angle)));
            }
            return new VectorPath2d(points, false);
        }

        private static VectorPath2d Circle(double cx, double cy, double radius)
        { return Arc(cx, cy, radius, 0, Math.PI * 2.0); }

        private static VectorPath2d Ellipse(double cx, double cy, double rx, double ry)
        {
            var points = new List<VectorPoint2d>();
            for (int i = 0; i <= 32; i++)
            {
                double angle = Math.PI * 2.0 * i / 32.0;
                points.Add(new VectorPoint2d(cx + rx * Math.Cos(angle), cy + ry * Math.Sin(angle)));
            }
            return new VectorPath2d(points, true);
        }

        private static List<VectorPath2d> DiagonalHatch()
        {
            var paths = new List<VectorPath2d>();
            for (int i = 0; i < 12; i++)
            {
                double x = i * 0.11;
                paths.Add(Segment(x, 0, x + 0.35, 0.35));
            }
            return paths;
        }
    }
}
