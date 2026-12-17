using System.Net;
using System.Text;

namespace AccessibleTrader.Plugins.AssetFeed.Tests
{
    /// <summary>Answers requests from a function and remembers them. No network.</summary>
    internal sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _answer;
        public List<HttpRequestMessage> Requests { get; } = new();

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) => _answer = answer;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(_answer(request));
        }
    }

    internal static class Fake
    {
        // Made-up numbers. Nothing here is real market data.
        public static string Body(string kind, params (string Date, double? Value)[] rows)
        {
            var series = string.Join(",", rows.Select(r =>
                $"{{\"date\":\"{r.Date}\",\"value\":{(r.Value.HasValue ? r.Value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "null")}}}"));
            return "{\"success\":true,\"data\":{\"asset\":{\"class\":\"stock\",\"identifier\":\"TEST\",\"name\":\"Test Co\"}," +
                   $"\"kind\":\"{kind}\",\"unit\":\"x\",\"days\":7,\"series\":[{series}]}},\"meta\":null}}";
        }

        public static HttpResponseMessage Ok(string body, int delayMinutes = 15, string? asOf = "2026-03-11T01:30:00+00:00")
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            response.Headers.TryAddWithoutValidation("x-data-delay-minutes", delayMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (asOf != null) response.Headers.TryAddWithoutValidation("x-data-as-of", asOf);
            return response;
        }

        public static HttpResponseMessage Error(HttpStatusCode status, string message) =>
            new(status)
            {
                Content = new StringContent(
                    "{\"success\":false,\"error\":{\"code\":\"x\",\"message\":\"" + message + "\"}}",
                    Encoding.UTF8, "application/json"),
            };

        public static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "assetfeed-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static FeedChart Chart(int delay, DateTime? asOf, params (string Day, double? Value)[] rows) =>
            new("stock", "TEST", "index", 7, delay, asOf,
                rows.Select(r => new FeedRow(DateOnly.ParseExact(r.Day, "yyyy-MM-dd"), r.Value)).ToList());
    }

    /// <summary>The key used by every test. It is made up.</summary>
    internal static class TestKey
    {
        public const string One = "test-key-one";
        public const string Two = "test-key-two";
    }
}
