// <copyright file="ExchangeHelperCore.Windows.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExchangeHelper
{
    using System.Numerics;
    using System.Runtime.InteropServices;
    using GameHelper;
    using ImGuiNET;

    /// <summary>
    ///     The buttons next to the exchange. Every time the exchange opens, its windows start as buttons; a
    ///     click opens the window (and turns on what it does), closing the window brings the button back.
    /// </summary>
    public sealed partial class ExchangeHelperCore
    {
        /// <summary>The exchange must be gone this long to count as closed, so a missed read doesn't close the windows.</summary>
        private static readonly TimeSpan ClosedAfter = TimeSpan.FromSeconds(1.5);

        private const float ColumnGap = 4;

        /// <summary>Where the next button or window of the column goes.</summary>
        private Vector2 columnPos;
        private DateTime exchangeSeen = DateTime.MinValue;
        private bool pricesOpen;
        private bool sellOpen;
        private bool portfolioOpen;

        /// <summary>Height the portfolio needed in the last frame. The sell list above it leaves that much free.</summary>
        private float portfolioHeight;

        /// <summary>The overlay counts too: clicking one of its windows takes the focus from the game.</summary>
        private static bool IsGameOrOverlayFocused()
        {
            if (Core.Process.Foreground) return true;
            _ = GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
            return pid == (uint)Environment.ProcessId;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        /// <summary>Back to buttons when the exchange was just opened.</summary>
        private void MinimizeOnOpen(DateTime now)
        {
            if (now - this.exchangeSeen > ClosedAfter) this.pricesOpen = this.sellOpen = this.portfolioOpen = this.tradesOpen = false;
            this.exchangeSeen = now;
        }

        /// <summary>
        ///     Draws the column next to the exchange: each feature is a button or its open window, and the next one
        ///     sits right below it.
        /// </summary>
        private void DrawColumn(ExchangeState state, DateTime now)
        {
            // The open item picker reaches past the exchange's right edge (PickerRight is 0 while it's closed).
            var right = Math.Max(state.PanelPos.X + state.PanelSize.X, state.PickerRight);
            this.columnPos = new Vector2(
                right + this.Settings.PanelOffsetX,
                state.PanelPos.Y + this.Settings.PanelOffsetY);
            var prices = this.PluginText.T("prices.title", "Exchange");
            var sellList = this.PluginText.T("sell.title", "Sell list");
            var portfolioTitle = this.PluginText.T("portfolio.title", "Portfolio");
            var width = new[] { prices, sellList, portfolioTitle }.Max(t => ImGui.CalcTextSize(t).X) + (ImGui.GetStyle().FramePadding.X * 2) + 12;
            if (this.Settings.ShowSuggestions)
            {
                if (this.pricesOpen) this.DrawPanel(state);
                else if (this.ColumnButton(prices, "Prices", width)) this.pricesOpen = true;
            }

            if (this.Settings.ShowSellList)
            {
                if (this.sellOpen) this.DrawSellList(state, now);
                else if (this.ColumnButton(sellList, "Sell", width)) this.sellOpen = true;
            }

            this.portfolioHeight = 0;
            if (this.Settings.ShowPortfolio)
            {
                if (this.tradesOpen) this.DrawTrades(state, this.columnPos, now);
                if (this.portfolioOpen)
                {
                    this.DrawPortfolio(state, now);
                }
                else
                {
                    var top = this.columnPos.Y;
                    if (this.ColumnButton(portfolioTitle, "Portfolio", width)) this.portfolioOpen = true;
                    this.portfolioHeight = this.columnPos.Y - top;
                }
            }
        }

        /// <summary>Moves the column down past the current window. Call right after its Begin.</summary>
        private void EndColumnSlot() => this.columnPos.Y += ImGui.GetWindowHeight() + ColumnGap;

        private bool ColumnButton(string text, string id, float width)
        {
            ImGui.SetNextWindowPos(this.columnPos);
            ImGui.SetNextWindowBgAlpha(0.88f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing |
                                           ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoMove;
            var clicked = false;
            if (ImGui.Begin($"##ExchangeHelperOpen{id}", flags)) clicked = ImGui.Button($"{text}##Open{id}", new Vector2(width, 0));
            this.EndColumnSlot();
            ImGui.End();
            return clicked;
        }
    }
}
