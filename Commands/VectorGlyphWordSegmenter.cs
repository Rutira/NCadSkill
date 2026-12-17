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

        public VectorGlyphWordMatch(string text, bool accepted, double meanConfidence,
            int glyphCount, int acceptedGlyphCount)
        {
            Text = text;
            Accepted = accepted;
            MeanConfidence = meanConfidence;
            GlyphCount = glyphCount;
            AcceptedGlyphCount = acceptedGlyphCount;
        }
    }

    /// <summary>
    /// Vertical-projection segmentation for a normalized component mask. It is a POC
    /// for glyph runs, not a full text/DBText conversion routine.
    /// </summary>
    internal static class VectorGlyphWordSegmenter
    {
        private const int MinimumBlankColumns = 2;
        private const double WordSpaceWidthFactor = 1.20;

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
            List<ColumnRun> runs = SplitColumns(mask);
            if (runs.Count == 0) return new VectorGlyphWordMatch(string.Empty, false, 0, 0, 0);

            var widths = new List<int>();
            foreach (ColumnRun run in runs) widths.Add(run.Width);
            widths.Sort();
            double typicalWidth = widths[widths.Count / 2];
            double spaceThreshold = Math.Max(MinimumBlankColumns, typicalWidth * WordSpaceWidthFactor);

            var text = new System.Text.StringBuilder();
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
                confidenceTotal / runs.Count, runs.Count, acceptedGlyphCount);
        }

        public static bool RunSyntheticFixtures(out string result)
        {
            var paths = new List<VectorPath2d>();
            VectorGlyphClassifier.AppendPrototypePaths('A', 0.0, paths);
            VectorGlyphClassifier.AppendPrototypePaths('1', 6.0, paths);
            VectorMask mask = VectorTextMaskBuilder.Build(paths, 64, 32);
            VectorGlyphWordMatch match = Recognize(mask);
            if (!match.Accepted || match.Text != "A1" || match.GlyphCount != 2 ||
                match.AcceptedGlyphCount != 2 || match.MeanConfidence < 0.95)
            {
                result = "word-segmentation=FAIL; text=" + match.Text + "; accepted=" + match.Accepted +
                    "; glyphs=" + match.GlyphCount + "; confidence=" +
                    match.MeanConfidence.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                return false;
            }
            result = "word-segmentation=PASS; text=A1; glyphs=2; confidence=" +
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
