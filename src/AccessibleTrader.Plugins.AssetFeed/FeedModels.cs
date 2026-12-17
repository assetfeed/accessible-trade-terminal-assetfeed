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

        /// <summary>True when the server answered. Only answers count against the daily request budget.</summary>
        public bool ServerReplied => Status > 0;
    }
}
