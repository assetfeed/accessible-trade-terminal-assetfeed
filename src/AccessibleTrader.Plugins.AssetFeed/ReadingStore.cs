using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AccessibleTrader.Plugins.AssetFeed
{
    /// <summary>What the store hands back: the rows plus how fresh they are.</summary>
    /// <param name="Stale">True when the rows are older than today's data day and a refresh was not possible.</param>
    internal sealed record StoredChart(FeedChart Chart, DateTime FetchedAtUtc, bool Stale, string? Warning);

    /// <summary>
    /// Keeps AssetFeed answers on disk so that a ticker costs at most
    /// <see cref="MaxRequestsPerTickerPerDay"/> requests a day, restarts included.
    ///
    /// <para>
    /// The "day" here is the DATA day: UTC now minus the data delay. It turns over when the
    /// new day's rows have been published, so the first fetch of a day already holds them.
    /// </para>
    ///
    /// <para>
    /// Only a good answer or a lasting refusal counts against the budget. A lasting refusal is a
    /// 401 (bad key), a 403 (the key does not allow this history) or a 422 (no data for the
    /// ticker). It is remembered for the day, so a refresh loop in the host cannot turn one
    /// refusal into many requests. Everything else may pass within minutes: a failure to connect,
    /// a server error (500, 502, 503) or the rate limit (429). Those are neither counted nor
    /// remembered, and the next read asks again.
    /// </para>
    ///
    /// <para>Files live under <c>{root}/{key hash}/{class}-{ticker}.json</c>. The hash keeps one
    /// key's answers from being served to another key with a different history depth. The key
    /// itself is never written.</para>
    /// </summary>
    internal sealed class ReadingStore
    {
        public const int MaxRequestsPerTickerPerDay = 2;

        private static readonly SemaphoreSlim Gate = new(1, 1);
        private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

        private readonly string _root;
        private readonly Func<DateTime> _utcNow;

        public ReadingStore(string root, Func<DateTime>? utcNow = null)
        {
            _root = root;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        public static string HashKey(string apiKey)
            => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(apiKey)))[..12].ToLowerInvariant();

        public async Task<StoredChart> GetAsync(
            string apiKey, string assetClass, string ticker, string kind, int days,
            Func<Task<FeedChart>> fetch)
        {
            await Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                DateTime now = _utcNow();
                string path = PathFor(apiKey, assetClass, ticker);
                var file = Load(path) ?? new TickerFile { Class = assetClass, Ticker = ticker };
                file.Kinds ??= new Dictionary<string, KindEntry>();
                file.Kinds.TryGetValue(kind, out var entry);

                int delay = file.LastDelayMinutes ?? AssetFeedClient.DefaultDelayMinutes;
                string dataDay = DataDay(now, delay);

                if (entry != null && entry.DataDay == dataDay && entry.Days == days)
                {
                    if (entry.Error == null)
                        return ToStored(entry, ticker, assetClass, kind, stale: false, warning: null);

                    if (AssetFeedException.IsLastingRefusal(entry.ErrorStatus))
                        return StaleOrThrow(entry, ticker, assetClass, kind,
                            new AssetFeedException(entry.ErrorStatus, entry.Error));

                    // An error kept by an older build that was not a lasting refusal: ask again.
                }

                if (file.BudgetDay != dataDay)
                {
                    file.BudgetDay = dataDay;
                    file.Requests = 0;
                }

                if (file.Requests >= MaxRequestsPerTickerPerDay)
                    return StaleOrThrow(entry, ticker, assetClass, kind,
                        new AssetFeedException(429,
                            $"The daily request budget for {ticker} is used. The reading will refresh tomorrow."));

                try
                {
                    var chart = await fetch().ConfigureAwait(false);
                    file.Requests++;
                    file.LastDelayMinutes = chart.DelayMinutes;
                    // The delay is only known now. Re-date the budget with it, keeping the count,
                    // so the next call (which uses the learned delay) sees the same day.
                    file.BudgetDay = DataDay(now, chart.DelayMinutes);
                    var fresh = new KindEntry
                    {
                        FetchedAtUtc = now,
                        DataDay = DataDay(now, chart.DelayMinutes),
                        Days = days,
                        DelayMinutes = chart.DelayMinutes,
                        AsOfUtc = chart.AsOfUtc,
                        Rows = chart.Rows.Select(r => new RowDto { Day = r.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Value = r.Value }).ToList(),
                    };
                    file.Kinds[kind] = fresh;
                    Save(path, file);
                    return ToStored(fresh, ticker, assetClass, kind, stale: false, warning: null);
                }
                catch (AssetFeedException ex) when (AssetFeedException.IsLastingRefusal(ex.Status))
                {
                    file.Requests++;
                    // Remember the refusal for the day. Keep the older rows, if any, for reading.
                    var failed = entry ?? new KindEntry { Days = days, DelayMinutes = delay };
                    failed.Days = days;
                    failed.DataDay = dataDay;
                    failed.FetchedAtUtc = now;
                    failed.Error = ex.Message;
                    failed.ErrorStatus = ex.Status;
                    file.Kinds[kind] = failed;
                    Save(path, file);
                    return StaleOrThrow(entry, ticker, assetClass, kind, ex);
                }
                catch (AssetFeedException ex)
                {
                    // Never reached the server, or it had a passing problem (server error, rate limit):
                    // not counted, not cached. The next read asks again.
                    return StaleOrThrow(entry, ticker, assetClass, kind, ex);
                }
            }
            finally
            {
                Gate.Release();
            }
        }

        internal static string DataDay(DateTime utcNow, int delayMinutes)
            => utcNow.AddMinutes(-delayMinutes).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        private static StoredChart StaleOrThrow(
            KindEntry? older, string ticker, string assetClass, string kind, AssetFeedException problem)
        {
            if (older is { Rows.Count: > 0 })
                return ToStored(older, ticker, assetClass, kind, stale: true, warning: problem.Message);
            throw problem;
        }

        private static StoredChart ToStored(
            KindEntry entry, string ticker, string assetClass, string kind, bool stale, string? warning)
        {
            var rows = entry.Rows
                .Select(r => new FeedRow(
                    DateOnly.ParseExact(r.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture), r.Value))
                .ToList();
            var chart = new FeedChart(assetClass, ticker, kind, entry.Days, entry.DelayMinutes, entry.AsOfUtc, rows);
            return new StoredChart(chart, entry.FetchedAtUtc, stale, warning);
        }

        private string PathFor(string apiKey, string assetClass, string ticker)
            => Path.Combine(_root, HashKey(apiKey), $"{assetClass}-{ticker}.json");

        private static TickerFile? Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                return JsonSerializer.Deserialize<TickerFile>(File.ReadAllText(path), Json);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // A damaged cache file is the same as no cache. The budget starts again for that ticker.
                return null;
            }
        }

        private static void Save(string path, TickerFile file)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temp = path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(file, Json));
                File.Move(temp, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Not being able to save only costs the restart survival. The answer is still good.
            }
        }

        internal sealed class TickerFile
        {
            public string Class { get; set; } = "";
            public string Ticker { get; set; } = "";
            public string? BudgetDay { get; set; }
            public int Requests { get; set; }
            public int? LastDelayMinutes { get; set; }
            public Dictionary<string, KindEntry>? Kinds { get; set; }
        }

        internal sealed class KindEntry
        {
            public DateTime FetchedAtUtc { get; set; }
            public string DataDay { get; set; } = "";
            public int Days { get; set; }
            public int DelayMinutes { get; set; } = AssetFeedClient.DefaultDelayMinutes;
            public DateTime? AsOfUtc { get; set; }
            public string? Error { get; set; }
            public int ErrorStatus { get; set; }
            public List<RowDto> Rows { get; set; } = new();
        }

        internal sealed class RowDto
        {
            public string Day { get; set; } = "";
            public double? Value { get; set; }
        }
    }
}
