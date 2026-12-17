using System.Net;

namespace AccessibleTrader.Plugins.AssetFeed.Tests
{
    public class ClientTests
    {
        [Fact]
        public async Task Sends_the_key_in_a_header_and_never_in_the_url()
        {
            var handler = new FakeHandler(_ => Fake.Ok(Fake.Body("index", ("2026-03-09", 40))));
            var client = new AssetFeedClient(new HttpClient(handler));

            await client.GetChartAsync(TestKey.One, "stock", "AAPL", "index", 7);

            var request = Assert.Single(handler.Requests);
            Assert.Equal("test-key-one", request.Headers.GetValues("X-Api-Token").Single());
            Assert.DoesNotContain("test-key-one", request.RequestUri!.ToString());
            Assert.Equal("/api/v2/get_chart_data", request.RequestUri.AbsolutePath);
            Assert.Equal("?class=stock&identifier=AAPL&kind=index&days=7", request.RequestUri.Query);
        }

        [Fact]
        public async Task Reads_rows_nulls_and_the_delay_headers()
        {
            var body = Fake.Body("index", ("2026-03-10", 50), ("2026-03-09", null), ("2026-03-08", 21));
            var client = new AssetFeedClient(new HttpClient(new FakeHandler(_ => Fake.Ok(body, 15, "2026-03-11T01:30:00+00:00"))));

            var chart = await client.GetChartAsync(TestKey.One, "stock", "TEST", "index", 7);

            Assert.Equal(15, chart.DelayMinutes);
            Assert.Equal(new DateTime(2026, 3, 11, 1, 30, 0, DateTimeKind.Utc), chart.AsOfUtc);
            // Sorted oldest first, and the null stays null.
            Assert.Equal(new double?[] { 21, null, 50 }, chart.Rows.Select(r => r.Value).ToArray());
            Assert.Equal(DateOnly.Parse("2026-03-08"), chart.Rows[0].Day);
        }

        [Fact]
        public async Task Assumes_a_full_day_delay_when_the_headers_are_missing()
        {
            var client = new AssetFeedClient(new HttpClient(new FakeHandler(
                _ => Fake.Ok(Fake.Body("index", ("2026-03-09", 40)), delayMinutes: -1, asOf: null))));
            // A negative delay is not valid, so the default applies.
            var response = Fake.Ok(Fake.Body("index", ("2026-03-09", 40)));
            response.Headers.Remove("x-data-delay-minutes");
            var plain = new AssetFeedClient(new HttpClient(new FakeHandler(_ => response)));

            var chart = await plain.GetChartAsync(TestKey.One, "stock", "TEST", "index", 7);
            Assert.Equal(24 * 60, chart.DelayMinutes);

            var chart2 = await client.GetChartAsync(TestKey.One, "stock", "TEST", "index", 7);
            Assert.Equal(24 * 60, chart2.DelayMinutes);
        }

        [Theory]
        [InlineData(HttpStatusCode.Unauthorized, 401, "did not accept the key")]
        [InlineData(HttpStatusCode.Forbidden, 403, "does not allow 7 days")]
        [InlineData((HttpStatusCode)422, 422, "no data for TEST")]
        [InlineData((HttpStatusCode)429, 429, "request limit")]
        public async Task Turns_refusals_into_plain_messages(HttpStatusCode status, int code, string expected)
        {
            var client = new AssetFeedClient(new HttpClient(new FakeHandler(_ => Fake.Error(status, "limit is 7 days"))));

            var ex = await Assert.ThrowsAsync<AssetFeedException>(
                () => client.GetChartAsync(TestKey.One, "stock", "TEST", "index", 7));

            Assert.Equal(code, ex.Status);
            Assert.True(ex.ServerReplied);
            Assert.Contains(expected, ex.Message);
            Assert.DoesNotContain("test-key-one", ex.Message);
        }

        [Fact]
        public async Task A_connection_failure_is_status_zero_and_does_not_leak_the_url()
        {
            var handler = new ThrowingHandler();
            var client = new AssetFeedClient(new HttpClient(handler));

            var ex = await Assert.ThrowsAsync<AssetFeedException>(
                () => client.GetChartAsync(TestKey.One, "stock", "TEST", "index", 7));

            Assert.Equal(0, ex.Status);
            Assert.False(ex.ServerReplied);
            Assert.DoesNotContain("api.assetfeed.com", ex.Message);
        }

        [Fact]
        public async Task An_answer_in_an_unknown_shape_is_an_error_not_an_empty_chart()
        {
            var client = new AssetFeedClient(new HttpClient(new FakeHandler(
                _ => Fake.Ok("{\"success\":true,\"data\":{}}"))));

            await Assert.ThrowsAsync<AssetFeedException>(
                () => client.GetChartAsync(TestKey.One, "stock", "TEST", "index", 7));
        }

        private sealed class ThrowingHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
                => throw new HttpRequestException("Connection refused to https://api.assetfeed.com/x");
        }
    }
}
