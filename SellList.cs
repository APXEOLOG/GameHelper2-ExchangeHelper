// <copyright file="SellList.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExchangeHelper
{
    /// <summary>One owned item worth selling. Values are in Chaos Orbs, from the downloaded prices.</summary>
    public sealed record SellItem(string Name, int Owned, double UnitChaos)
    {
        /// <summary>Gets the value of everything owned.</summary>
        public double TotalChaos => this.Owned * this.UnitChaos;
    }

    /// <summary>The player's next action for the current item.</summary>
    public enum SellStep
    {
        /// <summary>Choose the item in "I Have".</summary>
        PickHave,

        /// <summary>Choose a base currency in "I Want".</summary>
        PickWant,

        /// <summary>The order book hasn't loaded yet.</summary>
        WaitForBook,

        /// <summary>The chosen kind of order can't be made for this item.</summary>
        NoOrder,

        /// <summary>Type the two amounts.</summary>
        TypeAmounts,

        /// <summary>Both amounts match: place the order.</summary>
        PlaceOrder,
    }

    /// <summary>What to show for the current item.</summary>
    public sealed record SellGuide(SellStep Step, Suggestion? Order, bool HaveOk, bool WantOk, Suggestion? Live);

    /// <summary>Pure rules for the sell list (no game access), so they can be tested on their own.</summary>
    public static class SellList
    {
        /// <summary>Auto target: use the most valuable base currency that still gives at least this many units.</summary>
        private const double MinUnits = 20;

        /// <summary>
        ///     Owned items worth at least <paramref name="minChaos" /> in total, most valuable first. Base
        ///     currencies are what we sell for, so they aren't listed.
        /// </summary>
        /// <param name="owned">Owned count per item name.</param>
        /// <param name="price">Chaos value of one item, or null when unknown.</param>
        /// <param name="minChaos">Smallest total value to list.</param>
        /// <param name="unpriced">Owned items without a price.</param>
        public static List<SellItem> Build(
            IReadOnlyDictionary<string, int> owned,
            Func<string, double?> price,
            double minChaos,
            out List<string> unpriced)
        {
            var items = new List<SellItem>();
            unpriced = new List<string>();
            foreach (var (name, count) in owned)
            {
                if (count <= 0 || RateStore.IsBase(name)) continue;
                if (price(name) is not { } unit || !(unit > 0))
                {
                    unpriced.Add(name);
                    continue;
                }

                var item = new SellItem(name, count, unit);
                if (item.TotalChaos >= minChaos) items.Add(item);
            }

            unpriced.Sort(StringComparer.Ordinal);
            return items.OrderByDescending(i => i.TotalChaos).ThenBy(i => i.Name, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        ///     Which base currency to sell for. Orders are whole numbers, so a valuable currency only fits when
        ///     the total buys enough of it; otherwise rounding costs too much.
        /// </summary>
        public static string Target(double totalChaos, double chaosPerDivine, string? forced)
        {
            if (!string.IsNullOrEmpty(forced)) return forced;
            if (chaosPerDivine > 0 && totalChaos / chaosPerDivine >= MinUnits) return "Divine Orb";
            return totalChaos >= MinUnits ? "Chaos Orb" : "Exalted Orb";
        }

        /// <summary>
        ///     What the order pays compared with the downloaded price (1 = the same), or null when unknown.
        ///     Guards against following a thin or manipulated book.
        /// </summary>
        public static double? PaysShare(Suggestion order, double unitChaos, double? wantChaos) =>
            order.Want > 0 && order.Have > 0 && unitChaos > 0 && wantChaos is > 0
                ? order.Want * wantChaos.Value / (order.Have * unitChaos)
                : null;
    }

    /// <summary>Follows the player through the list: keeps the current item and what's done.</summary>
    public sealed class SellTracker
    {
        /// <summary>How long after the item is deselected a new order still counts as ours (the window resets first).</summary>
        private static readonly TimeSpan PlacedWindow = TimeSpan.FromSeconds(5);

        private readonly HashSet<string> done = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> skipped = new(StringComparer.OrdinalIgnoreCase);
        private string lastHave = string.Empty;
        private (string Item, int Orders, int Owned, DateTime Seen)? armed;

        /// <summary>Gets the current item's name (empty when the list is finished).</summary>
        public string Current { get; private set; } = string.Empty;

        public bool IsDone(string name) => this.done.Contains(name);

        public bool IsSkipped(string name) => this.skipped.Contains(name);

        public void Select(string name)
        {
            this.done.Remove(name);
            this.skipped.Remove(name);
            this.Current = name;
        }

        public void MarkDone(string name) => this.done.Add(name);

        public void Skip(string name) => this.skipped.Add(name);

        public void Clear()
        {
            this.done.Clear();
            this.skipped.Clear();
            this.Current = string.Empty;
            this.armed = null;
        }

        /// <summary>
        ///     Picks the current item: what the player just chose in the game if it's on the list, else the
        ///     current one, else the first that isn't done or skipped.
        /// </summary>
        public SellItem? Advance(IReadOnlyList<SellItem> items, string haveName)
        {
            SellItem? Open(string name) => items.FirstOrDefault(i =>
                i.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && !this.IsDone(i.Name) && !this.IsSkipped(i.Name));

            var chosen = haveName != this.lastHave ? Open(haveName) : null;
            this.lastHave = haveName;
            var item = chosen ?? Open(this.Current) ?? items.FirstOrDefault(i => !this.IsDone(i.Name) && !this.IsSkipped(i.Name));
            this.Current = item?.Name ?? string.Empty;
            return item;
        }

        /// <summary>The next step for <paramref name="item" />. The numbers always follow the live order book.</summary>
        public static SellGuide Guide(
            SellItem item,
            string haveName,
            string wantName,
            int haveAmount,
            int wantAmount,
            bool hasBook,
            Suggestion? live)
        {
            SellGuide Simple(SellStep step) => new(step, null, false, false, live);
            if (!haveName.Equals(item.Name, StringComparison.OrdinalIgnoreCase)) return Simple(SellStep.PickHave);
            if (!RateStore.IsBase(wantName)) return Simple(SellStep.PickWant);
            if (!hasBook) return Simple(SellStep.WaitForBook);
            if (live is not { Want: > 0 }) return Simple(SellStep.NoOrder);

            var haveOk = live.Have == haveAmount;
            var wantOk = live.Want == wantAmount;
            return new SellGuide(haveOk && wantOk ? SellStep.PlaceOrder : SellStep.TypeAmounts, live, haveOk, wantOk, live);
        }

        /// <summary>
        ///     Notices a placed order: while the item is ready to sell, the number of open orders went up or the
        ///     owned count dropped. The typed amounts don't matter, because the suggested ones may have just
        ///     changed. Marks that item done.
        /// </summary>
        /// <returns>The item that was just listed, or null.</returns>
        public string? DetectPlaced(SellItem? item, SellGuide? guide, int orders, IReadOnlyDictionary<string, int> owned, DateTime now)
        {
            // Checked first: the sell window may have been closed in the meantime.
            if (this.armed is { } old && now - old.Seen > PlacedWindow) this.armed = null;
            if (this.armed is { } a)
            {
                var left = owned.TryGetValue(a.Item, out var count) ? count : a.Owned;
                if ((a.Orders >= 0 && orders > a.Orders) || left < a.Owned)
                {
                    this.armed = null;
                    this.done.Add(a.Item);
                    return a.Item;
                }
            }

            if (item != null && guide is { Order: not null })
            {
                // Keep the first owned count (refreshing it could swallow the change we're waiting for), but follow
                // the order count down, so collecting a finished order doesn't hide the next one.
                this.armed = this.armed is { } b && b.Item == item.Name
                    ? b with { Seen = now, Orders = b.Orders < 0 ? orders : orders < 0 ? b.Orders : Math.Min(b.Orders, orders) }
                    : (item.Name, orders, item.Owned, now);
            }

            return null;
        }
    }
}
