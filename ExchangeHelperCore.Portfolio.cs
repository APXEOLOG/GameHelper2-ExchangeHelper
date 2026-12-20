// <copyright file="ExchangeHelperCore.Portfolio.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExchangeHelper
{
    using System.Numerics;
    using GameHelper.Utils;
    using ImGuiNET;

    /// <summary>
    ///     The portfolio: items that kept their value in past leagues, with this league's trend, so basic
    ///     currency doesn't have to sit in the stash losing value.
    /// </summary>
    public sealed partial class ExchangeHelperCore
    {
        private static readonly Vector4 Up = new(0.45f, 0.9f, 0.5f, 1f);
        private static readonly Vector4 Down = new(1f, 0.5f, 0.45f, 1f);
        private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);

        /// <summary>After copying a portfolio item, the sell list leaves the clipboard alone this long.</summary>
        private static readonly TimeSpan KeepCopied = TimeSpan.FromMinutes(1);

        private PortfolioData? portfolio;
        private string portfolioCopied = string.Empty;
        private DateTime portfolioCopiedAt = DateTime.MinValue;

        private string PortfolioPathname => Path.Join(this.DllDirectory, "config", "portfolio.json");

        private void DrawPortfolioSettings()
        {
            ImGui.Checkbox(this.PluginText.Label("settings.show_portfolio", "Offer the portfolio (button next to the Currency Exchange)", "ShowPortfolio"), ref this.Settings.ShowPortfolio);
            ImGuiHelper.ToolTip(this.PluginText.T("settings.show_portfolio_tooltip", "Items that kept their value in past leagues, with their trend in this one. Prices come from poe2scout and are only downloaded while the window is open. The league is the one set in the LootValue plugin."));
            ImGui.Indent();
            ImGui.BeginDisabled(!this.Settings.ShowPortfolio);
            ImGui.SliderInt(this.PluginText.Label("settings.portfolio_hours", "Download new prices every (hours)", "PortfolioHours"), ref this.Settings.PortfolioUpdateHours, 1, 24);
            ImGui.EndDisabled();
            ImGui.Unindent();
        }

        private void DrawPortfolio(ExchangeState state, DateTime now)
        {
            // Scrolls when the windows above leave too little room.
            ImGui.SetNextWindowPos(this.columnPos);
            ImGui.SetNextWindowSizeConstraints(Vector2.Zero, new Vector2(float.MaxValue, Math.Max(150, ImGui.GetIO().DisplaySize.Y - this.columnPos.Y - 8)));
            ImGui.SetNextWindowBgAlpha(0.9f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoMove;
            var visible = ImGui.Begin(this.PluginText.Title("portfolio.title", "Portfolio", "ExchangeHelperPortfolio"), ref this.portfolioOpen, flags);
            this.EndColumnSlot();
            if (visible) this.DrawPortfolioContent(state, now);

            // The whole content, not the window: a window squeezed once would never ask for its room back.
            this.portfolioHeight = ImGui.GetCursorPosY() + ImGui.GetStyle().WindowPadding.Y + ColumnGap;
            ImGui.End();
        }

        private void DrawPortfolioContent(ExchangeState state, DateTime now)
        {
            var league = this.prices?.League ?? string.Empty;
            if (this.portfolio == null || league.Length == 0)
            {
                ImGui.TextUnformatted(this.PluginText.T("portfolio.no_league", "League unknown. Enable the LootValue plugin and choose your league there."));
                return;
            }

            var data = this.PortfolioPrices(league, now);
            if (data == null)
            {
                ImGui.TextUnformatted(this.portfolio.Loading || this.portfolio.Error.Length == 0
                    ? this.PluginText.T("portfolio.loading", "Downloading prices from poe2scout...")
                    : this.PluginText.F("portfolio.failed", "Could not get prices from poe2scout ({0}). Trying again within 15 minutes.", this.portfolio.Error));
                return;
            }

            var newBuys = this.trades == null ? 0 : this.buys.Pending(this.trades.Trades).Count;
            var tradesText = this.PluginText.T("trades.title", "My trades");
            if (newBuys > 0) tradesText = this.PluginText.F("trades.open_new", "My trades ({0} new)", newBuys);
            if (ImGui.SmallButton($"{tradesText}##OpenTrades")) this.tradesOpen = !this.tradesOpen;
            ImGuiHelper.ToolTip(this.PluginText.T("trades.tip_open", "Write down what you bought and see how it does over time."));
            var budget = Portfolio.Budget(state.OwnedItems, data.Series);
            this.DrawPortfolioTable(state, Portfolio.Build(data.Series, budget));
            ImGui.TextDisabled(this.PluginText.T("portfolio.both", "Two numbers = against Divine / against Chaos. An item has to beat both."));

            ImGui.TextColored(Gold, "*");
            ImGui.SameLine();
            ImGui.TextUnformatted(this.PluginText.T("portfolio.legend", "= suggested. Split your currency between them instead of buying only one."));
            ImGui.TextUnformatted(this.portfolioCopied.Length > 0 && now - this.portfolioCopiedAt < KeepCopied
                ? this.PluginText.F("portfolio.copied", "Copied \"{0}\". Open \"I Want\" and paste it into the search.", this.portfolioCopied)
                : this.PluginText.T("portfolio.hint", "Click an item to copy its name."));
            if (budget > 0) ImGui.TextDisabled(this.PluginText.F("portfolio.budget", "You have about {0} Div in Divine, Chaos and Exalted.", Num(budget)));
            var day = data.LeagueDay();
            if (day <= Portfolio.DailyPatternUntilDay) this.DrawBuyingTime(now);
            if (day > Portfolio.LateDay)
            {
                ImGui.TextColored(Orange, this.PluginText.F("portfolio.late", "League day {0}: in past leagues, holding these after day {1} was close to a coin flip.", day, Portfolio.LateDay));
            }

            var age = this.PluginText.F("portfolio.age", "poe2scout prices, {0:0.#} hours old. Past leagues are no guarantee.", (now - data.Newest()).TotalHours);
            ImGui.TextDisabled(this.portfolio.Error.Length > 0 ? $"{age} ({this.portfolio.Error})" : age);
        }

        /// <summary>When these items are usually cheapest, in the player's own time.</summary>
        private void DrawBuyingTime(DateTime now)
        {
            static string Window(DateTime now, (int From, int To) utc) =>
                $"{now.Date.AddHours(utc.From).ToLocalTime():HH:mm}-{now.Date.AddHours(utc.To).ToLocalTime():HH:mm}";

            var cheap = Portfolio.InWindow(now, Portfolio.CheapUtc);
            var dear = Portfolio.InWindow(now, Portfolio.DearUtc);
            var text = this.PluginText.F("portfolio.time", "Usually cheapest {0}, dearest {1} (your time).", Window(now, Portfolio.CheapUtc), Window(now, Portfolio.DearUtc));
            if (cheap) ImGui.TextColored(Up, $"{text} {this.PluginText.T("portfolio.time_cheap", "Good time to buy.")}");
            else if (dear) ImGui.TextColored(Orange, $"{text} {this.PluginText.T("portfolio.time_dear", "Better to wait.")}");
            else ImGui.TextUnformatted(text);
            ImGuiHelper.ToolTip(this.PluginText.T("portfolio.tip_time", "From hourly prices of four leagues. The difference is a few percent and only showed early in the league."));
        }

        private void DrawPortfolioTable(ExchangeState state, List<PortfolioRow> rows)
        {
            if (!ImGui.BeginTable("##portfolio", 10, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingFixedFit)) return;
            foreach (var title in new[]
                     {
                         "##star", this.PluginText.T("sell.col_item", "Item"), this.PluginText.T("sell.col_owned", "Owned"),
                         this.PluginText.T("portfolio.col_price", "Price"), this.PluginText.T("portfolio.col_24h", "24 hours"),
                         this.PluginText.T("portfolio.col_3d", "3 days"),
                         this.PluginText.T("portfolio.col_7d", "7 days"), this.PluginText.T("portfolio.col_trend", "Last week"),
                         this.PluginText.T("portfolio.col_past", "Past leagues"), "##mark",
                     })
            {
                ImGui.TableSetupColumn(title);
            }

            ImGui.TableHeadersRow();
            foreach (var row in rows)
            {
                var basic = RateStore.IsBase(row.Item.Name);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (row.Suggested) ImGui.TextColored(Gold, "*");
                ImGui.TableNextColumn();
                ImGui.PushStyleColor(ImGuiCol.Text, row.Suggested ? Gold : basic ? Dim : Vector4.One);
                if (ImGui.Selectable($"{row.Item.Name}##portfolio", false, ImGuiSelectableFlags.SpanAllColumns))
                {
                    ImGui.SetClipboardText(row.Item.Name);
                    this.portfolioCopied = row.Item.Name;
                    this.portfolioCopiedAt = DateTime.UtcNow;
                }

                ImGui.PopStyleColor();
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(this.PortfolioTooltip(row));
                ImGui.TableNextColumn();
                var owned = state.OwnedItems.TryGetValue(row.Item.Name, out var count) ? count : 0;
                ImGui.TextUnformatted(owned > 0 ? $"{owned:N0}" : string.Empty);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(this.Worth(row.Price * this.prices!.ChaosPerDivine));
                ImGui.TableNextColumn();
                DrawChange(row.Change1);
                ImGui.TableNextColumn();
                DrawChange(row.Change3);
                ImGui.TableNextColumn();
                DrawChange(row.Change7);
                ImGui.TableNextColumn();
                if (row.Chart.Length > 1)
                {
                    var size = new Vector2(80, ImGui.GetTextLineHeight());
                    ImGui.PlotLines($"##chart{row.Item.Name}", ref row.Chart[0], row.Chart.Length, 0, string.Empty, row.Chart.Min(), row.Chart.Max(), size);
                }

                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{Times(row.Past.Divine)} / {Times(row.Past.Chaos)}");
                ImGui.TableNextColumn();
                if (row.Mark != PortfolioMark.None)
                {
                    ImGui.TextColored(Orange, row.Mark switch
                    {
                        PortfolioMark.Crashing => this.PluginText.T("portfolio.crashing", "crashing"),
                        PortfolioMark.Thin => this.PluginText.T("portfolio.thin", "little trade"),
                        _ => this.PluginText.T("portfolio.expensive", "expensive"),
                    });
                }
                else if (row.Signal == PortfolioSignal.Dip)
                {
                    ImGui.TextColored(Up, this.PluginText.T("portfolio.dip", "dip"));
                }
                else if (row.Signal == PortfolioSignal.Jumped)
                {
                    ImGui.TextColored(Orange, this.PluginText.T("portfolio.jumped", "just jumped"));
                }
            }

            ImGui.EndTable();
        }

        private string PortfolioTooltip(PortfolioRow row)
        {
            var lines = new List<string> { this.PluginText.F("portfolio.tip_volume", "Traded per day: about {0} Div", Num(row.Volume)) };
            lines.Add(this.PluginText.T("portfolio.tip_past", "Value on league day 35 compared with day 5, against Divine / Chaos (x1 = no change):"));
            lines.AddRange(Portfolio.PastLeagues.Select((l, i) => $"  {l}: {Times(row.PastAll[i].Divine)} / {Times(row.PastAll[i].Chaos)}"));
            if (row.Mark == PortfolioMark.Expensive) lines.Add(this.PluginText.T("portfolio.tip_expensive", "One costs more than a third of your Divine, Chaos and Exalted."));
            if (row.Mark == PortfolioMark.None && row.Signal == PortfolioSignal.Dip) lines.Add(this.PluginText.T("portfolio.tip_dip", "Cheaper than 3 or 7 days ago against Divine or Chaos. In past leagues these items usually did better after such a drop."));
            if (row.Mark == PortfolioMark.None && row.Signal == PortfolioSignal.Jumped) lines.Add(this.PluginText.T("portfolio.tip_jumped", "Just went up a lot. In past leagues waiting for a drop usually worked better."));
            return string.Join("\n", lines);
        }

        private static string Times(double? ratio) => ratio is { } r ? $"x{r:0.0}" : "-";

        /// <summary>"+12 / -3%": against Divine / against Chaos.</summary>
        private static void DrawChange(Versus change)
        {
            static void One(double? value, string after)
            {
                var percent = Math.Round((value ?? 0) * 100);
                if (value == null) ImGui.TextDisabled($"-{after}");
                else ImGui.TextColored(percent > 0 ? Up : percent < 0 ? Down : Dim, $"{percent:+0;-0;0}{after}");
            }

            One(change.Divine, string.Empty);
            ImGui.SameLine(0, 4);
            ImGui.TextDisabled("/");
            ImGui.SameLine(0, 4);
            One(change.Chaos, "%%");
        }
    }
}
