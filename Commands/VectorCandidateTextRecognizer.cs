using System;
using System.Collections.Generic;
using System.Text;

namespace NCadSkill.Commands
{
    internal sealed class VectorCandidateClassificationSummary
    {
        public int ComponentsConsidered;
        public int SkippedByShapeGate;
        public int EmptyMasks;
        public int AcceptedWords;
        public int RejectedWords;
        public int AcceptedGlyphs;
        public int RejectedGlyphs;
        public double MeanConfidence;
        public string Predictions = string.Empty;
        public readonly List<string> PreviewExamples = new List<string>();

        public string ToSummary()
        {
            return "componentsConsidered=" + ComponentsConsidered +
                ", shapeGateSkipped=" + SkippedByShapeGate + ", emptyMasks=" + EmptyMasks +
                ", wordsAccepted=" + AcceptedWords + ", wordsRejected=" + RejectedWords +
                ", glyphAccepted=" + AcceptedGlyphs + ", glyphRejected=" + RejectedGlyphs +
                ", meanConfidence=" + MeanConfidence.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
                ", textCandidates=" + Predictions + ", examples=[" + string.Join("|", PreviewExamples.ToArray()) + "]";
        }
    }

    internal enum VectorComponentOutcome
    {
        SkippedShape,
        EmptyMask,
        Rejected,
        Accepted
    }

    internal sealed class VectorComponentClassification
    {
        public VectorComponentOutcome Outcome { get; }
        public VectorGlyphWordMatch? Match { get; }
        public VectorMask? Mask { get; }

        public VectorComponentClassification(VectorComponentOutcome outcome, VectorGlyphWordMatch? match,
            VectorMask? mask)
        {
            Outcome = outcome;
            Match = match;
            Mask = mask;
        }
    }

    /// <summary>
    /// Confidence-only classifier diagnostic on small connected components. It deliberately
    /// emits candidate glyphs only; it never creates text or erases source geometry.
    /// </summary>
    internal static class VectorCandidateTextRecognizer
    {
        private const int MaxComponentEntities = 16;
        private const double MinComponentHeight = 0.05;
        private const double MinAspectRatio = 0.04;

        // s17 gate calibration (data: agents/verify-s17-*.md, tmp/s17-harness/calib.txt):
        // MaxComponentDimension 5.0 skipped every multi-glyph word (A1=6.0 world units at
        // baseScale; the real Diagnose path sees the same gate, so real P&ID tags were never
        // recognized). 25.0 covers the widest corpus word (scale120-P101 = 16.8) with margin;
        // side effect: an 8x6 toy frame now reaches the classifier and aliases to 'D' at 5x7
        // (known limitation, same d/m as golden boundary - not threshold-separable).
        // MaxAspectRatio 4.0 unchanged: word P101 aspect = 3.5 < 4; gate boundaries P-101
        // (4.67) and "A1 12" (4.92) still correctly skipped.
        internal static double MaxComponentDimension = 25.0;
        internal static double MaxAspectRatio = 4.0;

        public static VectorCandidateClassificationSummary Diagnose(VectorEntityGroupingResult grouping)
        {
            if (grouping == null) throw new ArgumentNullException(nameof(grouping));
            var summary = new VectorCandidateClassificationSummary();
            var predictions = new Dictionary<string, int>(StringComparer.Ordinal);
            double confidenceTotal = 0;

            foreach (VectorTextComponent component in grouping.Components)
            {
                VectorComponentClassification classification = ClassifyComponent(
                    component.Paths, component.Bounds, component.Entities.Count);
                if (classification.Outcome == VectorComponentOutcome.SkippedShape)
                {
                    summary.SkippedByShapeGate++;
                    continue;
                }
                if (classification.Outcome == VectorComponentOutcome.EmptyMask)
                {
                    summary.EmptyMasks++;
                    continue;
                }

                summary.ComponentsConsidered++;
                VectorGlyphWordMatch match = classification.Match!;
                confidenceTotal += match.MeanConfidence;
                summary.AcceptedGlyphs += match.AcceptedGlyphCount;
                summary.RejectedGlyphs += match.GlyphCount - match.AcceptedGlyphCount;
                if (!match.Accepted)
                {
                    summary.RejectedWords++;
                    continue;
                }

                summary.AcceptedWords++;
                int count;
                predictions.TryGetValue(match.Text, out count);
                predictions[match.Text] = count + 1;
                if (summary.PreviewExamples.Count < 12)
                {
                    summary.PreviewExamples.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "{0}@{1:0.##},{2:0.##};conf={3:0.00};entities={4}", match.Text,
                        component.Bounds.MinX, component.Bounds.MinY, match.MeanConfidence, component.Entities.Count));
                }
            }

            if (summary.ComponentsConsidered > 0)
                summary.MeanConfidence = confidenceTotal / summary.ComponentsConsidered;
            var ordered = new List<KeyValuePair<string, int>>(predictions);
            ordered.Sort(delegate(KeyValuePair<string, int> left, KeyValuePair<string, int> right)
            {
                int byCount = right.Value.CompareTo(left.Value);
                return byCount != 0 ? byCount : string.CompareOrdinal(left.Key, right.Key);
            });
            var builder = new StringBuilder();
            int limit = Math.Min(12, ordered.Count);
            for (int i = 0; i < limit; i++)
            {
                if (i > 0) builder.Append(',');
                builder.Append(ordered[i].Key).Append(':').Append(ordered[i].Value);
            }
            summary.Predictions = builder.ToString();
            return summary;
        }

        /// <summary>
        /// Human-readable reason why a component fails the shape gate ("none" when it passes).
        /// Single source of truth shared by ClassifyComponent and the s18 per-component
        /// detail diagnostic (agents/verify-s18-*.md); gate values stay identical.
        /// </summary>
        internal static string DescribeShapeSkip(int entityCount, double width, double height)
        {
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            if (entityCount <= 0 || entityCount > MaxComponentEntities)
                return "ent=" + entityCount.ToString(invariant);
            double maxDimension = Math.Max(width, height);
            if (maxDimension > MaxComponentDimension)
                return "dim>" + MaxComponentDimension.ToString("0.##", invariant);
            if (height <= MinComponentHeight)
                return "height<=" + MinComponentHeight.ToString("0.##", invariant);
            double aspect = height <= MinComponentHeight ? double.PositiveInfinity : width / height;
            if (aspect < MinAspectRatio)
                return "aspect<" + MinAspectRatio.ToString("0.##", invariant);
            if (aspect > MaxAspectRatio)
                return "aspect>" + MaxAspectRatio.ToString("0.##", invariant);
            return "none";
        }

        internal static VectorComponentClassification ClassifyComponent(IList<VectorPath2d> paths,
            VectorBounds2d bounds, int entityCount)
        {
            double width = bounds.Width;
            double height = bounds.Height;
            if (DescribeShapeSkip(entityCount, width, height) != "none")
                return new VectorComponentClassification(VectorComponentOutcome.SkippedShape, null, null);

            double aspect = height <= MinComponentHeight ? double.PositiveInfinity : width / height;

            int maskWidth = (int)Math.Ceiling(32.0 * Math.Max(1.0, aspect));
            maskWidth = Math.Max(24, Math.Min(160, maskWidth));
            VectorMask mask = VectorTextMaskBuilder.Build(paths, maskWidth, 32);
            if (mask.InkCount < 5)
                return new VectorComponentClassification(VectorComponentOutcome.EmptyMask, null, mask);

            VectorGlyphWordMatch match = VectorGlyphWordSegmenter.Recognize(mask);
            return new VectorComponentClassification(match.Accepted ? VectorComponentOutcome.Accepted :
                VectorComponentOutcome.Rejected, match, mask);
        }
    }
}
