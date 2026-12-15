# Gold Weekly Target cBot — XAUUSD (cTrader / Pepperstone Razor)

The "2% per week" bot: `GoldWeeklyTargetBot.cs`. Donchian breakout engine
selected by walk-forward backtest (`research/RESULTS.md` — PF 2.3
out-of-sample, ~6% max drawdown, best of 4 tested engines), wrapped in a
weekly governor that banks the gain once the week's target is reached.

| Component | Rule |
|---|---|
| Engine | Close breaks the 40-bar high/low + EMA(200) M15 + H1 EMA(50) bias + expansion bar ≥ 80% ATR + max chase 1.0 ATR + ATR regime ≥ 25th percentile |
| Exits | SL 4×ATR server-side, chandelier 3×ATR trail (never widened), fixed-gap tighten at +2R, no TP |
| Risk | 1.5% of equity per trade (see sweep below), one position at a time |
| Weekly governor | Stops new entries once week P/L ≥ **2%** of Monday's balance ("banked"); weekly loss limit 4% ends the week |
| Daily guards | 2% daily loss limit, max 4 trades/day, halt after 3 consecutive losses, spread cap as % of ATR |
| Session | Entries 07:00–19:00 UTC only, Friday close-out 20:30 UTC |

Backtest evidence (research harness, 20 months out-of-sample ending 2026-08):
mean **+1.9%/week**, median +2.1%, ~51% of weeks ≥ +2%, only ~7% of weeks
worse than −2%, max drawdown 6.3%. Lower-risk profile at 0.7%/trade:
+0.9%/week, 3% drawdown. Chasing 2%+/week at 2.0% risk doubles the share of
bad weeks — 1.5% is the recommended default.

Install: cTrader Desktop → Automate → New cBot → paste `GoldWeeklyTargetBot.cs`
→ Build → add to an **XAUUSD 15m** chart on **demo** → Play. Backtest on
tick data with commission before any live use. No news filter — pause around
FOMC/NFP/CPI. Trading leveraged gold carries substantial risk; backtests are
estimates, not guarantees.

Time filters note: all cBots here declare `TimeZone = TimeZones.UTC`, so
`Server.Time` is UTC on every broker — Pepperstone's GMT+2/+3 server clock
does not shift the session or Friday close-out. Gold's Friday close on
Pepperstone is 21:00 UTC (US DST) / 22:00 UTC (winter); the 20:30 UTC
close-out always fires before the market shuts.

---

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

---

# DonchianBreakoutBot — XAUUSD / BTCUSD (cTrader / Pepperstone Razor)

Breakout volatilité style Turtle dans `DonchianBreakoutBot.cs`. Entrée sur cassure du
plus haut/bas des N dernières bougies (close-based), sortie par chandelier ATR + canal
opposé M barres. Gère aussi en option les positions du cBot OrderBlockMax (label
`OBMAX01`) avec son propre trailing SL serveur.

## Réglages validés (backtest 1 an, tick data Pepperstone Razor)

| Paramètre | Valeur | Statut |
|---|---|---|
| Breakout Lookback N | **40** | Défaut du code |
| SL ATR Multiplier | **4.0** | Défaut du code |
| Partial Close % At 1R | **0** (désactivé) | Défaut du code |
| Trail Step Min (% of ATR) | **10** | Défaut du code |
| Chandelier ATR Multiplier | 3.0 | Défaut du code |
| Cooldown Bars After Exit | 3 | Défaut du code |

Résultats de la période de validation (15/07/2025 → 30/09/2026) :
**XAUUSD 15m ≈ +16 % net, BTCUSD 15m ≈ +17 % net**, 509 trades sur l'or (39 % de
réussite), sans verrouillage pertes consécutives ni erreur d'ordre. Ces valeurs sont
désormais les défauts du code — ne les changez pas sans re-optimiser sur 1 an minimum.

Sécurités actives : perte journalière max 2 %, pause après 4 pertes consécutives
(journée en cours seulement), filtre de spread en % d'ATR (cap pips OFF — obligatoire
sur BTC chez Pepperstone), cooldown 3 bougies après chaque sortie.

Le bot gère aussi les positions OrderBlockMax (trailing chandelier serveur, SL jamais
élargi, TP jamais touché) : l'attacher au même symbole que OrderBlockMax.

---

# VolumeTpoDeltaBot — Volume Profile + TPO + Delta (cTrader)

Complete cTrader Automate cBot in `VolumeTpoDeltaBot.cs`. No external dependencies,
standard cAlgo API only. Works on any symbol with tick volume; run on a 15m chart.

## Strategy summary

| Component | Rule |
|---|---|
| Volume profile | Per-session (calendar day) tick-volume profile on a fixed pip-size price grid; POC + Value Area (70%) by standard expansion |
| TPO profile | 30-minute TPO periods counting the price range touched; TPO POC drawn on chart |
| Delta | Upticks − downticks per bar from live tick direction (candle-strength fallback on bar data); breakout bar delta must exceed `Min Delta vs Average` × session average |
| Entry | Previous close inside Value Area, close beyond VAH/VAL + buffer |
| Stop loss | By mode: POC, opposite Value Area edge, or ATR × multiplier |
| Take profit | Close 50% at 1R and move SL to breakeven (+2 pip buffer); remainder targets 2.5R |
| Position size | Risk-based: default 0.7% of equity per trade |
| Kill switches | Max 2 trades/day, stop after 2 consecutive losses, 2% daily loss limit, max spread filter |
| Chart | Draws POC (orange), VAH/VAL (blue), TPO POC (gold) each bar |

## Install

Same as the other bots: cTrader Desktop → Automate → New cBot → paste the full
contents of `VolumeTpoDeltaBot.cs` → Build → add to a 15m chart on demo → Play.

## Recommended settings to optimize

- `Min Delta vs Average (x)`: 1.0–1.5 (higher = fewer, stronger breakouts)
- `Breakout Buffer (Pips)`: 0.5–3.0
- `Stop Mode`: test POC vs ATR (POC gives wider stops in trends)
- `Profile Bin Size (Pips)`: scale to the symbol's volatility (2 for FX majors, larger for XAU/BTC)
- `Value Area %`: 65–80

## Important notes

- Delta is exact only with **tick data** backtesting (cTrader: Backtesting →
  Tick data from server) or on live/demo feeds. On bar data the bot falls back
  to a candle-strength estimate, which is a much weaker signal.
- The profile builds per calendar day (UTC) and restarts at midnight; early
  signals wait for `Warm-up Bars` closed candles in the new session.
- Same in-memory TP1 caveat as the other bots: after a mid-trade restart the
  first partial may fire once more for positions opened before the restart.
- No news filter — pause the bot around high-impact releases.
- Trading leveraged products carries substantial risk. Run on demo first and
  treat backtests as estimates, not guarantees.
élargi, TP jamais touché) : l'attacher au même symbole que OrderBlockMax.

---

# OrderBlockMax — Order Blocks M5/M15 + CHoCH M1 (cTrader)

cBot complet dans `OrderBlockMax.cs`. Détecte les order blocks B1-B2-B3 avec imbalance
sur M5/M15, les qualifie par un score 5 étoiles (imbalance, Fibo 0.5, tendance EMA200 M5,
virginité, sweep de liquidité), puis entre sur CHoCH M1 confirmé après retest de la zone.

## Version proportionnelle + sortie suiveuse (mise à jour majeure)

- **Dimensionnement au risque** : le volume est calculé depuis la distance du SL swing M1
  (`risque % ÷ (SL pips × valeur du pip)`), plafonné à `Risque maximal par trade %`.
  Fini les refus "risque swing > plafond" et les lots fixes : chaque trade risque le
  même pourcentage. `Lot plancher` (0 = aucun) ne s'applique que s'il respecte le plafond.
- **Sortie 100 % suiveuse, sans TP** : l'ordre part sans take profit. Le SL suiveur
  s'arme dès que le net couvre spread + commissions, puis suit le meilleur prix avec un
  gap fixe (`Distance suivi (pips)`, défaut **7**), planché au breakeven ; il ne fait que
  se resserrer (pipeline de SL confirmé serveur). Si le prix revient à travers le niveau
  suivi avec profit verrouillé, sortie au marché.
- **Filtre sessions** : deux fenêtres UTC (défaut Londres 07:00–11:00, NY 13:30–16:30)
  + blocage du rollover 21:55–22:15. Hors fenêtre, aucune entrée.
- **Objectif journalier proportionnel** : `Objectif journalier % du solde` (défaut 1 %)
  au lieu d'un montant fixe.
- **Hygiène mémoire** : zones > 2 jours, signaux et historiques Fibo/EMA sont élagués
  (état plus léger en run continu).

Paramètres clés : `Risque maximal par trade %` (2.0), `Budget pertes par OB %` (2.0),
`Distance suivi (pips)` (7.0), `Armer suivi des que net >= 0` (ON), fenêtres de session.

## Symboles recommandés

EURUSD en priorité (spread le plus serré vs SL M1), puis NAS100/US30 avec un gap de
suivi élargi ; XAUUSD possible avec `Marge SL - multiplicateur spread` plus élevé.
Éviter le crypto (gaps weekend vs SL swing M1). Valider sur tick data avant tout réel.

## Migration

L'état local sauvegardé (version 85) est incompatible avec cette version (86) : le bot
affiche "Etat incompatible" au démarrage. Utiliser un nouveau `Identifiant unique`
(ex. `OBMAX02`) ou supprimer le stockage local de l'instance avant de relancer.
élargi, TP jamais touché) : l'attacher au même symbole que OrderBlockMax.

## DonchianBreakoutBot v2 — filtres qualite, heat cap, suivi 2 etages, etat persiste

Nouveautes (chacune desactivable individuellement) :

| Parametre | Defaut | Role |
|---|---|---|
| `Max Heat Total % (own + OBMax)` | **3.0** | Refuse une nouvelle entree si le risque ouvert total (positions Donchian + OrderBlockMax, SL actuels vs entree) + le risque du nouveau trade depasse le plafond. Protège du risque cumulé sur le même symbole. |
| `ATR Regime Min Percentile %` | **25** | Ignore les cassures quand l'ATR(20) est sous son 25e percentile des 100 dernieres barres (chop mort). 0 = off. |
| `Expansion Bar Min (% ATR)` | **80** | Exige que la bougie signal ait une range >= 80 % de l'ATR (filtre les faux breakouts sur bougies etroites). 0 = off. |
| `Max Entry Distance (x ATR)` | **1.0** | Refuse les entrees a plus de 1 ATR au-dela du canal (pas de chase). 0 = off. |
| `Resserrer suivi a 2R (style OBMax)` | **ON** | Au-dela de +2R, le chandelier 3×ATR est remplace par un suivi a gap fixe (`Gap suivi serre (pips)`, defaut **7**), planché au breakeven, jamais elargi — meme mecanisme que le trailing d'OrderBlockMax. |
| Etat persiste | — | Risque initial, meilleur prix, partial-done et halt pertes consecutives sont sauvegardes en LocalStorage : un redemarrage en cours de trade ne re-déclenche plus le partial et conserve le halt. |

**Attention** : les defauts historiques (+16 % / +17 % net sur 1 an) ont ete valides SANS
ces filtres. Revalider sur tick data 1 an avant tout reel ; pour reproduire l'ancien
comportement : heat 0, percentile 0, expansion 0, distance 0, resserrer OFF.

---
# ObmaxProBot (cTrader cBot, C#)

An improved momentum bot for **FX majors** and **Gold (XAUUSD)** on **M5–M15**.

Baseline being improved: `SMA(50) + fast MACD cross + big volume candle` trigger, Obmax style — **no take profit**.

## What's better than the baseline

| Baseline | This bot |
|---|---|
| SMA(50) flat trend filter | EMA(20/50) cross state **+ optional higher-timeframe EMA bias** — reacts faster, fewer flat-market whipsaws |
| "Fast MACD cross" | MACD (9/21/6) signal cross **on closed bar** + histogram slope + optional zero-line filter |
| "Big volume candle" (arbitrary) | **Relative tick-volume spike** (volume ≥ 1.8× its 20-bar average) + **body ≥ 55% of range** — rejects wicks/news spikes |
| Fixed pip stop | **ATR-based stop** (2×ATR) — adapts to gold's volatility vs majors |
| Fixed lots | **Risk-% position sizing** (default 1% per trade) |
| Only a stop | **Trailing chandelier stop** (2.5×ATR), **breakeven move at 1R**, opposite-signal exit, max-duration exit |
| Trades anytime | **Spread filter + session windows + day-of-week switches** |
| Nothing | Loss cooldown, daily loss cap, Friday close-out, max slippage |

## Install

1. cTrader → Automate → New cBot → paste `ObmaxProBot.cs` → Build.
2. Add to a chart of the symbol/timeframe you want (M5 or M15 recommended).

## Classic setup — recommended starting points

### Timeframes / symbols
- **EURUSD, GBPUSD, USDJPY**: M15, defaults as-is.
- **XAUUSD**: M5 or M15; raise `Max Spread (points)` to **350–500** (gold points are much larger), consider `Stop = ATR x` 2.5 and `Trailing = ATR x` 3.0.

### Parameters

| Group | Parameter | Default | Note |
|---|---|---|---|
| Entry | Volume SMA Period | 20 | baseline for the spike |
| Entry | Volume Spike Factor | 1.8 | raise to 2.2 for fewer, cleaner triggers |
| Entry | Min Body % of Range | 55 | candle quality; raise to 65 on M5 |
| Trend | EMA Fast / Slow | 20 / 50 | trend state filter |
| Trend | Use HTF Bias Filter | true | H1 EMA(50) bias — only trade with the bigger flow |
| MACD | Fast / Slow / Signal | 9 / 21 / 6 | "fast MACD" |
| MACD | Require Histogram Slope | true | avoids flat-cross fakeouts |
| MACD | Zero-Line Filter | false | enable for long-bias trend markets |
| Risk | Risk % Per Trade | 1.0 | |
| Risk | ATR Period | 14 | |
| Risk | Stop = ATR x | 2.0 | XAUUSD: 2.5 |
| Risk | Max Spread (points) | 30 | FX majors; XAUUSD: 350–500 |
| Risk | Max Slippage (pips) | 3 | order-range cap |
| Risk | Loss Cooldown (bars) | 10 | pause after 3 straight losses |
| Risk | Daily Loss Cap % | 4.0 | hard stop for the day |
| Exit | Trailing = ATR x | 2.5 | the "no TP" profit engine |
| Exit | Breakeven Trigger (R) | 1.0 | move SL to entry+5pts at 1R |
| Exit | Exit On Opposite Signal | true | flip out when signal reverses |
| Exit | Max Trade Duration (bars) | 60 | time-stop; 0 disables |

### Spreads
- The bot **skips entries when spread > `Max Spread (points)`** — this is what makes M5 scalping viable on majors.
- Typical caps: EURUSD 10–20 pts, GBPUSD 20–30 pts, USDJPY 15–25 pts, XAUUSD 350–500 pts (measure your broker's live spread first: it varies a lot).
- Existing positions are still **trailed and managed** even when the spread filter blocks new entries.

### Sessions (all UTC)
- **London**: 07:00–16:00 — best for EURUSD/GBPUSD.
- **New York**: 12:00–21:00 — overlaps London 12:00–16:00, strongest liquidity.
- **Asia**: 23:00–08:00 — off by default; enable only for JPY/AUD pairs.
- The 12:00–16:00 **London/NY overlap** is where this bot performs best; consider disabling Asia entirely.
- **Friday close-out**: all positions force-closed at 20:30 UTC to avoid weekend gap risk.
- Day switches let you skip e.g. Monday (weekend-gap chop) or NFP Fridays manually.

## Verification workflow
1. Backtest with **tick data** (cTrader "Tick data from server") — bar-based tests lie about the spread filter and trailing stop.
2. Compare vs. the baseline bot on the same window; check profit factor (>1.3), max drawdown, and that profit isn't concentrated in one session.
3. Run on **demo for 2–4 weeks** before live; start at 0.5% risk.

## Risk notice
Trading leveraged FX/metals involves substantial risk. Backtests are not indicative of future results. This bot is a starting framework — validate every parameter on your own broker's data.

---

# ApexMultiAssetBot — multi-asset, multi-symbol portfolio engine (cTrader + MT5)

The flagship bot of this repo: **one instance trades a whole portfolio** — FX, metals,
indices, crypto, commodities — by fusing the validated mechanics of the single-symbol
bots into a single engine with a portfolio-level risk layer. Two platform versions
ship side by side with identical logic and defaults:

| File | Platform |
|---|---|
| `ApexMultiAssetBot.cs` | cTrader Automate (cBot) |
| `ApexMultiAssetBot.mq5` | MetaTrader 5 (Expert Advisor) |

## What it combines

| Mechanic | Source |
|---|---|
| Close-based N-bar Donchian breakout, EMA(200) trend filter | DonchianBreakoutBot |
| MACD cross + EMA cross state + HTF EMA bias + tick-volume spike + body-quality candle | ObmaxProBot |
| ATR regime percentile, expansion-bar, max-chase quality filters | DonchianBreakoutBot v2 |
| ATR chandelier trail + OBMax-style fixed-gap tighten at +2R (floored at BE) | DonchianBreakoutBot v2 / OrderBlockMax |
| Session windows (London/NY/Asia), day switches, Friday close-out | ObmaxProBot |
| Portfolio heat cap + persisted state (partial-done, best move, halt) | DonchianBreakoutBot v2 |
| Trailing-only exits (no TP) | OrderBlockMax |
| Equity-spike capture (basket profit lock) | OrderBlockSpike |

New on top of all of them:

- **Three strategy modes**: `Donchian`, `Momentum`, or `Confluence` (default: a
  breakout only fires when momentum agrees — MACD side, volume spike, body quality).
- **Correlation bucket heat caps**: positions are classified into
  Metals / FX / Indices / Crypto / Commodities buckets and capped separately, so
  you never stack 4 correlated USD-long trades.
- **Equity trailing drawdown stop**: flattens everything and halts for the day if
  equity drops X % below its persisted running peak.
- **Rollover blackout** (21:55–22:15 UTC) — no entries during spread blowout.
- **Max positions total / per symbol**, basket-wide consecutive-loss halt,
  optional flatten-all on the daily loss limit.
- **ATR-% spread cap** that works identically on gold, FX, BTC and indices
  (fixed-pip caps don't transfer across assets).

## Strategy modes

| Mode | Entry rule |
|---|---|
| `Donchian` | Close breaks the N-bar (default 40) high/low + EMA(200) trend filter + quality filters |
| `Momentum` | Bull/bear candle + MACD line/signal cross (on closed bar) + EMA(20/50) state + H1 EMA(50) bias |
| `Confluence` (default) | Donchian breakout AND momentum agreement (MACD side + volume ≥ 1.8× 20-bar average + body ≥ 55 % of range) |
| `OrderBlockSMC` | B1-B2-B3 order block + FVG from OrderBlockMax: zones on the entry timeframe, CHoCH entry on a separate trigger timeframe — see below |

## Order Block (SMC) mode

Set `Strategy Mode = OrderBlockSMC` to trade the Smart Money Concepts engine ported
from `OrderBlockMax.cs`:

1. **Detection (B1-B2-B3 + FVG)** — exactly the pattern validated in OrderBlockMax:
   B1 is a counter-trend candle, B3 a displacement candle that gaps beyond B1's
   extreme (bullish: B3's low is above B1's high — that gap is the fair value
   gap). The zone is B1's full candle range.
2. **Quality score (0-4 stars)** — trend alignment (EMA200), impulse size
   (≥ 1.5× ATR), displacement body (≥ 60 % of range), and displacement beyond the
   20-bar range. Only zones with ≥ `Min OB Quality Score` (default 3) are kept.
3. **Zone lifecycle** — one active zone per symbol; invalidated when price closes
   through the far side or after `Max Zone Age` bars (default 60).
4. **Entry (CHoCH, on the trigger timeframe)** — like OrderBlockMax, the engine is
   two-timeframe: zones are detected on the chart/entry timeframe, while entries
   evaluate on `OB Trigger Timeframe` (default M1). On each new trigger-TF bar,
   the engine checks whether price has retested the zone and whether the
   trigger-TF close is beyond the most recent swing point (fractal within
   `CHoCH Swing Lookback`, default 12 bars) — that close confirms the change of
   character and fires the market order.
5. **Structural SL** — beyond the zone ± `SL Buffer Beyond Zone` (default 0.5× ATR)
   instead of the ATR multiple; sizing still uses the real SL distance.
6. **Exits** — unchanged: shared chandelier trail, +2R tighten, basket guards.

Like OrderBlockMax, the SMC engine runs on two timeframes (zones on the entry
timeframe, e.g. M15, and the CHoCH trigger on `OB Trigger Timeframe`, e.g. M1).
Differences vs the standalone `OrderBlockMax.cs`: no Fibonacci/liquidity-sweep
stars, zones are not drawn, and risk/exits go through Apex's portfolio layer
(heat caps, trailing engine, basket guards). Use OrderBlockMax directly if you
want the drawings and Fibonacci extras on one symbol.

## Portfolio risk layer (defaults)

- Risk % per trade: **0.5** (sized from the actual SL distance, per-symbol pip value)
- SL: **3.0 × ATR(20)** — no take profit, exits are trailing-based
- Portfolio heat cap: **4 %** of equity (sum of SL-based risk of all open bot positions)
- Bucket heat cap: **3 %** per correlation bucket
- Daily loss limit: **2 %** (flattens basket, blocks entries until next UTC day)
- Max consecutive losses: **6** (basket-wide, halts for the day)
- Equity trailing stop: **6 %** below persisted peak equity
- Basket profit lock: **2 %** of day-start balance (closes everything on the spike)
- Max spread: **25 % of ATR** per symbol

## Exits

ATR chandelier trail (3× ATR, server-side SL, never widened) → once the position
reaches **+2R** the trail switches to an OBMax-style fixed gap (7 pips) floored at
breakeven and only tightens. Optional: BE move at 1R, partial close at 1R,
opposite M-bar (10) channel exit, max trade duration, Friday 20:30 UTC close-out.

## Install — cTrader

1. cTrader Desktop → **Automate** → **New cBot** → paste the full contents of
   `ApexMultiAssetBot.cs` → **Build** (0 errors on cTrader 4.x/5.x).
2. Add it to **one** chart of any traded symbol (15m recommended). The bot
   subscribes to every symbol in the `Symbols` list itself via `MarketData.GetBars`.
3. Check the log: every symbol prints `Watching <symbol> [<bucket>]`. Symbols your
   broker names differently are skipped with a warning — fix the list to match
   (e.g. Pepperstone: `XAUUSD,EURUSD,GBPUSD,USDJPY,BTCUSD,NAS100`).
4. Backtest on **tick data** with multiple symbols enabled before any live use.

## Install — MetaTrader 5

1. MT5 → **File → Open Data Folder → MQL5/Experts** → copy `ApexMultiAssetBot.mq5`
   there, then compile in MetaEditor (0 errors).
2. Attach to **one** chart (15m recommended), enable **Algo Trading**.
3. The EA auto-enables every symbol in the list in Market Watch and creates its own
   indicator handles per symbol. Identify its trades by **magic number** (default 329655).
4. State (equity peak, per-position best move, partial-done) persists in terminal
   Global Variables, so a restart keeps the drawdown anchor and trailing state.
5. Backtest with **Every tick based on real ticks**; MT5 supports the multi-symbol
   portfolio natively in the strategy tester.

## Recommended starting portfolio

| Bucket | Symbols | Notes |
|---|---|---|
| Metals | XAUUSD | 15m defaults as validated in DonchianBreakoutBot |
| FX majors | EURUSD, GBPUSD, USDJPY | Confluence mode filters chop well |
| Crypto | BTCUSD | 24/7 — ignores session windows by default |
| Indices | NAS100 | Rollover blackout and Friday close protect against gaps |

Suggested conservative profile: risk 0.3–0.5 %, heat cap 3–4 %, daily loss 1.5–2 %,
equity stop 5–6 %. Re-optimize per symbol on tick data before live use.

## Important notes

- Trading leveraged products across multiple asset classes carries substantial
  risk. Run on **demo for at least a month**; treat backtests as estimates.
- The portfolio caps are only as good as the symbol list — keep it small
  (4–8 symbols) and diversified across buckets.
- Same in-memory caveats as the other bots: after a mid-trade restart the first
  partial may fire once more for positions opened before the restart (MT5
  persists partial-done in Global Variables; cTrader persists in LocalStorage).
- No news filter — pause the bot around FOMC, NFP and CPI.

---

# Order Flow Suite — DOM + Footprint indicators (cTrader)

Two overlay indicators, no dependencies, standard cAlgo API only,
`AccessRights.None`:

| File | What it shows |
|---|---|
| `ProfessionalDom.cs` | Live depth-of-market ladder drawn next to the current bar |
| `OrderFlowFootprint.cs` | Bid x Ask footprint clusters inside each candle |

## ProfessionalDom

- Per-price aggregated depth for both sides; bars scaled to the largest level
  and shaded by weight (brighter = heavier).
- Cumulative depth per side (running totals from best price outward).
- Header readout: total bid x ask, spread in pips, side-imbalance alert once
  one side dominates by the configured ratio (default 2.0).
- Volume in Units / Lots / Millions; refresh throttled to ~80 ms.
- Depth is limited to what the broker streams (typically ~10 levels per side).

## OrderFlowFootprint

- Volume split into bid-side / ask-side counts per price bucket
  (bucket size in ticks), with per-bar **delta** printed below each bar.
- **Diagonal imbalance**: a cell flags when its ask volume >= ratio x the bid
  volume one row lower (buy) or its bid volume >= ratio x the ask volume one
  row higher (sell); default ratio 3.0.
- **Stacked imbalance**: outlined boxes around runs of >= 3 consecutive
  flagged rows.
- **POC**: translucent band across the heaviest cluster of each bar.
- Rows are trimmed around the POC when a bar has more clusters than
  "Max Rows" (default 15).

## Install

cTrader Desktop → Automate → **New Indicator** (one per file) → paste the
`.cs` contents → Build (Ctrl+B) → add from Indicators > Custom to any chart.

## Data basis (footprint)

cAlgo does not expose the trade tape, so the footprint classifies **quote
ticks** with the tick rule (uptick = buy aggression, downtick = sell
aggression, unchanged carries the previous side). Volumes are tick counts,
not exchanged lots — a consistent proxy that leads price well, but it will
not equal true traded volume.

## Suggested settings

| Use | DOM | Footprint |
|---|---|---|
| FX majors scalping | 10 levels, Lots | cluster 1 tick, ratio 3.0, stacked 3 |
| Indices / wide-tick crypto | 10 levels, Millions | cluster 2–4 ticks, Max Rows 10–12 |
| News / volatile sessions | imbalance alert 2.5 | ratio 3.5–4.0 to cut noise |
