# ExchangeHelper

A [GameHelper2](https://github.com/Gordin/GameHelper2) plugin for the PoE2 **Currency Exchange**. It reads the live order book and helps you price sell orders.

- **Owned count:** shows how many of the "I Have" item you own, e.g. `(264)`, next to the "I Have" label.
- **Price suggestions:** a panel next to the exchange window with three orders for the amount you typed into "I Have" (or everything you own, if you typed nothing):

| Option | What it does |
|---|---|
| **Instant** | Matches the best buyer, so the order fills now. |
| **Undercut** | One step cheaper than the front seller, so nobody is ahead of you. |
| **Before wall** | Sits just in front of the first "wall" (a seller row much bigger than the others), behind the small rows. You wait a bit, but you don't compete with the wall. |

For each option it shows the number to type into **I Want**, the exact ratio, and how much competing stock is queued ahead of you. It also rates the order you have typed ("fills now" or "N ahead") and can list the order book, with the wall marked.

The order book is read from game memory, so you don't need to hover "Market Ratio". It's the same data as that tooltip: 5 rows per side plus the "and beyond" total.

**Display only.** The plugin never clicks, types or sends anything to the game.

## Install

1. Download `ExchangeHelper.zip` from the [latest release](../../releases/latest).
2. Extract it into GameHelper's `Plugins` folder, so you get `Plugins\ExchangeHelper\ExchangeHelper.dll`.
3. Start GameHelper and enable **ExchangeHelper** in the settings.

## Settings

| Setting | Default | Meaning |
|---|---|---|
| Show owned count | on | The `(264)` label. Offsets move it. |
| Show price suggestions | on | The panel. Offsets move it relative to the window's top-right corner. |
| Also list the order book | on | Both sides of the book, with the first wall marked. |
| Wall: times the median row | 5 | A competing row is a wall when its stock is at least this many times the median row... |
| Wall: minimum stock | 100 | ...and at least this much. |
| Find the order book again | | Forgets the calibrated offset (see below). |
| Write debug_snapshot.json | off | Writes what the plugin reads to `Plugins\ExchangeHelper\debug_snapshot.json` every 2 s. |

## How it works

- **The window** is found by shape, not by text, so the game language doesn't matter and it survives the window moving in the UI tree.
- **The order book** is two lists in the exchange window object: Available Trades, then Competing Trades. Each has 16-byte rows (`u16 give, u16 get, 4 unused bytes, i32 count, 4 unused bytes`) ending in a `(0, 0, count)` tail row, followed by the market rate as two `u16`.
- **Self-calibration:** its offset inside the window (`0x478` on PoE2 1.0.0c after the Dec 16 patch) is not hard-coded. The plugin scans the window's memory for those two lists and accepts a position only when the stored market rate equals the Market Ratio shown on screen. The offset is saved in the settings and checked again every frame; if a patch moves it, the plugin finds it again by itself.
- **Owned counts** come from the exchange's item picker, which keeps its counts while closed.

**Not yet confirmed:** which item the "count" of a row is measured in. The suggestions don't depend on it; only the "ahead of you" numbers do.

## Building from source

Clone this repo into `GameHelper2/Plugins/ExchangeHelper` and build:

```powershell
dotnet build Plugins/ExchangeHelper/ExchangeHelper.csproj -c Release
```

The build copies the plugin into GameHelper's output folder.

## License

[MIT](LICENSE)
