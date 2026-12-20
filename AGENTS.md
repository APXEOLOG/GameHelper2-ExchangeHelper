# ExchangeHelper: notes for agents

A GameHelper2 plugin. This repo is cloned into `GameHelper2/Plugins/ExchangeHelper` and builds against `..\..\GameHelper\GameHelper.csproj`. See GameHelper2's `CLAUDE.md` for how plugins load.

## Files

| File | Role |
|---|---|
| `ExchangeHelperCore.cs` | The plugin: settings UI, the owned-count label, the suggestions panel, debug snapshot, error pause. |
| `ExchangeReader.cs` | All game reads: finds the exchange window, reads its fields, calibrates and reads the order book, reads owned counts from the item picker. |
| `Pricing.cs` | Pure pricing rules (no game access): `Suggest` fixes the "I Have" amount (selling), `SuggestBuy` the "I Want" amount (buying, when "I Have" is a base currency). Test it on its own. |
| `ExchangeHelperCore.Sell.cs` | The sell list window and the frames around game fields. |
| `ExchangeHelperCore.Windows.cs` | The buttons next to the exchange and which windows are open (in memory, reset every time the exchange opens). |
| `SellList.cs` | Pure sell list rules: what to list, the next step, spotting a placed order. Test it on its own. |
| `PriceCache.cs` | Reads item values from LootValue's `price_cache.json` (sorting, filtering, the low price warning, and telling buyers from sellers near 1 : 1). |
| `ExchangeHelperCore.Portfolio.cs` | The portfolio window and its settings. |
| `Portfolio.cs` | Pure portfolio rules: the candidate items with their results in past leagues, ranking, marks. Test it on its own. |
| `PortfolioData.cs` | Downloads hourly prices from poe2scout in the background. |
| `OrderCards.cs` | Pure rules for reading completed purchases from the order cards, and the item codes. Test it on its own. |
| `ItemNames.tsv` | Metadata path and English name of every item poe2scout lists (from `Currencies/ByCategory`). Items missing here show as "unknown item"; add new ones after a patch. |
| `Trades.cs` | Pure rules for the player's own trades, and their file (`config/trades.json`; typed in by hand, so never discard it). Test it on its own. |
| `ExchangeHelperCore.Trades.cs` | The "My trades" window. |
| `Mem.cs` | Read-only memory access through GameHelper's internal SafeMemoryHandle (reflection). Never writes. |

## Rules

- **Display only.** Never click, type, move the mouse or send input to the game. The sell list may copy an item name to the clipboard, when its button is clicked or, with `SellAutoCopy`, once when the item picker opens while the sell list is open.
- **Rates** are always "my items per 1 wanted item". A higher rate is a cheaper offer.
  - Available rows: the buyer's order, `give` = wanted item, `get` = my item, so `rate = get / give`.
  - Competing rows: another seller's order, `give` = my item, `get` = wanted item, so `rate = give / get`.
- Orders are whole numbers on both sides (`u16` in memory), so every suggestion is rounded to a whole "I Want" amount that stays on the correct side of its target rate.

## Game layout (PoE2 1.0.0c, Dec 2026)

Exchange window children: `[6]` "I Want" label, `[7][0]` wanted item, `[5]` wanted amount, `[9]` "I Have" label, `[10][0]` offered item, `[8]` offered amount, `[12]` order ratio, `[14]` Market Ratio text (`{1} : {8.40}` markup), `[16]` Place Order button, `[18]` order count ("0/10"; "0/0" until loaded), `[21]` item picker (`[3]` title, same text as the side's label; `[4]` search box; rows `[6][list][category][group][row]`, row `[0]` name, `[1][0]` count; the list is child 1 or 2 and changes within a session, so the reader takes the child with the most children). Counts are empty until the picker has been opened for "I Have", and opening it for "I Want" blanks them all again, so the reader keeps the last counts it saw for "I Have". The first category holds a "Popular" group whose rows get other items at any time, so names are read again with every count, and an item's own category (later in the list) wins over "Popular".

Order book inside the window object, at the calibrated offset (`0x478` on 1.0.0c):
- `+0x00` std::vector: first list (buyers or sellers, depending on the item pair)
- `+0x18` std::vector: second list
- `+0x40` two `u16`: market rate (wanted, offered)

Rows are 16 bytes each, `(owner gives, owner gets)`; a full list (5 rows) ends with the `(0, 0, count)` tail, a short list has no tail, and a side with no orders is an empty vector. **Which vector holds the buyers depends on the item pair** (first for Alchemy -> Chaos, second for Gemcutter's Prism -> Chaos). `Pricing.FirstListIsBuyers` picks the reading whose best buyer and best seller are closer to the Market Ratio (log scale); near 1 : 1 both are equally close, so it then compares with LootValue's downloaded price, and shows no book when that can't tell either. Don't assume the Market Ratio equals the best buyer: Prism showed 1 : 5 with the best buyer at 1 : 4. Rows are kept in lowest terms; `BookRow.HaveLot/WantLot` carry them so `Pricing.Limits` can cap suggested lots at the book's largest (the "fills only in whole lots" behaviour is inferred from user reports, not confirmed). If a patch moves the child indexes, update `ExchangeReader` and the summary at the top of that file.

### Order cards

`[19]` -> its visible child -> one child per order. Card: `[1]` "Buying", `[2]` "Selling", `[3]` status ("Order Completed"), `[4][1]` amount received, `[5][1]` amount left, `[6]`/`[7]` ordered wanted/offered amounts, `[8]` ordered ratio, `[9]` actual ratio. Items are icons only. The card's UI element also holds the order (`+0x3B0` on 1.0.0c): `+0x00` u32 Unix time **when it was placed** (checked against Client.txt), `+0x2C` u32 code of the offered item, `+0x30` code of the wanted item, `+0x34` offered amount, `+0x38` amount left, `+0x3C` amount received, `+0x40` gold. `OrderCards.Read` searches for it instead of using a fixed offset. A code is MurmurHash2 (seed 0) of the item's metadata path. Checked on one completed order (8 ordered, 7 received); cards of open, partly collected or cancelled orders haven't been seen yet.

## Comparing targets

`Compare.cs` (pure, testable): `RateStore` learns "unit per 1 item" rates from base-pair books (geometric mean of best buyer and front seller), stores both directions, derives a missing pair through the third base currency, and is saved as `config/rates.json`. `ExchangeHelperCore.Remember` records each book whose "I Want" is a base currency (`seenBooks`, keyed `have|want`, used for `CompareBookMinutes`). `Compare.Targets` takes each remembered target book's best buyer (Instant) and front seller (Undercut) prices for the amount and converts them into the current "I Want"; it deliberately ignores our rounded orders. Base currencies are matched by English name (`RateStore.BaseCurrencies`).

## Portfolio

Hourly prices: `api.poe2scout.com/poe2/Leagues/<league>/Items/<itemId>/History?LogCount=&EndTime=&ReferenceCurrency=divine`; item ids from `Currencies/ByCategory`; past leagues work too. **Always pass a full-hour `EndTime`**: the hours are counted back from it, and without it their labels are up to an hour early. An hour's label is its start.

`Portfolio.Candidates` holds each item's value in Divine on league day 35 divided by day 5, for `PastLeagues`, measured with poe.ninja's daily history (`poe.ninja/poe2/api/economy/exchange/current/details?league=&type=&id=`). When a league ends, measure it again and add it.

Everything is judged by the worse result against Divine and Chaos. An hourly replay of three leagues (days 4-35) showed the candidates doing better over the next 7 days after a 7-day drop of 10% or a 3-day drop of 5%, and worse after a 24-hour jump of 8%, in every league; 24-hour drops said nothing reliable. Don't turn "falling" into a reason to skip an item; only a 40% loss in a week does that (a guess, not measured).

## Debugging

- Turn on **Write debug_snapshot.json** in the settings. Every 2 s it writes the names, amounts, owned count, offset, both book sides and the suggestions next to the DLL.
- The Inspector plugin (`APXEOLOG/GameHelper2-Inspector`) can browse the UI tree and read memory, to re-check the layout after a patch.
