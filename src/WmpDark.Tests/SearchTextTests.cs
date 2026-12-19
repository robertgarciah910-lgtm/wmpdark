using Xunit;

namespace WmpDark.Tests
{
    public class SearchTextTests
    {
        [Theory]
        [InlineData("En Tí", "En Ti", true)]
        [InlineData("En Ti", "En Tí", true)]
        [InlineData("en tí", "EN TI", true)]
        [InlineData("alabanzas", "Alabánzas", true)]
        [InlineData("Espanol", "Español", true)]
        [InlineData("Mark Conner", "Marco Barrientos", false)]
        public void MatchesIgnoringAccentsAndCase(string query, string text, bool expected)
        {
            Assert.Equal(expected, SearchText.ContainsFolded(text, SearchText.Fold(query)));
        }

        [Fact]
        public void EmptyQueryMatchesEverything()
        {
            Assert.True(SearchText.ContainsFolded("En Ti", SearchText.Fold(string.Empty)));
        }
    }
}
