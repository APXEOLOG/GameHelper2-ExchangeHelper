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
    public sealed class ExchangeHelperCore : PCore<ExchangeHelperSettings>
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

            this.reader = new ExchangeReader(this.Settings);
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
            ImGui.Checkbox(this.PluginText.Label("settings.show_suggestions", "Show price suggestions next to the Currency Exchange", "ShowSuggestions"), ref this.Settings.ShowSuggestions);
            ImGui.Indent();
            ImGui.BeginDisabled(!this.Settings.ShowSuggestions);
            ImGui.Checkbox(this.PluginText.Label("settings.show_sell_all", "Also suggest \"sell all\" orders", "ShowSellAll"), ref this.Settings.ShowSellAll);
            ImGui.SliderInt(this.PluginText.Label("settings.sell_all_keep", "May keep up to (%)", "SellAllKeep"), ref this.Settings.SellAllMaxKeepPercent, 0, 20);
            ImGuiHelper.ToolTip(this.PluginText.T("settings.sell_all_keep_tooltip", "Orders are whole numbers, so all you own may not divide well at the target ratio. \"Sell all\" may sell a few less (up to this share) when that loses less to rounding; the rest stays with you."));
            ImGui.Checkbox(this.PluginText.Label("settings.show_compare", "Compare Exalted / Chaos / Divine", "ShowCompare"), ref this.Settings.ShowCompare);
            ImGuiHelper.ToolTip(this.PluginText.T("settings.show_compare_tooltip", "Switch \"I Want\" between Exalted, Chaos and Divine for the same item: the panel compares what each would get you, converted with the rates from the Exalted/Chaos/Divine books you have opened."));
            ImGui.InputInt(this.PluginText.Label("settings.compare_minutes", "Compare: use books seen in the last (min)", "CompareMinutes"), ref this.Settings.CompareBookMinutes);
            ImGui.InputInt(this.PluginText.Label("settings.stale_minutes", "Compare: rates are stale after (min)", "StaleMinutes"), ref this.Settings.StaleRateMinutes);
            ImGui.SliderFloat(this.PluginText.Label("settings.same_percent", "Compare: \"about the same\" below (%)", "SamePercent"), ref this.Settings.SamePercent, 0f, 10f, "%.1f");
            ImGui.Checkbox(this.PluginText.Label("settings.show_book", "Also list the order book", "ShowBook"), ref this.Settings.ShowBook);
            ImGui.SliderFloat(this.PluginText.Label("settings.wall_factor", "Wall: times the median row", "WallFactor"), ref this.Settings.WallFactor, 2f, 20f, "%.1f");
            ImGuiHelper.ToolTip(this.PluginText.T("settings.wall_tooltip", "A competing row counts as a wall when its stock is at least this many times the median row and at least the minimum below. \"Before wall\" places your order just in front of the first wall."));
            ImGui.InputInt(this.PluginText.Label("settings.min_wall", "Wall: minimum stock", "MinWall"), ref this.Settings.MinWallStock);
            ImGui.InputInt(this.PluginText.Label("settings.panel_x", "Panel offset X", "PanelX"), ref this.Settings.PanelOffsetX);
            ImGui.InputInt(this.PluginText.Label("settings.panel_y", "Panel offset Y", "PanelY"), ref this.Settings.PanelOffsetY);
            ImGui.EndDisabled();
            ImGui.Unindent();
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
                this.Remember(state, now);
                if (this.Settings.ShowOwnedCount) this.DrawOwned(state);
                if (this.Settings.ShowSuggestions) this.DrawPanel(state);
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

        private void DrawPanel(ExchangeState state)
        {
            if (state.HaveName.Length == 0 || state.WantName.Length == 0) return;
            ImGui.SetNextWindowPos(new Vector2(
                state.PanelPos.X + state.PanelSize.X + this.Settings.PanelOffsetX,
                state.PanelPos.Y + this.Settings.PanelOffsetY));
            ImGui.SetNextWindowBgAlpha(0.88f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoInputs;
            if (!ImGui.Begin("##ExchangeHelperPanel", flags))
            {
                ImGui.End();
                return;
            }

            ImGui.TextColored(new Vector4(1f, 0.92f, 0.55f, 1f), $"Sell {state.HaveName} for {state.WantName}");
            this.DrawBaseRates();
            var book = state.Book;
            if (book == null)
            {
                ImGui.TextDisabled("Order book not found yet. It is located once a pair with a Market Ratio is selected.");
                ImGui.End();
                return;
            }

            ImGui.TextUnformatted($"Fill now at {Pricing.FormatRate(book.BestAvailable ?? double.NaN)}   " +
                       $"Front seller at {Pricing.FormatRate(book.BestCompeting ?? double.NaN)}");
            var minWall = Math.Max(0, this.Settings.MinWallStock);

            if (state.HaveAmount > 0)
            {
                ImGui.Spacing();
                ImGui.TextUnformatted($"Selling {state.HaveAmount:N0} (typed in I Have; may keep up to {this.Settings.SellAllMaxKeepPercent}% if that rounds better):");
                this.DrawSuggestions("##typed", this.Suggestions(book, state.HaveAmount));
            }

            if (this.Settings.ShowSellAll && state.Owned is > 0)
            {
                ImGui.Spacing();
                ImGui.TextUnformatted($"Sell all ({state.Owned:N0} owned):");
                this.DrawSuggestions("##sellall", this.Suggestions(book, state.Owned.Value));
            }
            else if (state.HaveAmount <= 0)
            {
                ImGui.TextDisabled("Type an amount into \"I Have\" to get suggestions.");
            }

            if (this.Settings.ShowCompare) this.DrawCompare(state);

            if (state.HaveAmount > 0 && state.WantAmount > 0)
            {
                ImGui.TextUnformatted($"Your order: {state.WantAmount:N0} for {state.HaveAmount:N0} " +
                           $"({Pricing.FormatRate((double)state.HaveAmount / state.WantAmount, exact: true)}): " +
                           Pricing.Describe(book, state.HaveAmount, state.WantAmount));
            }

            if (this.Settings.ShowBook && ImGui.BeginTable("##book", 4, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.BordersInnerV))
            {
                ImGui.TableSetupColumn("Fill now");
                ImGui.TableSetupColumn("Stock");
                ImGui.TableSetupColumn("Competing");
                ImGui.TableSetupColumn("Stock");
                ImGui.TableHeadersRow();
                var wall = Pricing.FindWall(book.Competing.Where(r => !r.IsTail).ToList(), this.Settings.WallFactor, Math.Max(0, this.Settings.MinWallStock));
                var rows = Math.Max(book.Available.Count, book.Competing.Count);
                for (var i = 0; i < rows; i++)
                {
                    ImGui.TableNextRow();
                    this.BookCell(book.Available, i, false);
                    this.BookCell(book.Competing, i, wall == i);
                }

                ImGui.EndTable();
            }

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

        private void DrawCompare(ExchangeState state)
        {
            var amount = state.HaveAmount > 0 ? state.HaveAmount : state.Owned ?? 0;
            if (amount <= 0 || !RateStore.IsBase(state.WantName)) return;
            var now = DateTime.UtcNow;
            var maxAge = TimeSpan.FromMinutes(Math.Max(1, this.Settings.CompareBookMinutes));
            var stale = TimeSpan.FromMinutes(Math.Max(1, this.Settings.StaleRateMinutes));
            var books = this.seenBooks
                .Where(kv => kv.Key.StartsWith(state.HaveName + "|", StringComparison.Ordinal) && now - kv.Value.Time <= maxAge)
                .ToDictionary(kv => kv.Key[(state.HaveName.Length + 1)..], kv => kv.Value);
            var options = Compare.Targets(state.HaveName, state.WantName, amount, books, this.rates, this.Suggestions);
            var missing = RateStore.BaseCurrencies.Where(c => c != state.HaveName && !books.ContainsKey(c)).Select(Compare.Short).ToList();

            ImGui.Spacing();
            var unit = Compare.Short(state.WantName);
            ImGui.TextUnformatted($"Compare targets for {amount:N0} (worth in {unit}):");
            if (options.Count >= 2)
            {
                var verdict = Compare.Verdict(options, state.WantName, this.Settings.SamePercent);
                if (verdict.Length > 0)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.92f, 0.55f, 1f));
                    ImGui.TextUnformatted(verdict);
                    ImGui.PopStyleColor();
                }
            }

            if (options.Count > 0 && ImGui.BeginTable("##compare", 6, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.BordersInnerV))
            {
                var green = new Vector4(0.55f, 1f, 0.55f, 1f);
                ImGui.TableSetupColumn("For");
                ImGui.TableSetupColumn("Instant");
                ImGui.TableSetupColumn($"Worth ({unit})");
                ImGui.TableSetupColumn("Undercut");
                ImGui.TableSetupColumn($"Worth ({unit})");
                ImGui.TableSetupColumn("Rate used");
                ImGui.TableHeadersRow();
                var bestInstant = options.Max(o => o.InstantWorth ?? 0);
                var bestUndercut = options.Max(o => o.UndercutWorth ?? 0);
                foreach (var o in options)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    var label = Compare.Short(o.Target) + (o.Target == state.WantName ? " (now)" : string.Empty);
                    ImGui.TextUnformatted(label);
                    Cell(o.Instant, o.InstantWorth, bestInstant);
                    Cell(o.Undercut, o.UndercutWorth, bestUndercut);
                    ImGui.TableNextColumn();
                    if (o.Target == state.WantName)
                    {
                        ImGui.TextDisabled("-");
                    }
                    else if (o.Rate == null)
                    {
                        ImGui.TextDisabled($"open {Compare.Short(o.Target)} / {unit} once");
                    }
                    else
                    {
                        var text = $"1 {Compare.Short(o.Target)} = {Num(o.Rate.Rate)} {unit}" +
                                   (o.Rate.Derived ? " (via 3rd)" : string.Empty) + $", {Age(now - o.Rate.Time)}";
                        if (now - o.Rate.Time > stale) ImGui.TextColored(new Vector4(1f, 0.6f, 0.4f, 1f), text + " (stale)");
                        else ImGui.TextDisabled(text);
                    }
                }

                ImGui.EndTable();

                void Cell(Suggestion? s, double? worth, double best)
                {
                    ImGui.TableNextColumn();
                    if (s == null) ImGui.TextDisabled("too few");
                    else ImGui.TextUnformatted($"{s.Want:N0} for {s.Have:N0}");
                    ImGui.TableNextColumn();
                    if (worth is not { } w) ImGui.TextDisabled("-");
                    else if (w >= best - 1e-9) ImGui.TextColored(green, Num(w));
                    else ImGui.TextUnformatted(Num(w));
                }
            }

            if (missing.Count > 0)
            {
                ImGui.TextDisabled($"To include {string.Join(" / ", missing)}: switch \"I Want\" to it for a moment.");
            }
        }

        private static string Age(TimeSpan t) => t.TotalMinutes < 1 ? "now" : t.TotalHours < 1 ? $"{t.TotalMinutes:0} min ago" : t.TotalDays < 1 ? $"{t.TotalHours:0.#} h ago" : $"{t.TotalDays:0} d ago";

        /// <summary>Suggestions for <paramref name="amount" />, recomputed only when the book or settings change.</summary>
        private List<Suggestion> Suggestions(OrderBook book, int amount)
        {
            var key = string.Join(";", book.Available.Concat(book.Competing).Select(r => $"{r.HaveLot}:{r.WantLot}x{r.Count}")) +
                      $"|{amount}|{this.Settings.WallFactor}|{this.Settings.MinWallStock}|{this.Settings.SellAllMaxKeepPercent}";
            if (this.suggestionCache.TryGetValue(key, out var cached)) return cached;
            if (this.suggestionCache.Count > 16) this.suggestionCache.Clear();
            var result = Pricing.Suggest(book, amount, this.Settings.WallFactor, Math.Max(0, this.Settings.MinWallStock), this.Settings.SellAllMaxKeepPercent / 100.0);
            this.suggestionCache[key] = result;
            return result;
        }

        private void DrawSuggestions(string id, List<Suggestion> suggestions)
        {
            if (suggestions.Count == 0 || !ImGui.BeginTable(id, 7, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.BordersInnerV))
            {
                return;
            }

            var green = new Vector4(0.55f, 1f, 0.55f, 1f);
            ImGui.TableSetupColumn("Option");
            ImGui.TableSetupColumn("Type in I Have");
            ImGui.TableSetupColumn("Type in I Want");
            ImGui.TableSetupColumn("Ratio");
            ImGui.TableSetupColumn("Lot");
            ImGui.TableSetupColumn("Ahead of you");
            ImGui.TableSetupColumn("Note");
            ImGui.TableHeadersRow();
            foreach (var s in suggestions)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.Text(s.Name);
                ImGui.TableNextColumn();
                if (s.Want > 0) ImGui.TextColored(green, s.Have.ToString("N0"));
                else ImGui.Text("-");

                ImGui.TableNextColumn();
                if (s.Want > 0)
                {
                    ImGui.TextColored(green, $"{s.Want:N0}");
                    ImGui.SameLine();
                    ImGui.TextDisabled($"({(double)s.Want / s.Have:0.####} each)");
                }
                else
                {
                    ImGui.Text("-");
                }

                ImGui.TableNextColumn();
                ImGui.Text(s.Want > 0 ? Pricing.FormatRate(s.Rate, exact: true) : "-");
                ImGui.TableNextColumn();
                ImGui.TextDisabled(s.Lot);
                ImGui.TableNextColumn();
                ImGui.Text(s.Name == "Instant" ? "-" : s.Ahead.ToString("N0"));
                ImGui.TableNextColumn();
                ImGui.TextDisabled(s.Note);
            }

            ImGui.EndTable();
        }

        private void BookCell(List<BookRow> side, int i, bool isWall)
        {
            ImGui.TableNextColumn();
            if (i < side.Count) ImGui.Text(side[i].IsTail ? "beyond" : Pricing.FormatRate(side[i].Rate));
            ImGui.TableNextColumn();
            if (i >= side.Count) return;
            if (isWall) ImGui.TextColored(new Vector4(1f, 0.5f, 0.4f, 1f), $"{side[i].Count:N0} wall");
            else ImGui.Text(side[i].Count.ToString("N0"));
        }

        private void WriteSnapshot(ExchangeState state)
        {
            var amount = state.HaveAmount > 0 ? state.HaveAmount : state.Owned ?? 0;
            var snapshot = new
            {
                time = DateTime.Now,
                state.WantName,
                state.HaveName,
                state.WantAmount,
                state.HaveAmount,
                state.Owned,
                bookOffset = $"0x{this.Settings.BookOffset:X}",
                marketRate = state.Book?.MarketRate,
                available = state.Book?.Available,
                competing = state.Book?.Competing,
                lotLimits = state.Book == null ? (LotLimits?)null : Pricing.Limits(state.Book),
                suggestions = state.Book == null ? null : this.Suggestions(state.Book, amount),
                sellAll = state.Book == null || state.Owned is not > 0 ? null : this.Suggestions(state.Book, state.Owned.Value),
                rates = this.rates.Rates,
                compare = state.Book == null ? null : Compare.Targets(
                    state.HaveName,
                    state.WantName,
                    amount,
                    this.seenBooks.Where(kv => kv.Key.StartsWith(state.HaveName + "|", StringComparison.Ordinal)).ToDictionary(kv => kv.Key[(state.HaveName.Length + 1)..], kv => kv.Value),
                    this.rates,
                    this.Suggestions),
                status = this.reader?.Status,
            };
            File.WriteAllText(Path.Join(this.DllDirectory, "debug_snapshot.json"), JsonConvert.SerializeObject(snapshot, Formatting.Indented));
        }
    }
}
