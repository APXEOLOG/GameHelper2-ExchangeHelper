// <copyright file="ExchangeHelperCore.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExchangeHelper
{
    using System.Numerics;
    using GameHelper.Plugin;
    using GameHelper.Utils;
    using ImGuiNET;
    using Newtonsoft.Json;

    /// <summary>
    ///     Currency Exchange helper: shows how many of the offered item you own and suggests orders
    ///     (instant, undercut, in front of the first wall) from the live order book. Display only:
    ///     it never clicks, types or sends anything to the game.
    /// </summary>
    public sealed partial class ExchangeHelperCore : PCore<ExchangeHelperSettings>
    {
        private static readonly TimeSpan ErrorPause = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan SnapshotInterval = TimeSpan.FromSeconds(2);
        private ExchangeReader? reader;
        private DateTime pausedUntil = DateTime.MinValue;
        private DateTime nextSnapshot = DateTime.MinValue;
        private string lastError = string.Empty;
        private readonly Dictionary<string, List<Suggestion>> suggestionCache = new();
        private readonly Dictionary<string, (OrderBook Book, DateTime Time)> seenBooks = new();
        private RateStore rates = new();
        private bool ratesDirty;
        private DateTime nextRatesSave = DateTime.MinValue;

        private string RatesPathname => Path.Join(this.DllDirectory, "config", "rates.json");

        private string SettingPathname => Path.Join(this.DllDirectory, "config", "settings.txt");

        /// <inheritdoc />
        public override void OnEnable(bool isGameOpened)
        {
            if (File.Exists(this.SettingPathname))
            {
                var content = File.ReadAllText(this.SettingPathname);
                this.Settings = JsonConvert.DeserializeObject<ExchangeHelperSettings>(content) ?? new ExchangeHelperSettings();
            }

            this.prices = new PriceCache(Path.Join(this.DllDirectory, "..", "LootValue", "price_cache.json"));
            this.reader = new ExchangeReader(this.Settings, this.prices.Chaos);
            this.portfolio?.Dispose();
            this.portfolio = new PortfolioData(this.PortfolioPathname);
            this.trades = new TradeBook(this.TradesPathname);
            try
            {
                if (File.Exists(this.RatesPathname))
                {
                    this.rates = JsonConvert.DeserializeObject<RateStore>(File.ReadAllText(this.RatesPathname)) ?? new RateStore();
                }
            }
            catch (Exception ex)
            {
                // A broken rates file only costs the remembered rates.
                Console.WriteLine($"[ExchangeHelper] ignoring rates.json: {ex.Message}");
                this.rates = new RateStore();
            }
        }

        /// <inheritdoc />
        public override void OnDisable()
        {
            this.reader?.Reset();
            this.reader = null;
            this.portfolio?.Dispose();
            this.portfolio = null;
            this.SaveRates();
            this.seenBooks.Clear();
        }

        private void SaveRates()
        {
            if (!this.ratesDirty) return;
            Directory.CreateDirectory(Path.GetDirectoryName(this.RatesPathname)!);
            File.WriteAllText(this.RatesPathname, JsonConvert.SerializeObject(this.rates, Formatting.Indented));
            this.ratesDirty = false;
        }

        /// <summary>Remembers the current book for the comparison, and the rate if it's a base pair.</summary>
        private void Remember(ExchangeState state, DateTime now)
        {
            if (state.Book == null || state.HaveName.Length == 0 || !RateStore.IsBase(state.WantName)) return;
            this.seenBooks[$"{state.HaveName}|{state.WantName}"] = (state.Book, now);
            if (this.rates.Record(state.HaveName, state.WantName, state.Book, now)) this.ratesDirty = true;
            if (this.ratesDirty && now >= this.nextRatesSave)
            {
                this.nextRatesSave = now + TimeSpan.FromSeconds(10);
                this.SaveRates();
            }
        }

        /// <inheritdoc />
        public override void SaveSettings()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(this.SettingPathname)!);
            File.WriteAllText(this.SettingPathname, JsonConvert.SerializeObject(this.Settings, Formatting.Indented));
        }

        /// <inheritdoc />
        public override void DrawSettings()
        {
            ImGui.TextWrapped(this.PluginText.T("plugin.description", string.Empty));
            ImGui.Checkbox(this.PluginText.Label("settings.show_owned", "Show owned count next to \"I Have\"", "ShowOwned"), ref this.Settings.ShowOwnedCount);
            ImGui.Checkbox(this.PluginText.Label("settings.show_suggestions", "Offer price suggestions (button next to the Currency Exchange)", "ShowSuggestions"), ref this.Settings.ShowSuggestions);
            ImGui.Indent();
            ImGui.BeginDisabled(!this.Settings.ShowSuggestions);
            ImGui.Checkbox(this.PluginText.Label("settings.show_sell_all", "Also suggest \"sell all\" orders", "ShowSellAll"), ref this.Settings.ShowSellAll);
            ImGui.SliderInt(this.PluginText.Label("settings.sell_all_keep", "May keep up to (%)", "SellAllKeep"), ref this.Settings.SellAllMaxKeepPercent, 0, 20);
            ImGuiHelper.ToolTip(this.PluginText.T("settings.sell_all_keep_tooltip", "Orders are whole numbers, so all you own may not divide well at the target ratio. \"Sell all\" may sell a few less (up to this share) when that loses less to rounding; the rest stays with you. When buying, it may suggest this much more than you typed."));
            ImGui.Checkbox(this.PluginText.Label("settings.show_compare", "Compare Exalted / Chaos / Divine", "ShowCompare"), ref this.Settings.ShowCompare);
            ImGuiHelper.ToolTip(this.PluginText.T("settings.show_compare_tooltip", "Switch \"I Want\" between Exalted, Chaos and Divine for the same item: the panel compares what each would get you, converted with the rates from the Exalted/Chaos/Divine books you have opened."));
            ImGui.InputInt(this.PluginText.Label("settings.compare_minutes", "Compare: use books seen in the last (min)", "CompareMinutes"), ref this.Settings.CompareBookMinutes);
            ImGui.InputInt(this.PluginText.Label("settings.stale_minutes", "Compare: rates are stale after (min)", "StaleMinutes"), ref this.Settings.StaleRateMinutes);
            ImGui.SliderFloat(this.PluginText.Label("settings.same_percent", "Compare: \"about the same\" below (%)", "SamePercent"), ref this.Settings.SamePercent, 0f, 10f, "%.1f");
            ImGui.SliderFloat(this.PluginText.Label("settings.wall_factor", "Wall: times the median row", "WallFactor"), ref this.Settings.WallFactor, 2f, 20f, "%.1f");
            ImGuiHelper.ToolTip(this.PluginText.T("settings.wall_tooltip", "A competing row counts as a wall when its stock is at least this many times the median row and at least the minimum below. \"Before wall\" places your order just in front of the first wall."));
            ImGui.InputInt(this.PluginText.Label("settings.min_wall", "Wall: minimum stock", "MinWall"), ref this.Settings.MinWallStock);
            ImGui.InputInt(this.PluginText.Label("settings.panel_x", "Panel offset X", "PanelX"), ref this.Settings.PanelOffsetX);
            ImGui.InputInt(this.PluginText.Label("settings.panel_y", "Panel offset Y", "PanelY"), ref this.Settings.PanelOffsetY);
            ImGui.EndDisabled();
            ImGui.Unindent();
            this.DrawPortfolioSettings();
            this.DrawSellSettings();
            ImGui.InputInt(this.PluginText.Label("settings.owned_x", "Owned label offset X", "OwnedX"), ref this.Settings.OwnedOffsetX);
            ImGui.InputInt(this.PluginText.Label("settings.owned_y", "Owned label offset Y", "OwnedY"), ref this.Settings.OwnedOffsetY);
            ImGui.Checkbox(this.PluginText.Label("settings.debug_snapshot", "Write debug_snapshot.json (troubleshooting)", "DebugSnapshot"), ref this.Settings.DebugSnapshot);
            if (ImGui.Button(this.PluginText.Label("settings.recalibrate", "Find the order book again", "Recalibrate")))
            {
                this.Settings.BookOffset = 0;
                this.reader?.Reset();
            }

            ImGui.TextUnformatted($"{this.PluginText.T("settings.status", "Status")}: {this.reader?.Status ?? "disabled"}");
            if (this.lastError.Length > 0) ImGui.TextWrapped($"Last error: {this.lastError}");
        }

        /// <inheritdoc />
        public override void DrawUI()
        {
            var now = DateTime.UtcNow;
            if (this.reader == null || now < this.pausedUntil) return;
            try
            {
                var state = this.reader.Read();
                if (state == null) return;
                this.prices?.Refresh(now);
                this.MinimizeOnOpen(now);
                this.Remember(state, now);
                this.buys.Update(state.CompletedBuys);

                // Reading goes on in the background, so open windows are still open when you come back.
                if (!IsGameOrOverlayFocused()) return;
                if (this.Settings.ShowOwnedCount) this.DrawOwned(state);
                this.DrawColumn(state, now);
                if (this.Settings.DebugSnapshot && now >= this.nextSnapshot)
                {
                    this.nextSnapshot = now + SnapshotInterval;
                    this.WriteSnapshot(state);
                }
            }
            catch (Exception ex)
            {
                // Never let a layout change break the overlay: pause this plugin and log once.
                this.lastError = ex.Message;
                this.pausedUntil = now + ErrorPause;
                this.reader.Reset();
                Console.WriteLine($"[ExchangeHelper] paused for {ErrorPause.TotalSeconds:0} s after an error: {ex}");
            }
        }

        private static string Num(double v) => v >= 100 ? v.ToString("N0") : v.ToString("0.##");

        private void DrawOwned(ExchangeState state)
        {
            if (state.Owned is not { } owned || !state.HaveLabelRect) return;
            var text = $"({owned:N0})";
            var size = ImGui.CalcTextSize(text);
            var pos = new Vector2(
                state.HaveLabelPos.X + state.HaveLabelSize.X + this.Settings.OwnedOffsetX,
                state.HaveLabelPos.Y + ((state.HaveLabelSize.Y - size.Y) * 0.5f) + this.Settings.OwnedOffsetY);
            var draw = ImGui.GetBackgroundDrawList();
            draw.AddRectFilled(pos - new Vector2(3, 1), pos + size + new Vector2(3, 1), 0xB0000000, 3f);
            draw.AddText(pos, 0xFF8CEBFF, text);
        }

        /// <summary>Offering a base currency means buying: the "I Want" amount is what counts.</summary>
        private static bool IsBuying(ExchangeState state) => RateStore.IsBase(state.HaveName);

        private void DrawPanel(ExchangeState state)
        {
            ImGui.SetNextWindowPos(this.columnPos);
            ImGui.SetNextWindowBgAlpha(0.88f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoMove;
            var visible = ImGui.Begin(this.PluginText.Title("prices.title", "Exchange", "ExchangeHelperPanel"), ref this.pricesOpen, flags);
            this.EndColumnSlot();
            if (!visible)
            {
                ImGui.End();
                return;
            }

            if (state.HaveName.Length == 0 || state.WantName.Length == 0)
            {
                ImGui.TextDisabled("Choose both items first.");
                ImGui.End();
                return;
            }

            var buying = IsBuying(state);
            ImGui.TextColored(new Vector4(1f, 0.92f, 0.55f, 1f), buying ? $"Buy {state.WantName} with {state.HaveName}" : $"Sell {state.HaveName} for {state.WantName}");
            this.DrawBaseRates();
            var book = state.Book;
            if (book == null)
            {
                ImGui.TextDisabled(state.BookUndecided
                    ? "The Market Ratio is too close to 1 : 1 to tell buyers from sellers, and there is no downloaded price to check against."
                    : "Order book not found yet. It is located once a pair with a Market Ratio is selected.");
                ImGui.End();
                return;
            }

            if (buying)
            {
                if (state.WantAmount > 0) this.DrawBuyOrders(state, book);
                else ImGui.TextDisabled("Type how many you want into \"I Want\" to get suggestions.");
                ImGui.End();
                return;
            }

            var typed = state.HaveAmount > 0 ? this.Suggestions(book, state.HaveAmount) : null;
            var all = this.Settings.ShowSellAll && state.Owned is > 0 ? this.Suggestions(book, state.Owned.Value) : null;
            if (typed == null && all == null)
            {
                ImGui.TextDisabled("Type an amount into \"I Have\" to get suggestions.");
            }
            else
            {
                this.DrawOrders(state, typed, all);
            }

            if (this.Settings.ShowCompare) this.DrawCompare(state);
            ImGui.End();
        }

        /// <summary>
        ///     Top right of the panel: "1 Chaos = 16.75 Ex   1 Divine = 22.5 Chaos", from the learned rates
        ///     ("n/a" until seen; "~" when worked out through the third currency; orange when stale).
        /// </summary>
        private void DrawBaseRates()
        {
            var now = DateTime.UtcNow;
            var stale = TimeSpan.FromMinutes(Math.Max(1, this.Settings.StaleRateMinutes));
            var parts = new[]
            {
                (Label: "1 Chaos = ", Unit: " Ex", Quote: this.rates.Price("Exalted Orb", "Chaos Orb")),
                (Label: "1 Divine = ", Unit: " Chaos", Quote: this.rates.Price("Chaos Orb", "Divine Orb")),
            }.Select(p => (Text: p.Label + (p.Quote == null ? "n/a" : $"{(p.Quote.Derived ? "~" : string.Empty)}{Num(p.Quote.Rate)}{p.Unit}"), p.Quote)).ToList();

            const float gap = 16f;
            var width = parts.Sum(p => ImGui.CalcTextSize(p.Text).X) + gap;
            ImGui.SameLine(0, 30);
            var right = ImGui.GetWindowWidth() - ImGui.GetStyle().WindowPadding.X - width;
            if (right > ImGui.GetCursorPosX()) ImGui.SetCursorPosX(right);
            for (var i = 0; i < parts.Count; i++)
            {
                if (i > 0) ImGui.SameLine(0, gap);
                var q = parts[i].Quote;
                var color = q == null ? new Vector4(0.6f, 0.6f, 0.6f, 1f)
                    : now - q.Time > stale ? new Vector4(1f, 0.6f, 0.4f, 1f)
                    : new Vector4(0.75f, 0.85f, 1f, 1f);
                ImGui.PushStyleColor(ImGuiCol.Text, color);
                ImGui.TextUnformatted(parts[i].Text);
                ImGui.PopStyleColor();
            }
        }

        /// <summary>
        ///     One line: which base currency gets the most for this item, from the targets' books seen in the
        ///     last few minutes. Without at least two, a hint how to compare.
        /// </summary>
        private void DrawCompare(ExchangeState state)
        {
            var amount = state.HaveAmount > 0 ? state.HaveAmount : state.Owned ?? 0;
            if (amount <= 0 || !RateStore.IsBase(state.WantName)) return;
            var now = DateTime.UtcNow;
            var maxAge = TimeSpan.FromMinutes(Math.Max(1, this.Settings.CompareBookMinutes));
            var books = this.seenBooks
                .Where(kv => kv.Key.StartsWith(state.HaveName + "|", StringComparison.Ordinal) && now - kv.Value.Time <= maxAge)
                .ToDictionary(kv => kv.Key[(state.HaveName.Length + 1)..], kv => kv.Value);
            var options = Compare.Targets(state.HaveName, state.WantName, amount, books, this.rates);
            var verdict = options.Count >= 2 ? Compare.Verdict(options, state.WantName, this.Settings.SamePercent) : string.Empty;
            ImGui.Spacing();
            if (verdict.Length > 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.92f, 0.55f, 1f));
                ImGui.TextUnformatted(verdict);
                ImGui.PopStyleColor();
            }
            else
            {
                var others = RateStore.BaseCurrencies.Where(c => c != state.HaveName && c != state.WantName).Select(Compare.Short);
                ImGui.TextDisabled($"To compare, switch \"I Want\" to {string.Join(" or ", others)} for a moment.");
            }
        }

        /// <summary>Suggestions for <paramref name="amount" />, recomputed only when the book or settings change.</summary>
        private List<Suggestion> Suggestions(OrderBook book, int amount, bool buying = false)
        {
            var key = string.Join(";", book.Available.Concat(book.Competing).Select(r => $"{r.HaveLot}:{r.WantLot}x{r.Count}")) +
                      $"|{amount}|{buying}|{this.Settings.WallFactor}|{this.Settings.MinWallStock}|{this.Settings.SellAllMaxKeepPercent}";
            if (this.suggestionCache.TryGetValue(key, out var cached)) return cached;
            if (this.suggestionCache.Count > 16) this.suggestionCache.Clear();
            var (wall, minWall, flex) = (this.Settings.WallFactor, Math.Max(0, this.Settings.MinWallStock), this.Settings.SellAllMaxKeepPercent / 100.0);
            var result = buying ? Pricing.SuggestBuy(book, amount, wall, minWall, flex) : Pricing.Suggest(book, amount, wall, minWall, flex);
            this.suggestionCache[key] = result;
            return result;
        }

        /// <summary>Buying: a row per option with what to type and the ratio, for the typed "I Want" amount.</summary>
        private void DrawBuyOrders(ExchangeState state, OrderBook book)
        {
            if (!ImGui.BeginTable("##buyorders", 5, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.BordersInnerV)) return;
            ImGui.TableSetupColumn("Option");
            ImGui.TableSetupColumn($"Buy {state.WantAmount:N0}");
            ImGui.TableSetupColumn("Ratio");
            ImGui.TableSetupColumn("Ahead of you");
            ImGui.TableSetupColumn("Note");
            ImGui.TableHeadersRow();
            foreach (var s in this.Suggestions(book, state.WantAmount, true))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(s.Name);
                OrderCell(s, "-");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(s.Want > 0 ? Pricing.FormatRate(s.Rate, true) : "-");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(s.Name == "Instant" || s.Want <= 0 ? "-" : s.Ahead.ToString("N0"));
                ImGui.TableNextColumn();
                ImGui.TextDisabled(ShortNote(s.Note));
            }

            ImGui.EndTable();
            ImGui.TextDisabled($"Type the first number into \"I Want\" ({Compare.Short(state.WantName)}), the second into \"I Have\" ({Compare.Short(state.HaveName)}).");
        }

        /// <summary>A table cell with what to type, "I Want for I Have", or <paramref name="none" />.</summary>
        private static void OrderCell(Suggestion s, string none)
        {
            ImGui.TableNextColumn();
            if (s.Want <= 0)
            {
                ImGui.TextDisabled(none);
                return;
            }

            ImGui.TextColored(Green, $"{s.Want:N0}");
            ImGui.SameLine(0, 4);
            ImGui.TextUnformatted("for");
            ImGui.SameLine(0, 4);
            ImGui.TextColored(Green, $"{s.Have:N0}");
        }

        /// <summary>
        ///     One table: a row per option, a column for the typed amount and one for "sell all". Each cell
        ///     is what to type: "I Want for I Have".
        /// </summary>
        private void DrawOrders(ExchangeState state, List<Suggestion>? typed, List<Suggestion>? all)
        {
            var columns = 3 + (typed != null ? 1 : 0) + (all != null ? 1 : 0);
            if (!ImGui.BeginTable("##orders", columns, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.BordersInnerV))
            {
                return;
            }

            var want = Compare.Short(state.WantName);
            var have = Compare.Short(state.HaveName);
            ImGui.TableSetupColumn("Option");
            if (typed != null) ImGui.TableSetupColumn($"Sell {state.HaveAmount:N0}");
            if (all != null) ImGui.TableSetupColumn($"Sell all ({state.Owned:N0})");
            ImGui.TableSetupColumn("Ahead of you");
            ImGui.TableSetupColumn("Note");
            ImGui.TableHeadersRow();
            var rows = (typed ?? all)!;
            for (var i = 0; i < rows.Count; i++)
            {
                var main = rows[i];
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(main.Name);
                if (typed != null) OrderCell(typed[i], "too few");
                if (all != null) OrderCell(all[i], "too few");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(main.Name == "Instant" || main.Want <= 0 ? "-" : main.Ahead.ToString("N0"));
                ImGui.TableNextColumn();
                ImGui.TextDisabled(ShortNote(main.Note));
            }

            ImGui.EndTable();
            ImGui.TextDisabled($"Type the first number into \"I Want\" ({want}), the second into \"I Have\" ({have}).");
        }

        /// <summary>Keeps only the notes that change what to do (no "fills now", no "keeps N": the numbers show that).</summary>
        private static string ShortNote(string note) => string.Join(
            "; ",
            note.Split("; ", StringSplitOptions.RemoveEmptyEntries)
                .Where(n => n != "fills now" && !n.StartsWith("keeps ", StringComparison.Ordinal)));

        private void WriteSnapshot(ExchangeState state)
        {
            var buying = IsBuying(state);
            var amount = buying ? state.WantAmount : state.HaveAmount > 0 ? state.HaveAmount : state.Owned ?? 0;
            var snapshot = new
            {
                time = DateTime.Now,
                state.WantName,
                state.HaveName,
                state.WantAmount,
                state.HaveAmount,
                state.Owned,
                buying,
                bookOffset = $"0x{this.Settings.BookOffset:X}",
                marketRate = state.Book?.MarketRate,
                available = state.Book?.Available,
                competing = state.Book?.Competing,
                lotLimits = state.Book == null ? (LotLimits?)null : Pricing.Limits(state.Book),
                suggestions = state.Book == null ? null : this.Suggestions(state.Book, amount, buying),
                sellAll = buying || state.Book == null || state.Owned is not > 0 ? null : this.Suggestions(state.Book, state.Owned.Value),
                rates = this.rates.Rates,
                compare = buying || state.Book == null ? null : Compare.Targets(
                    state.HaveName,
                    state.WantName,
                    amount,
                    this.seenBooks.Where(kv => kv.Key.StartsWith(state.HaveName + "|", StringComparison.Ordinal)).ToDictionary(kv => kv.Key[(state.HaveName.Length + 1)..], kv => kv.Value),
                    this.rates),
                state.Orders,
                ownedItems = state.OwnedItems.Where(kv => kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value),
                sellItem = this.sell.Current,
                status = this.reader?.Status,
            };
            File.WriteAllText(Path.Join(this.DllDirectory, "debug_snapshot.json"), JsonConvert.SerializeObject(snapshot, Formatting.Indented));
        }
    }
}
