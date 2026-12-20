// <copyright file="ExchangeHelperSettings.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExchangeHelper
{
    using GameHelper.Plugin;

    /// <summary>
    ///     <see cref="ExchangeHelperCore" /> settings.
    /// </summary>
    public sealed class ExchangeHelperSettings : IPSettings
    {
        /// <summary>Show "(264)" next to "I Have": how many of the offered item you own.</summary>
        public bool ShowOwnedCount = true;

        /// <summary>Show the price suggestion panel next to the Currency Exchange window.</summary>
        public bool ShowSuggestions = true;

        /// <summary>Also suggest orders for selling everything you own.</summary>
        public bool ShowSellAll = true;

        /// <summary>Suggestions may sell up to this share (percent) less when a smaller amount rounds better.</summary>
        public int SellAllMaxKeepPercent = 5;

        /// <summary>Compare selling for Exalted, Chaos and Divine, using rates learned from the books you open.</summary>
        public bool ShowCompare = true;

        /// <summary>A target's book is used in the comparison for this many minutes after you last saw it.</summary>
        public int CompareBookMinutes = 10;

        /// <summary>Rates older than this many minutes are shown as stale.</summary>
        public int StaleRateMinutes = 30;

        /// <summary>Differences below this percentage are "about the same".</summary>
        public float SamePercent = 2f;

        /// <summary>A competing row is a wall when its stock is at least this many times the median row.</summary>
        public float WallFactor = 5f;

        /// <summary>...and at least this much stock.</summary>
        public int MinWallStock = 100;

        /// <summary>Panel position relative to the window's top-right corner.</summary>
        public int PanelOffsetX = 12;

        /// <summary>Panel position relative to the window's top-right corner.</summary>
        public int PanelOffsetY = 0;

        /// <summary>Show the sell list: what to sell next, with the fields to fill highlighted.</summary>
        public bool ShowSellList = true;

        /// <summary>Only list items whose total is worth at least this many Exalted Orbs.</summary>
        public float SellMinExalted = 5f;

        /// <summary>Order the sell list suggests: "Instant", "Undercut" or "Before wall" (names from <see cref="Pricing" />).</summary>
        public string SellOrderType = "Undercut";

        /// <summary>Base currency the sell list sells for; empty = chosen per item.</summary>
        public string SellFor = string.Empty;

        /// <summary>Put the name to search for on the clipboard when the item picker opens in sell list mode.</summary>
        public bool SellAutoCopy = true;

        /// <summary>Warn when an order pays this much (percent) less than the downloaded price.</summary>
        public int SellWarnPercent = 25;

        /// <summary>Offer the portfolio: items that kept their value in past leagues.</summary>
        public bool ShowPortfolio = true;

        /// <summary>Download portfolio prices again after this many hours (only while its window is open).</summary>
        public int PortfolioUpdateHours = 1;

        /// <summary>Owned-count label position relative to the right end of the "I Have" label.</summary>
        public int OwnedOffsetX = -30;

        /// <summary>Owned-count label position relative to the "I Have" label's vertical centre.</summary>
        public int OwnedOffsetY = 0;

        /// <summary>Calibrated offset of the order book inside the exchange window (0 = not calibrated).</summary>
        public int BookOffset = 0;

        /// <summary>Write what the plugin reads to debug_snapshot.json every 2 s (for troubleshooting).</summary>
        public bool DebugSnapshot = false;
    }
}
