using System.Net;
using AccessibleTrader.Sdk.Enums;
using AccessibleTrader.Sdk.Models;
using AccessibleTrader.Sdk.Plugins;

namespace AccessibleTrader.Plugins.AssetFeed.Tests
{
    // The tests that touch environment variables must not run beside each other.
    [CollectionDefinition("environment", DisableParallelization = true)]
    public class EnvironmentCollection { }

    [Collection("environment")]
    public sealed class ProviderTests : IDisposable
    {
        private static readonly DateTime Noon = new(2026, 3, 11, 12, 0, 0, DateTimeKind.Utc);

        private readonly string? _savedKey = Environment.GetEnvironmentVariable(AssetFeedProvider.KeyVariable);
        private readonly string? _savedDays = Environment.GetEnvironmentVariable(AssetFeedProvider.DaysVariable);
        private readonly string? _savedCache = Environment.GetEnvironmentVariable(AssetFeedProvider.CacheVariable);

        public ProviderTests()
        {
            Environment.SetEnvironmentVariable(AssetFeedProvider.KeyVariable, null);
            Environment.SetEnvironmentVariable(AssetFeedProvider.DaysVariable, null);
            Environment.SetEnvironmentVariable(AssetFeedProvider.CacheVariable, null);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable(AssetFeedProvider.KeyVariable, _savedKey);
            Environment.SetEnvironmentVariable(AssetFeedProvider.DaysVariable, _savedDays);
            Environment.SetEnvironmentVariable(AssetFeedProvider.CacheVariable, _savedCache);
        }

        private static (AssetFeedProvider Provider, FakeHandler Handler, List<string> Errors) Make(
            Func<HttpRequestMessage, HttpResponseMessage>? answer = null, string? key = TestKey.One)
        {
            var handler = new FakeHandler(answer ?? DefaultAnswer);
            var provider = new AssetFeedProvider(new HttpClient(handler), Fake.TempDir(), () => Noon);
            var errors = new List<string>();
            provider.ErrorStream.Subscribe(errors.Add);
            if (key != null) provider.Configure(new Dictionary<string, string> { ["ApiKey"] = key });
            return (provider, handler, errors);
        }

        private static HttpResponseMessage DefaultAnswer(HttpRequestMessage request)
        {
            string query = request.RequestUri!.Query;
            if (query.Contains("kind=index"))
                return Fake.Ok(Fake.Body("index",
                    ("2026-03-04", 22), ("2026-03-05", null), ("2026-03-06", 48), ("2026-03-07", 71), ("2026-03-08", 0), ("2026-03-09", 55), ("2026-03-10", 80)));
            return Fake.Ok(Fake.Body("mentions",
                ("2026-03-02", 0), ("2026-03-03", 100), ("2026-03-04", 120), ("2026-03-05", 110), ("2026-03-06", 400), ("2026-03-07", 90), ("2026-03-08", 100), ("2026-03-09", 105), ("2026-03-10", 300)));
        }

        private static MarketDataRequest Req(string symbol, string market = "Sentiment|Stocks") =>
            new(market, symbol, "1d", 5000);

        [Fact]
        public async Task Reads_mood_and_leaves_the_null_day_empty()
        {
            var (provider, _, errors) = Make();

            var (bars, volumes) = await provider.FetchOhlcvAsync(Req("AAPL_MOOD"));

            // Row 03-10 is published at 03-11 00:15, before the 12:00 clock. 03-05 is null.
            Assert.Equal(new double[] { 22, 48, 71, ReadingSeries.ZeroStandIn, 55, 80 }, bars.Select(b => b.Close).ToArray());
            Assert.Equal(bars.Count, volumes.Count);
            Assert.Empty(errors);
        }

        [Fact]
        public async Task Shows_a_day_only_after_it_was_published()
        {
            var handler = new FakeHandler(DefaultAnswer);
            var clock = new DateTime(2026, 3, 11, 0, 10, 0, DateTimeKind.Utc); // 10 minutes after the 10th ended
            var provider = new AssetFeedProvider(new HttpClient(handler), Fake.TempDir(), () => clock);
            provider.Configure(new Dictionary<string, string> { ["ApiKey"] = TestKey.One });

            var (before, _) = await provider.FetchOhlcvAsync(Req("AAPL_MOOD"));
            Assert.DoesNotContain(before, b => b.Close == 80);   // the 10th is still inside the 15 minute delay

            clock = new DateTime(2026, 3, 11, 0, 12, 0, DateTimeKind.Utc);
            var (stillBefore, _) = await provider.FetchOhlcvAsync(Req("AAPL_MOOD"));
            Assert.DoesNotContain(stillBefore, b => b.Close == 80);
            Assert.Single(handler.Requests);                     // same data day: served from the kept answer

            clock = new DateTime(2026, 3, 11, 0, 20, 0, DateTimeKind.Utc);
            var (after, _) = await provider.FetchOhlcvAsync(Req("AAPL_MOOD"));
            Assert.Contains(after, b => b.Close == 80);          // published: the data day turned over
            Assert.Equal(2, handler.Requests.Count);
        }

        [Fact]
        public async Task Mood_mentions_and_buzz_for_a_ticker_cost_two_requests()
        {
            var (provider, handler, _) = Make();

            foreach (var symbol in new[] { "AAPL_MOOD", "AAPL_MENTIONS", "AAPL_BUZZ", "AAPL_MOOD", "AAPL_BUZZ" })
                await provider.FetchOhlcvAsync(Req(symbol));

            Assert.Equal(2, handler.Requests.Count);
        }

        [Fact]
        public async Task Mentions_drop_the_zero_before_tracking_and_buzz_is_a_ratio()
        {
            var (provider, _, _) = Make();

            var (mentions, _) = await provider.FetchOhlcvAsync(Req("AAPL_MENTIONS"));
            Assert.Equal(100, mentions[0].Close);   // the leading 0 on the 2nd is gone
            Assert.Equal(8, mentions.Count);

            var (buzz, _) = await provider.FetchOhlcvAsync(Req("AAPL_BUZZ"));
            // 03-06 is 400 against earlier 100, 120, 110 (median 110).
            Assert.Equal(400.0 / 110.0, buzz[0].Close, 6);
        }

        [Fact]
        public async Task Crypto_sub_type_asks_for_the_crypto_class()
        {
            var (provider, handler, _) = Make();
            await provider.FetchOhlcvAsync(Req("BTC_MOOD", "Sentiment|Crypto"));
            Assert.Contains("class=crypto&identifier=BTC&kind=index", handler.Requests.Single().RequestUri!.Query);
        }

        [Fact]
        public async Task Without_a_key_nothing_is_sent_and_the_user_is_told()
        {
            var (provider, handler, errors) = Make(key: null);

            Assert.False(provider.IsConfigured);
            var (bars, _) = await provider.FetchOhlcvAsync(Req("AAPL_MOOD"));

            Assert.Empty(bars);
            Assert.Empty(handler.Requests);
            Assert.Contains(errors, e => e.Contains("API Keys"));
        }

        [Fact]
        public void The_key_variable_is_used_when_nothing_is_saved()
        {
            Environment.SetEnvironmentVariable(AssetFeedProvider.KeyVariable, "from-environment");
            var (provider, _, _) = Make(key: null);
            Assert.True(provider.IsConfigured);
        }

        [Fact]
        public async Task The_saved_key_wins_over_the_variable()
        {
            Environment.SetEnvironmentVariable(AssetFeedProvider.KeyVariable, "from-environment");
            var (provider, handler, _) = Make(key: "from-profile");

            await provider.FetchOhlcvAsync(Req("AAPL_MOOD"));

            Assert.Equal("from-profile", handler.Requests.Single().Headers.GetValues("X-Api-Token").Single());
        }

        [Fact]
        public async Task A_key_that_allows_less_history_is_explained_once_and_not_retried()
        {
            var (provider, handler, errors) = Make(_ => Fake.Error(HttpStatusCode.Forbidden, "limit is 7 days"));
            Environment.SetEnvironmentVariable(AssetFeedProvider.DaysVariable, "30");

            for (int i = 0; i < 3; i++)
            {
                var (bars, _) = await provider.FetchOhlcvAsync(Req("AAPL_MOOD"));
                Assert.Empty(bars);
            }

            Assert.Single(handler.Requests);
            Assert.Contains("days=30", handler.Requests[0].RequestUri!.Query);
            Assert.Contains(errors, e => e.Contains("30 days") && e.Contains("limit is 7 days") && e.Contains("ASSETFEED_DAYS"));
        }

        [Fact]
        public async Task A_symbol_that_is_not_ours_is_reported()
        {
            var (provider, handler, errors) = Make();
            var (bars, _) = await provider.FetchOhlcvAsync(Req("AAPL_PRICE"));

            Assert.Empty(bars);
            Assert.Empty(handler.Requests);
            Assert.Single(errors);
        }

        [Fact]
        public async Task Validating_the_key_fills_the_cache_for_BTC_mood()
        {
            var (provider, handler, _) = Make();

            var (valid, message) = await provider.ValidateApiKeyAsync();
            Assert.True(valid, message);
            Assert.Single(handler.Requests);

            var (bars, _) = await provider.FetchOhlcvAsync(Req("BTC_MOOD", "Sentiment|Crypto"));
            Assert.NotEmpty(bars);
            Assert.Single(handler.Requests);
        }

        [Fact]
        public async Task A_rejected_key_fails_validation_with_the_reason()
        {
            var (provider, _, _) = Make(_ => Fake.Error(HttpStatusCode.Unauthorized, "bad"));
            var (valid, message) = await provider.ValidateApiKeyAsync();
            Assert.False(valid);
            Assert.Contains("did not accept the key", message);
        }

        [Fact]
        public async Task Both_stocks_and_coins_are_listed_with_all_three_readings()
        {
            var (provider, _, _) = Make();
            Assert.Equal(new[] { "Stocks", "Crypto" }, await provider.GetSupportedSubTypesAsync(MarketType.Sentiment));

            var stocks = await provider.GetAvailableSymbolsAsync(MarketType.Sentiment, "Stocks");
            var coins = await provider.GetAvailableSymbolsAsync(MarketType.Sentiment, "Crypto");
            Assert.Contains("AAPL_MOOD", stocks);
            Assert.Contains("AAPL_MENTIONS", stocks);
            Assert.Contains("AAPL_BUZZ", stocks);
            Assert.Contains("BTC_MOOD", coins);
            Assert.DoesNotContain("BTC_MOOD", stocks);
        }

        [Fact]
        public void The_provider_declares_what_the_host_needs()
        {
            var (provider, _, _) = Make();
            Assert.Equal("AssetFeed", provider.Name);
            Assert.True(provider.RequiresApiKey);
            Assert.Equal(new List<MarketType> { MarketType.Sentiment }, provider.SupportedMarkets);
            Assert.Equal(ProviderDataShape.SingleValueLine, provider.DataShape);
            Assert.Equal(new List<string> { "1d" }, provider.NativelySupportedTimeframes);
            Assert.Same(provider, provider.GetCapability<IMarketDataProvider>());
            // The description says it is not a signal.
            Assert.Contains("not a buy or sell signal", provider.Description);
        }

        [Fact]
        public void Spoken_bands_are_plain_words_and_make_no_sound()
        {
            var (provider, _, _) = Make();

            var mood = provider.GetSymbolRenderHints("AAPL_MOOD")!;
            Assert.Equal(0, mood.RangeMin);
            Assert.Equal(100, mood.RangeMax);
            Assert.Contains("{zone}", mood.SpeechTemplate);
            Assert.Contains(mood.ReferenceLevels!, l => l.BelowLabel == "mostly grumbling");
            Assert.Contains(mood.ReferenceLevels!, l => l.AboveLabel == "mostly upbeat");

            var buzz = provider.GetSymbolRenderHints("BTC_BUZZ")!;
            Assert.Contains(buzz.ReferenceLevels!, l => l.BelowLabel == "quiet");
            Assert.Contains(buzz.ReferenceLevels!, l => l.AboveLabel == "loud");

            foreach (var symbol in new[] { "AAPL_MOOD", "AAPL_MENTIONS", "AAPL_BUZZ" })
            {
                var hints = provider.GetSymbolRenderHints(symbol)!;
                foreach (var level in hints.ReferenceLevels ?? Array.Empty<LevelDescriptor>())
                {
                    Assert.False(level.PlayEarcon);
                    Assert.Equal(0f, level.ZoneNoiseAmount);
                    Assert.DoesNotContain("over", level.Name, StringComparison.OrdinalIgnoreCase);
                }
            }
            Assert.Null(provider.GetSymbolRenderHints("NOT_OURS"));
        }

        [Fact]
        public void Display_names_read_well_aloud()
        {
            var (provider, _, _) = Make();
            Assert.Equal("AAPL mood", provider.GetSymbolDisplayName("AAPL_MOOD"));
            Assert.Equal("BTC mentions", provider.GetSymbolDisplayName("BTC_MENTIONS"));
            Assert.Equal("BTC buzz", provider.GetSymbolDisplayName("BTC_BUZZ"));
        }

        [Fact]
        public void The_days_setting_accepts_only_what_the_api_allows()
        {
            Environment.SetEnvironmentVariable(AssetFeedProvider.DaysVariable, "30");
            Assert.Equal(30, AssetFeedProvider.ConfiguredDays());
            Environment.SetEnvironmentVariable(AssetFeedProvider.DaysVariable, "31");
            Assert.Equal(7, AssetFeedProvider.ConfiguredDays());
            Environment.SetEnvironmentVariable(AssetFeedProvider.DaysVariable, "abc");
            Assert.Equal(7, AssetFeedProvider.ConfiguredDays());
        }

        [Fact]
        public async Task An_empty_answer_is_explained_in_the_error_text()
        {
            var (provider, _, errors) = Make(_ => Fake.Ok(Fake.Body("index")));

            var (bars, _) = await provider.FetchOhlcvAsync(Req("AAPL_MOOD"));

            Assert.Empty(bars);
            Assert.Contains(errors, e => e.Contains("no days of data for AAPL") && e.Contains("less history than the 7 days"));
        }

        [Fact]
        public async Task Buzz_with_too_short_a_history_says_so_while_mentions_still_load()
        {
            var (provider, _, errors) = Make(_ => Fake.Ok(
                Fake.Body("mentions", ("2026-03-05", 10), ("2026-03-06", 20), ("2026-03-07", 30))));

            var (mentions, _) = await provider.FetchOhlcvAsync(Req("AAPL_MENTIONS"));
            Assert.Equal(3, mentions.Count);
            Assert.Empty(errors);

            var (buzz, _) = await provider.FetchOhlcvAsync(Req("AAPL_BUZZ"));
            Assert.Empty(buzz);
            Assert.Contains(errors, e => e.Contains("at least 4 days") && e.Contains("3 readable days"));
        }

        [Fact]
        public async Task A_range_with_no_bars_in_it_is_not_reported_as_a_problem()
        {
            var (provider, _, errors) = Make();
            long future = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

            var (bars, _) = await provider.FetchOhlcvAsync(Req("AAPL_MOOD") with { Since = future });

            Assert.Empty(bars);
            Assert.Empty(errors);
        }

        [Fact]
        public async Task Without_any_setting_the_plugin_asks_for_seven_days()
        {
            var (provider, handler, errors) = Make();

            var (bars, _) = await provider.FetchOhlcvAsync(Req("AAPL_MOOD"));

            Assert.NotEmpty(bars);
            Assert.Empty(errors);
            Assert.Contains("days=7", handler.Requests.Single().RequestUri!.Query);
            Assert.Equal(7, AssetFeedProvider.DefaultDays);
        }

        [Fact]
        public void Without_a_cache_setting_the_cache_goes_under_the_local_app_data_folder()
        {
            string root = AssetFeedProvider.DefaultCacheRoot();

            Assert.True(Path.IsPathRooted(root));
            Assert.EndsWith(Path.Combine("AccessibleTrader", "PluginData", "AssetFeed"), root);
        }

        [Fact]
        public void A_cache_setting_that_is_not_a_full_path_is_ignored_not_an_error()
        {
            string normal = AssetFeedProvider.DefaultCacheRoot();
            Environment.SetEnvironmentVariable(AssetFeedProvider.CacheVariable, "relative\\folder");

            Assert.Equal(normal, AssetFeedProvider.DefaultCacheRoot());
        }

        [Fact]
        public void A_cache_setting_with_a_full_path_moves_the_cache()
        {
            string elsewhere = Fake.TempDir();
            Environment.SetEnvironmentVariable(AssetFeedProvider.CacheVariable, elsewhere);

            Assert.Equal(elsewhere, AssetFeedProvider.DefaultCacheRoot());
        }
    }
}
