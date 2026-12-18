// <copyright file="Pricing.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExchangeHelper
{
    /// <summary>
    ///     One order-book row. <see cref="Rate" /> is always "my item per 1 wanted item" (how many of the
    ///     item I sell go for one of the item I want), so a higher rate is a cheaper offer for my item.
    /// </summary>
    public readonly record struct BookRow(double Rate, int Count, bool IsTail);

    /// <summary>The order book from the seller's point of view.</summary>
    public sealed class OrderBook
    {
        /// <summary>Buyers I can fill now, best first (lowest rate first). Last row may be the tail.</summary>
        public List<BookRow> Available { get; init; } = new();

        /// <summary>Other sellers like me, queue order (highest rate first). Last row may be the tail.</summary>
        public List<BookRow> Competing { get; init; } = new();

        /// <summary>Gets or sets a value indicating whether the buyers were in the first list in memory (diagnostics).</summary>
        public bool FirstListIsBuyers { get; set; }

        /// <summary>Gets or sets the game's market rate (my items per wanted item), if known.</summary>
        public double? MarketRate { get; set; }

        /// <summary>Best rate I can fill at right now, if any buyer exists.</summary>
        public double? BestAvailable => this.Available.Where(r => !r.IsTail).Select(r => (double?)r.Rate).FirstOrDefault();

        /// <summary>Front-of-queue competing rate, if any seller exists.</summary>
        public double? BestCompeting => this.Competing.Where(r => !r.IsTail).Select(r => (double?)r.Rate).FirstOrDefault();
    }

    /// <summary>One suggested order: type <see cref="Want" /> into "I Want" for <see cref="Have" /> items.</summary>
    public sealed record Suggestion(string Name, int Have, int Want, long Ahead, string Note)
    {
        /// <summary>Gets my items per wanted item for this order.</summary>
        public double Rate => this.Want > 0 ? (double)this.Have / this.Want : double.PositiveInfinity;
    }

    /// <summary>
    ///     Pure pricing rules (no game access), so they can be tested on their own.
    /// </summary>
    public static class Pricing
    {
        /// <summary>
        ///     Builds the three suggestions for selling <paramref name="have" /> items.
        /// </summary>
        /// <param name="book">Order book.</param>
        /// <param name="have">How many items to sell.</param>
        /// <param name="wallFactor">A competing row is a wall when its count is at least this times the median row.</param>
        /// <param name="minWall">...and at least this many.</param>
        public static List<Suggestion> Suggest(OrderBook book, int have, double wallFactor, int minWall)
        {
            var result = new List<Suggestion>();
            if (have <= 0) return result;
            var bestAvailable = book.BestAvailable;
            var rows = book.Competing.Where(r => !r.IsTail).ToList();

            // Instant: give at least the best buyer's rate, i.e. ask for at most have / rate.
            if (bestAvailable is { } fill)
            {
                var want = (int)Math.Floor(have / fill + 1e-9);
                result.Add(want >= 1
                    ? new Suggestion("Instant", have, want, 0, "fills now")
                    : new Suggestion("Instant", have, 0, 0, "amount too small"));
            }

            if (rows.Count == 0)
            {
                return result;
            }

            // Undercut: one step cheaper than the front seller.
            result.Add(InFrontOf("Undercut", rows, 0, have, bestAvailable));

            // Before the wall: one step in front of the first big row, behind the small ones.
            var wallIndex = FindWall(rows, wallFactor, minWall);
            if (wallIndex is null)
            {
                // No clear wall: go in front of the biggest row instead of to the back of the book.
                var biggest = rows.Select((r, i) => (r.Count, i)).Max().i;
                var s = InFrontOf("Before wall", rows, biggest, have, bestAvailable);
                result.Add(s with { Note = s.Note.Length > 0 ? s.Note : $"no clear wall; ahead of the biggest row ({rows[biggest].Count:N0})" });
            }
            else if (wallIndex == 0)
            {
                var s = InFrontOf("Before wall", rows, 0, have, bestAvailable);
                result.Add(s with { Note = s.Note.Length > 0 ? s.Note : "wall is at the front" });
            }
            else
            {
                var w = rows[wallIndex.Value];
                var s = InFrontOf("Before wall", rows, wallIndex.Value, have, bestAvailable);
                result.Add(s with { Note = s.Note.Length > 0 ? s.Note : $"wall {w.Count:N0} at {FormatRate(w.Rate)}" });
            }

            return result;
        }

        /// <summary>
        ///     Index of the first wall row, or null. A row is a wall when its count is at least
        ///     <paramref name="wallFactor" /> times the median of the other rows, and at least <paramref name="minWall" />.
        /// </summary>
        public static int? FindWall(IReadOnlyList<BookRow> rows, double wallFactor, int minWall)
        {
            if (rows.Count < 2) return null;
            for (var i = 0; i < rows.Count; i++)
            {
                var others = rows.Where((_, j) => j != i).Select(r => (double)r.Count).OrderBy(c => c).ToList();
                var median = others.Count % 2 == 1
                    ? others[others.Count / 2]
                    : (others[(others.Count / 2) - 1] + others[others.Count / 2]) / 2.0;
                if (rows[i].Count >= minWall && rows[i].Count >= wallFactor * Math.Max(median, 1)) return i;
            }

            return null;
        }

        /// <summary>Stock queued in front of an order at <paramref name="rate" /> (rows at the same or a cheaper rate).</summary>
        public static long AheadOf(IEnumerable<BookRow> competing, double rate) =>
            competing.Where(r => !r.IsTail && r.Rate >= rate - 1e-9).Sum(r => (long)r.Count);

        /// <summary>Describes where an order would sit: fills now, or how much is queued in front of it.</summary>
        public static string Describe(OrderBook book, int have, int want)
        {
            if (have <= 0 || want <= 0) return string.Empty;
            var rate = (double)have / want;
            if (book.BestAvailable is { } fill && rate >= fill - 1e-9) return "fills now";
            return $"{AheadOf(book.Competing, rate):N0} ahead";
        }

        /// <summary>Formats a rate the way the game does ("1 : 7.60").</summary>
        /// <param name="rate">My items per wanted item.</param>
        /// <param name="exact">Show up to 3 decimals, so an undercut doesn't print the same as the row it beats.</param>
        public static string FormatRate(double rate, bool exact = false) =>
            !double.IsFinite(rate) ? "-" : rate >= 1
                ? $"1 : {Trim(rate, exact)}"
                : $"{Trim(1 / rate, exact)} : 1";

        // The game prints "1 : 10", "1 : 7.60", "7.50 : 1": two decimals unless whole.
        private static string Trim(double v, bool exact)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var s = v.ToString("0.00", inv);
            if (exact && Math.Abs(Math.Round(v, 2) - v) > 1e-9) return v.ToString("0.000", inv);
            return s.EndsWith(".00", StringComparison.Ordinal) ? s[..^3] : s;
        }

        private static Suggestion InFrontOf(string name, IReadOnlyList<BookRow> rows, int index, int have, double? bestAvailable)
        {
            // Strictly cheaper than rows[index]: want < have / rate, so the largest whole want below that.
            var target = rows[index].Rate;
            var want = (int)Math.Ceiling((have / target) - 1e-9) - 1;
            if (want < 1) return new Suggestion(name, have, 0, 0, "amount too small");
            var rate = (double)have / want;
            if (bestAvailable is { } fill && rate >= fill - 1e-9)
            {
                // Spread too thin: this would cross the book and fill like Instant.
                var instant = (int)Math.Floor(have / fill + 1e-9);
                return new Suggestion(name, have, Math.Max(instant, 1), 0, "would fill now (no spread)");
            }

            return new Suggestion(name, have, want, AheadOf(rows, rate), string.Empty);
        }
    }
}
