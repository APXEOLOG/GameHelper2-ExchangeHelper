# ExchangeHelper

A [GameHelper2](https://github.com/Gordin/GameHelper2) plugin for the PoE2 **Currency Exchange**. It reads the live order book, suggests prices for selling and buying, guides you through selling your loot item by item, and shows which items keep their value better than basic currency.

When the exchange opens, you see three small buttons in a column next to it: **Exchange**, **Sell list** and **Portfolio**. Click one to open its window in the button's place and turn on what it does; whatever is below moves down. Closing the window (X) brings the button back, and everything starts as buttons again the next time you open the exchange. Nothing is drawn while another program is in front of the game.

- **Owned count:** shows how many of the "I Have" item you own, e.g. `(264)`, next to the "I Have" label.
- **Price suggestions:** a panel next to the exchange window with three orders for the amount you typed into "I Have":

| Option | What it does |
|---|---|
| **Instant** | Matches the best buyer, so the order fills now. |
| **Undercut** | One step cheaper than the front seller, so nobody is ahead of you. |
| **Before wall** | Sits just in front of the first "wall" (a seller row much bigger than the others), behind the small rows. You wait a bit, but you don't compete with the wall. |

The panel is one small table: a row per option, a column for the amount you typed and one for selling everything you own. Each cell is what to type, "I Want for I Have" (e.g. `55 for 19`). It also shows how much competing stock is queued ahead of you, and a note only when it matters ("no room to undercut", "odd lot", where the wall is). The top right shows the current Exalted/Chaos and Divine/Chaos rates.

- **Sell all:** the same three options for everything you own.
- **Rounding and lots:** both fields take whole numbers, so an amount may not divide well at the target ratio. For each option the plugin tries every amount from yours down to 5% less (a setting) and picks the order that gives away the least to rounding; ties go to selling more. The "I Have" number in the table shows how many to sell.
- **Compare Exalted / Chaos / Divine:** every pair can be traded, so the same item may be worth more sold for a different base currency. Switch "I Want" between Exalted, Chaos and Divine for the item you're selling, and the panel adds one line saying which is best, e.g. "Instant: Exalted is 11.7% better". It compares other players' prices, not our whole-number orders: Instant = what the best buyer pays, Undercut = what the front seller asks, each for your amount and converted into the currency you're looking at (under 2% is "about the same", since converting back costs some spread).
  - The conversion rates are learned from the base pairs' own books (Exalted/Chaos, Chaos/Divine, Exalted/Divine) whenever you open one, using the middle of the spread. A missing pair is worked out through the third currency. Rates are saved in `config/rates.json`, so they survive restarts; each shows its age and turns orange after 30 minutes.
  - Only one book is in memory at a time, so each target's book is remembered for 10 minutes after you saw it.
  - The top right of the panel always shows the current rates, e.g. `1 Chaos = 16.75 Ex   1 Divine = 22.5 Chaos` ("n/a" until seen, "~" when worked out through the third currency, orange when stale).
  - Base currencies are matched by their English names.
- **Too few to list:** with very few items, the nearest whole-number order can be far from the market (1 Fracturing Orb when sellers ask 2.10 Divine: the next order up is 3). Undercut and Before wall orders more than about 5% from their target say "too few to list near the market" instead. Instant still shows, with "rounding loses N%" when that's over 3%.
- **Thin spread or few items:** when no whole-number order fits between the front seller and the best buyer, or the next step down would cost more than about 5%, Undercut and Before wall join that seller's queue at the closest ratio that doesn't fill now, and say so ("no room to undercut").
- **Realistic lots:** the game stores each order in lowest terms (its "lot", e.g. 64 : 23), and an order seems to fill only in whole lots. An order like 201 for 200 is one indivisible lot, so it fills a little or not at all. The plugin only suggests lots no bigger than those already in the book (at least 20 per side), giving up at most 3% of the price for that. When no such lot is close enough, it shows the plain order with "odd lot, may fill only partly".

The order book is read from game memory, so you don't need to hover "Market Ratio". It's the same data as that tooltip: 5 rows per side plus the "and beyond" total.

## Buying

When **I Have** is Chaos, Exalted or Divine, the **Exchange** window switches to buying: type how many you want into **I Want**, and it shows what to offer for that many.

| Option | What it does |
|---|---|
| **Instant** | Pays what the cheapest seller asks, so the order fills now. |
| **Outbid** | Offers one step more than the top buyer, so nobody is ahead of you. |
| **Before wall** | Offers one step more than the first big group of buyers. Cheaper, but you wait behind the small ones. |

It never suggests fewer than you typed, but may suggest up to 5% more (the "May keep up to" setting) when that rounds better. For a few cheap items, whole numbers can make you overpay; it then says how much, and how many the same price buys. Trading one base currency for another also counts as buying.

## Portfolio

Basic currency loses value during a league. This window lists items that gained value against Divine in past leagues, with their trend in this one.

- **Columns:** how many you own, the price, the change over 24 hours, 3 and 7 days, a chart of the last week, and how the item did in past leagues (its value on league day 35 compared with day 5; the middle result of three leagues). Hover a row for each league and the daily trade volume. Prices are hourly; each one is the middle of three hours, so a single odd trade doesn't count.
- **Two numbers** in a cell are against Divine / against Chaos. An item has to beat both to be worth holding, so everything is judged by the worse of the two.
- **Suggestions:** up to three items are marked with `*`. Past leagues count most. A drop over 3 or 7 days counts a little in an item's favour ("dip") and a fresh jump a little against it ("just jumped"): in all three past leagues, these items did better in the week after a drop and worse after a jump. Items that lost more than 40% in a week, are rarely traded, or cost more than a third of your Divine, Chaos and Exalted aren't suggested.
- **Time of day** (first 12 league days): these items are usually cheapest at 14:00-17:00 UTC and dearest at 02:00-08:00 UTC, by a few percent. The window shows both in your own time. Later in the league there was no reliable difference.
- **Buying one:** click it to copy its name, open **I Want** and paste it. The **Exchange** window then suggests what to offer.
- Divine, Chaos and Exalted are at the bottom for comparison.

**My trades** (button at the top of the window) tracks what you bought:

- **Completed purchases** are offered with what you really got and paid, read from the order card below the exchange. Click **Add** to track one, or **Skip**. **Check** means the plugin isn't sure: it fills the form so you can correct it. Open the exchange before you collect an order, or the plugin can't see it.
- Or type one in: the amount, the item, what you paid in total and when (empty = now).
- Each trade shows what it's worth now and a chart since you bought it. **Gain** compares it with keeping the same value in Divine / in Chaos, at the prices of the hour you bought.
- The item list has the portfolio items and everything you own. Items that aren't in the portfolio get no chart, because their price comes from LootValue.
- Trades are saved in `config/trades.json`, per league. Remove one after you sell it.

Past leagues are no guarantee: there are only three of them, and patches change what items are worth. Trading costs aren't included. After about league day 35 these items did no better than Divine about half the time, and the window says so.

Prices come from [poe2scout](https://poe2scout.com) and run one to two hours behind. They are downloaded only while the window is open, every hour (a setting), and kept in `config/portfolio.json`. The league is the one chosen in the **LootValue** plugin.

## Sell list

This window guides you through selling what you own, one item at a time. You do every click and key press.

1. Open the Currency Exchange, click the **Sell list** button, then click **I Have** once, so the game loads your item counts.
2. The list shows what you own, most valuable first. Stacks worth less than 5 Exalted in total are left out; you can change that in the plugin settings.
3. Follow the yellow frames: choose the item, choose the currency, type the two numbers. When the item picker opens, the name to search for is already on the clipboard, so you can paste it into the search box (a setting; **Copy name** does it by hand).
4. A field turns green when its number matches. When both match, **Place Order** is framed too. Check the numbers and click it.
5. The list moves to the next item when it sees the new order. If it doesn't, click **Mark as listed**.

- **Order type:** Instant, Undercut (default) or Before wall, with the same numbers as the suggestions panel for everything you own.
- **Currency:** "Auto" picks Divine or Chaos when the stack is worth at least 20 of it, otherwise Exalted, so rounding stays small. You can also choose one, or just pick another one in the game.
- **Live numbers:** the two numbers always follow the order book. If the price changes after you typed them, the fields turn yellow again with the new numbers.
- **Low price warning:** orange text when the order pays 25% (a setting) less than the usual price, for example because the book is nearly empty.
- Click any item to jump to it, **Skip** to pass, **Start over** to clear the marks. Marks are kept in memory only.
- Values come from the bundled **LootValue** plugin's downloaded prices, so keep it enabled. Names are matched in English. Items without a price are counted below the list.

**Display only.** The plugin never clicks, types or sends anything to the game.

## Install

Needs GameHelper2 **3.0.9 or later**.

### From GameHelper (updates from there too)

1. Open **Settings → Plugins → Add from GitHub** and enter `https://github.com/APXEOLOG/GameHelper2-ExchangeHelper`.
2. Confirm the installation, then enable **ExchangeHelper** in the plugin list.

### By hand

1. Download `ExchangeHelper.zip` from the [latest release](../../releases/latest).
2. Extract it into a new folder `Plugins\ExchangeHelper` inside GameHelper, so you get `Plugins\ExchangeHelper\ExchangeHelper.dll`. The files are at the top level of the zip.
3. Restart GameHelper and enable **ExchangeHelper**.

## Settings

| Setting | Default | Meaning |
|---|---|---|
| Show owned count | on | The `(264)` label. Offsets move it. |
| Offer price suggestions | on | The **Exchange** button and its panel. They sit at the right edge of the exchange, or of the item picker while it is open; offsets move both. |
| Also suggest "sell all" orders | on | The "Sell all" column. |
| May keep up to (%) | 5 | When buying: how many more than typed it may suggest. When selling: how much a suggestion may hold back when a smaller amount rounds better or fits a normal lot. 0 = always sell the full amount. |
| Compare Exalted / Chaos / Divine | on | The "which currency is best" line. |
| Compare: use books seen in the last (min) | 10 | How long a target's book stays in the comparison. |
| Compare: rates are stale after (min) | 30 | Older rates are shown in orange. |
| Compare: "about the same" below (%) | 2 | Smaller differences aren't called a winner. |
| Wall: times the median row | 5 | A competing row is a wall when its stock is at least this many times the median row... |
| Wall: minimum stock | 100 | ...and at least this much. |
| Offer the portfolio | on | The **Portfolio** button and its window. |
| Download new prices every (hours) | 1 | For the portfolio, only while its window is open. |
| Offer the sell list | on | The **Sell list** button, its window and its frames. |
| Hide stacks worth less than (Exalted) | 5 | The whole stack counts, not one item. 0 lists everything that has a price. |
| Copy the item name when the item picker opens | on | Only while the sell list is open. Replaces what you had copied. |
| Warn when an order pays less than the usual price by (%) | 25 | The low price warning. |
| Find the order book again | | Forgets the calibrated offset (see below). |
| Write debug_snapshot.json | off | Writes what the plugin reads to `Plugins\ExchangeHelper\debug_snapshot.json` every 2 s. |

## How it works

- **The window** is found by shape, not by text, so the game language doesn't matter and it survives the window moving in the UI tree.
- **The order book** is two lists in the exchange window object. Each has 16-byte rows (`u16 give, u16 get, 4 unused bytes, i32 count, 4 unused bytes`, from the order owner's side) ending in a `(0, 0, count)` tail row, followed by the market rate as two `u16`. Which list holds the buyers depends on the item pair; read the wrong way round, every rate comes out inverted, so the plugin picks the reading that sits closer to the Market Ratio, or near 1 : 1, where that can't tell, the one closer to LootValue's downloaded price.
- **Self-calibration:** its offset inside the window (`0x478` on PoE2 1.0.0c after the Dec 16 patch) is not hard-coded. The plugin scans the window's memory for those two lists and accepts a position only when the stored market rate equals the Market Ratio shown on screen and the buyers/sellers reading is clear-cut. The offset is saved in the settings and checked again every frame; if a patch moves it, the plugin finds it again by itself.
- **Owned counts** come from the exchange's item picker, which keeps its counts while closed. The game clears them when you open "I Want", so the plugin remembers the last ones; they update when you open "I Have" again.

**Not yet confirmed:** which item the "count" of a row is measured in. The suggestions don't depend on it; only the "ahead of you" numbers do.

## Building from source

Clone this repo into `GameHelper2/Plugins/ExchangeHelper` and build:

```powershell
dotnet build Plugins/ExchangeHelper/ExchangeHelper.csproj -c Release
```

The build copies the plugin into GameHelper's output folder.

## Releasing (maintainers)

Raise `<Version>` in `ExchangeHelper.csproj`, commit, and push a matching tag (`v1.2.3`). The GitHub workflow builds against the GameHelper2 version pinned in `release.yml`, checks that the tag matches, and attaches `ExchangeHelper.zip` and `plugin.json` to the release (GameHelper's updater needs both). That GameHelper2 version also becomes the minimum version in `plugin.json`. Running the workflow manually builds without releasing.

## License

[MIT](LICENSE)
