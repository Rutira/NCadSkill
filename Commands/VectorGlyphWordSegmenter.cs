using System;
using System.Collections.Generic;

namespace NCadSkill.Commands
{
    internal sealed class VectorGlyphWordMatch
    {
        public string Text { get; }
        public bool Accepted { get; }
        public double MeanConfidence { get; }
        public int GlyphCount { get; }
        public int AcceptedGlyphCount { get; }

        /// <summary>
        /// Per-run classifier details (best/second symbol, distance, margin), in run order.
        /// Diagnostics only; may be empty for matches produced without run details.
        /// </summary>
        public List<VectorGlyphMatch> RunMatches { get; }

        public VectorGlyphWordMatch(string text, bool accepted, double meanConfidence,
            int glyphCount, int acceptedGlyphCount, List<VectorGlyphMatch>? runMatches = null)
        {
            Text = text;
            Accepted = accepted;
            MeanConfidence = meanConfidence;
            GlyphCount = glyphCount;
            AcceptedGlyphCount = acceptedGlyphCount;
            RunMatches = runMatches ?? new List<VectorGlyphMatch>();
        }
    }

    /// <summary>
    /// Vertical-projection segmentation for a normalized component mask. It is a POC
    /// for glyph runs, not a full text/DBText conversion routine.
    /// </summary>
    internal static class VectorGlyphWordSegmenter
    {
        // s17: tunable for gate calibration (see agents/verify-s17-*.md); default is the
        // session-16 value.
        internal static int MinimumBlankColumns = 2;
        private const double WordSpaceWidthFactor = 1.20;

        /// <summary>
        /// Dilation radius in pixels applied to the mask before SplitColumns (s17 fix for
        /// the s16 structural defect: 1-px raster strokes leave blank gaps of up to ~4 px
        /// between adjacent cell columns, tearing one glyph into several runs). Dilation by
        /// r bridges gaps of up to 2r px; classification still sees the original mask
        /// (minimal intervention, classifier prototypes unchanged). Tunable for calibration.
        /// Full closing (dilate+erode) was rejected empirically: erosion re-opens the gaps
        /// because the strokes are 1 px wide (see agents/verify-s17-*.md).
        /// </summary>
        internal static int ClosingRadius = 2;

        private struct ColumnRun
        {
            public readonly int Start;
            public readonly int EndExclusive;
            public int Width => EndExclusive - Start;
            public ColumnRun(int start, int endExclusive) { Start = start; EndExclusive = endExclusive; }
        }

        public static VectorGlyphWordMatch Recognize(VectorMask mask)
        {
            if (mask == null) throw new ArgumentNullException(nameof(mask));
            // s17: segmentation runs on the morphologically dilated mask so one-pixel raster
            // strokes do not tear a glyph into several column runs; classification still
            // samples the original mask (dilation must not change classifier distances).
            VectorMask segmentationMask = ClosingRadius > 0 ? mask.MorphDilate(ClosingRadius) : mask;
            List<ColumnRun> runs = SplitColumns(segmentationMask);
            if (runs.Count == 0) return new VectorGlyphWordMatch(string.Empty, false, 0, 0, 0);

            var widths = new List<int>();
            foreach (ColumnRun run in runs) widths.Add(run.Width);
            widths.Sort();
            double typicalWidth = widths[widths.Count / 2];
            double spaceThreshold = Math.Max(MinimumBlankColumns, typicalWidth * WordSpaceWidthFactor);

            var text = new System.Text.StringBuilder();
            var runMatches = new List<VectorGlyphMatch>();
            bool allAccepted = true;
            double confidenceTotal = 0;
            int acceptedGlyphCount = 0;
            for (int i = 0; i < runs.Count; i++)
            {
                if (i > 0)
                {
                    int gap = runs[i].Start - runs[i - 1].EndExclusive;
                    if (gap > spaceThreshold) text.Append(' ');
                }
                VectorGlyphMatch match = VectorGlyphClassifier.Classify(mask,
                    runs[i].Start, runs[i].EndExclusive);
                runMatches.Add(match);
                confidenceTotal += match.Confidence;
                if (match.Accepted)
                {
                    text.Append(match.Symbol);
                    acceptedGlyphCount++;
                }
                else
                {
                    text.Append('?');
                    allAccepted = false;
                }
            }
            return new VectorGlyphWordMatch(text.ToString(), allAccepted,
                confidenceTotal / runs.Count, runs.Count, acceptedGlyphCount, runMatches);
        }

        public static bool RunSyntheticFixtures(out string result)
        {
            // s16.1 lesson: this fixture must validate the real Diagnose path
            // (shape gates -> aspect-formula mask -> per-run classify), not a fixed 64x32
            // mask classified as a whole. Scale 0.5 keeps the A1 component inside the
            // shape gates (max dimension <= 5.0 world units).
            const double scale = 0.5;
            var prototypePaths = new List<VectorPath2d>();
            VectorGlyphClassifier.AppendPrototypePaths('A', 0.0, prototypePaths);
            VectorGlyphClassifier.AppendPrototypePaths('1', 6.0, prototypePaths);
            var paths = new List<VectorPath2d>();
            foreach (VectorPath2d path in prototypePaths)
            {
                var points = new List<VectorPoint2d>(path.Points.Count);
                foreach (VectorPoint2d point in path.Points)
                    points.Add(new VectorPoint2d(point.X * scale, point.Y * scale));
                paths.Add(new VectorPath2d(points, path.Closed, path.FillGroup));
            }
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
            foreach (VectorPath2d path in paths)
                foreach (VectorPoint2d point in path.Points)
                {
                    minX = Math.Min(minX, point.X); minY = Math.Min(minY, point.Y);
                    maxX = Math.Max(maxX, point.X); maxY = Math.Max(maxY, point.Y);
                }
            VectorComponentClassification classification = VectorCandidateTextRecognizer.ClassifyComponent(
                paths, new VectorBounds2d(minX, minY, maxX, maxY), 2);
            VectorGlyphWordMatch? match = classification.Match;
            if (classification.Outcome != VectorComponentOutcome.Accepted || match == null ||
                match.Text != "A1" || match.GlyphCount != 2 || match.AcceptedGlyphCount != 2 ||
                match.MeanConfidence < 0.95)
            {
                result = "word-segmentation=FAIL; path=Diagnose; outcome=" + classification.Outcome +
                    "; text=" + (match == null ? "<none>" : match.Text) +
                    "; accepted=" + (match != null && match.Accepted) +
                    "; glyphs=" + (match == null ? 0 : match.GlyphCount) +
                    "; confidence=" + (match == null ? 0.0 : match.MeanConfidence)
                        .ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                return false;
            }
            result = "word-segmentation=PASS; path=Diagnose; text=A1; glyphs=2; confidence=" +
                match.MeanConfidence.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }

        private static List<ColumnRun> SplitColumns(VectorMask mask)
        {
            var runs = new List<ColumnRun>();
            bool[] active = new bool[mask.Width];
            for (int x = 0; x < mask.Width; x++)
            {
                for (int y = 0; y < mask.Height; y++)
                {
                    if (!mask.IsInkAtPixel(x, y)) continue;
                    active[x] = true;
                    break;
                }
            }

            int start = -1;
            int blankCount = 0;
            for (int x = 0; x < mask.Width; x++)
            {
                if (active[x])
                {
                    if (start < 0) start = x;
                    else if (blankCount >= MinimumBlankColumns)
                    {
                        int end = x - blankCount;
                        if (end > start) runs.Add(new ColumnRun(start, end));
                        start = x;
                    }
                    blankCount = 0;
                }
                else if (start >= 0)
                {
                    blankCount++;
                }
            }
            if (start >= 0)
            {
                int end = mask.Width - blankCount;
                if (end > start) runs.Add(new ColumnRun(start, end));
            }
            return runs;
        }
    }
}
