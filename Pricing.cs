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
        ///     Builds the three suggestions for selling exactly <paramref name="have" /> items.
        /// </summary>
        /// <param name="book">Order book.</param>
        /// <param name="have">How many items to sell.</param>
        /// <param name="wallFactor">A competing row is a wall when its count is at least this times the median of the other rows.</param>
        /// <param name="minWall">...and at least this many.</param>
        public static List<Suggestion> Suggest(OrderBook book, int have, double wallFactor, int minWall)
        {
            if (have <= 0) return new List<Suggestion>();
            have = Math.Min(have, MaxAmount);
            return Targets(book, wallFactor, minWall).Select(t => Make(book, t, have, MaxWant(have, t), string.Empty)).ToList();
        }

        /// <summary>
        ///     "Sell all": for each option, the amount to sell (all of <paramref name="owned" />, or up to
        ///     <paramref name="maxKeepFraction" /> less) whose whole-number order loses the least to rounding.
        ///     Selling 200 of 201 can be better than 201 when 201 doesn't divide well at the target ratio.
        /// </summary>
        public static List<Suggestion> SuggestSellAll(OrderBook book, int owned, double wallFactor, int minWall, double maxKeepFraction)
        {
            if (owned <= 0) return new List<Suggestion>();
            owned = Math.Min(owned, MaxAmount);
            var minHave = Math.Max(1, owned - (int)Math.Floor(owned * Math.Clamp(maxKeepFraction, 0, 0.5)));
            minHave = Math.Max(minHave, owned - MaxSellAllSteps);
            var result = new List<Suggestion>();
            foreach (var t in Targets(book, wallFactor, minWall))
            {
                // Loss = wanted items given up to rounding, measured at the target ratio. Unsold items are kept,
                // so they cost nothing here; ties go to selling more.
                int bestHave = 0, bestWant = 0;
                var bestLoss = double.MaxValue;
                for (var h = owned; h >= minHave; h--)
                {
                    var w = MaxWant(h, t);
                    if (w < 1) continue;
                    var loss = (h / t.Rate) - w;
                    if (loss < bestLoss - 1e-9)
                    {
                        bestLoss = loss;
                        bestHave = h;
                        bestWant = w;
                    }
                }

                var note = bestHave > 0 && bestHave < owned ? $"keeps {owned - bestHave:N0}" : string.Empty;
                result.Add(bestHave == 0
                    ? new Suggestion(t.Name, owned, 0, 0, "amount too small")
                    : Make(book, t, bestHave, bestWant, note));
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

        /// <summary>Largest amount the game accepts in one field (orders are stored as u16).</summary>
        private const int MaxAmount = 65535;

        /// <summary>Cap on how many amounts "sell all" tries per option.</summary>
        private const int MaxSellAllSteps = 2000;

        /// <summary>
        ///     A target ratio. Strict targets must be beaten (more of my item per wanted item than the row
        ///     I want to get in front of); Instant only has to reach the best buyer's ratio.
        /// </summary>
        private sealed record Target(string Name, double Rate, bool Strict, string Note);

        private static List<Target> Targets(OrderBook book, double wallFactor, int minWall)
        {
            var targets = new List<Target>();
            if (book.BestAvailable is { } fill) targets.Add(new Target("Instant", fill, false, "fills now"));
            var rows = book.Competing.Where(r => !r.IsTail).ToList();
            if (rows.Count == 0) return targets;

            // Undercut: one step cheaper than the front seller.
            targets.Add(new Target("Undercut", rows[0].Rate, true, string.Empty));

            // Before the wall: one step in front of the first big row, behind the small ones. Without a
            // clear wall, in front of the biggest row instead of at the back of the book.
            var wallIndex = FindWall(rows, wallFactor, minWall);
            if (wallIndex is null)
            {
                var biggest = rows.Select((r, i) => (r.Count, i)).Max().i;
                targets.Add(new Target("Before wall", rows[biggest].Rate, true, $"no clear wall; ahead of the biggest row ({rows[biggest].Count:N0})"));
            }
            else
            {
                var w = rows[wallIndex.Value];
                targets.Add(new Target("Before wall", w.Rate, true, wallIndex == 0 ? "wall is at the front" : $"wall {w.Count:N0} at {FormatRate(w.Rate)}"));
            }

            return targets;
        }

        /// <summary>The most I can ask for <paramref name="have" /> items and still meet the target.</summary>
        private static int MaxWant(int have, Target t) => Math.Min(MaxAmount, t.Strict
            ? (int)Math.Ceiling((have / t.Rate) - 1e-9) - 1
            : (int)Math.Floor((have / t.Rate) + 1e-9));

        private static Suggestion Make(OrderBook book, Target t, int have, int want, string extraNote)
        {
            static string Join(string a, string b) => a.Length == 0 ? b : b.Length == 0 ? a : $"{a}; {b}";
            if (want < 1) return new Suggestion(t.Name, have, 0, 0, "amount too small");
            var rate = (double)have / want;
            if (t.Strict && book.BestAvailable is { } fill && rate >= fill - 1e-9)
            {
                // Spread too thin: this would cross the book and fill like Instant.
                var instant = (int)Math.Floor((have / fill) + 1e-9);
                return new Suggestion(t.Name, have, Math.Max(instant, 1), 0, Join("would fill now (no spread)", extraNote));
            }

            return new Suggestion(t.Name, have, want, t.Strict ? AheadOf(book.Competing, rate) : 0, Join(t.Note, extraNote));
        }
    }
}
