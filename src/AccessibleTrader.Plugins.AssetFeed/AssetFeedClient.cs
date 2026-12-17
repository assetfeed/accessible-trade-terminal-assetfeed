using System.Globalization;
using System.Text.Json;

namespace AccessibleTrader.Plugins.AssetFeed
{
    /// <summary>
    /// One call to <c>GET /api/v2/get_chart_data</c>. Knows the wire format and nothing about caching.
    /// The key is sent in the <c>X-Api-Token</c> header and is never put in a URL or a message.
    /// </summary>
    internal sealed class AssetFeedClient
    {
        public const string DefaultBaseUrl = "https://api.assetfeed.com";
        public const string Host = "api.assetfeed.com";

        // When the response does not say how late the data is, assume the slowest case.
        public const int DefaultDelayMinutes = 24 * 60;

        private readonly HttpClient _http;
        private readonly string _baseUrl;

        public AssetFeedClient(HttpClient http, string baseUrl = DefaultBaseUrl)
        {
            _http = http;
            _baseUrl = baseUrl.TrimEnd('/');
        }

        public async Task<FeedChart> GetChartAsync(
            string apiKey, string assetClass, string identifier, string kind, int days,
            CancellationToken ct = default)
        {
            string url = string.Create(CultureInfo.InvariantCulture,
                $"{_baseUrl}/api/v2/get_chart_data?class={Uri.EscapeDataString(assetClass)}" +
                $"&identifier={Uri.EscapeDataString(identifier)}&kind={Uri.EscapeDataString(kind)}&days={days}");

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("X-Api-Token", apiKey);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // The exception text can carry the request URL. Say only what kind of failure it was.
                throw new AssetFeedException(0,
                    $"AssetFeed could not be reached ({ex.GetType().Name}).", ex);
            }

            using (response)
            {
                string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                int status = (int)response.StatusCode;

                if (!response.IsSuccessStatusCode)
                    throw new AssetFeedException(status, DescribeFailure(status, body, identifier, days));

                return Parse(body, response, assetClass, identifier, kind, days);
            }
        }

        internal static string DescribeFailure(int status, string body, string identifier, int days)
        {
            string? serverMessage = TryReadErrorMessage(body);
            return status switch
            {
                401 => "AssetFeed did not accept the key. Check it in API Keys.",
                403 => "The AssetFeed key does not allow " + days.ToString(CultureInfo.InvariantCulture) +
                       " days of history" + (serverMessage != null ? ": " + serverMessage : ".") +
                       " Lower ASSETFEED_DAYS.",
                422 => $"AssetFeed has no data for {identifier}.",
                429 => "AssetFeed request limit reached. Try again later.",
                _ => $"AssetFeed answered with status {status}" + (serverMessage != null ? ": " + serverMessage : "."),
            };
        }

        private static string? TryReadErrorMessage(string body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var error) &&
                    error.ValueKind == JsonValueKind.Object &&
                    error.TryGetProperty("message", out var message) &&
                    message.ValueKind == JsonValueKind.String)
                {
                    string text = message.GetString() ?? "";
                    return text.Length == 0 ? null : (text.Length > 200 ? text[..200] : text);
                }
            }
            catch (JsonException) { }
            return null;
        }

        internal static FeedChart Parse(
            string body, HttpResponseMessage response,
            string assetClass, string identifier, string kind, int days)
        {
            JsonDocument doc;
            try { doc = JsonDocument.Parse(body); }
            catch (JsonException ex)
            {
                throw new AssetFeedException(502, "AssetFeed sent an answer that is not JSON.", ex);
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True ||
                    !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
                    !data.TryGetProperty("series", out var series) || series.ValueKind != JsonValueKind.Array)
                {
                    throw new AssetFeedException(502, "AssetFeed sent an answer in a shape the plugin does not know.");
                }

                var rows = new List<FeedRow>(series.GetArrayLength());
                foreach (var item in series.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object ||
                        !item.TryGetProperty("date", out var date) || date.ValueKind != JsonValueKind.String ||
                        !DateOnly.TryParseExact(date.GetString(), "yyyy-MM-dd",
                            CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                        continue;

                    double? value = null;
                    if (item.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Number &&
                        v.TryGetDouble(out var number) && double.IsFinite(number))
                        value = number;

                    rows.Add(new FeedRow(day, value));
                }
                rows.Sort((a, b) => a.Day.CompareTo(b.Day));

                return new FeedChart(
                    assetClass, identifier, kind, days,
                    ReadDelayMinutes(response),
                    ReadAsOf(response),
                    rows);
            }
        }

        private static int ReadDelayMinutes(HttpResponseMessage response)
        {
            if (response.Headers.TryGetValues("x-data-delay-minutes", out var values) &&
                int.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) &&
                minutes >= 0)
                return minutes;
            return DefaultDelayMinutes;
        }

        private static DateTime? ReadAsOf(HttpResponseMessage response)
        {
            if (response.Headers.TryGetValues("x-data-as-of", out var values) &&
                DateTimeOffset.TryParse(values.FirstOrDefault(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var asOf))
                return asOf.UtcDateTime;
            return null;
        }
    }
}
