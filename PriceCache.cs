// <copyright file="PriceCache.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExchangeHelper
{
    using System.Text.RegularExpressions;
    using Newtonsoft.Json;

    /// <summary>
    ///     Item prices from the bundled LootValue plugin's cache file (poe2scout or poe.ninja, refreshed by
    ///     LootValue). Read-only. Used to sort and filter the sell list and to tell the book's sides apart near 1 : 1; orders are
    ///     priced from the live book.
    /// </summary>
    internal sealed class PriceCache
    {
        private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(10);
        private readonly string path;
        private DateTime nextCheck = DateTime.MinValue;
        private DateTime loadedWrite = DateTime.MinValue;
        private Task? loading;
        private volatile Snapshot? data;

        public PriceCache(string path)
        {
            this.path = path;
        }

        /// <summary>Gets a value indicating whether prices are loaded.</summary>
        public bool Ready => this.data != null;

        /// <summary>Gets when LootValue downloaded the prices.</summary>
        public DateTime FetchedUtc => this.data?.LastFetchUtc ?? DateTime.MinValue;

        /// <summary>Gets the league the prices are for, as chosen in LootValue (empty when unknown).</summary>
        public string League => this.data?.League ?? string.Empty;

        /// <summary>Gets the Chaos value of a Divine Orb (0 when unknown).</summary>
        public double ChaosPerDivine => this.data?.ChaosPerDivine ?? 0;

        /// <summary>Gets the Chaos value of an Exalted Orb (0 when unknown).</summary>
        public double ChaosPerExalted => this.data?.ChaosPerExalted ?? 0;

        /// <summary>Loads the file again in the background when it has changed.</summary>
        public void Refresh(DateTime now)
        {
            if (now < this.nextCheck || this.loading is { IsCompleted: false }) return;
            this.nextCheck = now + CheckInterval;
            if (!File.Exists(this.path)) return;
            var write = File.GetLastWriteTimeUtc(this.path);
            if (write == this.loadedWrite) return;
            this.loading = Task.Run(() =>
            {
                try
                {
                    var snapshot = JsonConvert.DeserializeObject<Snapshot>(File.ReadAllText(this.path));
                    if (snapshot?.FlatPricesChaos is not { Count: > 0 }) return;
                    this.data = snapshot;
                    this.loadedWrite = write;
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
                {
                    // LootValue may be writing the file right now; the next check tries again.
                }
            });
        }

        /// <summary>Chaos value of one item, or null when unknown.</summary>
        public double? Chaos(string name)
        {
            var d = this.data;
            if (d == null) return null;
            if (name == "Divine Orb" && d.ChaosPerDivine > 0) return d.ChaosPerDivine;
            if (name == "Exalted Orb" && d.ChaosPerExalted > 0) return d.ChaosPerExalted;
            if (name == "Chaos Orb") return 1;

            // Same key as LootValue's NormalizeKey.
            var key = Regex.Replace(name.Trim().ToLowerInvariant(), "[^a-z0-9]+", string.Empty);
            return d.FlatPricesChaos.TryGetValue(key, out var value) && value > 0 ? value : null;
        }

        private sealed class Snapshot
        {
            public string League { get; set; } = string.Empty;

            public DateTime LastFetchUtc { get; set; }

            public double ChaosPerDivine { get; set; }

            public double ChaosPerExalted { get; set; }

            public Dictionary<string, double> FlatPricesChaos { get; set; } = new();
        }
    }
}
