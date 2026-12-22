# AssetFeed plugin for Accessible Trade Terminal

An optional plugin that adds a spoken reading of **how much talk there is** about a stock or coin and **what mood** that talk is in. The data comes from [AssetFeed](https://assetfeed.com/market-data/api).

**This is a reading, not a signal.** It says what people are talking about and in which tone. It does not say what to buy or sell, and it is not built to be used as a trading rule. Listen to it next to the chart, the way a headline is read.

The plugin is off unless it is installed, and each person uses their own AssetFeed key. No key is stored in this repository.

**A trusted plugin works with the rights of the person who uses the terminal.** Once you trust the file, it can do what you can do on your computer. Trust it only when the file comes from a source you know and its SHA-256 matches the one in the release notes.

## What you hear

Open **Analytics, Sentiment, AssetFeed**. Pick a stock or a coin. Each ticker has three readings:

| Symbol | What it is | What is spoken |
|---|---|---|
| `AAPL_MOOD` | Mood, 0 (very bearish) to 100 (very bullish) | `AAPL mood. 27 out of 100.` |
| `AAPL_MENTIONS` | Posts about the ticker per day | `AAPL mentions. 946 per day.` |
| `AAPL_BUZZ` | Mentions as a multiple of the usual level | `AAPL buzz. 2.26 times the usual.` |

"Usual" is the middle value of the days before. Buzz needs three earlier days, so the first days of a short history have no value.

On the current version of the terminal, the numbers are read aloud, but the word labels are not.

Any other ticker can be typed in the same shape (`TICKER_MOOD`). The lists hold twenty stocks and twelve coins.

The date on each value is the day it was published, not the day the talk happened. See "When a value shows up" below.

## Install

1. Get `AccessibleTrader.Plugins.AssetFeed.dll`. Take it from a release, or build it yourself (see "Build and test" below). The SHA-256 of every release is published in the release notes.
2. Put that one file in the terminal's plugins folder. **Settings, Plugins** shows where that folder is. Restart the terminal.
3. The terminal tells you that the plugin was not loaded because it is not trusted. This is expected the first time.
4. Open **Settings**, then the **Plugins** tab. Find the AssetFeed plugin and compare the fingerprint shown there with the SHA-256 in the release notes. They must be the same. If they differ, do not trust the file.
5. Choose **Trust**, then **Confirm trust**.
6. Restart the terminal.
7. Open **API Keys** (Alt+K), choose **AssetFeed**, and paste the key.

Every new build is a different file with a different fingerprint, so every new build has to be trusted again. Repeat steps 4 to 6 after each update, and after each build you make yourself.

If no key is saved, the plugin reads the `ASSETFEED_API_KEY` environment variable instead. A saved key wins.

## Checking the file

- The SHA-256 of every release is published in the release notes.
- Every build also writes a file named `AccessibleTrader.Plugins.AssetFeed.dll.sha256` next to the DLL. It holds the SHA-256 in lower-case letters, on one line. Only the DLL goes into the plugins folder.
- A build you make yourself is its own file, so it has its own SHA-256. For that build, compare with the `.sha256` file your build wrote.
- To work out the SHA-256 of a file yourself, in PowerShell: `Get-FileHash AccessibleTrader.Plugins.AssetFeed.dll -Algorithm SHA256`. PowerShell prints it in capital letters. Letter case does not matter when you compare.

## The key and the history

The key is the only thing you have to set up. `ASSETFEED_DAYS` and `ASSETFEED_CACHE_DIR` are optional, and the plugin works without them.

**A free key is limited, and the reading will be thin.** It gives about 7 days of history, and the data runs about a day behind. That leaves only a handful of days, and a day with too few posts has no mood at all. Buzz needs three earlier days to compare with, so on a free key it has very few values. It is enough to try the plugin and hear what it sounds like, but not enough to follow how the mood moves over weeks. For a longer history see https://assetfeed.com/pricing.

The plugin asks for 7 days by default. To ask for more, set `ASSETFEED_DAYS` to one of 3, 7, 14, 30, 90, 180 or 365. If the key does not allow that many days, the load fails, the error text says that the key does not allow that many days, and the chart stays empty. Lower `ASSETFEED_DAYS` or remove it.

## Requests and the cache

- Mood is one request per ticker per day. Mentions and buzz share one request per ticker per day. A ticker takes at most two requests a day.
- Answers are saved on disk and survive a restart. By default they live in `%LOCALAPPDATA%\AccessibleTrader\PluginData\AssetFeed\`, in a folder named after a short hash of the key, so one key's answers are never used for another. The key itself is never written. To move the folder, set `ASSETFEED_CACHE_DIR` to a full path. You do not have to.
- A "day" turns over when the feed has published the new day, not at midnight.
- Three answers are kept for the day, so they are not asked again and again: the key is not accepted (401), the key does not allow that much history (403), and there is no data for the ticker (422). If an older answer is on disk, it is shown instead of nothing.
- Anything else is tried again the next time the chart loads, and does not use up the two requests of the day. That covers a server error (500, 502, 503), the request limit (429), and a failure to connect.

## When a value shows up

A value describes a whole UTC day, so it cannot be known before that day is over. The feed also runs behind real time. Day D is shown from the moment `end of D + the feed's delay`, and the bar carries that time, not D. So the date you hear for a value is the day it was published, which is later than the day the talk was about. The delay is read from the answer. If the answer does not state one, a full day is assumed. A day that the feed has not closed yet is never shown.

## Empty days

A mood of "no value" means too few posts to tell. It is not zero and not neutral. That day has no bar at all.

Mentions of 0 before the feed began following an asset are left out too. The feed reports them for days before tracking started.

The terminal drops any bar whose value is exactly 0. A real reading of 0 (a mood of 0, or a day with no mentions after tracking began) would disappear and look like "no value". The plugin shows it as 0.01 instead, which is spoken as a number close to zero.

## When a chart is empty or a load fails

On its own, the terminal says only that the chart is empty. So the plugin puts the reason in the error text it hands to the terminal, in plain words. The reasons are:

- AssetFeed sent no days at all. The key may allow less history than the days asked for, or the asset is not followed yet.
- The days AssetFeed sent are not published yet.
- Too few posts to tell the mood on any of the days.
- No mentions in the days sent.
- Buzz needs at least four days of mentions, and fewer were sent. A short key history is the usual cause.
- The key was not accepted, or it does not allow the history asked for, or AssetFeed has no data for the ticker.
- The request limit was reached, or AssetFeed could not be reached.

A scroll range with no values in it is normal and is not reported.

Values are daily. There is no live stream.

## Build and test

The plugin builds against the SDK project of the terminal. Put a checkout of the terminal next to this one, so that `../accessible-trade-terminal/AccessibleTrader.Sdk/AccessibleTrader.Sdk.csproj` exists, or pass `-p:AccessibleTraderSdkProject=<path>`.

The .NET SDK version is pinned in `global.json`.

```
dotnet build src/AccessibleTrader.Plugins.AssetFeed -c Release
dotnet test tests/AccessibleTrader.Plugins.AssetFeed.Tests
```

The tests use made-up data and no network.

The built file is `src/AccessibleTrader.Plugins.AssetFeed/bin/Release/net10.0/AccessibleTrader.Plugins.AssetFeed.dll`. The build writes its SHA-256 to `AccessibleTrader.Plugins.AssetFeed.dll.sha256` in the same folder and prints it at the end of the build.

## License

GPL-3.0. See `LICENSE`.
