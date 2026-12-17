using System.Text.RegularExpressions;

namespace AccessibleTrader.Plugins.AssetFeed
{
    internal enum ReadingKind { Mood, Mentions, Noise }

    /// <summary>
    /// A chart symbol of this plugin: <c>AAPL_MOOD</c>, <c>AAPL_MENTIONS</c>, <c>BTC_NOISE</c>.
    /// MOOD and MENTIONS are one request each. NOISE is worked out from the MENTIONS answer.
    /// </summary>
    internal sealed record FeedSymbol(string Ticker, ReadingKind Kind)
    {
        // Upper-case letters, digits, dot and dash. Short enough for a file name and a URL.
        private static readonly Regex TickerShape = new("^[A-Z0-9][A-Z0-9.\\-]{0,15}$", RegexOptions.Compiled);

        public const string MoodSuffix = "MOOD";
        public const string MentionsSuffix = "MENTIONS";
        public const string NoiseSuffix = "NOISE";

        public string Text => $"{Ticker}_{Suffix(Kind)}";

        /// <summary>The API kind this symbol needs: "index" for mood, "mentions" for the other two.</summary>
        public string ApiKind => Kind == ReadingKind.Mood ? "index" : "mentions";

        public static string Suffix(ReadingKind kind) => kind switch
        {
            ReadingKind.Mood => MoodSuffix,
            ReadingKind.Mentions => MentionsSuffix,
            _ => NoiseSuffix,
        };

        public static bool IsValidTicker(string? ticker) => ticker != null && TickerShape.IsMatch(ticker);

        public static bool TryParse(string? text, out FeedSymbol symbol)
        {
            symbol = null!;
            if (string.IsNullOrWhiteSpace(text)) return false;

            string upper = text.Trim().ToUpperInvariant();
            int cut = upper.LastIndexOf('_');
            if (cut <= 0 || cut == upper.Length - 1) return false;

            string ticker = upper[..cut];
            ReadingKind kind;
            switch (upper[(cut + 1)..])
            {
                case MoodSuffix: kind = ReadingKind.Mood; break;
                case MentionsSuffix: kind = ReadingKind.Mentions; break;
                case NoiseSuffix: kind = ReadingKind.Noise; break;
                default: return false;
            }

            if (!IsValidTicker(ticker)) return false;
            symbol = new FeedSymbol(ticker, kind);
            return true;
        }
    }

    /// <summary>The tickers offered in the symbol list. Any other valid ticker can still be typed in.</summary>
    internal static class Catalogue
    {
        public const string StocksSubType = "Stocks";
        public const string CryptoSubType = "Crypto";

        public static readonly IReadOnlyList<string> Stocks = new[]
        {
            "AAPL", "MSFT", "NVDA", "GOOGL", "AMZN", "META", "TSLA", "AMD", "NFLX", "AVGO",
            "JPM", "V", "WMT", "XOM", "JNJ", "DIS", "BA", "INTC", "COIN", "MSTR",
        };

        public static readonly IReadOnlyList<string> Coins = new[]
        {
            "BTC", "ETH", "SOL", "XRP", "BNB", "DOGE", "ADA", "AVAX", "LINK", "DOT", "LTC", "TRX",
        };

        /// <summary>"crypto" or "stock", for the API's <c>class</c> parameter.</summary>
        public static string ClassFor(string ticker, string subType)
        {
            if (subType.Equals(CryptoSubType, StringComparison.OrdinalIgnoreCase)) return "crypto";
            if (subType.Equals(StocksSubType, StringComparison.OrdinalIgnoreCase)) return "stock";
            return Coins.Contains(ticker, StringComparer.Ordinal) ? "crypto" : "stock";
        }
    }
}
