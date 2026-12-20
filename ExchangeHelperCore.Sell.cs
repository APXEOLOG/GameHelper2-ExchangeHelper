// <copyright file="ExchangeHelperCore.Sell.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExchangeHelper
{
    using System.Numerics;
    using GameHelper.Plugin;
    using GameHelper.Utils;
    using ImGuiNET;

    /// <summary>
    ///     The sell list: what to sell next, which field to fill and with what. It only draws; the player does
    ///     every click and key press. The item name goes to the clipboard when its button is clicked or, if enabled, when
    ///     the item picker opens.
    /// </summary>
    public sealed partial class ExchangeHelperCore
    {
        private const uint NextColor = 0xFF40D0FF;
        private const uint DoneColor = 0xFF60E060;
        private static readonly Vector4 Gold = new(1f, 0.92f, 0.55f, 1f);
        private static readonly Vector4 Green = new(0.55f, 1f, 0.55f, 1f);
        private static readonly Vector4 Orange = new(1f, 0.6f, 0.4f, 1f);
        private static readonly string[] OrderTypes = { "Instant", "Undercut", "Before wall" };
        private static readonly TimeSpan OldPrices = TimeSpan.FromHours(3);

        private readonly SellTracker sell = new();
        private PriceCache? prices;
        private string lastPlaced = string.Empty;

        /// <summary>Name already copied for the open item picker, so it's copied once and not every frame.</summary>
        private string autoCopied = string.Empty;

        private void DrawSellSettings()
        {
            ImGui.Checkbox(this.PluginText.Label("settings.show_sell_list", "Offer the sell list (button next to the Currency Exchange)", "ShowSellList"), ref this.Settings.ShowSellList);
            ImGuiHelper.ToolTip(this.PluginText.T("settings.show_sell_list_tooltip", "Lists what you own by value, and highlights what to click and type to sell each item. You do every click yourself. Values come from the LootValue plugin's prices, so keep it enabled."));
            ImGui.Indent();
            ImGui.BeginDisabled(!this.Settings.ShowSellList);
            ImGui.Checkbox(this.PluginText.Label("settings.sell_auto_copy", "Copy the item name when the item picker opens", "SellAutoCopy"), ref this.Settings.SellAutoCopy);
            ImGuiHelper.ToolTip(this.PluginText.T("settings.sell_auto_copy_tooltip", "When the item picker opens while the sell list is open, the name to search for is put on the clipboard, so you can paste it into the search box. This replaces what you had copied."));
            if (ImGui.InputFloat(this.PluginText.Label("settings.sell_min", "Hide stacks worth less than (Exalted)", "SellMin"), ref this.Settings.SellMinExalted, 0, 0, "%.1f"))
            {
                this.Settings.SellMinExalted = Math.Max(0, this.Settings.SellMinExalted);
            }

            ImGuiHelper.ToolTip(this.PluginText.T("settings.sell_min_tooltip", "Leaves out items when everything you own of them is worth less than this many Exalted Orbs. 0 lists everything that has a price."));
            ImGui.SliderInt(this.PluginText.Label("settings.sell_warn", "Warn when an order pays less than the usual price by (%)", "SellWarn"), ref this.Settings.SellWarnPercent, 5, 90);
            ImGui.EndDisabled();
            ImGui.Unindent();
        }

        private void DrawSellList(ExchangeState state, DateTime now)
        {
            if (this.prices == null) return;
            var perExalted = this.prices.ChaosPerExalted;
            var items = SellList.Build(state.OwnedItems, this.prices.Chaos, this.Settings.SellMinExalted * perExalted, out var unpriced);
            var item = this.sell.Advance(items, state.HaveName);
            SellGuide? guide = null;
            var target = string.Empty;
            if (item != null)
            {
                target = SellList.Target(item.TotalChaos, this.prices.ChaosPerDivine, this.Settings.SellFor);
                var isCurrent = state.HaveName.Equals(item.Name, StringComparison.OrdinalIgnoreCase);
                var live = isCurrent && state.Book != null
                    ? this.Suggestions(state.Book, item.Owned).FirstOrDefault(s => s.Name == this.Settings.SellOrderType)
                    : null;
                guide = SellTracker.Guide(item, state.HaveName, state.WantName, state.HaveAmount, state.WantAmount, state.Book != null, live);
            }

            if (this.sell.DetectPlaced(item, guide, state.Orders, state.OwnedItems, now) is { } placed) this.lastPlaced = placed;
            if (item != null && guide != null) this.DrawHighlights(state, item, guide, target, now);
            this.DrawSellWindow(state, items, unpriced, item, guide, target, now);
        }

        private void DrawSellWindow(
            ExchangeState state,
            List<SellItem> items,
            List<string> unpriced,
            SellItem? item,
            SellGuide? guide,
            string target,
            DateTime now)
        {
            // Resizable, but it never reaches past the bottom of the screen, and leaves room for the portfolio below.
            var maxHeight = Math.Max(200, ImGui.GetIO().DisplaySize.Y - this.columnPos.Y - this.portfolioHeight - 8);
            ImGui.SetNextWindowPos(this.columnPos);
            ImGui.SetNextWindowSizeConstraints(new Vector2(320, 200), new Vector2(float.MaxValue, maxHeight));
            ImGui.SetNextWindowSize(new Vector2(480, 460), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowBgAlpha(0.9f);
            var visible = ImGui.Begin(this.PluginText.Title("sell.title", "Sell list", "ExchangeHelperSell"), ref this.sellOpen, ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav);
            this.EndColumnSlot();
            if (!visible)
            {
                ImGui.End();
                return;
            }

            this.DrawSellOptions();
            ImGui.Separator();
            if (!this.prices!.Ready)
            {
                ImGui.TextWrapped(this.PluginText.T("sell.no_prices", "No prices yet. Enable the LootValue plugin: the list uses the prices it downloads."));
            }
            else if (state.OwnedItems.Values.All(c => c == 0))
            {
                ImGui.TextWrapped(this.PluginText.T("sell.no_counts", "Click \"I Have\" once, so the game loads how many of each item you own."));
            }
            else if (item == null || guide == null)
            {
                ImGui.TextWrapped(this.PluginText.F("sell.finished", "Nothing left to sell. Stacks worth less than {0:0.#} Exalted are hidden (plugin settings).", this.Settings.SellMinExalted));
            }
            else
            {
                this.DrawCurrentItem(state, item, guide, target);
            }

            if (this.lastPlaced.Length > 0) ImGui.TextDisabled(this.PluginText.F("sell.placed", "Listed: {0}", this.lastPlaced));
            if (this.prices.Ready && now - this.prices.FetchedUtc > OldPrices)
            {
                ImGui.TextColored(Orange, this.PluginText.F("sell.old_prices", "Prices are {0:0} hours old.", (now - this.prices.FetchedUtc).TotalHours));
            }

            this.DrawSellTable(items);
            if (unpriced.Count > 0)
            {
                ImGui.TextDisabled(this.PluginText.F("sell.unpriced", "{0} owned items have no price", unpriced.Count));
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(string.Join("\n", unpriced.Select(n => $"{n} ({state.OwnedItems[n]:N0})")));
            }

            ImGui.End();
        }

        private void DrawSellOptions()
        {
            ImGui.SetNextItemWidth(110);
            if (ImGui.BeginCombo("##SellOrderType", this.Settings.SellOrderType))
            {
                foreach (var type in OrderTypes)
                {
                    if (ImGui.Selectable(type, type == this.Settings.SellOrderType)) this.Settings.SellOrderType = type;
                }

                ImGui.EndCombo();
            }

            ImGui.SameLine();
            ImGui.TextUnformatted(this.PluginText.T("sell.for", "for"));
            ImGui.SameLine();
            ImGui.SetNextItemWidth(100);
            var auto = this.PluginText.T("sell.auto", "Auto");
            if (ImGui.BeginCombo("##SellFor", this.Settings.SellFor.Length == 0 ? auto : Compare.Short(this.Settings.SellFor)))
            {
                if (ImGui.Selectable(auto, this.Settings.SellFor.Length == 0)) this.Settings.SellFor = string.Empty;
                foreach (var currency in RateStore.BaseCurrencies)
                {
                    if (ImGui.Selectable(Compare.Short(currency), currency == this.Settings.SellFor)) this.Settings.SellFor = currency;
                }

                ImGui.EndCombo();
            }

            ImGui.SameLine();
            if (ImGui.Button(this.PluginText.Label("sell.reset", "Start over", "SellReset")))
            {
                this.sell.Clear();
                this.lastPlaced = string.Empty;
            }
        }

        private void DrawCurrentItem(ExchangeState state, SellItem item, SellGuide guide, string target)
        {
            ImGui.TextColored(Gold, $"{item.Name} x{item.Owned:N0}");
            ImGui.SameLine();
            ImGui.TextDisabled($"~{this.Worth(item.TotalChaos)}");

            var text = guide.Step switch
            {
                SellStep.PickHave => this.PluginText.T("sell.step_have", "1. Click \"I Have\" and choose this item. Paste its name into the search (\"Copy name\" copies it)."),
                SellStep.PickWant => this.PluginText.F("sell.step_want", "2. Click \"I Want\" and choose {0}.", target),
                SellStep.WaitForBook => this.PluginText.T("sell.step_wait", "Waiting for the order book..."),
                SellStep.TypeAmounts => this.PluginText.F("sell.step_type", "3. Type {0:N0} into \"I Want\" and {1:N0} into \"I Have\".", guide.Order!.Want, guide.Order.Have),
                SellStep.PlaceOrder => this.PluginText.T("sell.step_place", "4. Both numbers match. Check them, then click Place Order."),
                _ => guide.Live is { Note.Length: > 0 } live
                    ? this.PluginText.F("sell.step_none_note", "No {0} order: {1}. Skip it or choose another order type.", this.Settings.SellOrderType, live.Note)
                    : this.PluginText.F("sell.step_none", "No {0} order is possible here. Skip it or choose another order type.", this.Settings.SellOrderType),
            };
            ImGui.PushStyleColor(ImGuiCol.Text, guide.Step == SellStep.PlaceOrder ? Green : guide.Step == SellStep.NoOrder ? Orange : Vector4.One);
            ImGui.TextWrapped(text);
            ImGui.PopStyleColor();

            if (guide.Order != null)
            {
                if (guide.Order.Ahead > 0) ImGui.TextDisabled(this.PluginText.F("sell.ahead", "{0:N0} ahead of you", guide.Order.Ahead));
                var share = SellList.PaysShare(guide.Order, item.UnitChaos, this.prices!.Chaos(state.WantName));
                if (share < 1 - (this.Settings.SellWarnPercent / 100.0))
                {
                    ImGui.TextColored(Orange, this.PluginText.F("sell.low", "Pays {0:0}% less than the usual price.", (1 - share.Value) * 100));
                }
            }

            if (ImGui.Button(this.PluginText.Label("sell.copy", "Copy name", "SellCopy"))) ImGui.SetClipboardText(item.Name);
            ImGui.SameLine();
            if (ImGui.Button(this.PluginText.Label("sell.skip", "Skip", "SellSkip"))) this.sell.Skip(item.Name);
            ImGui.SameLine();
            if (ImGui.Button(this.PluginText.Label("sell.done", "Mark as listed", "SellDone"))) this.sell.MarkDone(item.Name);
        }

        private void DrawSellTable(List<SellItem> items)
        {
            if (items.Count == 0) return;
            var size = new Vector2(0, -ImGui.GetTextLineHeightWithSpacing());
            if (!ImGui.BeginTable("##sell", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY, size)) return;
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn(this.PluginText.T("sell.col_item", "Item"), ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn(this.PluginText.T("sell.col_owned", "Owned"), ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn(this.PluginText.T("sell.col_worth", "Worth"), ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn("##status", ImGuiTableColumnFlags.WidthFixed, 60);
            ImGui.TableHeadersRow();
            foreach (var i in items)
            {
                var done = this.sell.IsDone(i.Name);
                var skipped = this.sell.IsSkipped(i.Name);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.PushStyleColor(ImGuiCol.Text, done || skipped ? new Vector4(0.55f, 0.55f, 0.55f, 1f) : Vector4.One);
                if (ImGui.Selectable($"{i.Name}##sell", i.Name == this.sell.Current, ImGuiSelectableFlags.SpanAllColumns)) this.sell.Select(i.Name);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{i.Owned:N0}");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(this.Worth(i.TotalChaos));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(done ? this.PluginText.T("sell.status_listed", "listed") : skipped ? this.PluginText.T("sell.status_skipped", "skipped") : string.Empty);
                ImGui.PopStyleColor();
            }

            ImGui.EndTable();
        }

        /// <summary>A Chaos value in the biggest currency it is worth at least one of: Divine, Chaos, else Exalted.</summary>
        private string Worth(double chaos)
        {
            var (divine, exalted) = (this.prices!.ChaosPerDivine, this.prices.ChaosPerExalted);
            return divine > 0 && chaos >= divine ? $"{Num(chaos / divine)} Div"
                : chaos >= 1 || exalted <= 0 ? $"{Num(chaos)} Chaos"
                : $"{Num(chaos / exalted)} Ex";
        }

        /// <summary>Frames the next thing to click or fill (yellow) and the fields that are right (green).</summary>
        private void DrawHighlights(ExchangeState state, SellItem item, SellGuide guide, string target, DateTime now)
        {
            var open = state.PickerSearch != IntPtr.Zero;
            if (!open) this.autoCopied = string.Empty;
            if (open)
            {
                var wanted = state.PickerForWant ? target : item.Name;
                if (this.Settings.SellAutoCopy && wanted != this.autoCopied && now - this.portfolioCopiedAt > KeepCopied)
                {
                    this.autoCopied = wanted;
                    ImGui.SetClipboardText(wanted);
                }

                var row = this.reader!.FindPickerRow(wanted, now);
                Frame(row != IntPtr.Zero ? row : state.PickerSearch, NextColor, row != IntPtr.Zero ? string.Empty : wanted);
                return;
            }

            switch (guide.Step)
            {
                case SellStep.PickHave:
                    Frame(state.HaveSelector, NextColor, item.Name);
                    break;
                case SellStep.PickWant:
                    Frame(state.WantSelector, NextColor, target);
                    break;
                case SellStep.TypeAmounts:
                case SellStep.PlaceOrder:
                    Frame(state.WantField, guide.WantOk ? DoneColor : NextColor, guide.WantOk ? string.Empty : guide.Order!.Want.ToString());
                    Frame(state.HaveField, guide.HaveOk ? DoneColor : NextColor, guide.HaveOk ? string.Empty : guide.Order!.Have.ToString());
                    if (guide.Step == SellStep.PlaceOrder) Frame(state.PlaceButton, DoneColor, string.Empty);
                    break;
            }
        }

        /// <summary>Draws a frame around a game element, with a label above it.</summary>
        private static void Frame(IntPtr element, uint color, string label)
        {
            if (element == IntPtr.Zero || !PluginUiElementReflection.TryGetAbsoluteRect(element, out var pos, out var size)) return;
            var draw = ImGui.GetBackgroundDrawList();
            draw.AddRect(pos - new Vector2(3, 3), pos + size + new Vector2(3, 3), color, 4f, ImDrawFlags.None, 3f);
            if (label.Length == 0) return;
            var text = ImGui.CalcTextSize(label);
            var at = new Vector2(pos.X, pos.Y - text.Y - 8);
            draw.AddRectFilled(at - new Vector2(4, 2), at + text + new Vector2(4, 2), 0xE0000000, 3f);
            draw.AddText(at, color, label);
        }
    }
}
