// <copyright file="ExchangeReader.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExchangeHelper
{
    using System.Globalization;
    using System.Numerics;
    using System.Text.RegularExpressions;
    using GameHelper;
    using GameHelper.Plugin;
    using GameHelper.RemoteObjects.UiElement;
    using GameOffsets.Natives;
    using GameOffsets.Objects.UiElement;

    /// <summary>What the plugin knows about the open Currency Exchange window this frame.</summary>
    internal sealed class ExchangeState
    {
        public IntPtr Panel;
        public string WantName = string.Empty;
        public string HaveName = string.Empty;
        public int WantAmount;
        public int HaveAmount;
        public OrderBook? Book;
        public int? Owned;
        public Vector2 PanelPos;
        public Vector2 PanelSize;
        public Vector2 HaveLabelPos;
        public Vector2 HaveLabelSize;
        public bool HaveLabelRect;
    }

    /// <summary>
    ///     Read-only access to the Currency Exchange window. Child indexes are from PoE2 1.0 (Dec 2026):
    ///     [6] "I Want" label, [7][0] wanted item name, [5] wanted amount, [9] "I Have" label,
    ///     [10][0] offered item name, [8] offered amount, [12] order ratio, [14] Market Ratio text,
    ///     [21] item picker. The window itself moves between top-level indexes, so it is found by shape.
    ///     The order book lives in the window object: two std::vectors 0x18 apart (Available, then
    ///     Competing) of 16-byte rows (u16 give, u16 get, 4 unused bytes, i32 count, 4 unused bytes); the last
    ///     row of each is the (0, 0, count) "and beyond" tail. 0x40 after the first vector sit two u16 with the
    ///     market rate (wanted, offered), which equals the Market Ratio text; calibration finds the offset
    ///     where all of that holds.
    /// </summary>
    internal sealed class ExchangeReader
    {
        private const int RowSize = 16;
        private const int CalibrationScanBytes = 0x1000;
        private static readonly Regex MarketNumbers = new(@"\{([\d.,]+)\}\s*:\s*<[^>]*>\{([\d.,]+)\}", RegexOptions.Compiled);
        private static readonly TimeSpan PanelSearchInterval = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan CalibrationInterval = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan OwnedRefreshInterval = TimeSpan.FromSeconds(3);

        private readonly ExchangeHelperSettings settings;
        private IntPtr panel;
        private DateTime nextPanelSearch = DateTime.MinValue;
        private DateTime nextCalibration = DateTime.MinValue;
        private DateTime nextOwnedRefresh = DateTime.MinValue;
        private Dictionary<string, int> owned = new(StringComparer.OrdinalIgnoreCase);
        private string ownedForHaveName = string.Empty;

        public ExchangeReader(ExchangeHelperSettings settings)
        {
            this.settings = settings;
        }

        /// <summary>Gets a short status for the settings window.</summary>
        public string Status { get; private set; } = "Currency Exchange not open";

        public void Reset()
        {
            this.panel = IntPtr.Zero;
            this.owned.Clear();
            this.ownedForHaveName = string.Empty;
            this.nextPanelSearch = this.nextCalibration = this.nextOwnedRefresh = DateTime.MinValue;
        }

        /// <summary>Reads the open exchange window, or returns null when it isn't open.</summary>
        public ExchangeState? Read()
        {
            var now = DateTime.UtcNow;
            if (!this.IsPanel(this.panel))
            {
                this.panel = IntPtr.Zero;
                if (now < this.nextPanelSearch) return null;
                this.nextPanelSearch = now + PanelSearchInterval;
                this.panel = this.FindPanel();
                if (this.panel == IntPtr.Zero)
                {
                    this.Status = "Currency Exchange not open";
                    return null;
                }
            }

            var kids = Children(this.panel);
            var state = new ExchangeState
            {
                Panel = this.panel,
                WantName = FirstLine(Label(Child(kids, 7, 0))),
                HaveName = FirstLine(Label(Child(kids, 10, 0))),
                WantAmount = ParseInt(Label(At(kids, 5))),
                HaveAmount = ParseInt(Label(At(kids, 8))),
            };
            PluginUiElementReflection.TryGetAbsoluteRect(this.panel, out state.PanelPos, out state.PanelSize);
            state.HaveLabelRect = PluginUiElementReflection.TryGetAbsoluteRect(At(kids, 9), out state.HaveLabelPos, out state.HaveLabelSize);
            state.Book = this.ReadBook(this.panel, Label(At(kids, 14)), now);
            state.Owned = this.ReadOwned(kids, state.HaveName, now);
            this.Status = state.Book == null
                ? "Currency Exchange open; order book not located yet (select an item pair)"
                : $"Order book at window +0x{this.settings.BookOffset:X}";
            return state;
        }

        private static IntPtr[] Children(IntPtr address) =>
            Mem.TryRead<UiElementBaseOffset>(address, out var o) ? Mem.ReadPtrVector(o.ChildrensPtr) : Array.Empty<IntPtr>();

        private static bool IsVisible(IntPtr address) =>
            address != IntPtr.Zero && Mem.TryRead<UiElementBaseOffset>(address, out var o) && UiElementBaseFuncs.IsVisibleChecker(o.Flags);

        private static IntPtr At(IntPtr[] kids, int index) => index >= 0 && index < kids.Length ? kids[index] : IntPtr.Zero;

        private static IntPtr Child(IntPtr[] kids, int index, int sub) => At(Children(At(kids, index)), sub);

        private static string Label(IntPtr address) => address == IntPtr.Zero ? string.Empty : UiElementBase.ReadLabelText(address);

        private static string FirstLine(string s) => s.Split('\n')[0].Trim();

        private static int ParseInt(string s)
        {
            var digits = new string(s.Where(char.IsDigit).ToArray());
            return digits.Length is > 0 and <= 9 ? int.Parse(digits, CultureInfo.InvariantCulture) : 0;
        }

        /// <summary>Shape check that doesn't depend on the game language.</summary>
        private bool IsPanel(IntPtr address)
        {
            if (!IsVisible(address)) return false;
            var kids = Children(address);
            if (kids.Length < 20) return false;
            return Label(At(kids, 6)).Trim().Length > 0 && Label(At(kids, 9)).Trim().Length > 0 &&
                   Children(At(kids, 7)).Length > 0 && Children(At(kids, 10)).Length > 0;
        }

        private IntPtr FindPanel()
        {
            var gameUi = Core.States.InGameStateObject.GameUi.Address;
            foreach (var top in Children(gameUi))
            {
                if (this.IsPanel(top)) return top;
            }

            return IntPtr.Zero;
        }

        private OrderBook? ReadBook(IntPtr panelAddress, string marketText, DateTime now)
        {
            var expected = ParseMarket(marketText);
            if (this.settings.BookOffset > 0 &&
                TryReadBookAt(panelAddress, this.settings.BookOffset, out var book) &&
                Matches(book, expected))
            {
                return book;
            }

            // Calibrate only against a visible market ratio, so a random match can't be confirmed.
            if (now < this.nextCalibration || expected is null) return null;
            this.nextCalibration = now + CalibrationInterval;
            var bytes = Mem.ReadArray<byte>(panelAddress, CalibrationScanBytes);
            for (var off = 0; off + 0x30 <= bytes.Length; off += 8)
            {
                var first = BitConverter.ToInt64(bytes, off);
                var last = BitConverter.ToInt64(bytes, off + 8);
                var span = last - first;
                if (first <= 0x10000 || span <= 0 || span % RowSize != 0 || span > RowSize * 64) continue;
                if (TryReadBookAt(panelAddress, off, out book) && Matches(book, expected))
                {
                    this.settings.BookOffset = off;
                    return book;
                }
            }

            return null;
        }

        /// <summary>Parses the Market Ratio text ("{1} : {8.40}") as my items per wanted item.</summary>
        private static double? ParseMarket(string text)
        {
            var m = MarketNumbers.Match(text);
            if (!m.Success) return null;
            if (!double.TryParse(m.Groups[1].Value.Replace(",", string.Empty), NumberStyles.Float, CultureInfo.InvariantCulture, out var want) ||
                !double.TryParse(m.Groups[2].Value.Replace(",", string.Empty), NumberStyles.Float, CultureInfo.InvariantCulture, out var have) ||
                want <= 0)
            {
                return null;
            }

            return have / want;
        }

        /// <summary>The stored market rate must equal the Market Ratio text (the game rounds it to 2 decimals).</summary>
        private static bool Matches(OrderBook book, double? expected)
        {
            if (expected is null) return true;
            return book.MarketRate is { } rate && Math.Abs(rate - expected.Value) <= Math.Max(0.006, expected.Value * 0.006);
        }

        private static bool TryReadBookAt(IntPtr panelAddress, int offset, out OrderBook book)
        {
            book = new OrderBook();
            if (!Mem.TryRead<StdVector>(panelAddress + offset, out var available) ||
                !Mem.TryRead<StdVector>(panelAddress + offset + 0x18, out var competing))
            {
                return false;
            }

            if (!TryReadRows(available, availableSide: true, book.Available) ||
                !TryReadRows(competing, availableSide: false, book.Competing))
            {
                return false;
            }

            if (Mem.TryRead<uint>(panelAddress + offset + 0x40, out var packed))
            {
                var want = packed & 0xFFFF;
                var have = packed >> 16;
                book.MarketRate = want > 0 && have > 0 ? (double)have / want : null;
            }

            return true;
        }

        /// <summary>
        ///     Reads one side. Available rows are the buyer's (give = wanted item, get = my item);
        ///     Competing rows are other sellers' (give = my item, get = wanted item).
        /// </summary>
        private static bool TryReadRows(StdVector vector, bool availableSide, List<BookRow> rows)
        {
            var span = vector.Last.ToInt64() - vector.First.ToInt64();
            if (vector.First == IntPtr.Zero || span <= 0 || span % RowSize != 0 || span > RowSize * 64) return false;
            var bytes = Mem.ReadArray<byte>(vector.First, (int)span);
            if (bytes.Length != span) return false;
            for (var i = 0; i < bytes.Length; i += RowSize)
            {
                var give = BitConverter.ToUInt16(bytes, i);
                var get = BitConverter.ToUInt16(bytes, i + 2);
                var count = BitConverter.ToInt32(bytes, i + 8);
                var isLast = i + RowSize == bytes.Length;
                if (count < 0) return false;
                if (give == 0 && get == 0)
                {
                    if (!isLast) return false;
                    rows.Add(new BookRow(double.NaN, count, true));
                    continue;
                }

                if (give == 0 || get == 0) return false;
                rows.Add(new BookRow(availableSide ? (double)get / give : (double)give / get, count, false));
            }

            // Every list we have seen ends with the tail row; requiring it keeps random memory out.
            return rows.Count > 0 && rows[^1].IsTail;
        }

        /// <summary>Owned counts come from the (usually hidden) item picker, which keeps them after closing.</summary>
        private int? ReadOwned(IntPtr[] panelKids, string haveName, DateTime now)
        {
            if (haveName.Length == 0) return null;
            if (now >= this.nextOwnedRefresh || (!this.owned.ContainsKey(haveName) && haveName != this.ownedForHaveName))
            {
                this.nextOwnedRefresh = now + OwnedRefreshInterval;
                this.ownedForHaveName = haveName;
                var fresh = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var kid in panelKids)
                {
                    var list = Child(Children(kid), 6, 1);
                    if (list == IntPtr.Zero) continue;
                    foreach (var category in Children(list))
                    {
                        foreach (var group in Children(category))
                        {
                            var rows = Children(group);
                            for (var r = 1; r < rows.Length; r++)
                            {
                                var cells = Children(rows[r]);
                                if (cells.Length < 2) continue;
                                var name = FirstLine(Label(cells[0]));
                                if (name.Length == 0) continue;
                                var amount = ParseInt(Label(At(Children(cells[1]), 0)));
                                if (!fresh.TryGetValue(name, out var existing) || amount > existing) fresh[name] = amount;
                            }
                        }
                    }

                    if (fresh.Count > 0) break;
                }

                if (fresh.Count > 0) this.owned = fresh;
            }

            return this.owned.TryGetValue(haveName, out var count) ? count : null;
        }
    }
}
