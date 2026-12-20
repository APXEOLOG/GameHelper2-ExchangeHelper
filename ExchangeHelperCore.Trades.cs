// <copyright file="ExchangeHelperCore.Trades.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExchangeHelper
{
    using System.Globalization;
    using System.Numerics;
    using GameHelper.Utils;
    using ImGuiNET;

    /// <summary>The "My trades" window: purchases the player wrote down, and how they did since.</summary>
    public sealed partial class ExchangeHelperCore
    {
        private const string TradeTimeFormat = "yyyy-MM-dd HH:mm";
        private static readonly TimeSpan ConfirmRemove = TimeSpan.FromSeconds(4);

        private TradeBook? trades;
        private bool tradesOpen;
        private string newItem = string.Empty;
        private int newCount;
        private int newPaid;
        private string newCurrency = Portfolio.Chaos;

        /// <summary>Local time; empty = now.</summary>
        private string newTime = string.Empty;
        private string tradeError = string.Empty;
        private Trade? removing;
        private DateTime removingSince = DateTime.MinValue;

        /// <summary>The order the form was filled from; null when typed in.</summary>
        private string? newOrder;
        private readonly BuyInbox buys = new();

        private string TradesPathname => Path.Join(this.DllDirectory, "config", "trades.json");

        /// <summary>The league's prices (null while there are none), downloading new ones when needed.</summary>
        private PortfolioData.Snapshot? PortfolioPrices(string league, DateTime now)
        {
            if (this.portfolio == null || league.Length == 0) return null;

            // Items with trades are loaded back to the first one, for the chart.
            var since = this.trades?.Trades.Where(t => t.League == league).GroupBy(t => t.Item).ToDictionary(g => g.Key, g => g.Min(t => t.TimeUtc));
            this.portfolio.Refresh(league, TimeSpan.FromHours(Math.Clamp(this.Settings.PortfolioUpdateHours, 1, 24)), now, since);
            var data = this.portfolio.For(league);
            if (data != null) this.trades?.Settle(league, data.Series);
            return data;
        }

        private void DrawTrades(ExchangeState state, Vector2 portfolioPos, DateTime now)
        {
            ImGui.SetNextWindowPos(portfolioPos + new Vector2(40, 60), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowBgAlpha(0.95f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoNav;
            if (ImGui.Begin(this.PluginText.Title("trades.title", "My trades", "ExchangeHelperTrades"), ref this.tradesOpen, flags)) this.DrawTradesContent(state, now);
            ImGui.End();
        }

        private void DrawTradesContent(ExchangeState state, DateTime now)
        {
            var league = this.prices?.League ?? string.Empty;
            var data = this.PortfolioPrices(league, now);
            if (data == null || this.trades == null)
            {
                ImGui.TextUnformatted(this.PluginText.T("trades.no_prices", "No prices yet. The Portfolio window says why."));
                return;
            }

            var chaosPerDivine = this.prices!.ChaosPerDivine;
            var results = this.trades.Trades.Where(t => t.League == league).OrderByDescending(t => t.TimeUtc)
                .Select(t => TradeMath.Result(t, data.Series, name => chaosPerDivine > 0 ? this.prices.Chaos(name) / chaosPerDivine : null)).ToList();
            if (results.Count == 0) ImGui.TextUnformatted(this.PluginText.T("trades.empty", "Write down what you bought to see how it does over time."));
            else this.DrawTradesTable(results, data, now);

            ImGui.Separator();
            this.DrawCompletedBuys(league, data);
            this.DrawTradeForm(state, league, data, now);
            if (this.trades.Error.Length > 0) ImGui.TextColored(Orange, this.PluginText.F("trades.save_failed", "Could not save your trades: {0}", this.trades.Error));
        }

        private void DrawTradesTable(List<TradeResult> results, PortfolioData.Snapshot data, DateTime now)
        {
            if (ImGui.BeginTable("##trades", 8, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingFixedFit))
            {
                foreach (var title in new[]
                         {
                             this.PluginText.T("trades.col_bought", "Bought"), this.PluginText.T("sell.col_item", "Item"),
                             this.PluginText.T("trades.col_paid", "Paid"), this.PluginText.T("trades.col_each", "Each"),
                             this.PluginText.T("trades.col_worth", "Worth now"), this.PluginText.T("trades.col_gain", "Gain"),
                             this.PluginText.T("trades.col_chart", "Since then"), "##remove",
                         })
                {
                    ImGui.TableSetupColumn(title);
                }

                ImGui.TableHeadersRow();
                for (var i = 0; i < results.Count; i++) this.DrawTradeRow(results[i], i, data, now);
                if (results.Count > 1 && TradeMath.Total(results) is { } total)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(this.PluginText.T("trades.total", "Total"));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"{Num(total.Trade.PaidDivine)} Div");
                    ImGui.TableNextColumn();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"{Num(total.WorthDivine ?? 0)} Div");
                    ImGui.TableNextColumn();
                    DrawChange(total.Change);
                }

                ImGui.EndTable();
            }

            ImGui.TextDisabled(this.PluginText.T("trades.both", "Gain = compared with keeping the same value in Divine / in Chaos. Selling costs aren't included."));
        }

        private void DrawTradeRow(TradeResult result, int row, PortfolioData.Snapshot data, DateTime now)
        {
            var trade = result.Trade;
            ImGui.PushID(row);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(trade.TimeUtc.ToLocalTime().ToString("dd MMM HH:mm", CultureInfo.CurrentCulture));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{trade.Count:N0} x {trade.Item}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{Num(trade.Paid)} {Compare.Short(trade.Currency)}");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(this.PluginText.F("trades.tip_paid", "Worth {0} Div or {1} Chaos back then.", Num(trade.PaidDivine), Num(trade.PaidChaos)));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(Num(trade.Paid / trade.Count));
            ImGui.TableNextColumn();
            if (result.WorthDivine is { } divine && result.WorthChaos is { } chaos)
            {
                // In the currency that was paid when possible, so it compares with the "Paid" column.
                ImGui.TextUnformatted(trade.Currency == Portfolio.Chaos ? $"{Num(chaos)} Chaos"
                    : trade.Currency == Portfolio.Divine ? $"{Num(divine)} Div"
                    : this.Worth(chaos));
                if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{Num(divine)} Div\n{Num(chaos)} Chaos");
            }
            else
            {
                ImGui.TextDisabled("-");
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(this.PluginText.T("trades.tip_no_price", "No price for this item right now."));
            }

            ImGui.TableNextColumn();
            DrawChange(result.Change);
            ImGui.TableNextColumn();
            var chart = TradeMath.Chart(trade, data.Series);
            if (chart.Length > 1)
            {
                ImGui.PlotLines("##since", ref chart[0], chart.Length, 0, string.Empty, chart.Min(), chart.Max(), new Vector2(80, ImGui.GetTextLineHeight()));
            }

            ImGui.TableNextColumn();
            var asking = this.removing == trade && now - this.removingSince < ConfirmRemove;
            if (ImGui.SmallButton($"{(asking ? this.PluginText.T("trades.sure", "Sure?") : this.PluginText.T("trades.remove", "Remove"))}##remove"))
            {
                if (asking) this.trades!.Remove(trade);
                (this.removing, this.removingSince) = asking ? (null, now) : (trade, now);
            }

            ImGui.PopID();
        }

        /// <summary>Completed purchases from the order cards, to add with one click.</summary>
        private void DrawCompletedBuys(string league, PortfolioData.Snapshot data)
        {
            var pending = this.buys.Pending(this.trades!.Trades);
            if (pending.Count == 0) return;
            ImGui.TextUnformatted(this.PluginText.T("trades.completed", "Completed purchases"));
            ImGuiHelper.ToolTip(this.PluginText.T("trades.tip_completed", "From the order cards below the exchange: what you really got and paid. The time is when you placed the order."));
            foreach (var buy in pending)
            {
                ImGui.PushID(buy.Key);

                // Anything doubtful goes into the form to be checked first.
                var sure = buy.Exact && buy.Item.Length > 0;
                if (ImGui.SmallButton(sure ? this.PluginText.T("trades.add", "Add") : this.PluginText.T("trades.check", "Check")))
                {
                    var trade = new Trade { League = league, Item = buy.Item, Count = buy.Count, Paid = buy.Paid, Currency = buy.Currency, TimeUtc = buy.TimeUtc, Order = buy.Key };
                    if (sure && TradeMath.Value(trade, data.Series))
                    {
                        this.trades.Add(trade);
                    }
                    else
                    {
                        (this.newItem, this.newCount, this.newPaid, this.newCurrency, this.newOrder) = (buy.Item, buy.Count, buy.Paid, buy.Currency, buy.Key);
                        this.newTime = buy.TimeUtc.ToLocalTime().ToString(TradeTimeFormat, CultureInfo.InvariantCulture);
                        this.tradeError = sure
                            ? this.PluginText.T("trades.err_prices", "No currency prices for that time.")
                            : this.PluginText.T("trades.check_numbers", "Check these, then click Add.");
                    }
                }

                ImGui.SameLine();
                if (ImGui.SmallButton(this.PluginText.T("trades.skip", "Skip"))) this.buys.Skip(buy);
                ImGui.SameLine();
                var name = buy.Item.Length > 0 ? buy.Item : this.PluginText.T("trades.unknown", "unknown item");
                ImGui.TextUnformatted(this.PluginText.F(
                    "trades.completed_row",
                    "{0:N0} x {1} for {2:N0} {3}, {4}",
                    buy.Count,
                    name,
                    buy.Paid,
                    Compare.Short(buy.Currency),
                    buy.TimeUtc.ToLocalTime().ToString("dd MMM HH:mm", CultureInfo.CurrentCulture)));
                ImGui.PopID();
            }

            ImGui.Separator();
        }

        private void DrawTradeForm(ExchangeState state, string league, PortfolioData.Snapshot data, DateTime now)
        {
            ImGui.TextUnformatted(this.PluginText.T("trades.add_title", "Add a purchase"));
            ImGui.SetNextItemWidth(70);
            ImGui.InputInt("##TradeCount", ref this.newCount, 0);
            ImGui.SameLine();
            ImGui.TextUnformatted("x");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(230);
            if (ImGui.BeginCombo("##TradeItem", this.newItem.Length == 0 ? this.PluginText.T("trades.choose", "Choose an item") : this.newItem, ImGuiComboFlags.HeightLarge))
            {
                foreach (var name in Portfolio.Candidates.Select(c => c.Name)) this.TradeItemChoice(name);
                ImGui.Separator();
                foreach (var name in state.OwnedItems.Where(o => o.Value > 0).Select(o => o.Key).Where(n => Portfolio.Candidates.All(c => c.Name != n)).Order(StringComparer.Ordinal))
                {
                    this.TradeItemChoice(name);
                }

                ImGui.EndCombo();
            }

            ImGui.SameLine();
            ImGui.TextUnformatted(this.PluginText.T("trades.for", "for"));
            ImGui.SameLine();
            ImGui.SetNextItemWidth(80);
            ImGui.InputInt("##TradePaid", ref this.newPaid, 0);
            ImGuiHelper.ToolTip(this.PluginText.T("trades.tip_total", "What you paid in total, not for one."));
            ImGui.SameLine();
            ImGui.SetNextItemWidth(90);
            if (ImGui.BeginCombo("##TradeCurrency", Compare.Short(this.newCurrency)))
            {
                foreach (var currency in RateStore.BaseCurrencies)
                {
                    if (ImGui.Selectable(Compare.Short(currency), currency == this.newCurrency)) this.newCurrency = currency;
                }

                ImGui.EndCombo();
            }

            ImGui.SetNextItemWidth(150);
            ImGui.InputTextWithHint("##TradeTime", DateTime.Now.ToString(TradeTimeFormat, CultureInfo.InvariantCulture), ref this.newTime, 32);
            ImGuiHelper.ToolTip(this.PluginText.T("trades.tip_time", "When you bought it, in your own time, like 2026-12-20 18:30. Leave empty for now."));
            ImGui.SameLine();
            if (ImGui.Button(this.PluginText.Label("trades.add", "Add", "TradeAdd"))) this.AddTrade(league, data, now);
            if (this.tradeError.Length > 0)
            {
                ImGui.SameLine();
                ImGui.TextColored(Orange, this.tradeError);
            }
        }

        private void TradeItemChoice(string name)
        {
            if (ImGui.Selectable(name, name == this.newItem)) this.newItem = name;
        }

        private void AddTrade(string league, PortfolioData.Snapshot data, DateTime now)
        {
            var time = now;
            if (this.newItem.Length == 0 || this.newCount <= 0 || this.newPaid <= 0)
            {
                this.tradeError = this.PluginText.T("trades.err_fields", "Choose an item and enter both numbers.");
                return;
            }

            if (this.newTime.Trim().Length > 0)
            {
                if (!DateTime.TryParseExact(this.newTime.Trim(), TradeTimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out time))
                {
                    this.tradeError = this.PluginText.T("trades.err_time", "Write the time like 2026-12-20 18:30.");
                    return;
                }

                if (time > now)
                {
                    this.tradeError = this.PluginText.T("trades.err_future", "That time is in the future.");
                    return;
                }
            }

            var trade = new Trade { League = league, Item = this.newItem, Count = this.newCount, Paid = this.newPaid, Currency = this.newCurrency, TimeUtc = time, Order = this.newOrder };
            if (!TradeMath.Value(trade, data.Series))
            {
                this.tradeError = this.PluginText.T("trades.err_prices", "No currency prices for that time.");
                return;
            }

            this.trades!.Add(trade);
            this.newOrder = null;
            (this.newItem, this.newCount, this.newPaid, this.newTime, this.tradeError) = (string.Empty, 0, 0, string.Empty, string.Empty);
        }
    }
}
