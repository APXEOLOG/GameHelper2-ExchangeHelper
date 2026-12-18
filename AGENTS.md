# ExchangeHelper: notes for agents

A GameHelper2 plugin. This repo is cloned into `GameHelper2/Plugins/ExchangeHelper` and builds against `..\..\GameHelper\GameHelper.csproj`. See GameHelper2's `CLAUDE.md` for how plugins load.

## Files

| File | Role |
|---|---|
| `ExchangeHelperCore.cs` | The plugin: settings UI, the owned-count label, the suggestions panel, debug snapshot, error pause. |
| `ExchangeReader.cs` | All game reads: finds the exchange window, reads its fields, calibrates and reads the order book, reads owned counts from the item picker. |
| `Pricing.cs` | Pure pricing rules (no game access). Test it on its own. |
| `Mem.cs` | Read-only memory access through GameHelper's internal SafeMemoryHandle (reflection). Never writes. |

## Rules

- **Display only.** Never click, type, move the mouse or send input to the game.
- **Rates** are always "my items per 1 wanted item". A higher rate is a cheaper offer.
  - Available rows: the buyer's order, `give` = wanted item, `get` = my item, so `rate = get / give`.
  - Competing rows: another seller's order, `give` = my item, `get` = wanted item, so `rate = give / get`.
- Orders are whole numbers on both sides (`u16` in memory), so every suggestion is rounded to a whole "I Want" amount that stays on the correct side of its target rate.

## Game layout (PoE2 1.0.0c, Dec 2026)

Exchange window children: `[6]` "I Want" label, `[7][0]` wanted item, `[5]` wanted amount, `[9]` "I Have" label, `[10][0]` offered item, `[8]` offered amount, `[12]` order ratio, `[14]` Market Ratio text (`{1} : {8.40}` markup), `[21]` item picker (rows `[6][1][category][group][row]`, row `[0]` name, `[1][0]` count).

Order book inside the window object, at the calibrated offset (`0x478` on 1.0.0c):
- `+0x00` std::vector: first list (buyers or sellers, depending on the item pair)
- `+0x18` std::vector: second list
- `+0x40` two `u16`: market rate (wanted, offered)

Rows are 16 bytes each, `(owner gives, owner gets)`; a full list (5 rows) ends with the `(0, 0, count)` tail, a short list has no tail, and a side with no orders is an empty vector. **Which vector holds the buyers depends on the item pair** (first for Alchemy -> Chaos, second for Gemcutter's Prism -> Chaos). `ExchangeReader.TryReadBookAt` picks the reading whose best buyer and best seller are closer to the Market Ratio (log scale). Don't assume the Market Ratio equals the best buyer: Prism showed 1 : 5 with the best buyer at 1 : 4. Rows are kept in lowest terms; `BookRow.HaveLot/WantLot` carry them so `Pricing.Limits` can cap suggested lots at the book's largest (the "fills only in whole lots" behaviour is inferred from user reports, not confirmed). If a patch moves the child indexes, update `ExchangeReader` and the summary at the top of that file.

## Comparing targets

`Compare.cs` (pure, testable): `RateStore` learns "unit per 1 item" rates from base-pair books (geometric mean of best buyer and front seller), stores both directions, derives a missing pair through the third base currency, and is saved as `config/rates.json`. `ExchangeHelperCore.Remember` records each book whose "I Want" is a base currency (`seenBooks`, keyed `have|want`, used for `CompareBookMinutes`). `Compare.Targets` takes each remembered target book's best buyer (Instant) and front seller (Undercut) prices for the amount and converts them into the current "I Want"; it deliberately ignores our rounded orders. Base currencies are matched by English name (`RateStore.BaseCurrencies`).

## Debugging

- Turn on **Write debug_snapshot.json** in the settings. Every 2 s it writes the names, amounts, owned count, offset, both book sides and the suggestions next to the DLL.
- The Inspector plugin (`APXEOLOG/GameHelper2-Inspector`) can browse the UI tree and read memory, to re-check the layout after a patch.
