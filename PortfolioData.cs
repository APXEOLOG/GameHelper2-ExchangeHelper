// <copyright file="PortfolioData.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExchangeHelper
{
    using System.Globalization;
    using System.Net;
    using System.Net.Http;
    using Newtonsoft.Json;
    using Newtonsoft.Json.Linq;

    /// <summary>
    ///     Hourly prices of the portfolio items from poe2scout. Downloaded in the background, one item at a time,
    ///     and kept in a file, so a restart doesn't download them again.
    /// </summary>
    public sealed class PortfolioData : IDisposable
    {
        private const string Leagues = "https://api.poe2scout.com/poe2/Leagues";

        /// <summary>Raise when the file's contents change meaning, so old files are ignored.</summary>
        private const int FileVersion = 2;

        /// <summary>A week, and a few hours to compare its start with.</summary>
        private const int Hours = (7 * 24) + 8;

        /// <summary>
        ///     Chaos is loaded further back, to tell how old the league is (up to 41 days). So is Exalted, so trades can
        ///     be valued at the time they were made.
        /// </summary>
        private const int MaxHours = 1000;
        private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(400);
        private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(15);
        private readonly string path;
        private readonly HttpClient http;
        private readonly CancellationTokenSource stop = new();
        private DateTime nextTry = DateTime.MinValue;
        private Task? loading;
        private volatile Snapshot? data;
        private volatile string error = string.Empty;

        public PortfolioData(string path)
        {
            this.path = path;
            this.http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            this.http.DefaultRequestHeaders.Add("User-Agent", "ExchangeHelper-GameHelper-Plugin");
            try
            {
                if (File.Exists(path) && JsonConvert.DeserializeObject<Snapshot>(File.ReadAllText(path)) is { Version: FileVersion } saved) this.data = saved;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // A broken file only costs one download.
                this.data = null;
            }
        }

        /// <summary>Gets a value indicating whether a download is running.</summary>
        public bool Loading => this.loading is { IsCompleted: false };

        /// <summary>Gets why the last download failed, or an empty string.</summary>
        public string Error => this.error;

        /// <summary>The prices of <paramref name="league" />, or null when there are none yet.</summary>
        public Snapshot? For(string league) => this.data is { Series.Count: > 0 } d && d.League == league ? d : null;

        /// <summary>
        ///     Downloads the prices when they are older than <paramref name="maxAge" />. Call only while they are shown.
        ///     Items in <paramref name="since" /> are loaded back to that time when it is more than a week ago.
        /// </summary>
        public void Refresh(string league, TimeSpan maxAge, DateTime now, IReadOnlyDictionary<string, DateTime>? since = null)
        {
            if (league.Length == 0 || this.Loading || now < this.nextTry) return;
            if (this.For(league) is { } have && now - have.FetchedUtc < maxAge) return;
            this.nextTry = now + RetryAfter;
            this.loading = Task.Run(() => this.Download(league, since, this.stop.Token));
        }

        public void Dispose()
        {
            this.stop.Cancel();
            this.http.Dispose();
        }

        /// <summary>Reads a history response, oldest first. Hours without trades are null in it.</summary>
        public static List<PricePoint> Parse(string json)
        {
            var points = new List<PricePoint>();
            foreach (var h in JObject.Parse(json)["PriceHistory"] as JArray ?? new JArray())
            {
                if (h is not JObject || h["Time"] is not { } t) continue;
                var price = (double?)h["Price"] ?? 0;
                if (price > 0) points.Add(new PricePoint(t.ToObject<DateTime>().ToUniversalTime(), price, (double?)h["Quantity"] ?? 0));
            }

            return points.OrderBy(p => p.Time).ToList();
        }

        private async Task Download(string league, IReadOnlyDictionary<string, DateTime>? since, CancellationToken token)
        {
            var now = DateTime.UtcNow;

            // poe2scout counts the hours back from EndTime, and labels them wrongly unless it is a full hour.
            var end = now.Date.AddHours(now.Hour).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            var fresh = new Snapshot { Version = FileVersion, League = league, FetchedUtc = now };
            var failed = string.Empty;
            foreach (var item in Portfolio.Candidates.Concat(Portfolio.Basics).Where(i => i.Id > 0))
            {
                try
                {
                    var hours = item.Name is Portfolio.Chaos or Portfolio.Exalted ? MaxHours
                        : since != null && since.TryGetValue(item.Name, out var first) ? Math.Clamp((int)(now - first).TotalHours + 8, Hours, MaxHours)
                        : Hours;
                    var url = $"{Leagues}/{Uri.EscapeDataString(league)}/Items/{item.Id}/History?LogCount={hours}&EndTime={end}&ReferenceCurrency=divine";
                    using var response = await this.http.GetAsync(url, token).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode)
                    {
                        var points = Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
                        if (points.Count > 0) fresh.Series[item.Name] = points;
                    }
                    else if (response.StatusCode != HttpStatusCode.NotFound)
                    {
                        // Not found = nobody traded it in this league. Anything else: stop asking.
                        failed = $"HTTP {(int)response.StatusCode}";
                        break;
                    }

                    await Task.Delay(Pause, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or FormatException or ObjectDisposedException)
                {
                    if (token.IsCancellationRequested) return;
                    failed = ex is OperationCanceledException ? "timeout" : ex.Message;
                    break;
                }
            }

            // Half a download would hide items or lose the currencies everything is measured in: keep the old one.
            if (failed.Length == 0 && !fresh.Series.ContainsKey(Portfolio.Chaos)) failed = "no prices for this league";
            this.error = failed;
            if (failed.Length > 0) return;
            this.data = fresh;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(this.path)!);
                File.WriteAllText(this.path, JsonConvert.SerializeObject(fresh));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[ExchangeHelper] could not save portfolio.json: {ex.Message}");
            }
        }

        /// <summary>One download.</summary>
        public sealed class Snapshot
        {
            public int Version { get; set; }

            public string League { get; set; } = string.Empty;

            public DateTime FetchedUtc { get; set; }

            public Dictionary<string, List<PricePoint>> Series { get; set; } = new();

            /// <summary>League day of the newest price (1 = the first day with prices).</summary>
            public int LeagueDay() => this.Series.TryGetValue(Portfolio.Chaos, out var s) && s.Count > 0 ? (int)(s[^1].Time - s[0].Time).TotalDays + 1 : 0;

            /// <summary>When the newest prices are from.</summary>
            public DateTime Newest() => this.Series.Values.Where(s => s.Count > 0).Select(s => s[^1].Time.AddHours(1)).DefaultIfEmpty().Max();
        }
    }
}
