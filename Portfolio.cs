// <copyright file="Portfolio.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExchangeHelper
{
    /// <summary>One hour of an item's price, in Divine, and how many were traded.</summary>
    public readonly record struct PricePoint(DateTime Time, double Divine, double Quantity);

    /// <summary>
    ///     An item worth tracking. <see cref="Id" /> is its poe2scout item id. <see cref="Past" /> is its value in
    ///     Divine on league day 35 divided by day 5, in each of <see cref="Portfolio.PastLeagues" /> (null = no data).
    /// </summary>
    public sealed record PortfolioItem(string Name, int Id, params double?[] Past);

    /// <summary>Why an item isn't suggested.</summary>
    public enum PortfolioMark
    {
        /// <summary>Nothing against it.</summary>
        None,

        /// <summary>Lost so much in a week that something probably changed.</summary>
        Crashing,

        /// <summary>Too little trade to sell it again easily.</summary>
        Thin,

        /// <summary>One costs too large a part of what the player has.</summary>
        Expensive,
    }

    /// <summary>What the last days say about buying now.</summary>
    public enum PortfolioSignal
    {
        None,

        /// <summary>Cheaper than three or seven days ago.</summary>
        Dip,

        /// <summary>Just went up a lot.</summary>
        Jumped,
    }

    /// <summary>A change or ratio against both currencies. <see cref="Worse" /> is the one that counts.</summary>
    public readonly record struct Versus(double? Divine, double? Chaos)
    {
        /// <summary>Gets the lower one: an item only beats holding currency if it beats both.</summary>
        public double? Worse => this.Divine is { } d && this.Chaos is { } c ? Math.Min(d, c) : null;
    }

    /// <summary>One line of the portfolio. Changes are fractions (0.1 = +10%).</summary>
    public sealed record PortfolioRow(
        PortfolioItem Item,
        double Price,
        Versus Change1,
        Versus Change3,
        Versus Change7,
        double Volume,
        Versus Past,
        IReadOnlyList<Versus> PastAll,
        PortfolioMark Mark,
        PortfolioSignal Signal,
        bool Suggested,
        float[] Chart);

    /// <summary>Pure portfolio rules (no game or network access), so they can be tested on their own.</summary>
    public static class Portfolio
    {
        public const string Divine = "Divine Orb";
        public const string Chaos = "Chaos Orb";
        public const string Exalted = "Exalted Orb";

        /// <summary>The leagues <see cref="PortfolioItem.Past" /> was measured in.</summary>
        public static readonly string[] PastLeagues = { "Rise of the Abyssal", "Fate of the Vaal", "Runes of Aldur" };

        /// <summary>After this league day, holding these items was close to a coin flip against Divine.</summary>
        public const int LateDay = 35;

        /// <summary>
        ///     Items that gained against Divine in every past league with data. Measured on 2026-12-20 from
        ///     poe.ninja's daily prices; measure again when a league ends.
        /// </summary>
        public static readonly PortfolioItem[] Candidates =
        {
            new("Mirror of Kalandra", 295, 2.31, 15.39, null),
            new("Hinekora's Lock", 4287, 5.23, 9.45, 10.85),
            new("Omen of Light", 4351, 1.62, 14.86, 2.43),
            new("Omen of Whittling", 420, 2.54, 18.14, 3.67),
            new("Omen of Sinistral Annulment", 432, 1.98, 18.12, 3.10),
            new("Omen of Dextral Annulment", 433, 2.08, 10.51, 2.32),
            new("Omen of Sinistral Erasure", 421, 1.45, 12.38, 2.11),
            new("Omen of Dextral Erasure", 422, 1.73, 10.94, 2.14),
            new("Fracturing Orb", 294, 1.37, 32.64, 5.56),
            new("Ancient Rib", 4379, 1.43, 17.02, 1.13),
            new("Greater Chaos Orb", 4275, 1.17, 2.31, 3.08),
        };

        /// <summary>Shown for comparison, never suggested. Divine is the unit of every price, so it isn't downloaded.</summary>
        public static readonly PortfolioItem[] Basics =
        {
            new(Divine, 0, 1, 1, 1),
            new(Chaos, 287, 1.20, 1.91, 3.11),
            new(Exalted, 290, 0.19, 0.31, 0.11),
        };

        // Hours of the day (UTC) when these items were below / above the day's middle price in all four leagues
        // with hourly prices (days 2-12), by about 1-5%. Later in the league there was no such window.
        public static readonly (int From, int To) CheapUtc = (14, 17);
        public static readonly (int From, int To) DearUtc = (2, 8);
        public const int DailyPatternUntilDay = 12;

        /// <summary>Whether <paramref name="utc" /> is inside a window of hours.</summary>
        public static bool InWindow(DateTime utc, (int From, int To) window) => utc.Hour >= window.From && utc.Hour < window.To;

        /// <summary>How many items to suggest, so the player spreads the risk.</summary>
        public const int Suggestions = 3;

        private const double MinVolume = 200;

        /// <summary>A week's loss that suggests a patch or a new way to farm the item, not a dip.</summary>
        private const double Crash7 = -0.4;

        // From replaying three leagues hour by hour (days 4-35): over the next week these items did better after
        // a 7-day or 3-day drop than otherwise, in every league, and worse after a 24-hour jump. A 24-hour drop
        // said nothing reliable. The effects are smaller than the differences between items, so they only
        // shift the order a little.
        private const double Dip3 = -0.05;
        private const double Dip7 = -0.10;
        private const double Jump1 = 0.08;
        private const double Jump3 = 0.20;
        private const double Weight = 0.3;

        /// <summary>
        ///     Builds the table: candidates best first, then the basic currencies. Everything is judged by the
        ///     worse result of the two currencies.
        /// </summary>
        /// <param name="series">Hourly prices per item name, oldest first.</param>
        /// <param name="budget">What the player has in basic currency, in Divine (0 = unknown).</param>
        public static List<PortfolioRow> Build(IReadOnlyDictionary<string, List<PricePoint>> series, double budget)
        {
            if (!series.TryGetValue(Chaos, out var chaos) || chaos.Count == 0) return new List<PortfolioRow>();
            var rows = new List<(double Score, PortfolioRow Row)>();
            foreach (var item in Candidates)
            {
                if (!series.TryGetValue(item.Name, out var own) || own.Count == 0) continue;
                var row = Row(item, own, chaos, budget);
                rows.Add((Score(row), row));
            }

            var left = Suggestions;
            var result = new List<PortfolioRow>();
            foreach (var (_, row) in rows.OrderByDescending(r => r.Score))
            {
                var suggest = left > 0 && row.Mark == PortfolioMark.None && row.Past.Worse > 1;
                if (suggest) left--;
                result.Add(row with { Suggested = suggest });
            }

            foreach (var item in Basics)
            {
                var own = item.Name == Divine ? chaos.Select(p => p with { Divine = 1 }).ToList() : series.GetValueOrDefault(item.Name);
                if (own is not { Count: > 0 }) continue;
                result.Add(Row(item, own, chaos, 0) with { Mark = PortfolioMark.None, Signal = PortfolioSignal.None });
            }

            return result;
        }

        private static double Score(PortfolioRow row)
        {
            static double Log(double? change, double limit) => Math.Clamp(Math.Log(1 + (change ?? 0)), -limit, limit);
            var recent = Log(row.Change7.Worse, 0.4) + Log(row.Change3.Worse, 0.3) + Math.Max(0, Log(row.Change1.Worse, 0.2));
            return Math.Log(row.Past.Worse ?? 1) - (Weight * recent);
        }

        /// <summary>The player's basic currencies in Divine.</summary>
        public static double Budget(IReadOnlyDictionary<string, int> owned, IReadOnlyDictionary<string, List<PricePoint>> series)
        {
            double Value(string name) => owned.GetValueOrDefault(name) *
                (name == Divine ? 1 : series.TryGetValue(name, out var s) ? Now(s) ?? 0 : 0);
            return Value(Divine) + Value(Chaos) + Value(Exalted);
        }

        private static PortfolioRow Row(PortfolioItem item, List<PricePoint> own, List<PricePoint> chaos, double budget)
        {
            // Single hours jump around (a few trades can set the price), so every price is the middle one of three.
            var now = own[^1].Time.AddHours(-1);
            double? InChaos(DateTime t) => Near(own, t) / Near(chaos, t);
            Versus Since(int days) => new(
                (Near(own, now) / Near(own, now.AddDays(-days))) - 1,
                (InChaos(now) / InChaos(now.AddDays(-days))) - 1);
            var chaosPast = Basics.First(b => b.Name == Chaos).Past;
            var past = item.Past.Select((p, i) => new Versus(p, p / chaosPast[i])).ToList();
            var price = Now(own) ?? own[^1].Divine;
            var volume = own.Where(p => p.Time > own[^1].Time.AddDays(-1)).Sum(p => p.Quantity * p.Divine);
            var (c1, c3, c7) = (Since(1), Since(3), Since(7));
            var mark = c7.Worse < Crash7 ? PortfolioMark.Crashing
                : volume < MinVolume ? PortfolioMark.Thin
                : budget > 0 && price > budget / Suggestions ? PortfolioMark.Expensive
                : PortfolioMark.None;

            // A fresh jump is about right now, so it comes first.
            var signal = c1.Worse >= Jump1 || c3.Worse >= Jump3 ? PortfolioSignal.Jumped
                : c3.Worse <= Dip3 || c7.Worse <= Dip7 ? PortfolioSignal.Dip
                : PortfolioSignal.None;

            // The chart follows the price against an even mix of both currencies, over the last week.
            var chart = own.Where(p => p.Time >= own[^1].Time.AddDays(-7))
                .Select(p => Near(own, p.Time) / Math.Sqrt(Near(chaos, p.Time) ?? double.NaN))
                .Where(v => v is { } x && double.IsFinite(x)).Select(v => (float)v!.Value).ToArray();
            var middle = new Versus(Median(past.Select(p => p.Divine)), Median(past.Select(p => p.Chaos)));
            return new PortfolioRow(item, price, c1, c3, c7, volume, middle, past, mark, signal, false, chart);
        }

        /// <summary>The current price: the middle one of the last three hours.</summary>
        private static double? Now(List<PricePoint> series) => series.Count == 0 ? null : Near(series, series[^1].Time.AddHours(-1));

        /// <summary>The middle price of the hours right around <paramref name="time" />, or null when nothing was traded then.</summary>
        private static double? Near(List<PricePoint> series, DateTime time)
        {
            // First hour that isn't too early, by halving: called for every point of the chart.
            var (low, high) = (0, series.Count);
            while (low < high)
            {
                var mid = (low + high) / 2;
                if (series[mid].Time < time.AddHours(-1)) low = mid + 1;
                else high = mid;
            }

            return Median(series.Skip(low).TakeWhile(p => p.Time <= time.AddHours(1)).Select(p => (double?)p.Divine));
        }

        /// <summary>Middle value; with two, the lower one, to stay careful.</summary>
        private static double? Median(IEnumerable<double?> values)
        {
            var v = values.OfType<double>().Order().ToList();
            return v.Count == 0 ? null : v[(v.Count - 1) / 2];
        }
    }
}
