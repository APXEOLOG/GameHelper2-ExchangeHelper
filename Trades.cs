// <copyright file="Trades.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExchangeHelper
{
    using Newtonsoft.Json;

    /// <summary>One purchase the player wrote down.</summary>
    public sealed class Trade
    {
        public string League { get; set; } = string.Empty;

        public string Item { get; set; } = string.Empty;

        public int Count { get; set; }

        /// <summary>Gets or sets the total paid, in <see cref="Currency" />.</summary>
        public double Paid { get; set; }

        public string Currency { get; set; } = string.Empty;

        public DateTime TimeUtc { get; set; }

        /// <summary>Gets or sets the order it came from (<see cref="CompletedBuy.Key" />), null when typed in.</summary>
        public string? Order { get; set; }

        /// <summary>Gets or sets what <see cref="Paid" /> was worth in Divine back then.</summary>
        public double PaidDivine { get; set; }

        /// <summary>Gets or sets what <see cref="Paid" /> was worth in Chaos back then.</summary>
        public double PaidChaos { get; set; }

        /// <summary>
        ///     Gets or sets a value indicating whether the worths above use prices from the hour of the trade.
        ///     Prices run an hour or two behind, so a new trade starts with the latest ones.
        /// </summary>
        public bool Settled { get; set; }
    }

    /// <summary>A trade with what it is worth now. Null = no price.</summary>
    public sealed record TradeResult(Trade Trade, double? WorthDivine, double? WorthChaos)
    {
        /// <summary>Gets the gain compared with having kept the same value in Divine / in Chaos.</summary>
        public Versus Change => new((this.WorthDivine / this.Trade.PaidDivine) - 1, (this.WorthChaos / this.Trade.PaidChaos) - 1);
    }

    /// <summary>Pure rules for valuing trades.</summary>
    public static class TradeMath
    {
        /// <summary>A new trade may be newer than the newest price by this much; then the newest price is used.</summary>
        private static readonly TimeSpan MaxLag = TimeSpan.FromHours(24);

        /// <summary>
        ///     Works out what was paid in Divine and Chaos, with the prices at the time of the trade.
        ///     Returns false when there are no prices for that time; the trade is unchanged then.
        /// </summary>
        public static bool Value(Trade trade, IReadOnlyDictionary<string, List<PricePoint>> series)
        {
            if (!series.TryGetValue(Portfolio.Chaos, out var chaos) || chaos.Count == 0) return false;
            var paidIn = trade.Currency == Portfolio.Divine ? null : series.GetValueOrDefault(trade.Currency);
            if (trade.Currency != Portfolio.Divine && paidIn is not { Count: > 0 }) return false;

            var settled = trade.TimeUtc <= chaos[^1].Time;
            if (!settled && trade.TimeUtc - chaos[^1].Time > MaxLag) return false;
            double? At(List<PricePoint> s) => settled ? Portfolio.Near(s, trade.TimeUtc) : Portfolio.Now(s);
            var currency = paidIn == null ? 1 : At(paidIn);
            if (currency is not > 0 || At(chaos) is not { } chaosPrice || !(chaosPrice > 0)) return false;
            trade.PaidDivine = trade.Paid * currency.Value;
            trade.PaidChaos = trade.PaidDivine / chaosPrice;
            trade.Settled = settled;
            return true;
        }

        /// <summary>What the trade is worth now. <paramref name="fallback" /> prices items the series don't have, in Divine.</summary>
        public static TradeResult Result(Trade trade, IReadOnlyDictionary<string, List<PricePoint>> series, Func<string, double?> fallback)
        {
            var unit = trade.Item == Portfolio.Divine ? 1
                : series.TryGetValue(trade.Item, out var own) ? Portfolio.Now(own)
                : fallback(trade.Item);
            var divine = unit * trade.Count;
            var chaos = series.TryGetValue(Portfolio.Chaos, out var c) ? Portfolio.Now(c) : null;
            return new TradeResult(trade, divine, divine / chaos);
        }

        /// <summary>All trades together, leaving out those without a price. Null when none has one.</summary>
        public static TradeResult? Total(IEnumerable<TradeResult> results)
        {
            var priced = results.Where(r => r.WorthDivine != null && r.WorthChaos != null).ToList();
            if (priced.Count == 0) return null;
            var sum = new Trade { PaidDivine = priced.Sum(r => r.Trade.PaidDivine), PaidChaos = priced.Sum(r => r.Trade.PaidChaos) };
            return new TradeResult(sum, priced.Sum(r => r.WorthDivine), priced.Sum(r => r.WorthChaos));
        }

        /// <summary>
        ///     The gain since the trade, hour by hour, in percent, against an even mix of Divine and Chaos.
        ///     Empty when the item's prices aren't tracked.
        /// </summary>
        public static float[] Chart(Trade trade, IReadOnlyDictionary<string, List<PricePoint>> series)
        {
            if (!series.TryGetValue(trade.Item, out var own) || !series.TryGetValue(Portfolio.Chaos, out var chaos)) return Array.Empty<float>();
            var paid = Math.Sqrt(trade.PaidDivine * trade.PaidChaos);
            return own.Where(p => p.Time >= trade.TimeUtc)
                .Select(p => Portfolio.Near(own, p.Time) * trade.Count / Math.Sqrt(Portfolio.Near(chaos, p.Time) ?? double.NaN))
                .Where(v => v is { } x && double.IsFinite(x))
                .Select(v => (float)(((v!.Value / paid) - 1) * 100)).ToArray();
        }
    }

    /// <summary>The player's trades, saved in a file after every change.</summary>
    public sealed class TradeBook
    {
        private readonly string path;

        public TradeBook(string path)
        {
            this.path = path;
            try
            {
                if (File.Exists(path)) this.Trades = JsonConvert.DeserializeObject<List<Trade>>(File.ReadAllText(path)) ?? new List<Trade>();
            }
            catch (JsonException)
            {
                // The player typed these in, so never overwrite a file we can't read.
                File.Move(path, $"{path}.broken-{DateTime.Now:yyyyMMdd-HHmmss}");
            }
        }

        public List<Trade> Trades { get; private set; } = new();

        /// <summary>Gets why the last save failed, or an empty string.</summary>
        public string Error { get; private set; } = string.Empty;

        public void Add(Trade trade)
        {
            this.Trades.Add(trade);
            this.Save();
        }

        public void Remove(Trade trade)
        {
            if (this.Trades.Remove(trade)) this.Save();
        }

        /// <summary>Values new trades again once the prices of their hour are known.</summary>
        public void Settle(string league, IReadOnlyDictionary<string, List<PricePoint>> series)
        {
            var changed = false;
            foreach (var trade in this.Trades.Where(t => !t.Settled && t.League == league)) changed |= TradeMath.Value(trade, series) && trade.Settled;
            if (changed) this.Save();
        }

        private void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(this.path)!);
                var temp = this.path + ".tmp";
                File.WriteAllText(temp, JsonConvert.SerializeObject(this.Trades, Formatting.Indented));
                File.Move(temp, this.path, true);
                this.Error = string.Empty;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                this.Error = ex.Message;
            }
        }
    }
}
