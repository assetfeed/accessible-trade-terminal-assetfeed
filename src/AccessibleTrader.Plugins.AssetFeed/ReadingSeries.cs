using AccessibleTrader.Sdk.Models;
using AccessibleTrader.Sdk.Plugins;

namespace AccessibleTrader.Plugins.AssetFeed
{
    /// <summary>
    /// Turns stored rows into chart bars.
    ///
    /// <para>
    /// <b>When a value may be seen.</b> A row describes a whole UTC day. It cannot be known before
    /// that day is over, and the feed runs a further delay behind real time, so day D becomes
    /// readable at <c>D + 1 day + delay</c>. Each bar is stamped with that moment, not with D, and
    /// bars whose moment has not arrived are left out. A day the feed has not closed yet (the
    /// current, partial day) is left out too.
    /// </para>
    ///
    /// <para>
    /// <b>Empty stays empty.</b> A null mood means too few posts to tell. That day produces no bar.
    /// It is never turned into 0 or into a middle value.
    /// </para>
    /// </summary>
    internal static class ReadingSeries
    {
        /// <summary>How many earlier days make the "usual" level for buzz.</summary>
        public const int BuzzWindowDays = 28;

        /// <summary>The fewest earlier days needed before buzz is worked out.</summary>
        public const int BuzzMinimumDays = 3;

        /// <summary>The moment the value for <paramref name="day"/> first becomes readable.</summary>
        public static DateTime AvailableAt(DateOnly day, int delayMinutes)
            => AnalyticsPublicationLag
                .ForWholeDayMetric(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc))
                .AddMinutes(delayMinutes);

        /// <summary>The rows that are readable at <paramref name="nowUtc"/>, oldest first, nulls included.</summary>
        public static List<FeedRow> Known(FeedChart chart, DateTime nowUtc)
        {
            var known = new List<FeedRow>(chart.Rows.Count);
            foreach (var row in chart.Rows)
            {
                var dayEnd = AnalyticsPublicationLag.ForWholeDayMetric(
                    row.Day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
                // Still being written: the feed has not closed this day.
                if (chart.AsOfUtc is { } asOf && dayEnd > asOf) continue;
                if (AvailableAt(row.Day, chart.DelayMinutes) > nowUtc) continue;
                known.Add(row);
            }
            return known;
        }

        public static List<Ohlcv> Mood(FeedChart chart, DateTime nowUtc)
            => ToBars(Known(chart, nowUtc), chart.DelayMinutes);

        public static List<Ohlcv> Mentions(FeedChart chart, DateTime nowUtc)
            => ToBars(WithoutLeadingZeros(Known(chart, nowUtc)), chart.DelayMinutes);

        /// <summary>
        /// Mentions for the day divided by the middle (median) of the days before it, so 1.0 is a
        /// usual day and 2.0 is twice as loud. Only earlier days are used. Needs
        /// <see cref="BuzzMinimumDays"/> of them, so the first days of a short history have no value.
        /// </summary>
        public static List<Ohlcv> Buzz(FeedChart chart, DateTime nowUtc)
        {
            var rows = WithoutLeadingZeros(Known(chart, nowUtc))
                .Where(r => r.Value.HasValue)
                .ToList();

            var bars = new List<Ohlcv>();
            for (int i = 0; i < rows.Count; i++)
            {
                int from = Math.Max(0, i - BuzzWindowDays);
                int count = i - from;
                if (count < BuzzMinimumDays) continue;

                double usual = Median(rows.Skip(from).Take(count).Select(r => r.Value!.Value));
                if (usual <= 0) continue;

                double ratio = rows[i].Value!.Value / usual;
                bars.Add(Bar(AvailableAt(rows[i].Day, chart.DelayMinutes), ratio));
            }
            return bars;
        }

        /// <summary>
        /// A plain reason why <paramref name="chart"/> has nothing to show for <paramref name="kind"/>,
        /// written to be read aloud. The terminal says only "empty chart" by itself, so the provider
        /// passes this text on as the error. The most specific reason that fits is given.
        /// </summary>
        public static string WhyEmpty(FeedChart chart, ReadingKind kind, DateTime nowUtc)
        {
            string id = chart.Identifier;
            int sent = chart.Rows.Count;

            if (sent == 0)
                return $"AssetFeed sent no days of data for {id}. " +
                       $"The key may allow less history than the {chart.Days} days asked for, " +
                       $"or AssetFeed may not follow {id} yet.";

            var known = Known(chart, nowUtc);
            if (known.Count == 0)
                return $"What AssetFeed sent for {id} is not published yet. " +
                       "A day is shown only after it has ended and the feed's delay has passed.";

            if (kind == ReadingKind.Mood)
                return known.Any(r => r.Value.HasValue)
                    ? NothingToShow(id)
                    : $"Too few posts about {id} to tell the mood on " +
                      (sent == 1 ? "the day" : $"any of the {sent} days") + " AssetFeed sent.";

            var mentions = WithoutLeadingZeros(known);
            if (mentions.Count == 0)
                return $"AssetFeed has no mentions of {id} in " + (sent == 1 ? "the day" : $"the {sent} days") + " it sent.";
            if (kind == ReadingKind.Mentions)
                return NothingToShow(id);

            int values = mentions.Count(r => r.Value.HasValue);
            if (values <= BuzzMinimumDays)
                return $"Buzz compares each day with the {BuzzMinimumDays} days before it, " +
                       $"so it needs at least {BuzzMinimumDays + 1} days of mentions. " +
                       $"AssetFeed sent {values} readable {(values == 1 ? "day" : "days")} for {id}. " +
                       $"The key may allow less history than the {chart.Days} days asked for.";

            return $"Mentions of {id} are too low to tell what a usual day looks like, so buzz cannot be worked out.";
        }

        private static string NothingToShow(string id) => $"AssetFeed sent nothing to show for {id}.";

        /// <summary>
        /// The feed can report 0 for days before it began following an asset. Those zeros mean
        /// "not followed yet", so the run of zeros at the start of the history is dropped.
        /// </summary>
        internal static List<FeedRow> WithoutLeadingZeros(List<FeedRow> rows)
        {
            int first = rows.FindIndex(r => r.Value is > 0);
            return first < 0 ? new List<FeedRow>() : rows.GetRange(first, rows.Count - first);
        }

        internal static double Median(IEnumerable<double> values)
        {
            var sorted = values.OrderBy(v => v).ToArray();
            if (sorted.Length == 0) return double.NaN;
            int mid = sorted.Length / 2;
            return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
        }

        private static List<Ohlcv> ToBars(List<FeedRow> rows, int delayMinutes)
        {
            var bars = new List<Ohlcv>(rows.Count);
            foreach (var row in rows)
            {
                if (row.Value is not { } value) continue; // null: too few posts, no bar
                bars.Add(Bar(AvailableAt(row.Day, delayMinutes), value));
            }
            return bars;
        }

        /// <summary>
        /// What a real zero is charted as. The host drops every bar whose open, high, low or close is
        /// exactly 0 (it takes them for a forming candle with no trades), so a true reading of 0 would
        /// vanish and read as "no data". A hundredth is not 0 to the host, is far below one index
        /// point or one mention, and is spoken as a number close to zero.
        /// </summary>
        internal const double ZeroStandIn = 0.01;

        private static Ohlcv Bar(DateTime at, double value)
        {
            double shown = value == 0 ? ZeroStandIn : value;
            return new(at, shown, shown, shown, shown, 0);
        }
    }
}
