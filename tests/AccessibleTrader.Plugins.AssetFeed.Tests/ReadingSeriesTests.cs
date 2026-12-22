namespace AccessibleTrader.Plugins.AssetFeed.Tests
{
    public class ReadingSeriesTests
    {
        private static DateTime Utc(int y, int m, int d, int h = 0, int min = 0) =>
            new(y, m, d, h, min, 0, DateTimeKind.Utc);

        [Fact]
        public void A_day_is_stamped_when_it_became_readable_not_for_the_day_it_describes()
        {
            var chart = Fake.Chart(15, null, ("2026-03-09", 40));
            var bars = ReadingSeries.Mood(chart, Utc(2026, 3, 12));

            var bar = Assert.Single(bars);
            Assert.Equal(Utc(2026, 3, 10, 0, 15), bar.Date);
        }

        [Fact]
        public void A_day_is_hidden_until_the_end_of_the_day_plus_the_delay()
        {
            var chart = Fake.Chart(15, null, ("2026-03-09", 40));

            Assert.Empty(ReadingSeries.Mood(chart, Utc(2026, 3, 9, 12)));        // the day itself
            Assert.Empty(ReadingSeries.Mood(chart, Utc(2026, 3, 10, 0, 14)));    // over, but still inside the delay
            Assert.Single(ReadingSeries.Mood(chart, Utc(2026, 3, 10, 0, 15)));   // published
        }

        [Fact]
        public void A_full_day_delay_moves_the_stamp_a_whole_day_later()
        {
            var chart = Fake.Chart(24 * 60, null, ("2026-03-09", 40));

            Assert.Empty(ReadingSeries.Mood(chart, Utc(2026, 3, 10, 12)));
            var bar = Assert.Single(ReadingSeries.Mood(chart, Utc(2026, 3, 11)));
            Assert.Equal(Utc(2026, 3, 11), bar.Date);
        }

        [Fact]
        public void A_day_the_feed_has_not_closed_is_left_out_even_when_the_clock_says_otherwise()
        {
            // As-of is 2026-03-10 06:00, so the 10th is still partial. The clock is far ahead.
            var chart = Fake.Chart(0, Utc(2026, 3, 10, 6), ("2026-03-09", 40), ("2026-03-10", 90));
            var bars = ReadingSeries.Mood(chart, Utc(2026, 3, 20));

            var bar = Assert.Single(bars);
            Assert.Equal(40, bar.Close);
        }

        [Fact]
        public void A_null_day_gives_no_bar_and_never_zero_or_a_middle_value()
        {
            var chart = Fake.Chart(15, null, ("2026-03-06", 30), ("2026-03-07", null), ("2026-03-08", 70));
            var bars = ReadingSeries.Mood(chart, Utc(2026, 3, 12));

            Assert.Equal(new[] { 30.0, 70.0 }, bars.Select(b => b.Close).ToArray());
            Assert.DoesNotContain(bars, b => b.Close == 0 || b.Close == 50);
        }

        [Fact]
        public void A_real_zero_mood_is_kept()
        {
            var chart = Fake.Chart(15, null, ("2026-03-06", 0), ("2026-03-07", 12));
            var bars = ReadingSeries.Mood(chart, Utc(2026, 3, 12));
            Assert.Equal(2, bars.Count);
            // Not exactly 0: the host drops bars with a 0 leg. It is still close to zero.
            Assert.Equal(ReadingSeries.ZeroStandIn, bars[0].Close);
            Assert.True(bars[0].Close < 0.05);
            Assert.All(bars, b => Assert.True(b.Open != 0 && b.High != 0 && b.Low != 0 && b.Close != 0));
            Assert.Equal(12.0, bars[1].Close);
        }

        [Fact]
        public void Zeros_before_the_first_mention_are_dropped_but_later_zeros_stay()
        {
            var chart = Fake.Chart(15, null,
                ("2026-03-01", 0), ("2026-03-02", 0), ("2026-03-03", 5), ("2026-03-04", 0), ("2026-03-05", 8));
            var bars = ReadingSeries.Mentions(chart, Utc(2026, 3, 12));

            Assert.Equal(3, bars.Count);
            Assert.Equal(5.0, bars[0].Close);
            Assert.Equal(ReadingSeries.ZeroStandIn, bars[1].Close);   // a real zero day, kept visible
            Assert.Equal(8.0, bars[2].Close);
        }

        [Fact]
        public void Buzz_is_today_over_the_median_of_earlier_days_only()
        {
            // Earlier days 10, 20, 30 -> median 20. The 4th day is 40 -> 2.0.
            // A later spike must not change the 4th day: only earlier days count.
            var chart = Fake.Chart(15, null,
                ("2026-03-01", 10), ("2026-03-02", 20), ("2026-03-03", 30), ("2026-03-04", 40), ("2026-03-05", 1000));
            var bars = ReadingSeries.Buzz(chart, Utc(2026, 3, 12));

            Assert.Equal(2, bars.Count);
            Assert.Equal(2.0, bars[0].Close, 6);
            Assert.Equal(Utc(2026, 3, 5, 0, 15), bars[0].Date);
            // Day 5: earlier days 10, 20, 30, 40 -> median 25 -> 40.
            Assert.Equal(40.0, bars[1].Close, 6);
        }

        [Fact]
        public void Buzz_needs_three_earlier_days()
        {
            var chart = Fake.Chart(15, null, ("2026-03-01", 10), ("2026-03-02", 20), ("2026-03-03", 30));
            Assert.Empty(ReadingSeries.Buzz(chart, Utc(2026, 3, 12)));
        }

        [Fact]
        public void Buzz_is_empty_when_the_usual_level_is_zero()
        {
            var chart = Fake.Chart(15, null,
                ("2026-03-01", 1), ("2026-03-02", 0), ("2026-03-03", 0), ("2026-03-04", 0), ("2026-03-05", 9));
            var bars = ReadingSeries.Buzz(chart, Utc(2026, 3, 12));

            // Day 4: earlier 1,0,0 -> median 0 -> skipped. Day 5: earlier 1,0,0,0 -> median 0 -> skipped.
            Assert.Empty(bars);
        }

        [Fact]
        public void Median_of_an_even_count_is_the_middle_pair_average()
        {
            Assert.Equal(25.0, ReadingSeries.Median(new[] { 40.0, 10.0, 30.0, 20.0 }));
        }

        [Fact]
        public void An_empty_chart_says_the_key_may_give_less_history_than_asked()
        {
            var chart = Fake.Chart(15, null);

            string why = ReadingSeries.WhyEmpty(chart, ReadingKind.Mood, Utc(2026, 3, 12));

            Assert.Contains("no days of data for TEST", why);
            Assert.Contains("less history than the 7 days", why);
        }

        [Fact]
        public void Days_that_are_not_published_yet_are_named_as_the_reason()
        {
            var chart = Fake.Chart(15, null, ("2026-03-09", 40), ("2026-03-10", 50));

            string why = ReadingSeries.WhyEmpty(chart, ReadingKind.Mood, Utc(2026, 3, 9, 12));

            Assert.Contains("not published yet", why);
        }

        [Fact]
        public void A_mood_of_only_null_days_says_there_were_too_few_posts()
        {
            var chart = Fake.Chart(15, null, ("2026-03-06", null), ("2026-03-07", null));

            string why = ReadingSeries.WhyEmpty(chart, ReadingKind.Mood, Utc(2026, 3, 12));

            Assert.Contains("Too few posts about TEST", why);
            Assert.Contains("the 2 days", why);
        }

        [Fact]
        public void Mentions_of_only_zero_say_there_were_no_mentions()
        {
            var chart = Fake.Chart(15, null, ("2026-03-06", 0), ("2026-03-07", 0));

            string why = ReadingSeries.WhyEmpty(chart, ReadingKind.Mentions, Utc(2026, 3, 12));

            Assert.Contains("no mentions of TEST", why);
        }

        [Fact]
        public void Buzz_with_too_short_a_history_says_how_many_days_it_needs()
        {
            var chart = Fake.Chart(15, null, ("2026-03-01", 10), ("2026-03-02", 20), ("2026-03-03", 30));

            string why = ReadingSeries.WhyEmpty(chart, ReadingKind.Buzz, Utc(2026, 3, 12));

            Assert.Contains("at least 4 days", why);
            Assert.Contains("3 readable days", why);
        }

        [Fact]
        public void Buzz_with_a_usual_level_of_zero_says_mentions_are_too_low()
        {
            var chart = Fake.Chart(15, null,
                ("2026-03-01", 1), ("2026-03-02", 0), ("2026-03-03", 0), ("2026-03-04", 0), ("2026-03-05", 9));

            string why = ReadingSeries.WhyEmpty(chart, ReadingKind.Buzz, Utc(2026, 3, 12));

            Assert.Contains("too low", why);
        }
    }
}
