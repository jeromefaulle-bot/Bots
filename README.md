# Gold Trend Pullback cBot — XAUUSD (cTrader / Pepperstone Razor)

Complete cTrader Automate cBot in `GoldTrendPullbackBot.cs`. No external dependencies,
standard cAlgo API only, so it runs identically on a Pepperstone Razor demo account
(Razor just means raw spreads + commission — nothing in the code is broker-specific).

## Strategy summary

| Component | Rule |
|---|---|
| Timeframe | 15m entries, 1H trend filter |
| Trend filter | Price > EMA(50) and EMA(20) > EMA(50) on 1H = long bias only (mirror for short), requires ADX(14) ≥ 20 |
| Entry | Pullback to 15m EMA(20) + rejection candle (close in top/bottom third) + RSI confirmation |
| Session | New entries only 07:00–17:00 UTC (London + NY), optional flat-close at session end |
| Stop loss | 1.5 × ATR(14) |
| Take profit | Close 50% at 1R and move SL to breakeven (+2 pip buffer); remainder targets 2.5R |
| Position size | Risk-based: default 0.7% of equity per trade |
| Kill switches | Max 3 trades/day, stop after 2 consecutive losses, 2% daily loss limit, max spread filter |

## Install on Pepperstone Razor demo

1. Open **cTrader Desktop** (log into your Pepperstone demo account).
2. Go to the **Automate** tab → **New cBot**.
3. Delete the template code and paste the full contents of `GoldTrendPullbackBot.cs`.
4. Click **Build** (should compile with 0 errors on cTrader 4.x/5.x).
5. Switch to the **Chart** tab, open an **XAUUSD 15m** chart.
6. Click the **Automate** icon on the chart, select `GoldTrendPullbackBot`,
   confirm the account shown is your **demo** account, then press **Play**.
7. Check the **Automate log** for the "Opened ..." / "Order failed" messages.

## Recommended settings to optimize

- `Risk % Per Trade`: 0.3–1.0
- `SL ATR Multiplier`: 1.2–2.0
- `TP2 (R)`: 2.0–3.5
- `Min ADX`: 15–25
- Session hours: test 07:00–17:00 vs 08:00–20:00 UTC

Backtest on **tick data** (cTrader: Backtesting → Tick data from server) over 3+ years
including spread/commission (Razor: ~$0.30–0.50 spread + ~$3.50/lot/side commission —
set the commission in the backtest symbol settings) before any live use.

## Important notes

- The bot acts only on closed 15m candles (OnBar), so no intrabar repainting.
- Partial-close state is in-memory: if you restart the bot mid-trade, the first
  TP1 partial for positions opened before the restart may fire again once (it
  re-derives risk from the stored entry risk, then marks it done).
- There is **no built-in news filter**. Manually pause the bot around FOMC, NFP,
  and CPI, or wire in an economic calendar feed.
- Trading leveraged gold carries substantial risk. Run this on demo for at least
  a month and treat backtests as estimates, not guarantees.
