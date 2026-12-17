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

        [Fact]
        public async Task A_refusal_is_counted_and_remembered_for_the_day()
        {
            var store = new ReadingStore(Fake.TempDir(), () => Noon);
            int calls = 0;
            Func<Task<FeedChart>> refused = () =>
            {
                calls++;
                throw new AssetFeedException(401, "AssetFeed did not accept the key.");
            };

            for (int i = 0; i < 4; i++)
            {
                var ex = await Assert.ThrowsAsync<AssetFeedException>(
                    () => store.GetAsync(TestKey.One, "stock", "AAPL", "index", 7, refused));
                Assert.Equal(401, ex.Status);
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
    }
}
