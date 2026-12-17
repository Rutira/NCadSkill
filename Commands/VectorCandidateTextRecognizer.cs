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
        private const double MaxComponentDimension = 5.0;
        private const double MinComponentHeight = 0.05;
        private const double MinAspectRatio = 0.04;
        private const double MaxAspectRatio = 4.0;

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

        internal static VectorComponentClassification ClassifyComponent(IList<VectorPath2d> paths,
            VectorBounds2d bounds, int entityCount)
        {
            double width = bounds.Width;
            double height = bounds.Height;
            double maxDimension = bounds.MaxDimension;
            double aspect = height <= MinComponentHeight ? double.PositiveInfinity : width / height;
            if (entityCount <= 0 || entityCount > MaxComponentEntities || maxDimension > MaxComponentDimension ||
                height <= MinComponentHeight || aspect < MinAspectRatio || aspect > MaxAspectRatio)
                return new VectorComponentClassification(VectorComponentOutcome.SkippedShape, null, null);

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
