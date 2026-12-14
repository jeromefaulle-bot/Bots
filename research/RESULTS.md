# XAUUSD strategy research results

Run: 2026-12-14, harness `backtest.py`, data Exness XAUUSDm M5
2023-12-01 → 2026-08-21 (192,552 bars, aggregated to 64,234 M15 bars).
Costs: $0.35 spread + $0.07/oz commission round-trip. Risk governor: 2%
daily loss limit, 4 trades/day max, halt after 3 consecutive losses.
Walk-forward split: **IS** 2023-12 → 2025-08 (tuning window, defaults only),
**OOS** 2025-08 → 2026-08 (out-of-sample, never touched during comparison).

`ret` = compounded return, `PF` = profit factor (incl. partial fills),
`DD` = max drawdown, weekly stats over the period.

## 1. Strategy comparison (risk 1.5%/trade)

| Strategy | Period | Ret | Trades | WR | PF | Max DD | Wk mean | Wk ≥ +2% | Wk ≤ −2% |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Trend pullback | IS | +428% | 939 | 68.8% | 1.33 | 21.9% | +2.04% | 51.7% | 21.8% |
| Trend pullback | OOS | +332% | 574 | 71.3% | 1.41 | 13.9% | +2.81% | 54.5% | 18.2% |
| **Donchian breakout** | IS | +284% | 623 | 52.5% | **1.89** | **7.0%** | +1.61% | 36.8% | 6.9% |
| **Donchian breakout** | OOS | +182% | 363 | 54.3% | **2.32** | **6.3%** | +1.94% | 50.9% | 7.3% |
| London breakout | IS | +5% | 381 | 49.7% | 1.02 | 27.6% | +0.10% | 27.6% | 21.8% |
| London breakout | OOS | +39% | 102 | 59.9% | 1.77 | 7.8% | +0.59% | 23.6% | 10.9% |
| Mean reversion | IS | −58% | 231 | 32.0% | 0.64 | 61.3% | −0.95% | 18.4% | 36.8% |
| Mean reversion | OOS | −49% | 146 | 28.8% | 0.55 | 50.6% | −1.18% | 12.7% | 34.5% |

**Verdict: Donchian breakout.** Best profit factor in *both* windows, half
the drawdown of trend pullback, and — the metric that matters for a "2% per
week" goal — the fewest bad weeks (≤ −2% in only ~7% of weeks vs ~20% for
trend pullback). Mean reversion loses money on gold in every configuration
and is rejected.

## 2. Risk sweep for the Donchian engine (weekly target math)

| Risk/trade | Period | Ret | PF | Max DD | Wk mean | Wk ≥ +2% | Wk ≤ −2% |
|---:|---|---:|---:|---:|---:|---:|---:|
| 0.5% | IS | +59% | 1.92 | 2.4% | +0.54% | 9.2% | 0.0% |
| 0.5% | OOS | +42% | 2.37 | 2.2% | +0.64% | 7.3% | 0.0% |
| 0.7% | IS | +90% | 1.92 | 3.3% | +0.75% | 17.2% | 2.3% |
| 0.7% | OOS | +63% | 2.36 | 3.0% | +0.90% | 18.2% | 0.0% |
| 1.0% | IS | +150% | 1.91 | 4.7% | +1.08% | 28.7% | 3.4% |
| 1.0% | OOS | +101% | 2.34 | 4.3% | +1.29% | 40.0% | 3.6% |
| **1.5%** | IS | +284% | 1.89 | 7.0% | **+1.61%** | 36.8% | 6.9% |
| **1.5%** | OOS | +182% | 2.32 | 6.3% | **+1.94%** | 50.9% | 7.3% |
| 2.0% | IS | +499% | 1.88 | 8.8% | +2.17% | 43.7% | 14.9% |
| 2.0% | OOS | +296% | 2.29 | 8.4% | +2.60% | 52.7% | 7.3% |

**Recommendation: 1.5% per trade** (the `GoldWeeklyTargetBot.cs` default).
Mean weekly ≈ +1.6–1.9%, median ≈ +1.3–2.1%, max drawdown ~6–7%, and about
half of all weeks reach +2%. At 2.0% the mean crosses 2%/week but roughly
doubles the share of losing-worse-than-−2% weeks in-sample (14.9%) — that is
the cost of chasing the target. 0.7% (the repo's other bots' default) is the
conservative profile: ~0.9%/week with 3% drawdown.

## 3. Parameter robustness of the winner (risk 1.5%/trade)

| Lookback | Chandelier ×ATR | IS ret / PF | OOS ret / PF |
|---:|---:|---|---|
| 30 | 2.5 | +722% / 2.49 | +426% / 3.32 |
| 30 | 3.0 | +469% / 2.13 | +274% / 2.52 |
| 30 | 3.5 | +430% / 1.99 | +247% / 2.39 |
| 40 | 2.5 | +414% / 2.18 | +253% / 2.88 |
| **40** | **3.0** | **+284% / 1.89** | **+182% / 2.32** |
| 40 | 3.5 | +273% / 1.79 | +169% / 2.20 |
| 50 | 2.5 | +303% / 2.10 | +141% / 2.33 |
| 50 | 3.0 | +221% / 1.85 | +109% / 1.97 |
| 50 | 3.5 | +227% / 1.78 | +100% / 1.86 |

Every tested combination is profitable in both windows (PF 1.78–3.32), so
the edge is not a parameter artifact. Defaults (40 / 3.0) are kept
conservative rather than cherry-picking the best cell (30 / 2.5).

## 4. Reproduce

```bash
python3 research/backtest.py            # table 1
python3 research/backtest.py --sweep    # tables 2-3
```

See [README.md](README.md) for data setup and caveats. Bar-data numbers are
for ranking only — validate on cTrader tick data before demo/live use.
