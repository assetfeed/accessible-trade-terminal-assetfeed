# AssetFeed plugin for Accessible Trade Terminal

An optional plugin that adds a spoken reading of **how loud** a stock or coin is and **what mood** the talk about it is in. The data comes from [AssetFeed](https://assetfeed.com/market-data/api).

**This is a reading, not a signal.** It says what people are talking about and in which tone. It does not say what to buy or sell, and it is not built to be used as a trading rule. Listen to it next to the chart, the way a headline is read.

The plugin is off unless it is installed, and each person uses their own AssetFeed key. No key is stored in this repository.

## What you hear

Open **Analytics, Sentiment, AssetFeed**. Pick a stock or a coin. Each ticker has three readings:

| Symbol | What it is | What is spoken |
|---|---|---|
| `AAPL_MOOD` | Mood, 0 (very bearish) to 100 (very bullish) | `AAPL mood. 27 out of 100, mostly grumbling` |
| `AAPL_MENTIONS` | Posts about the ticker per day | `AAPL mentions. 946 per day.` |
| `AAPL_NOISE` | Mentions as a multiple of the usual level | `AAPL noise. 2.26 times the usual, loud` |

Mood is split into three plain words: *mostly grumbling* (under 35), *mixed* and *mostly upbeat* (over 65). Noise is *quiet* (under 0.7 times the usual), *usual* and *loud* (over 1.5 times). "Usual" is the middle value of the days before. Noise needs three earlier days, so the first days of a short history have no value.

Hear both on neighbouring tabs and a day reads as, for example, "loud day, mostly grumbling".

Any other ticker can be typed in the same shape (`TICKER_MOOD`). The lists hold twenty stocks and twelve coins.

## Install

1. Build the plugin (see below) or take `AccessibleTrader.Plugins.AssetFeed.dll` from a build.
2. Copy that one file into `%LOCALAPPDATA%\AccessibleTrader\Plugins\` (on other systems, the `Plugins` folder inside the terminal's data folder). Restart the terminal.
3. The terminal only loads plugin files it trusts. Do one of these:
   - Add the file's SHA-256 to `plugins_trusted.manifest`, which sits next to the terminal's program file. One line per file, for example `<hash>  # AccessibleTrader.Plugins.AssetFeed.dll`. In PowerShell: `Get-FileHash AccessibleTrader.Plugins.AssetFeed.dll`.
   - Or start the terminal with the environment variable `ACCESSIBLETRADER_ALLOW_UNVERIFIED_PLUGINS=1`. This turns the check off for every plugin, so use it only for plugins that are known.
4. Open **API Keys** (Alt+K), choose **AssetFeed**, and paste the key.

If no key is saved, the plugin reads the `ASSETFEED_API_KEY` environment variable instead. A saved key wins.

## The key and the history

The history that is available depends on the key. A free key gives 7 days. A longer history needs a key that allows it. The plugin asks for 7 days by default. Set `ASSETFEED_DAYS` to one of 3, 7, 14, 30, 90, 180 or 365 to ask for more. If the key does not allow that many days, the load fails and the chart stays empty. Lower `ASSETFEED_DAYS`.

## Requests and the cache

- Mood is one request per ticker per day. Mentions and noise share one request per ticker per day. The most a ticker can cost is two requests a day.
- Answers are saved on disk and survive a restart. They live in `%LOCALAPPDATA%\AccessibleTrader\PluginData\AssetFeed\`, in a folder named after a short hash of the key, so one key's answers are never used for another. The key itself is never written. Move the folder with `ASSETFEED_CACHE_DIR`.
- A "day" turns over when the feed has published the new day, not at midnight.
- A refusal (bad key, unknown ticker, limit reached) is also kept for the day, so it is not asked again and again. If an older answer is on disk, it is shown instead of nothing.
- A failure to connect is not counted and not kept.

## When a value shows up

A value describes a whole UTC day, so it cannot be known before that day is over. The feed also runs behind real time. Day D is shown from the moment `end of D + the feed's delay`, and the bar carries that time, not D. The delay is read from the answer. If the answer does not state one, a full day is assumed. A day that the feed has not closed yet is never shown.

## Empty days

A mood of "no value" means too few posts to tell. It is not zero and not neutral. That day has no bar at all.

Mentions of 0 before the feed began following an asset are left out too. The feed reports them for days before tracking started.

The terminal drops any bar whose value is exactly 0. A real reading of 0 (a mood of 0, or a day with no mentions after tracking began) would disappear and look like "no value". The plugin shows it as 0.01 instead, which is spoken as a number close to zero.

## Spoken words need one change in the terminal

The words (*mostly grumbling*, *loud*) are read by the terminal's `{zone}` token from the band labels in the reading's hints. The terminal currently does not copy those labels for single-value series, so on an unchanged terminal the number is spoken and the word is left out. A small change that copies them is on the branch [`analytics-render-hints-band-labels`](https://github.com/assetfeed/accessible-trade-terminal/tree/analytics-render-hints-band-labels), with a test.

## Limits

- If a load fails, the terminal says that the chart is empty. It does not read out the reason. The usual reasons are a missing or wrong key, a history longer than the key allows (lower `ASSETFEED_DAYS`), and a ticker the feed does not know.
- Values are daily. There is no live stream.

## Build and test

The plugin builds against the SDK project of the terminal. Put a checkout of the terminal next to this one, so that `../accessible-trade-terminal/AccessibleTrader.Sdk/AccessibleTrader.Sdk.csproj` exists, or pass `-p:AccessibleTraderSdkProject=<path>`.

The .NET SDK version is pinned in `global.json`.

```
dotnet build src/AccessibleTrader.Plugins.AssetFeed -c Release
dotnet test tests/AccessibleTrader.Plugins.AssetFeed.Tests
```

The tests use made-up data and no network.

The built file is `src/AccessibleTrader.Plugins.AssetFeed/bin/Release/net10.0/AccessibleTrader.Plugins.AssetFeed.dll`.

## License

GPL-3.0. See `LICENSE`.
