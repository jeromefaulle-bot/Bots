# Strategy research harness (XAUUSD)

Pure-stdlib Python harness that compares candidate XAUUSD strategies on real
M5 bars with realistic costs, one shared risk model, and a walk-forward split.
Results live in [RESULTS.md](RESULTS.md).

## Why

The repo already ships several cBots with hand-tuned defaults. This harness
answers one question with data instead of opinion: **which entry engine, at
which risk level, comes closest to the "2% per week" goal with the least
drawdown?**

## Setup

The sandbox/data note: market-data endpoints (Stooq, Yahoo) block automated
access, so the harness runs on a broker-exported CSV.

1. Get an M5 CSV of XAUUSD covering at least 2 years. Two sources that work:
   - Export from MetaTrader (View → Symbols → Bars → export), or
   - the public dataset used for the committed results:
     `Anilk2978/xauusd-csv` on GitHub (Exness XAUUSDm M5, 2023-12 → 2026-08,
     tab-separated MT5 format) — download its CSV into `data/XAUUSD_M5.csv`
     (`data/` is git-ignored).
2. Run:

```bash
python3 research/backtest.py                       # strategy comparison
python3 research/backtest.py --sweep               # risk sweep + param grid
python3 research/backtest.py --risk 1.5            # custom risk per trade
```

## What it models

| Piece | Setting |
|---|---|
| Entry decisions | Closed M15 bars only (no repainting) |
| Fill simulation | M5 resolution; SL checked before TP inside a bar (conservative) |
| Costs | $0.35 spread (half per side) + $0.07/oz round-trip commission (Razor-like) |
| Sizing | Risk % of current equity / SL distance |
| Governor | Daily loss limit 2%, max 4 trades/day, halt after 3 consecutive losses/day |
| Walk-forward | In-sample 2023-12 → 2025-08, out-of-sample 2025-08 → 2026-08 |

## Caveats — read before trusting any number

- Bar-data fills with modeled costs are optimistic vs. real tick data. The
  numbers are for **ranking strategies**, not for projecting returns. Before
  any live use, re-run the winning bot in cTrader with
  **Backtesting → Tick data from server** and your broker's commission.
- The dataset is an Exness feed stamped in server time, treated here as UTC.
  Session-dependent strategies (London breakout) shift if your feed differs.
- 2.7 years includes a strong gold bull run. Long-side results benefit from
  it; the short side and chop regimes are where the OOS window adds value.
- No news filter anywhere: pause around FOMC/NFP/CPI in live use.
