using HostMgd.ApplicationServices;
using Teigha.Runtime;
using Application = HostMgd.ApplicationServices.Application;

namespace NCadSkill.Commands
{
    /// <summary>Non-destructive synthetic self-test for the vector-text mask stage.</summary>
    public static class VectorTextMaskCommands
    {
        public const string SelfTestCommandName = "NCS_VECTOR_TEXT_MASK_SELFTEST";

        [CommandMethod(SelfTestCommandName)]
        public static void RunSelfTest()
        {
            bool maskPassed = VectorTextMaskBuilder.RunSyntheticFixtures(out string maskResult);
            bool entityPassed = VectorEntityPathExtractor.RunSyntheticFixtures(out string entityResult);
            bool groupingPassed = VectorEntityCandidateGrouper.RunSyntheticFixtures(out string groupingResult);
            bool glyphPassed = VectorGlyphClassifier.RunSyntheticFixtures(out string glyphResult);
            bool wordPassed = VectorGlyphWordSegmenter.RunSyntheticFixtures(out string wordResult);
            bool passed = maskPassed && entityPassed && groupingPassed && glyphPassed && wordPassed;
            string result = maskResult + "; " + entityResult + "; " + groupingResult + "; " + glyphResult + "; " + wordResult;
            string marker = SelfTestCommandName + (passed ? ": PASS; " : ": FAIL; ") + result;
            Diagnostics.Write(marker);
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document != null) document.Editor.WriteMessage("\n" + marker + "\n");
        }
    }
}
