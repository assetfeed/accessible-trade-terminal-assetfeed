using System.Globalization;
using AccessibleTrader.Sdk.Enums;
using AccessibleTrader.Sdk.Models;
using AccessibleTrader.Sdk.Plugins;
using AccessibleTrader.Sdk.Services;

namespace AccessibleTrader.Plugins.AssetFeed
{
    /// <summary>
    /// A spoken reading of how loud a stock or coin is and what mood the talk about it is in,
    /// from AssetFeed. Daily values, shown a day or more after the fact.
    ///
    /// <para>
    /// <b>This is a reading, not a signal.</b> It says what people are talking about and in which
    /// tone. It does not say what to buy or sell, and nothing here is built to be used as a rule.
    /// </para>
    ///
    /// <para>Three symbols per ticker, in the Sentiment market:</para>
    /// <list type="bullet">
    ///   <item><c>{TICKER}_MOOD</c> - 0 to 100, from very bearish to very bullish. Spoken with a
    ///   plain word: "mostly grumbling", "mixed" or "mostly upbeat".</item>
    ///   <item><c>{TICKER}_MENTIONS</c> - posts per day.</item>
    ///   <item><c>{TICKER}_BUZZ</c> - mentions as a multiple of the usual level, spoken as "quiet",
    ///   "usual" or "loud". Worked out from the mentions answer, so it costs no extra request.</item>
    /// </list>
    ///
    /// <para>
    /// <b>Cost.</b> MOOD is one request and MENTIONS (with BUZZ) is one request, so a ticker costs
    /// two requests a day at most. Answers are kept on disk and survive a restart. See
    /// <see cref="ReadingStore"/>.
    /// </para>
    ///
    /// <para>
    /// <b>Point in time.</b> A day is shown only from the moment it was published, never from the
    /// day it describes. See <see cref="ReadingSeries"/>.
    /// </para>
    /// </summary>
    public sealed class AssetFeedProvider : BaseMarketDataProvider
    {
        public const string ProviderName = "AssetFeed";

        /// <summary>Environment variable read when no key is saved in API Keys.</summary>
        public const string KeyVariable = "ASSETFEED_API_KEY";

        /// <summary>Environment variable that sets how many days of history are asked for. Default 7.</summary>
        public const string DaysVariable = "ASSETFEED_DAYS";

        /// <summary>Environment variable that moves the on-disk cache.</summary>
        public const string CacheVariable = "ASSETFEED_CACHE_DIR";

        public const int DefaultDays = 7;
        private static readonly int[] AllowedDays = { 3, 7, 14, 30, 90, 180, 365 };

        private readonly HttpClient _http;
        private readonly AssetFeedClient _client;
        private readonly ReadingStore _store;
        private readonly Func<DateTime> _utcNow;
        private string? _savedKey;

        public AssetFeedProvider()
            : this(
                PluginHostServices.CreateHttpClient(ProviderName, new[] { AssetFeedClient.Host }),
                DefaultCacheRoot(),
                () => DateTime.UtcNow)
        {
        }

        internal AssetFeedProvider(HttpClient http, string cacheRoot, Func<DateTime> utcNow, string baseUrl = AssetFeedClient.DefaultBaseUrl)
        {
            _http = http;
            _client = new AssetFeedClient(http, baseUrl);
            _utcNow = utcNow;
            _store = new ReadingStore(cacheRoot, utcNow);
        }

        public override string Name => ProviderName;

        public override string Description =>
            "AssetFeed: a daily reading of mood and buzz for a stock or coin, shown a day or more after the fact. " +
            "A reading to listen to, not a buy or sell signal.";

        public override List<MarketType> SupportedMarkets => new() { MarketType.Sentiment };
        public override bool SupportsSymbolSearch => false;
        public override bool RequiresApiKey => true;
        public override bool IsConfigured => !string.IsNullOrEmpty(ApiKey);
        public override bool SupportsLiveUpdates => false;
        public override ProviderEnvironment Environment => ProviderEnvironment.HistoricalOnly;
        public override int MaxBarsPerRequest => 5000;
        public override ProviderDataShape DataShape => ProviderDataShape.SingleValueLine;
        public override List<string> NativelySupportedTimeframes => new() { StandardTimeframes.OneDay };

        /// <summary>The key saved in API Keys, or the environment variable when nothing is saved.</summary>
        private string? ApiKey
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(_savedKey)) return _savedKey;
                string? fromEnvironment = System.Environment.GetEnvironmentVariable(KeyVariable);
                return string.IsNullOrWhiteSpace(fromEnvironment) ? null : fromEnvironment.Trim();
            }
        }

        public override void Configure(Dictionary<string, string> config)
        {
            if (config.TryGetValue(ProviderConfigKeys.ApiKey, out var key) && !string.IsNullOrWhiteSpace(key))
                _savedKey = key.Trim();
        }

        /// <summary>
        /// Checks the key by reading BTC mood once (the terminal does not call this itself). The answer goes into the same cache the chart
        /// uses, so loading BTC_MOOD afterwards costs nothing.
        /// </summary>
        public override async Task<(bool IsValid, string Message)> ValidateApiKeyAsync()
        {
            if (!IsConfigured) return (false, "No AssetFeed key is set. Add it in API Keys.");
            try
            {
                await LoadAsync(new FeedSymbol("BTC", ReadingKind.Mood), Catalogue.CryptoSubType).ConfigureAwait(false);
                return (true, "AssetFeed accepted the key.");
            }
            catch (AssetFeedException ex)
            {
                return (false, ex.Message);
            }
        }

        public override string GetSymbolDisplayName(string symbol)
        {
            if (!FeedSymbol.TryParse(symbol, out var parsed)) return symbol;
            return parsed.Kind switch
            {
                ReadingKind.Mood => $"{parsed.Ticker} mood",
                ReadingKind.Mentions => $"{parsed.Ticker} mentions",
                _ => $"{parsed.Ticker} buzz",
            };
        }

        /// <summary>
        /// The words the app speaks for each value come from these bands. The app reads the band
        /// label of the level nearest to the value, so each series is split into three plain words.
        /// No band uses the names Overbought or Oversold, and no level plays a sound: this is not a
        /// signal, and nothing about it should sound like one.
        /// </summary>
        public override SymbolRenderHints? GetSymbolRenderHints(string symbol)
        {
            if (!FeedSymbol.TryParse(symbol, out var parsed)) return null;
            return parsed.Kind switch
            {
                ReadingKind.Mood => new SymbolRenderHints(
                    RangeMin: 0,
                    RangeMax: 100,
                    DisplayType: ComponentDisplayType.Oscillator,
                    SpeechTemplate: "{name}. {value:F0} out of 100, {zone}",
                    ColorHex: "#4FC3F7",
                    ReferenceLevels: new[]
                    {
                        new LevelDescriptor("Grumbling edge", 35, "#888888", DashStyle.Dot,
                            AboveLabel: "mixed", BelowLabel: "mostly grumbling"),
                        new LevelDescriptor("Upbeat edge", 65, "#888888", DashStyle.Dot,
                            AboveLabel: "mostly upbeat", BelowLabel: "mixed"),
                    }),
                ReadingKind.Mentions => new SymbolRenderHints(
                    RangeMin: 0,
                    DisplayType: ComponentDisplayType.Line,
                    SpeechTemplate: "{name}. {value:F0} per day.",
                    ColorHex: "#FFB74D"),
                _ => new SymbolRenderHints(
                    RangeMin: 0,
                    DisplayType: ComponentDisplayType.Line,
                    SpeechTemplate: "{name}. {value:F1} times the usual, {zone}",
                    ColorHex: "#FFB74D",
                    ReferenceLevels: new[]
                    {
                        new LevelDescriptor("Quiet edge", 0.7, "#888888", DashStyle.Dot,
                            AboveLabel: "usual", BelowLabel: "quiet"),
                        new LevelDescriptor("Loud edge", 1.5, "#888888", DashStyle.Dot,
                            AboveLabel: "loud", BelowLabel: "usual"),
                    }),
            };
        }

        public override Task EnsureConnectedAsync()
        {
            _connectionStateStream.OnNext(ConnectionState.Connected);
            return Task.CompletedTask;
        }

        public override Task SetSubscriptionAsync(string market, string symbol, string timeframe) => Task.CompletedTask;

        public override Task DisconnectAsync()
        {
            _connectionStateStream.OnNext(ConnectionState.Disconnected);
            return Task.CompletedTask;
        }

        public override Task<List<string>> GetSupportedSubTypesAsync(MarketType market)
            => Task.FromResult(new List<string> { Catalogue.StocksSubType, Catalogue.CryptoSubType });

        public override Task<List<string>> GetAvailableSymbolsAsync(MarketType market, string subType = "Spot")
        {
            var tickers = subType.Equals(Catalogue.CryptoSubType, StringComparison.OrdinalIgnoreCase)
                ? Catalogue.Coins
                : Catalogue.Stocks;
            var symbols = new List<string>(tickers.Count * 3);
            foreach (var ticker in tickers)
                foreach (var kind in new[] { ReadingKind.Mood, ReadingKind.Mentions, ReadingKind.Buzz })
                    symbols.Add(new FeedSymbol(ticker, kind).Text);
            return Task.FromResult(symbols);
        }

        public override Task<List<string>> GetSupportedTimeframesAsync()
            => Task.FromResult(NativelySupportedTimeframes);

        public override Task<(List<OrderBookEntry> Bids, List<OrderBookEntry> Asks)> GetOrderBookAsync(string symbol, int limit = 10)
            => Task.FromResult((new List<OrderBookEntry>(), new List<OrderBookEntry>()));

        public override async Task<(List<Ohlcv> Ohlcv, List<(long Timestamp, double Volume)> Volume)> FetchOhlcvAsync(MarketDataRequest request)
        {
            var none = (new List<Ohlcv>(), new List<(long, double)>());

            if (!FeedSymbol.TryParse(request.Symbol, out var symbol))
            {
                SurfaceError(
                    $"AssetFeed does not know the symbol {request.Symbol}. Use a ticker with _MOOD, _MENTIONS or _BUZZ.",
                    ErrorSeverity.Medium, ErrorCategory.Provider, request.Symbol);
                return none;
            }

            if (!IsConfigured)
            {
                SurfaceError("AssetFeed needs a key. Add it in API Keys.",
                    ErrorSeverity.Medium, ErrorCategory.Provider, request.Symbol);
                return none;
            }

            try
            {
                var stored = await LoadAsync(symbol, MarketKey.SubType(request.Market)).ConfigureAwait(false);
                if (stored.Warning != null)
                    SurfaceError($"{stored.Warning} Showing the last reading kept on disk.",
                        ErrorSeverity.Low, ErrorCategory.Provider, request.Symbol);

                DateTime now = _utcNow();
                var bars = symbol.Kind switch
                {
                    ReadingKind.Mood => ReadingSeries.Mood(stored.Chart, now),
                    ReadingKind.Mentions => ReadingSeries.Mentions(stored.Chart, now),
                    _ => ReadingSeries.Buzz(stored.Chart, now),
                };

                // Said before the scroll range is applied: a range with no bars in it is normal, a chart
                // with no bars at all is not, and the terminal does not say why by itself.
                if (bars.Count == 0)
                    SurfaceError(ReadingSeries.WhyEmpty(stored.Chart, symbol.Kind, now),
                        ErrorSeverity.Medium, ErrorCategory.Provider, request.Symbol);

                if (request.Since.HasValue)
                {
                    var since = DateTimeOffset.FromUnixTimeMilliseconds(request.Since.Value).UtcDateTime;
                    bars = bars.Where(b => b.Date >= since).ToList();
                }
                if (request.Until.HasValue)
                {
                    var until = DateTimeOffset.FromUnixTimeMilliseconds(request.Until.Value).UtcDateTime;
                    bars = bars.Where(b => b.Date <= until).ToList();
                }

                var volumes = bars
                    .Select(b => (new DateTimeOffset(b.Date, TimeSpan.Zero).ToUnixTimeMilliseconds(), b.Volume))
                    .ToList();
                return (bars, volumes);
            }
            catch (AssetFeedException ex)
            {
                SurfaceError(ex.Message, ErrorSeverity.Medium, ErrorCategory.Provider, request.Symbol);
                // A dead network belongs to the pipeline's retry and circuit breaker.
                if (!ex.ServerReplied && TransportFailure.IsTransient(ex)) throw;
                return none;
            }
        }

        private Task<StoredChart> LoadAsync(FeedSymbol symbol, string subType)
        {
            string key = ApiKey!;
            string assetClass = Catalogue.ClassFor(symbol.Ticker, subType);
            int days = ConfiguredDays();
            return _store.GetAsync(
                key, assetClass, symbol.Ticker, symbol.ApiKind, days,
                () => _client.GetChartAsync(key, assetClass, symbol.Ticker, symbol.ApiKind, days));
        }

        internal static int ConfiguredDays()
        {
            string? raw = System.Environment.GetEnvironmentVariable(DaysVariable);
            return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days) &&
                   AllowedDays.Contains(days)
                ? days
                : DefaultDays;
        }

        internal static string DefaultCacheRoot()
        {
            string? overridden = System.Environment.GetEnvironmentVariable(CacheVariable);
            if (!string.IsNullOrWhiteSpace(overridden) && Path.IsPathRooted(overridden)) return overridden;

            // GetFolderPath returns an empty string on Unix when the folder does not exist yet.
            string local = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(local) || !Path.IsPathRooted(local))
            {
                string? xdg = System.Environment.GetEnvironmentVariable("XDG_DATA_HOME");
                string? home = System.Environment.GetEnvironmentVariable("HOME");
                local = !string.IsNullOrWhiteSpace(xdg) && Path.IsPathRooted(xdg) ? xdg
                    : !string.IsNullOrWhiteSpace(home) && Path.IsPathRooted(home) ? Path.Combine(home, ".local", "share")
                    : Path.Combine(Path.GetTempPath(), "AccessibleTraderData");
            }
            return Path.Combine(local, "AccessibleTrader", "PluginData", ProviderName);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _http.Dispose();
            base.Dispose(disposing);
        }
    }
}
