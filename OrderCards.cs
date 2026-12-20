// <copyright file="OrderCards.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExchangeHelper
{
    using System.Text;

    /// <summary>
    ///     A purchase from an order card that says "Order Completed". <see cref="Item" /> is empty when its code isn't
    ///     in the item list. <see cref="Exact" /> is false when the amounts don't match the card's actual ratio,
    ///     for example when a part was collected before. <see cref="TimeUtc" /> is when the order was placed.
    /// </summary>
    public sealed record CompletedBuy(string Key, string Item, int Count, int Paid, string Currency, DateTime TimeUtc, bool Exact);

    /// <summary>The codes the game stores for items: a hash of the item's metadata path.</summary>
    public static class ItemCodes
    {
        private static readonly Lazy<Dictionary<uint, string>> Names = new(Load);

        /// <summary>The item's English name, or an empty string when the code is unknown.</summary>
        public static string Name(uint code) => Names.Value.GetValueOrDefault(code, string.Empty);

        /// <summary>MurmurHash2 (32 bit, seed 0) of the path as UTF-8.</summary>
        public static uint Code(string path)
        {
            const uint m = 0x5bd1e995;
            var data = Encoding.UTF8.GetBytes(path);
            var h = (uint)data.Length;
            var i = 0;
            unchecked
            {
                for (; data.Length - i >= 4; i += 4)
                {
                    var k = BitConverter.ToUInt32(data, i) * m;
                    h = (h * m) ^ ((k ^ (k >> 24)) * m);
                }

                if (i < data.Length)
                {
                    for (var j = data.Length - 1; j >= i; j--) h ^= (uint)data[j] << (8 * (j - i));
                    h *= m;
                }

                h = (h ^ (h >> 13)) * m;
                return h ^ (h >> 15);
            }
        }

        private static Dictionary<uint, string> Load()
        {
            var names = new Dictionary<uint, string>();
            using var stream = typeof(ItemCodes).Assembly.GetManifestResourceStream("ExchangeHelper.ItemNames.tsv");
            if (stream == null) return names;
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                var tab = line.IndexOf('\t');
                if (tab > 0) names[Code(line[..tab])] = line[(tab + 1)..].Trim();
            }

            return names;
        }
    }

    /// <summary>Pure rules for reading the order cards below the exchange.</summary>
    public static class OrderCards
    {
        // Positions in 4-byte steps from the offered item's code.
        private const int Time = -11;
        private const int WantCode = 1;
        private const int Offered = 2;
        private const int Left = 3;
        private const int Got = 4;
        private static readonly TimeSpan MaxAge = TimeSpan.FromDays(60);

        /// <summary>
        ///     Finds the order in the card's memory. It is recognised by the code of a base currency followed by the
        ///     offered amount the card shows, so it is still found when a patch moves it.
        /// </summary>
        /// <param name="data">Part of the card's UI element.</param>
        /// <param name="offered">The offered amount on the card.</param>
        /// <param name="actualRatio">Offered per wanted item, as shown under "actual ratio".</param>
        /// <param name="now">Current time (UTC).</param>
        /// <returns>The purchase, or null when this isn't one or nothing was bought.</returns>
        public static CompletedBuy? Read(uint[] data, int offered, double? actualRatio, DateTime now)
        {
            for (var i = -Time; offered > 0 && i + Got < data.Length; i++)
            {
                if (data[i + Offered] != offered || data[i + Left] >= offered || data[i + Got] is 0 or > 1_000_000) continue;
                var currency = ItemCodes.Name(data[i]);
                if (!RateStore.IsBase(currency)) continue;
                var time = DateTimeOffset.FromUnixTimeSeconds(data[i + Time]).UtcDateTime;
                if (time > now.AddHours(1) || now - time > MaxAge) continue;

                var item = ItemCodes.Name(data[i + WantCode]);
                if (RateStore.IsBase(item)) return null;
                var (count, paid) = ((int)data[i + Got], offered - (int)data[i + Left]);
                var exact = actualRatio is > 0 and var ratio && Math.Abs(((double)paid / count / ratio) - 1) < 0.01;
                return new CompletedBuy($"{data[i + Time]}-{data[i]:X8}-{data[i + WantCode]:X8}-{offered}", item, count, paid, currency, time, exact);
            }

            return null;
        }
    }

    /// <summary>Completed purchases seen since the overlay started, until they are added or skipped.</summary>
    public sealed class BuyInbox
    {
        private readonly Dictionary<string, CompletedBuy> seen = new();
        private readonly HashSet<string> skipped = new();

        /// <summary>Remembers purchases. Collecting one lowers its amounts, so the biggest one seen counts.</summary>
        public void Update(IEnumerable<CompletedBuy> cards)
        {
            foreach (var card in cards)
            {
                if (!this.seen.TryGetValue(card.Key, out var old) || card.Count > old.Count) this.seen[card.Key] = card;
            }
        }

        public void Skip(CompletedBuy buy) => this.skipped.Add(buy.Key);

        /// <summary>What isn't in <paramref name="trades" /> or skipped, newest first.</summary>
        public List<CompletedBuy> Pending(IEnumerable<Trade> trades)
        {
            var added = trades.Select(t => t.Order).OfType<string>().ToHashSet();
            return this.seen.Values.Where(b => !added.Contains(b.Key) && !this.skipped.Contains(b.Key)).OrderByDescending(b => b.TimeUtc).ToList();
        }
    }
}
