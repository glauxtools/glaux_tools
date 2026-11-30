using Buraqueira_Tools;
using Xunit;

namespace Glaux_Tools.Tests
{
    public class PillViewLayerTests
    {
        [Fact]
        public void Matcher_MatchesPillViewGeneratorActiveNames_AndAliases()
        {
            Assert.True(PillViewLayerMatcher.Matches("Model_Top", new[] { "Top" }, out _));
            Assert.True(PillViewLayerMatcher.Matches("Model_Top", new[] { "Planta" }, out _));
            Assert.True(PillViewLayerMatcher.Matches("Vista Superior (Planta) — Teatro", new[] { "Top" }, out _));
            Assert.False(PillViewLayerMatcher.Matches("Model_Right", new[] { "Top" }, out _));

            Assert.True(PillViewLayerMatcher.Matches("Teatro_Isometric_NE", new[] { "Isometric NE" }, out _));
            Assert.True(PillViewLayerMatcher.Matches("Teatro_Isometric_NE", new[] { "Iso NE" }, out _));
            Assert.True(PillViewLayerMatcher.Matches("Teatro_Isometric_NE", new[] { "Isometric" }, out _));
            Assert.False(PillViewLayerMatcher.Matches("Teatro_Isometric_NW", new[] { "Isometric NE" }, out _));
        }

        [Fact]
        public void Matcher_SupportsMultipleCommaSeparatedRules_Groups_AndNegation()
        {
            // Lista separada por vírgula
            Assert.True(PillViewLayerMatcher.Matches("Model_Top", new[] { "Top, Isometric NE" }, out _));
            Assert.True(PillViewLayerMatcher.Matches("Model_Isometric_NE", new[] { "Top, Isometric NE" }, out _));
            Assert.False(PillViewLayerMatcher.Matches("Model_Right", new[] { "Top, Isometric NE" }, out _));

            // Negação exclusiva (!Top -> aparece em todas menos Top)
            Assert.False(PillViewLayerMatcher.Matches("Model_Top", new[] { "!Top" }, out _));
            Assert.True(PillViewLayerMatcher.Matches("Model_Right", new[] { "!Top" }, out _));
            Assert.True(PillViewLayerMatcher.Matches("Model_Isometric_NE", new[] { "!Top" }, out _));

            // Grupo positivo + exclusão
            Assert.True(PillViewLayerMatcher.Matches("Model_Right", new[] { "Orthogonal", "!Top" }, out _));
            Assert.False(PillViewLayerMatcher.Matches("Model_Top", new[] { "Orthogonal", "!Top" }, out _));

            // Nome customizado de vista (ex.: Corte_AA)
            Assert.True(PillViewLayerMatcher.Matches("Teatro_Corte_AA", new[] { "Corte AA" }, out _));
            Assert.False(PillViewLayerMatcher.Matches("Teatro_Corte_BB", new[] { "Corte AA" }, out _));
        }

        [Fact]
        public void Matcher_EmptyRules_MatchesEverything_AndAvoidsPartialWordFalsePositives()
        {
            Assert.True(PillViewLayerMatcher.Matches("Model_Right", new string[0], out _));
            Assert.True(PillViewLayerMatcher.Matches("Model_Right", new[] { "All" }, out _));
            Assert.True(PillViewLayerMatcher.Matches("Model_Right", new[] { "*" }, out _));
            // 'Top' não pode bater em 'Stop_View'
            Assert.False(PillViewLayerMatcher.Matches("Stop_View", new[] { "Top" }, out _));
        }
    }
}
