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

        /// <summary>Owned count per item, from the item picker (all 0 until it was opened once this game session).</summary>
        public IReadOnlyDictionary<string, int> OwnedItems = new Dictionary<string, int>();

        /// <summary>First number of the "3/10" text; -1 when it can't be read.</summary>
        public int Orders = -1;

        /// <summary>Purchases on the order cards that say "Order Completed".</summary>
        public IReadOnlyList<CompletedBuy> CompletedBuys = Array.Empty<CompletedBuy>();

        // Elements to highlight (zero when missing).
        public IntPtr WantSelector;
        public IntPtr HaveSelector;
        public IntPtr WantField;
        public IntPtr HaveField;
        public IntPtr PlaceButton;

        /// <summary>The item picker's search box, set only while the picker is open.</summary>
        public IntPtr PickerSearch;

        /// <summary>The open picker chooses the wanted item (its title equals the "I Want" label).</summary>
        public bool PickerForWant;

        /// <summary>The book was found, but not which side is which (Market Ratio near 1 : 1 and no downloaded price).</summary>
        public bool BookUndecided;

        /// <summary>Right edge of the open item picker; 0 while it's closed.</summary>
        public float PickerRight;
    }

    /// <summary>
    ///     Read-only access to the Currency Exchange window. Child indexes are from PoE2 1.0 (Dec 2026):
    ///     [6] "I Want" label, [7][0] wanted item name, [5] wanted amount, [9] "I Have" label,
    ///     [10][0] offered item name, [8] offered amount, [12] order ratio, [14] Market Ratio text,
    ///     [16] Place Order button, [18] order count ("3/10"), [21] item picker ([3] title, same text as the side's label; [4] search box). The window itself moves between top-level indexes, so it is found by shape.
    ///     The order book lives in the window object: two std::vectors 0x18 apart (Available, then
    ///     Competing) of 16-byte rows (u16 give, u16 get, 4 unused bytes, i32 count, 4 unused bytes); the last
    ///     row of each is the (0, 0, count) "and beyond" tail. 0x40 after the first vector sit two u16 with the
    ///     market rate. Which list holds the buyers depends on the item pair; see TryReadBookAt.
    /// </summary>
    internal sealed class ExchangeReader
    {
        private const int RowSize = 16;

        /// <summary>Rows shown per side before the "and beyond" tail.</summary>
        private const int VisibleRows = 5;
        private const int CalibrationScanBytes = 0x1000;

        private static readonly Regex MarketNumbers = new(@"\{([\d.,]+)\}\s*:\s*<[^>]*>\{([\d.,]+)\}", RegexOptions.Compiled);
        private static readonly TimeSpan PanelSearchInterval = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan CalibrationInterval = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan OwnedRefreshInterval = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan OwnedRefreshWhileOpen = TimeSpan.FromSeconds(1);

        private readonly ExchangeHelperSettings settings;
        private IntPtr panel;
        private DateTime nextPanelSearch = DateTime.MinValue;
        private DateTime nextCalibration = DateTime.MinValue;
        private DateTime nextOwnedRefresh = DateTime.MinValue;
        private static readonly TimeSpan PickerRefreshInterval = TimeSpan.FromMilliseconds(250);

        /// <summary>The picker rows aren't scroll-corrected, so a row is only pointed at when the search leaves few of them.</summary>
        private const int MaxFilteredRows = 12;

        private readonly List<(string Name, IntPtr Row, IntPtr NameLabel, IntPtr Count)> pickerRows = new();
        private Dictionary<string, int> owned = new(StringComparer.OrdinalIgnoreCase);
        private DateTime nextPickerRefresh = DateTime.MinValue;
        private string pickerRowFor = string.Empty;
        private IntPtr pickerRow;
        private IntPtr pickerList;
        private (bool Open, bool ForWant) pickerMode;

        private readonly Func<string, double?> price;
        private static readonly TimeSpan CardsInterval = TimeSpan.FromSeconds(1);

        /// <summary>Where in an order card's UI element the order is looked for (0x3B0-0x3F0 on 1.0.0c).</summary>
        private const int CardScanStart = 0x300;
        private const int CardScanBytes = 0x200;
        private DateTime nextCards = DateTime.MinValue;
        private IReadOnlyList<CompletedBuy> completedBuys = Array.Empty<CompletedBuy>();

        /// <param name="settings">Plugin settings (the calibrated offset is stored there).</param>
        /// <param name="price">Downloaded Chaos value of an item, or null when unknown.</param>
        public ExchangeReader(ExchangeHelperSettings settings, Func<string, double?> price)
        {
            this.settings = settings;
            this.price = price;
        }

        /// <summary>Gets a short status for the settings window.</summary>
        public string Status { get; private set; } = "Currency Exchange not open";

        public void Reset()
        {
            this.panel = IntPtr.Zero;
            this.owned = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            this.pickerRows.Clear();
            this.nextPickerRefresh = DateTime.MinValue;
            this.nextPanelSearch = this.nextCalibration = this.nextOwnedRefresh = this.nextCards = DateTime.MinValue;
            this.completedBuys = Array.Empty<CompletedBuy>();
        }

        /// <summary>Reads the open exchange window, or returns null when it isn't open.</summary>
        public ExchangeState? Read()
        {
            var now = DateTime.UtcNow;
            if (!this.IsPanel(this.panel))
            {
                this.panel = IntPtr.Zero;
                this.pickerRows.Clear();
                this.nextOwnedRefresh = DateTime.MinValue;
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
            var priceRate = this.price(state.WantName) is { } wantPrice && this.price(state.HaveName) is > 0 and var havePrice ? wantPrice / havePrice : (double?)null;
            state.Book = this.ReadBook(this.panel, Label(At(kids, 14)), priceRate, now, out state.BookUndecided);
            var picker = At(kids, 21);
            var pickerOpen = IsVisible(picker);
            state.PickerForWant = IsForWant(kids);
            if (this.pickerMode != (pickerOpen, state.PickerForWant))
            {
                this.pickerMode = (pickerOpen, state.PickerForWant);
                this.pickerRows.Clear();
                this.nextOwnedRefresh = DateTime.MinValue;
            }

            this.RefreshOwned(kids, pickerOpen, now);
            state.OwnedItems = this.owned;
            state.Owned = this.owned.TryGetValue(state.HaveName, out var count) ? count : null;
            state.Orders = ParseOrders(Label(At(kids, 18)));
            if (now >= this.nextCards)
            {
                this.nextCards = now + CardsInterval;
                this.completedBuys = ReadCompletedBuys(At(kids, 19), now);
            }

            state.CompletedBuys = this.completedBuys;
            state.WantSelector = At(kids, 7);
            state.HaveSelector = At(kids, 10);
            state.WantField = At(kids, 5);
            state.HaveField = At(kids, 8);
            state.PlaceButton = At(kids, 16);
            if (pickerOpen && PluginUiElementReflection.TryGetAbsoluteRect(picker, out var pickerPos, out var pickerSize))
            {
                state.PickerRight = pickerPos.X + pickerSize.X;
            }

            state.PickerSearch = pickerOpen ? Child(kids, 21, 4) : IntPtr.Zero;
            this.Status = state.Book == null
                ? "Currency Exchange open; order book not located (needs a pair with a Market Ratio)"
                : $"Order book at window +0x{this.settings.BookOffset:X} (buyers in the {(state.Book.FirstListIsBuyers ? "first" : "second")} list)";
            return state;
        }

        /// <summary>
        ///     Order cards: [19] -> the visible list -> cards. A card has [3] status text, [4][1] amount received,
        ///     [5][1] amount left, [6] and [7] ordered amounts, [9] actual ratio. The items are only icons, so their
        ///     codes are read from the card itself.
        /// </summary>
        private static List<CompletedBuy> ReadCompletedBuys(IntPtr area, DateTime now)
        {
            var result = new List<CompletedBuy>();
            foreach (var card in Children(area).Where(IsVisible).SelectMany(Children))
            {
                var cells = Children(card);
                if (cells.Length < 10 || !IsVisible(card) || !Label(cells[3]).Contains("Completed", StringComparison.OrdinalIgnoreCase)) continue;
                var data = Mem.ReadArray<uint>(card + CardScanStart, CardScanBytes / sizeof(uint));
                if (OrderCards.Read(data, ParseInt(Label(cells[7])), ParseRatio(Label(cells[9])), now) is { } buy) result.Add(buy);
            }

            return result;
        }

        /// <summary>"{1} : {88}" -> 88: my items per wanted item.</summary>
        private static double? ParseRatio(string text)
        {
            var m = MarketNumbers.Match(text);
            return m.Success &&
                   double.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var want) &&
                   double.TryParse(m.Groups[2].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var have) && want > 0
                ? have / want
                : null;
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

        private OrderBook? ReadBook(IntPtr panelAddress, string marketText, double? priceRate, DateTime now, out bool undecided)
        {
            undecided = false;
            // The market ratio is needed to tell which list is which (see TryReadBookAt), so without it
            // there is no book; it is shown whenever a pair with buyers is selected.
            var expected = ParseMarket(marketText);
            if (expected is null) return null;
            if (this.settings.BookOffset > 0)
            {
                if (TryReadBookAt(panelAddress, this.settings.BookOffset, expected.Value, priceRate, out var known, out undecided)) return known;
                if (undecided) return null;
            }

            if (now < this.nextCalibration) return null;
            this.nextCalibration = now + CalibrationInterval;
            var bytes = Mem.ReadArray<byte>(panelAddress, CalibrationScanBytes);
            for (var off = 0; off + 0x48 <= bytes.Length; off += 8)
            {
                var first = BitConverter.ToInt64(bytes, off);
                var last = BitConverter.ToInt64(bytes, off + 8);
                var span = last - first;
                if (first <= 0x10000 || span <= 0 || span % RowSize != 0 || span > RowSize * 64) continue;
                if (TryReadBookAt(panelAddress, off, expected.Value, priceRate, out var book, out _))
                {
                    this.settings.BookOffset = off;
                    return book;
                }
            }

            return null;
        }

        /// <summary>Parses the Market Ratio text ("{1} : {8.40}", I Want : I Have) as my items per wanted item.</summary>
        private static double? ParseMarket(string text)
        {
            var m = MarketNumbers.Match(text);
            if (!m.Success) return null;
            if (!double.TryParse(m.Groups[1].Value.Replace(",", string.Empty), NumberStyles.Float, CultureInfo.InvariantCulture, out var want) ||
                !double.TryParse(m.Groups[2].Value.Replace(",", string.Empty), NumberStyles.Float, CultureInfo.InvariantCulture, out var have) ||
                want <= 0 || have <= 0)
            {
                return null;
            }

            return have / want;
        }

        /// <summary>The game prints ratios with 2 decimals.</summary>
        private static bool Close(double a, double b) => Math.Abs(a - b) <= Math.Max(0.006, b * 0.006);

        /// <summary>
        ///     Reads the book at <paramref name="offset" />. Rows are always (what the order's owner gives,
        ///     what they get), but which of the two lists holds the buyers depends on the item pair (for
        ///     Alchemy -> Chaos the first list, for Gemcutter's Prism -> Chaos the second). Read the wrong
        ///     way round, every rate comes out inverted; <see cref="Pricing.FirstListIsBuyers" /> picks the side.
        ///     (The Market Ratio is near the book but not always the best buyer: Prism showed 1 : 5 with the
        ///     best buyer at 1 : 4.) <paramref name="undecided" /> is set when the rows are fine but that fails.
        ///     The stored market rate pair (I Want, I Have) must equal the Market Ratio text, which keeps
        ///     calibration from accepting random memory.
        /// </summary>
        private static bool TryReadBookAt(IntPtr panelAddress, int offset, double expected, double? priceRate, out OrderBook book, out bool undecided)
        {
            undecided = false;
            book = new OrderBook();
            if (!Mem.TryRead<StdVector>(panelAddress + offset, out var firstVector) ||
                !Mem.TryRead<StdVector>(panelAddress + offset + 0x18, out var secondVector) ||
                !TryReadRawRows(firstVector, out var first) ||
                !TryReadRawRows(secondVector, out var second) ||
                !Mem.TryRead<uint>(panelAddress + offset + 0x40, out var packed))
            {
                return false;
            }

            var want = packed & 0xFFFF;
            var have = packed >> 16;
            if (want == 0 || have == 0 || !Close((double)have / want, expected)) return false;

            // Buyers give the wanted item and get mine; other sellers give mine and get the wanted item.
            static double? BuyerRate(List<RawRow> rows) => rows.Count > 0 && !rows[0].Tail ? (double)rows[0].Get / rows[0].Give : null;
            static double? SellerRate(List<RawRow> rows) => rows.Count > 0 && !rows[0].Tail ? (double)rows[0].Give / rows[0].Get : null;
            var side = Pricing.FirstListIsBuyers((BuyerRate(first), SellerRate(second)), (BuyerRate(second), SellerRate(first)), expected, priceRate);
            if (side is not { } firstIsBuyers)
            {
                undecided = first.Count + second.Count > 0;
                return false;
            }

            var buyers = firstIsBuyers ? first : second;
            var sellers = firstIsBuyers ? second : first;

            book.Available.AddRange(buyers.Select(r => r.Tail ? new BookRow(double.NaN, r.Count, true) : new BookRow((double)r.Get / r.Give, r.Count, false, r.Get, r.Give)));
            book.Competing.AddRange(sellers.Select(r => r.Tail ? new BookRow(double.NaN, r.Count, true) : new BookRow((double)r.Give / r.Get, r.Count, false, r.Give, r.Get)));
            book.MarketRate = expected;
            book.FirstListIsBuyers = firstIsBuyers;
            return true;
        }

        private readonly record struct RawRow(ushort Give, ushort Get, int Count, bool Tail);

        private static bool TryReadRawRows(StdVector vector, out List<RawRow> rows)
        {
            rows = new List<RawRow>();
            var span = vector.Last.ToInt64() - vector.First.ToInt64();
            if (span == 0 && vector.End.ToInt64() >= vector.First.ToInt64()) return true; // no orders on this side
            if (vector.First == IntPtr.Zero || span < 0 || span % RowSize != 0 || span > RowSize * 64) return false;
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
                    rows.Add(new RawRow(0, 0, count, true));
                    continue;
                }

                if (give == 0 || get == 0) return false;
                rows.Add(new RawRow(give, get, count, false));
            }

            // A full list (5 rows) ends with the "and beyond" tail row; a short one has none. Requiring the
            // tail on full lists keeps random memory out.
            return rows.Count > 0 && (rows[^1].Tail || rows.Count < VisibleRows);
        }

        /// <summary>"3/10" -> 3; -1 for "0/0", which is shown until the orders load.</summary>
        private static int ParseOrders(string text)
        {
            var slash = text.IndexOf('/');
            return slash > 0 && text[(slash + 1)..].Trim() != "0" && int.TryParse(text[..slash].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;
        }

        /// <summary>
        ///     The picker row of <paramref name="name" />, once the search has narrowed the list enough for its
        ///     position to be reliable; zero otherwise. Call only while the picker is open.
        /// </summary>
        public IntPtr FindPickerRow(string name, DateTime now)
        {
            if (now < this.nextPickerRefresh && name == this.pickerRowFor) return this.pickerRow;
            this.nextPickerRefresh = now + PickerRefreshInterval;
            this.pickerRowFor = name;
            this.pickerRow = IntPtr.Zero;
            var visible = 0;
            foreach (var (rowName, row, _, _) in this.pickerRows)
            {
                if (!IsVisible(row)) continue;
                if (++visible > MaxFilteredRows) return this.pickerRow = IntPtr.Zero;
                if (rowName.Equals(name, StringComparison.OrdinalIgnoreCase)) this.pickerRow = row;
            }

            return this.pickerRow;
        }

        /// <summary>
        ///     Owned counts come from the (usually hidden) item picker, which keeps them after closing. Both sides
        ///     share it, and opening it for "I Want" blanks every count, so the last counts seen for "I Have" are
        ///     kept until it shows counts again. The rows are only searched again when the game replaces the list.
        /// </summary>
        private void RefreshOwned(IntPtr[] panelKids, bool pickerOpen, DateTime now)
        {
            if (now < this.nextOwnedRefresh) return;
            this.nextOwnedRefresh = now + (pickerOpen ? OwnedRefreshWhileOpen : OwnedRefreshInterval);

            // Picker [21] -> scroll view [6] -> list -> category -> group -> rows (the first is a heading).
            // The list's index in the scroll view changes between 1 and 2, so take the child with the most children.
            var list = Children(Child(panelKids, 21, 6)).DefaultIfEmpty().MaxBy(c => Children(c).Length);
            if (this.pickerRows.Count == 0 || list != this.pickerList)
            {
                this.pickerList = list;
                this.FindPickerRows(list);
            }
            else
            {
                // The "Popular" group puts other items into the same rows, so a name kept from before can be wrong.
                for (var i = 0; i < this.pickerRows.Count; i++)
                {
                    var row = this.pickerRows[i];
                    this.pickerRows[i] = row with { Name = FirstLine(Label(row.NameLabel)) };
                }
            }

            if (IsForWant(panelKids)) return;
            var anyCount = false;
            var fresh = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, _, _, count) in this.pickerRows)
            {
                if (name.Length == 0) continue;
                var text = Label(count);
                anyCount |= text.Length > 0;

                // "Popular" comes first and repeats items; the item's own category, read later, is the one to trust.
                fresh[name] = ParseInt(text);
            }

            // Checked again because the game may have switched sides while the counts were being read.
            if (anyCount && !IsForWant(panelKids)) this.owned = fresh;
        }

        /// <summary>Whether the picker was last opened for "I Want". Compares texts, so it works in any game language.</summary>
        private static bool IsForWant(IntPtr[] panelKids)
        {
            var title = Label(Child(panelKids, 21, 3)).Trim();
            return title.Length > 0 && title == Label(At(panelKids, 6)).Trim();
        }

        private void FindPickerRows(IntPtr list)
        {
            this.pickerRows.Clear();
            foreach (var category in Children(list))
            {
                foreach (var group in Children(category))
                {
                    foreach (var row in Children(group).Skip(1))
                    {
                        var cells = Children(row);
                        if (cells.Length < 2) continue;
                        var name = FirstLine(Label(cells[0]));
                        if (name.Length > 0) this.pickerRows.Add((name, row, cells[0], At(Children(cells[1]), 0)));
                    }
                }
            }
        }
    }
}
