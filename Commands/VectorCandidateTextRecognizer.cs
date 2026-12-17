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
        public int AcceptedGlyphs;
        public int RejectedGlyphs;
        public double MeanConfidence;
        public string Predictions = string.Empty;

        public string ToSummary()
        {
            return "glyphComponents=" + ComponentsConsidered +
                ", shapeGateSkipped=" + SkippedByShapeGate + ", emptyMasks=" + EmptyMasks +
                ", glyphAccepted=" + AcceptedGlyphs + ", glyphRejected=" + RejectedGlyphs +
                ", meanConfidence=" + MeanConfidence.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
                ", predictions=" + Predictions;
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
            var predictions = new Dictionary<char, int>();
            double confidenceTotal = 0;

            foreach (VectorTextComponent component in grouping.Components)
            {
                double width = component.Bounds.Width;
                double height = component.Bounds.Height;
                double maxDimension = component.Bounds.MaxDimension;
                double aspect = height <= MinComponentHeight ? double.PositiveInfinity : width / height;
                if (component.Entities.Count == 0 || component.Entities.Count > MaxComponentEntities ||
                    maxDimension > MaxComponentDimension || height <= MinComponentHeight ||
                    aspect < MinAspectRatio || aspect > MaxAspectRatio)
                {
                    summary.SkippedByShapeGate++;
                    continue;
                }

                summary.ComponentsConsidered++;
                VectorMask mask = VectorTextMaskBuilder.Build(component.Paths);
                if (mask.InkCount < 5)
                {
                    summary.EmptyMasks++;
                    continue;
                }
                VectorGlyphMatch match = VectorGlyphClassifier.Classify(mask);
                confidenceTotal += match.Confidence;
                if (!match.Accepted)
                {
                    summary.RejectedGlyphs++;
                    continue;
                }

                summary.AcceptedGlyphs++;
                int count;
                predictions.TryGetValue(match.Symbol, out count);
                predictions[match.Symbol] = count + 1;
            }

            if (summary.ComponentsConsidered > 0)
                summary.MeanConfidence = confidenceTotal / summary.ComponentsConsidered;
            var ordered = new List<KeyValuePair<char, int>>(predictions);
            ordered.Sort(delegate(KeyValuePair<char, int> left, KeyValuePair<char, int> right)
            {
                int byCount = right.Value.CompareTo(left.Value);
                return byCount != 0 ? byCount : left.Key.CompareTo(right.Key);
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
    }
}
