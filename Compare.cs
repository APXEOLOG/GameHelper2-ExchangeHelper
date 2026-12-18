// <copyright file="Compare.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExchangeHelper
{
    /// <summary>
    ///     Exchange rates between the base currencies, learned from the books the player opens.
    ///     A rate is "how many <c>Unit</c> for 1 <c>Item</c>", taken from the middle of the spread.
    /// </summary>
    public sealed class RateStore
    {
        /// <summary>The currencies items are usually sold for, cheapest first (English names, as the game shows them).</summary>
        public static readonly string[] BaseCurrencies = { "Exalted Orb", "Chaos Orb", "Divine Orb" };

        /// <summary>Gets the learned rates, both directions, keyed "unit|item".</summary>
        public Dictionary<string, StoredRate> Rates { get; init; } = new();

        /// <summary>True when <paramref name="name" /> is one of <see cref="BaseCurrencies" />.</summary>
        public static bool IsBase(string name) => BaseCurrencies.Contains(name);

        /// <summary>
        ///     Middle of the spread for a book: geometric mean of the best buyer and the front seller,
        ///     in my items per wanted item. Falls back to whichever side exists, then the market rate.
        /// </summary>
        public static double? Mid(OrderBook book)
        {
            var (b, s) = (book.BestAvailable, book.BestCompeting);
            if (b is { } x && s is { } y) return Math.Sqrt(x * y);
            return b ?? s ?? book.MarketRate;
        }

        /// <summary>Records the book of <paramref name="have" /> -> <paramref name="want" />, if both are base currencies.</summary>
        /// <returns>True if a rate was stored.</returns>
        public bool Record(string have, string want, OrderBook book, DateTime time)
        {
            if (have == want || !IsBase(have) || !IsBase(want) || Mid(book) is not { } mid || !(mid > 0)) return false;
            this.Rates[$"{have}|{want}"] = new StoredRate(mid, time);
            this.Rates[$"{want}|{have}"] = new StoredRate(1 / mid, time);
            return true;
        }

        /// <summary>
        ///     How many <paramref name="unit" /> one <paramref name="item" /> is worth: directly, or through the
        ///     third base currency. Null when unknown.
        /// </summary>
        public Quote? Price(string unit, string item)
        {
            if (unit == item) return new Quote(1, DateTime.MaxValue, false);
            if (this.Rates.TryGetValue($"{unit}|{item}", out var direct)) return new Quote(direct.Rate, direct.Time, false);
            foreach (var via in BaseCurrencies)
            {
                if (via == unit || via == item) continue;
                if (this.Rates.TryGetValue($"{unit}|{via}", out var a) && this.Rates.TryGetValue($"{via}|{item}", out var b))
                {
                    return new Quote(a.Rate * b.Rate, a.Time < b.Time ? a.Time : b.Time, true);
                }
            }

            return null;
        }
    }

    /// <summary>A stored rate and when it was seen.</summary>
    public sealed record StoredRate(double Rate, DateTime Time);

    /// <summary>A price: <see cref="Rate" /> units per item, as old as <see cref="Time" />, maybe through a third currency.</summary>
    public sealed record Quote(double Rate, DateTime Time, bool Derived);

    /// <summary>One target currency in the comparison.</summary>
    /// <param name="Target">Currency I'd sell for.</param>
    /// <param name="InstantWorth">What the best buyer pays for the amount, converted into the current target.</param>
    /// <param name="UndercutWorth">What the front seller asks for the amount, converted into the current target.</param>
    /// <param name="BookTime">When that target's book was seen.</param>
    /// <param name="Rate">Conversion used (current target per 1 <paramref name="Target" />); null if unknown.</param>
    public sealed record TargetOption(string Target, double? InstantWorth, double? UndercutWorth, DateTime BookTime, Quote? Rate);

    /// <summary>Compares selling the same item for different base currencies.</summary>
    public static class Compare
    {
        /// <summary>
        ///     For each base currency with a recent book for <c>have -> target</c>: what other players' orders
        ///     are worth for <paramref name="amount" /> items, converted into <paramref name="currentWant" />.
        ///     Instant = the best buyer's price, Undercut = the front seller's price. These are the book's
        ///     prices, not our whole-number orders, so a small amount's rounding doesn't skew the comparison.
        /// </summary>
        public static List<TargetOption> Targets(
            string have,
            string currentWant,
            int amount,
            IReadOnlyDictionary<string, (OrderBook Book, DateTime Time)> booksByTarget,
            RateStore rates)
        {
            var result = new List<TargetOption>();
            if (amount <= 0 || !RateStore.IsBase(currentWant)) return result;
            foreach (var target in RateStore.BaseCurrencies)
            {
                if (target == have || !booksByTarget.TryGetValue(target, out var seen)) continue;
                var rate = rates.Price(currentWant, target);

                // Rates are "my items per wanted item", so the amount buys amount / rate wanted items.
                double? Worth(double? x) => x is > 0 && rate != null ? amount / x.Value * rate.Rate : null;
                result.Add(new TargetOption(target, Worth(seen.Book.BestAvailable), Worth(seen.Book.BestCompeting), seen.Time, rate));
            }

            return result;
        }

        /// <summary>
        ///     A one-line verdict: which target is best for Instant (and Undercut), and by how much over the
        ///     current target. Differences under <paramref name="samePercent" /> are "about the same".
        /// </summary>
        public static string Verdict(IReadOnlyList<TargetOption> options, string currentWant, double samePercent)
        {
            string Part(string label, Func<TargetOption, double?> worth)
            {
                var known = options.Where(o => worth(o) is > 0).ToList();
                var current = known.FirstOrDefault(o => o.Target == currentWant);
                if (known.Count < 2 || current == null) return string.Empty;
                var best = known.MaxBy(o => worth(o)!.Value)!;
                if (best.Target == currentWant) return $"{label}: {Short(currentWant)} is best";
                var gain = ((worth(best)!.Value / worth(current)!.Value) - 1) * 100;
                return gain < samePercent
                    ? $"{label}: about the same ({Short(best.Target)} +{gain:0.#}%)"
                    : $"{label}: {Short(best.Target)} is {gain:0.#}% better";
            }

            var parts = new[] { Part("Instant", o => o.InstantWorth), Part("Undercut", o => o.UndercutWorth) }.Where(p => p.Length > 0);
            return string.Join("   ", parts);
        }

        /// <summary>"Exalted Orb" -> "Exalted".</summary>
        public static string Short(string currency) => currency.EndsWith(" Orb", StringComparison.Ordinal) ? currency[..^4] : currency;
    }
}
