namespace AccessibleTrader.Plugins.AssetFeed
{
    /// <summary>One day of a series. <see cref="Value"/> is null when the day had too few posts to tell.</summary>
    internal sealed record FeedRow(DateOnly Day, double? Value);

    /// <summary>One answer from the AssetFeed chart endpoint, as the plugin keeps it.</summary>
    /// <param name="DelayMinutes">How far behind real time the data runs, from the response headers.</param>
    /// <param name="AsOfUtc">The moment the data is current to, from the response headers.</param>
    internal sealed record FeedChart(
        string Class,
        string Identifier,
        string Kind,
        int Days,
        int DelayMinutes,
        DateTime? AsOfUtc,
        IReadOnlyList<FeedRow> Rows);

    /// <summary>The API refused or could not answer. <see cref="Status"/> is 0 when no reply came back.</summary>
    internal sealed class AssetFeedException : Exception
    {
        public int Status { get; }

        public AssetFeedException(int status, string message, Exception? inner = null)
            : base(message, inner) => Status = status;

        /// <summary>True when the server answered.</summary>
        public bool ServerReplied => Status > 0;

        /// <summary>
        /// True for the three answers that mean this key or this ticker will not work today: 401 (the key
        /// is not accepted), 403 (the key does not allow this much history) and 422 (no data for the
        /// ticker). Only these are kept for the day and counted against the request budget. A server error
        /// (500, 502, 503) or the rate limit (429) can pass within minutes, so it is tried again on the
        /// next read.
        /// </summary>
        public static bool IsLastingRefusal(int status) => status is 401 or 403 or 422;
    }
}
