using System;
using System.Collections.Generic;

namespace NCadSkill.Commands
{
    internal sealed class VectorGlyphMatch
    {
        public readonly char Symbol;
        public readonly char SecondSymbol;
        public readonly double Distance;
        public readonly double Confidence;
        public readonly double Margin;
        public readonly bool Accepted;

        public VectorGlyphMatch(char symbol, char secondSymbol, double distance, double margin, bool accepted)
        {
            Symbol = symbol;
            SecondSymbol = secondSymbol;
            Distance = distance;
            Confidence = 1.0 - distance;
            Margin = margin;
            Accepted = accepted;
        }
    }

    /// <summary>
    /// First constrained vector-mask prototype matcher (5x7 digits/uppercase ASCII).
    /// It reports a candidate and confidence only; it does not write text or erase geometry.
    /// </summary>
    internal static class VectorGlyphClassifier
    {
        private const int GridWidth = 5;
        private const int GridHeight = 7;
        private const int MinimumInkPixels = 5;
        // s17 gate calibration (data: agents/verify-s17-*.md): golden runs max distance
        // 0.057; the synthetic FPs circle/ellipse/cross sit at 0.086..0.171, so 0.08 kills
        // all three while keeping every golden. Trade-off: real degraded glyphs with
        // distance > 0.08 are rejected (precision-first; diagnostics-only stage).
        // MinimumMargin 0.03 unchanged (FP margins overlap golden margins - not separable).
        internal static double MaximumDistance = 0.08;
        internal static double MinimumMargin = 0.03;

        private sealed class GlyphPrototype
        {
            public readonly char Symbol;
            public readonly string[] Rows;
            public GlyphPrototype(char symbol, string rows)
            {
                Symbol = symbol;
                Rows = rows.Split('/');
            }
        }

        private static readonly GlyphPrototype[] Prototypes =
        {
            new GlyphPrototype('0', "01110/10001/10011/10101/11001/10001/01110"),
            new GlyphPrototype('1', "00100/01100/00100/00100/00100/00100/01110"),
            new GlyphPrototype('2', "01110/10001/00001/00010/00100/01000/11111"),
            new GlyphPrototype('3', "11110/00001/00001/01110/00001/00001/11110"),
            new GlyphPrototype('4', "00010/00110/01010/10010/11111/00010/00010"),
            new GlyphPrototype('5', "11111/10000/10000/11110/00001/00001/11110"),
            new GlyphPrototype('6', "01110/10000/10000/11110/10001/10001/01110"),
            new GlyphPrototype('7', "11111/00001/00010/00100/01000/01000/01000"),
            new GlyphPrototype('8', "01110/10001/10001/01110/10001/10001/01110"),
            new GlyphPrototype('9', "01110/10001/10001/01111/00001/00001/01110"),
            new GlyphPrototype('A', "01110/10001/10001/11111/10001/10001/10001"),
            new GlyphPrototype('B', "11110/10001/10001/11110/10001/10001/11110"),
            new GlyphPrototype('C', "01111/10000/10000/10000/10000/10000/01111"),
            new GlyphPrototype('D', "11110/10001/10001/10001/10001/10001/11110"),
            new GlyphPrototype('E', "11111/10000/10000/11110/10000/10000/11111"),
            new GlyphPrototype('F', "11111/10000/10000/11110/10000/10000/10000"),
            new GlyphPrototype('G', "01111/10000/10000/10111/10001/10001/01111"),
            new GlyphPrototype('H', "10001/10001/10001/11111/10001/10001/10001"),
            new GlyphPrototype('I', "01110/00100/00100/00100/00100/00100/01110"),
            new GlyphPrototype('J', "00001/00001/00001/00001/10001/10001/01110"),
            new GlyphPrototype('K', "10001/10010/10100/11000/10100/10010/10001"),
            new GlyphPrototype('L', "10000/10000/10000/10000/10000/10000/11111"),
            new GlyphPrototype('M', "10001/11011/10101/10101/10001/10001/10001"),
            new GlyphPrototype('N', "10001/11001/10101/10011/10001/10001/10001"),
            new GlyphPrototype('O', "01110/10001/10001/10001/10001/10001/01110"),
            new GlyphPrototype('P', "11110/10001/10001/11110/10000/10000/10000"),
            new GlyphPrototype('Q', "01110/10001/10001/10001/10101/10010/01101"),
            new GlyphPrototype('R', "11110/10001/10001/11110/10100/10010/10001"),
            new GlyphPrototype('S', "01111/10000/10000/01110/00001/00001/11110"),
            new GlyphPrototype('T', "11111/00100/00100/00100/00100/00100/00100"),
            new GlyphPrototype('U', "10001/10001/10001/10001/10001/10001/01110"),
            new GlyphPrototype('V', "10001/10001/10001/10001/10001/01010/00100"),
            new GlyphPrototype('W', "10001/10001/10001/10101/10101/10101/01010"),
            new GlyphPrototype('X', "10001/10001/01010/00100/01010/10001/10001"),
            new GlyphPrototype('Y', "10001/10001/01010/00100/00100/00100/00100"),
            new GlyphPrototype('Z', "11111/00001/00010/00100/01000/10000/11111"),
            new GlyphPrototype('-', "00000/00000/00000/11111/00000/00000/00000")
        };

        private static readonly Dictionary<char, bool[,]> PrototypeGrids = BuildPrototypeGrids();

        public static VectorGlyphMatch Classify(VectorMask mask, int left = 0, int rightExclusive = -1)
        {
            if (mask == null) throw new ArgumentNullException(nameof(mask));
            if (rightExclusive < 0 || rightExclusive > mask.Width) rightExclusive = mask.Width;
            left = Math.Max(0, left);
            if (rightExclusive <= left || mask.InkCount < MinimumInkPixels)
                return new VectorGlyphMatch('?', '?', 1.0, 0.0, false);

            bool[,] sample = Downsample(mask, left, rightExclusive);
            char bestSymbol = '?';
            char secondSymbol = '?';
            double bestDistance = double.PositiveInfinity;
            double secondDistance = double.PositiveInfinity;
            foreach (KeyValuePair<char, bool[,]> prototype in PrototypeGrids)
            {
                double distance = HammingDistance(sample, prototype.Value);
                if (distance < bestDistance)
                {
                    secondDistance = bestDistance;
                    secondSymbol = bestSymbol;
                    bestDistance = distance;
                    bestSymbol = prototype.Key;
                }
                else if (distance < secondDistance)
                {
                    secondDistance = distance;
                    secondSymbol = prototype.Key;
                }
            }
            double margin = secondDistance - bestDistance;
            bool accepted = bestDistance <= MaximumDistance && margin >= MinimumMargin;
            return new VectorGlyphMatch(bestSymbol, secondSymbol, bestDistance, margin, accepted);
        }

        public static bool RunSyntheticFixtures(out string result)
        {
            char[] samples = { 'A', '1', 'P', '7', '-' };
            foreach (char symbol in samples)
            {
                VectorMask mask = BuildPrototypeMask(symbol);
                VectorGlyphMatch match = Classify(mask);
                if (!match.Accepted || match.Symbol != symbol || match.Distance > 0.001)
                {
                    result = "glyph-template=" + symbol + ":FAIL; best=" + match.Symbol +
                        "; distance=" + match.Distance.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
                        "; margin=" + match.Margin.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                    return false;
                }
            }
            result = "glyph-template=PASS; tested=A,1,P,7,-; alphabet=0-9A-Z-; mode=confidence-only";
            return true;
        }

        private static Dictionary<char, bool[,]> BuildPrototypeGrids()
        {
            var result = new Dictionary<char, bool[,]>();
            foreach (GlyphPrototype prototype in Prototypes)
            {
                VectorMask mask = BuildPrototypeMask(prototype);
                result[prototype.Symbol] = Downsample(mask, 0, mask.Width);
            }
            return result;
        }

        private static VectorMask BuildPrototypeMask(char symbol)
        {
            foreach (GlyphPrototype prototype in Prototypes)
                if (prototype.Symbol == symbol) return BuildPrototypeMask(prototype);
            throw new ArgumentOutOfRangeException(nameof(symbol));
        }

        internal static void AppendPrototypePaths(char symbol, double offsetX, List<VectorPath2d> output)
        {
            foreach (GlyphPrototype prototype in Prototypes)
            {
                if (prototype.Symbol != symbol) continue;
                AppendPrototypePaths(prototype, offsetX, output);
                return;
            }
            throw new ArgumentOutOfRangeException(nameof(symbol));
        }

        private static VectorMask BuildPrototypeMask(GlyphPrototype prototype)
        {
            var paths = new List<VectorPath2d>();
            AppendPrototypePaths(prototype, 0, paths);
            return VectorTextMaskBuilder.Build(paths);
        }

        private static void AppendPrototypePaths(GlyphPrototype prototype, double offsetX,
            List<VectorPath2d> paths)
        {
            if (prototype.Rows.Length != GridHeight)
                throw new InvalidOperationException("Prototype row count must be 7: " + prototype.Symbol);
            for (int row = 0; row < GridHeight; row++)
            {
                string pattern = prototype.Rows[row];
                if (pattern.Length != GridWidth)
                    throw new InvalidOperationException("Prototype column count must be 5: " + prototype.Symbol);
                int column = 0;
                while (column < GridWidth)
                {
                    while (column < GridWidth && pattern[column] != '1') column++;
                    if (column >= GridWidth) break;
                    int first = column;
                    while (column + 1 < GridWidth && pattern[column + 1] == '1') column++;
                    int last = column;
                    double y = GridHeight - 1 - row;
                    paths.Add(new VectorPath2d(new[]
                    {
                        new VectorPoint2d(offsetX + first, y), new VectorPoint2d(offsetX + last, y)
                    }, false));
                    column++;
                }
            }
        }

        private static bool[,] Downsample(VectorMask mask, int left, int rightExclusive)
        {
            var grid = new bool[GridHeight, GridWidth];
            int regionWidth = rightExclusive - left;
            for (int row = 0; row < GridHeight; row++)
            {
                int y0 = row * mask.Height / GridHeight;
                int y1 = Math.Max(y0 + 1, (row + 1) * mask.Height / GridHeight);
                for (int column = 0; column < GridWidth; column++)
                {
                    int x0 = left + column * regionWidth / GridWidth;
                    int x1 = left + Math.Max(column + 1, (column + 1) * regionWidth / GridWidth);
                    x1 = Math.Min(rightExclusive, x1);
                    int ink = 0;
                    int cell = Math.Max(1, (x1 - x0) * (y1 - y0));
                    for (int y = y0; y < y1; y++)
                        for (int x = x0; x < x1; x++)
                            if (mask.IsInkAtPixel(x, y)) ink++;
                    grid[row, column] = ink >= Math.Max(1, Math.Ceiling(cell * 0.02));
                }
            }
            return grid;
        }

        private static double HammingDistance(bool[,] sample, bool[,] prototype)
        {
            int errors = 0;
            for (int row = 0; row < GridHeight; row++)
                for (int column = 0; column < GridWidth; column++)
                    if (sample[row, column] != prototype[row, column]) errors++;
            return errors / (double)(GridWidth * GridHeight);
        }
    }
}
