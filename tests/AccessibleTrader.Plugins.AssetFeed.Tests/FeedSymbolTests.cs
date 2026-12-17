namespace AccessibleTrader.Plugins.AssetFeed.Tests
{
    public class FeedSymbolTests
    {
        [Theory]
        [InlineData("AAPL_MOOD", "AAPL", "Mood", "index")]
        [InlineData("btc_mentions", "BTC", "Mentions", "mentions")]
        [InlineData("BRK.B_NOISE", "BRK.B", "Noise", "mentions")]
        public void Reads_a_symbol(string text, string ticker, string kind, string apiKind)
        {
            Assert.True(FeedSymbol.TryParse(text, out var symbol));
            Assert.Equal(ticker, symbol.Ticker);
            Assert.Equal(Enum.Parse<ReadingKind>(kind), symbol.Kind);
            Assert.Equal(apiKind, symbol.ApiKind);
        }

        [Theory]
        [InlineData("")]
        [InlineData("AAPL")]
        [InlineData("AAPL_")]
        [InlineData("_MOOD")]
        [InlineData("AAPL_PRICE")]
        [InlineData("AA PL_MOOD")]
        [InlineData("../x_MOOD")]
        [InlineData("AAPL&class=x_MOOD")]
        public void Refuses_anything_else(string text)
        {
            Assert.False(FeedSymbol.TryParse(text, out _));
        }

        [Fact]
        public void Class_follows_the_sub_type_and_falls_back_to_the_coin_list()
        {
            Assert.Equal("crypto", Catalogue.ClassFor("AAPL", "Crypto"));
            Assert.Equal("stock", Catalogue.ClassFor("BTC", "Stocks"));
            Assert.Equal("crypto", Catalogue.ClassFor("BTC", ""));
            Assert.Equal("stock", Catalogue.ClassFor("AAPL", ""));
        }
    }
}
