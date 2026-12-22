namespace AccessibleTrader.Plugins.AssetFeed.Tests
{
    public class ReadingStoreTests
    {
        private static readonly DateTime Noon = new(2026, 3, 11, 12, 0, 0, DateTimeKind.Utc);

        private static FeedChart Chart(string kind, int delay = 15) =>
            new("stock", "AAPL", kind, 7, delay, Noon, new List<FeedRow> { new(DateOnly.Parse("2026-03-09"), 40) });

        private sealed class Counter
        {
            public int Calls;
            public Func<Task<FeedChart>> For(string kind, int delay = 15) => () =>
            {
                Calls++;
                return Task.FromResult(Chart(kind, delay));
            };
        }

        [Fact]
        public async Task A_ticker_costs_two_requests_a_day_however_often_it_is_read()
        {
            var store = new ReadingStore(Fake.TempDir(), () => Noon);
            var calls = new Counter();

            for (int i = 0; i < 5; i++)
            {
                await store.GetAsync(TestKey.One, "stock", "AAPL", "index", 7, calls.For("index"));
                await store.GetAsync(TestKey.One, "stock", "AAPL", "mentions", 7, calls.For("mentions"));
            }

            Assert.Equal(2, calls.Calls);
        }

        [Fact]
        public async Task The_cache_survives_a_restart()
        {
            string dir = Fake.TempDir();
            var calls = new Counter();

            var first = new ReadingStore(dir, () => Noon);
            await first.GetAsync(TestKey.One, "stock", "AAPL", "index", 7, calls.For("index"));

            var afterRestart = new ReadingStore(dir, () => Noon.AddHours(3));
            var again = await afterRestart.GetAsync(TestKey.One, "stock", "AAPL", "index", 7, calls.For("index"));

            Assert.Equal(1, calls.Calls);
            Assert.False(again.Stale);
            Assert.Single(again.Chart.Rows);
        }

        [Fact]
        public async Task A_new_data_day_fetches_again()
        {
            string dir = Fake.TempDir();
            var calls = new Counter();
            var store = new ReadingStore(dir, () => Noon);
            await store.GetAsync(TestKey.One, "stock", "AAPL", "index", 7, calls.For("index"));

            var tomorrow = new ReadingStore(dir, () => Noon.AddDays(1));
            await tomorrow.GetAsync(TestKey.One, "stock", "AAPL", "index", 7, calls.For("index"));

            Assert.Equal(2, calls.Calls);
        }

        [Fact]
        public async Task The_data_day_turns_over_after_the_delay_not_at_midnight()
        {
            string dir = Fake.TempDir();
            var calls = new Counter();
            // Fetched late on the 11th. The feed runs 15 minutes behind.
            await new ReadingStore(dir, () => new DateTime(2026, 3, 11, 23, 0, 0, DateTimeKind.Utc))
                .GetAsync(TestKey.One, "stock", "AAPL", "index", 7, calls.For("index"));

            // 00:10 on the 12th: the 11th's rows are not published yet, so the old answer still stands.
            await new ReadingStore(dir, () => new DateTime(2026, 3, 12, 0, 10, 0, DateTimeKind.Utc))
                .GetAsync(TestKey.One, "stock", "AAPL", "index", 7, calls.For("index"));
            Assert.Equal(1, calls.Calls);

            // 00:20: published, so this is a new data day.
            await new ReadingStore(dir, () => new DateTime(2026, 3, 12, 0, 20, 0, DateTimeKind.Utc))
                .GetAsync(TestKey.One, "stock", "AAPL", "index", 7, calls.For("index"));
            Assert.Equal(2, calls.Calls);
        }

        [Fact]
        public async Task The_daily_budget_stops_a_third_request_and_serves_the_old_answer()
        {
            string dir = Fake.TempDir();
            var calls = new Counter();
            var store = new ReadingStore(dir, () => Noon);
            await store.GetAsync(TestKey.One, "stock", "AAPL", "index", 7, calls.For("index"));
            await store.GetAsync(TestKey.One, "stock", "AAPL", "mentions", 7, calls.For("mentions"));

            // A different depth would need a new answer, but the ticker has used its two requests.
            var held = await store.GetAsync(TestKey.One, "stock", "AAPL", "index", 30, calls.For("index"));

            Assert.Equal(2, calls.Calls);
            Assert.True(held.Stale);
            Assert.Contains("budget", held.Warning);
        }

        [Fact]
        public async Task A_budget_with_nothing_kept_is_an_error()
        {
            var store = new ReadingStore(Fake.TempDir(), () => Noon);
            var calls = new Counter();
            await store.GetAsync(TestKey.One, "stock", "AAPL", "index", 7, calls.For("index"));
            await store.GetAsync(TestKey.One, "stock", "AAPL", "mentions", 7, calls.For("mentions"));

            await Assert.ThrowsAsync<AssetFeedException>(
                () => store.GetAsync(TestKey.One, "stock", "AAPL", "other", 7, calls.For("other")));
            Assert.Equal(2, calls.Calls);
        }

        [Fact]
        public async Task Another_ticker_has_its_own_budget()
        {
            var store = new ReadingStore(Fake.TempDir(), () => Noon);
            var calls = new Counter();
            await store.GetAsync(TestKey.One, "stock", "AAPL", "index", 7, calls.For("index"));
            await store.GetAsync(TestKey.One, "stock", "MSFT", "index", 7, calls.For("index"));
            Assert.Equal(2, calls.Calls);
        }

        [Fact]
        public async Task Another_key_does_not_read_this_keys_answers()
        {
            string dir = Fake.TempDir();
            var calls = new Counter();
            var store = new ReadingStore(dir, () => Noon);
            await store.GetAsync(TestKey.One, "stock", "AAPL", "index", 7, calls.For("index"));
            await store.GetAsync(TestKey.Two, "stock", "AAPL", "index", 7, calls.For("index"));

            Assert.Equal(2, calls.Calls);
            // The key itself is never written to disk.
            foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                Assert.DoesNotContain("test-key", File.ReadAllText(file));
                Assert.DoesNotContain("test-key", file);
            }
        }

        [Theory]
        [InlineData(401)]
        [InlineData(403)]
        [InlineData(422)]
        public async Task A_refused_key_or_ticker_is_counted_and_remembered_for_the_day(int status)
        {
            var store = new ReadingStore(Fake.TempDir(), () => Noon);
            int calls = 0;
            Func<Task<FeedChart>> refused = () =>
            {
                calls++;
                throw new AssetFeedException(status, "AssetFeed refused the request.");
            };

            for (int i = 0; i < 4; i++)
            {
                var ex = await Assert.ThrowsAsync<AssetFeedException>(
                    () => store.GetAsync(TestKey.One, "stock", "AAPL", "index", 7, refused));
                Assert.Equal(status, ex.Status);
            }

            Assert.Equal(1, calls);
        }

        [Fact]
        public async Task A_refusal_after_a_good_day_still_serves_the_old_rows()
        {
            string dir = Fake.TempDir();
            var calls = new Counter();
            await new ReadingStore(dir, () => Noon).GetAsync(TestKey.One, "stock", "AAPL", "index", 7, calls.For("index"));

            var next = new ReadingStore(dir, () => Noon.AddDays(1));
            Func<Task<FeedChart>> refused = () => throw new AssetFeedException(429, "AssetFeed request limit reached.");
            var held = await next.GetAsync(TestKey.One, "stock", "AAPL", "index", 7, refused);
            var heldAgain = await next.GetAsync(TestKey.One, "stock", "AAPL", "index", 7, refused);

            Assert.True(held.Stale);
            Assert.True(heldAgain.Stale);
            Assert.Single(held.Chart.Rows);
        }

        [Fact]
        public async Task A_failure_to_connect_is_neither_counted_nor_cached()
        {
            var store = new ReadingStore(Fake.TempDir(), () => Noon);
            int calls = 0;
            Func<Task<FeedChart>> down = () =>
            {
                calls++;
                throw new AssetFeedException(0, "AssetFeed could not be reached.");
            };

            for (int i = 0; i < 3; i++)
                await Assert.ThrowsAsync<AssetFeedException>(
                    () => store.GetAsync(TestKey.One, "stock", "AAPL", "index", 7, down));
            Assert.Equal(3, calls);

            // The two real requests of the day are still there.
            var good = new Counter();
            await store.GetAsync(TestKey.One, "stock", "AAPL", "index", 7, good.For("index"));
            await store.GetAsync(TestKey.One, "stock", "AAPL", "mentions", 7, good.For("mentions"));
            Assert.Equal(2, good.Calls);
        }

        [Theory]
        [InlineData(429)]
        [InlineData(500)]
        [InlineData(502)]
        [InlineData(503)]
        public async Task A_busy_or_broken_server_is_not_remembered_for_the_day(int status)
        {
            var store = new ReadingStore(Fake.TempDir(), () => Noon);
            int failures = 0;
            Func<Task<FeedChart>> broken = () =>
            {
                failures++;
                throw new AssetFeedException(status, "AssetFeed answered with status " + status + ".");
            };

            // Every read asks the server again, because the next try may work.
            for (int i = 0; i < 3; i++)
                await Assert.ThrowsAsync<AssetFeedException>(
                    () => store.GetAsync(TestKey.One, "stock", "AAPL", "index", 7, broken));
            Assert.Equal(3, failures);

            // The outage has not used up the day: the first good answer is still fetched.
            var good = new Counter();
            var chart = await store.GetAsync(TestKey.One, "stock", "AAPL", "index", 7, good.For("index"));
            Assert.Equal(1, good.Calls);
            Assert.False(chart.Stale);
        }

        [Fact]
        public async Task A_server_error_kept_by_an_older_build_does_not_hold_the_day()
        {
            string dir = Fake.TempDir();
            // An earlier build kept every server answer, 503 included, until the data day turned over.
            string folder = Path.Combine(dir, ReadingStore.HashKey(TestKey.One));
            Directory.CreateDirectory(folder);
            var kept = new ReadingStore.TickerFile
            {
                Class = "stock",
                Ticker = "AAPL",
                BudgetDay = "2026-03-11",
                Requests = 1,
                LastDelayMinutes = 15,
                Kinds = new Dictionary<string, ReadingStore.KindEntry>
                {
                    ["index"] = new ReadingStore.KindEntry
                    {
                        FetchedAtUtc = Noon.AddHours(-1),
                        DataDay = "2026-03-11",
                        Days = 7,
                        DelayMinutes = 15,
                        Error = "AssetFeed answered with status 503.",
                        ErrorStatus = 503,
                    },
                },
            };
            File.WriteAllText(Path.Combine(folder, "stock-AAPL.json"), System.Text.Json.JsonSerializer.Serialize(kept));

            var calls = new Counter();
            var result = await new ReadingStore(dir, () => Noon)
                .GetAsync(TestKey.One, "stock", "AAPL", "index", 7, calls.For("index"));

            Assert.Equal(1, calls.Calls);
            Assert.Single(result.Chart.Rows);
        }    }
}
