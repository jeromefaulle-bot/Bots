#!/usr/bin/env python3
"""XAUUSD strategy research harness.

Compares candidate M15 strategies on real M5 bars with realistic trading costs,
run through one position-sizing / risk-governor model, then reports weekly
return statistics against the "2% per week" target.

Data: MT5-exported M5 CSV (tab separated, MetaTrader header row), e.g.
    research/data/XAUUSD_M5.csv   (git-ignored, see research/README.md)

Usage:
    python3 research/backtest.py --csv research/data/XAUUSD_M5.csv

Pure standard library. All times are treated as UTC (verify your feed's server
timezone before trusting session-dependent results).
"""

import argparse
import csv
import math
from datetime import datetime, timedelta

# Tunable cost / account model (Pepperstone Razor-like defaults)
SPREAD_USD = 0.35            # quoted spread; half paid on each side
COMMISSION_PER_OZ_RT = 0.07  # $3.5 per lot per side, 1 lot = 100 oz
START_EQUITY = 10_000.0
RISK_PCT = 0.7               # % of equity risked per trade
DAILY_LOSS_LIMIT_PCT = 2.0
MAX_TRADES_PER_DAY = 4
MAX_CONSEC_LOSSES_PER_DAY = 3
IS_END = "2025-08-01"        # walk-forward split: in-sample / out-of-sample


def load_m5(path):
    bars = []
    with open(path, newline="") as f:
        reader = csv.reader(f, delimiter="\t")
        header = next(reader)
        idx = {name.strip("<>").upper(): i for i, name in enumerate(header)}
        for row in reader:
            if len(row) < len(header):
                continue
            t = datetime.strptime(row[idx["DATE"]] + " " + row[idx["TIME"]],
                                  "%Y.%m.%d %H:%M:%S")
            bars.append((t,
                         float(row[idx["OPEN"]]), float(row[idx["HIGH"]]),
                         float(row[idx["LOW"]]), float(row[idx["CLOSE"]])))
    bars.sort(key=lambda b: b[0])
    return bars


def aggregate(bars, minutes):
    out = []
    cur = None
    for t, o, h, l, c in bars:
        bucket = t.replace(minute=(t.minute // minutes) * minutes, second=0)
        if cur is None or cur[0] != bucket:
            if cur is not None:
                out.append(cur)
            cur = [bucket, o, h, l, c]
        else:
            cur[2] = max(cur[2], h)
            cur[3] = min(cur[3], l)
            cur[4] = c
    if cur is not None:
        out.append(cur)
    return out


# --------------------------------------------------------------------------
def ema_series(vals, period):
    out = [None] * len(vals)
    if len(vals) < period:
        return out
    k = 2.0 / (period + 1)
    e = sum(vals[:period]) / period
    out[period - 1] = e
    for i in range(period, len(vals)):
        e = vals[i] * k + e * (1 - k)
        out[i] = e
    return out


def rsi_series(closes, period):
    out = [None] * len(closes)
    if len(closes) <= period:
        return out
    gains = losses = 0.0
    for i in range(1, period + 1):
        d = closes[i] - closes[i - 1]
        gains += max(d, 0.0)
        losses += max(-d, 0.0)
    ag, al = gains / period, losses / period
    out[period] = 100.0 if al == 0 else 100.0 - 100.0 / (1.0 + ag / al)
    for i in range(period + 1, len(closes)):
        d = closes[i] - closes[i - 1]
        ag = (ag * (period - 1) + max(d, 0.0)) / period
        al = (al * (period - 1) + max(-d, 0.0)) / period
        out[i] = 100.0 if al == 0 else 100.0 - 100.0 / (1.0 + ag / al)
    return out


def atr_series(bars, period):
    out = [None] * len(bars)
    trs = []
    for i in range(len(bars)):
        _, o, h, l, c = bars[i]
        if i == 0:
            tr = h - l
        else:
            pc = bars[i - 1][4]
            tr = max(h - l, abs(h - pc), abs(l - pc))
        trs.append(tr)
        if i >= period - 1:
            out[i] = sum(trs[i - period + 1:i + 1]) / period
    return out


def adx_series(bars, period):
    n = len(bars)
    out = [None] * n
    if n < 2 * period + 2:
        return out
    str_ = sp = sn = 0.0
    dxs = []
    for i in range(1, n):
        _, _, h, l, _ = bars[i]
        ph, pl = bars[i - 1][2], bars[i - 1][3]
        tr = max(h - l, abs(h - ph), abs(l - pl))
        up, dn = h - ph, pl - l
        pdm = up if up > dn and up > 0 else 0.0
        ndm = dn if dn > up and dn > 0 else 0.0
        if i <= period:
            str_ += tr
            sp += pdm
            sn += ndm
            if i == period:
                pdi = 100.0 * sp / str_ if str_ else 0.0
                ndi = 100.0 * sn / str_ if str_ else 0.0
                dx = 100.0 * abs(pdi - ndi) / (pdi + ndi) if (pdi + ndi) else 0.0
                dxs.append(dx)
        else:
            str_ = str_ - str_prev + tr
            sp = sp - sp_prev + pdm
            sn = sn - sn_prev + ndm
            pdi = 100.0 * sp / str_ if str_ else 0.0
            ndi = 100.0 * sn / str_ if str_ else 0.0
            dx = 100.0 * abs(pdi - ndi) / (pdi + ndi) if (pdi + ndi) else 0.0
            dxs.append(dx)
            if len(dxs) == period:
                out[i] = sum(dxs) / period
            elif len(dxs) > period:
                out[i] = (out[i - 1] * (period - 1) + dx) / period
        str_prev, sp_prev, sn_prev = str_, sp, sn
    return out


# --------------------------------------------------------------------------
class Position:
    __slots__ = ("side", "units", "entry", "sl", "tp1", "final_tp",
                 "sl_dist", "tp1_frac", "partial_done", "peak",
                 "open_time", "open_bar_m5")

    def __init__(self, side, units, entry, sl, tp1, final_tp, sl_dist,
                 tp1_frac, open_time, open_bar_m5):
        self.side = side
        self.units = units
        self.entry = entry
        self.sl = sl
        self.tp1 = tp1
        self.final_tp = final_tp
        self.sl_dist = sl_dist
        self.tp1_frac = tp1_frac
        self.partial_done = False
        self.peak = entry
        self.open_time = open_time
        self.open_bar_m5 = open_bar_m5


class Sim:
    """M5-resolution event engine; strategies decide on closed M15 bars."""

    def __init__(self, m5, m15, h1, strategy, risk_pct=RISK_PCT,
                 daily_loss_limit=DAILY_LOSS_LIMIT_PCT,
                 max_trades=MAX_TRADES_PER_DAY,
                 max_consec=MAX_CONSEC_LOSSES_PER_DAY,
                 spread=SPREAD_USD, commission=COMMISSION_PER_OZ_RT):
        self.m5 = m5
        self.m15 = m15
        self.h1 = h1
        self.s = strategy
        self.risk_pct = risk_pct
        self.daily_loss_limit = daily_loss_limit
        self.max_trades = max_trades
        self.max_consec = max_consec
        self.spread = spread
        self.commission = commission

    def run(self):
        s = self.s
        m5, m15 = self.m5, self.m15
        f15 = s.m15_setup(m15)
        h1f = s.h1_setup(self.h1)
        self.f15 = f15
        self.h1f = h1f

        self.equity = START_EQUITY
        self.equity_curve = []
        self.pos = None
        self.trades = []
        self.day = None
        self.day_start_equity = START_EQUITY
        self.day_pnl = 0.0
        self.day_trades = 0
        self.day_consec_losses = 0
        self.pending = None
        self.last_j = -1
        self.prev_j = -1

        h1_ptr = 0
        m15_ptr = 0
        n15 = len(m15)
        for i, (t, o, h, l, c) in enumerate(m5):
            day = t.date()
            if day != self.day:
                self.day = day
                self.day_start_equity = self.equity
                self.day_pnl = 0.0
                self.day_trades = 0
                self.day_consec_losses = 0

            # advance M15 pointer: index of last fully closed M15 bar
            while m15_ptr < n15 and m15[m15_ptr][0] < t:
                m15_ptr += 1
            self.last_j = m15_ptr - 1

            if self.pos:
                self._manage(i, t, o, h, l, c)

            if self.pending is not None and self.pos is None:
                self._open_pending(i, t, o)

            j = self.last_j
            new_bar = j > self.prev_j
            if new_bar:
                self.prev_j = j
            if (new_bar and j >= 0 and not self.pos and self.pending is None
                    and self.day_trades < self.max_trades
                    and self.day_consec_losses < self.max_consec
                    and self.day_pnl > -self.daily_loss_limit / 100.0
                    * self.day_start_equity):
                key = t.replace(minute=0, second=0)
                while h1_ptr < len(self.h1) and self.h1[h1_ptr][0] < key:
                    h1_ptr += 1
                cur_h1 = h1f[h1_ptr - 1] if h1_ptr > 0 else None
                sig = s.on_bar(j, m15, f15, cur_h1, t)
                if sig is not None:
                    self.pending = sig
            self.equity_curve.append((t, self.equity))
        self._close_at_end()
        return self._stats()

    # -- position management on each M5 bar -----------------------------
    def _manage(self, i, t, o, h, l, c):
        p = self.pos
        exit_px = None
        if p.side == "long":
            if l <= p.sl:
                exit_px = p.sl - self.spread / 2.0
            elif p.final_tp and h >= p.final_tp:
                exit_px = p.final_tp - self.spread / 2.0
        else:
            if h >= p.sl:
                exit_px = p.sl + self.spread / 2.0
            elif p.final_tp and l <= p.final_tp:
                exit_px = p.final_tp + self.spread / 2.0
        if exit_px is not None:
            self._exit(p, exit_px, t, "exit")
            return

        # TP1: full or partial
        if not p.partial_done and p.tp1 and p.tp1_frac > 0:
            hit = (p.side == "long" and h >= p.tp1) or \
                  (p.side == "short" and l <= p.tp1)
            if hit:
                if p.tp1_frac >= 1.0:
                    px = p.tp1 - self.spread / 2.0 if p.side == "long" \
                        else p.tp1 + self.spread / 2.0
                    self._exit(p, px, t, "exit")
                    return
                closed = p.units * p.tp1_frac
                px = p.tp1 - self.spread / 2.0 if p.side == "long" \
                    else p.tp1 + self.spread / 2.0
                pnl = (px - p.entry) * closed
                if p.side == "short":
                    pnl = -pnl
                pnl -= closed * self.commission
                self._book(pnl)
                self.trades.append((pnl, p.open_time, t, "tp1"))
                p.units -= closed
                p.partial_done = True
                buf = 0.10
                p.sl = p.entry + buf if p.side == "long" else p.entry - buf

        p.peak = max(p.peak, h) if p.side == "long" else min(p.peak, l)
        new_sl = self.s.trail(p, self.m15, self.f15, self.last_j, self.m5, i)
        if new_sl is not None:
            if p.side == "long" and new_sl > p.sl:
                p.sl = new_sl
            elif p.side == "short" and new_sl < p.sl:
                p.sl = new_sl
        if self.s.time_exit(p, t):
            px = c - self.spread / 2.0 if p.side == "long" \
                else c + self.spread / 2.0
            self._exit(p, px, t, "time")

    def _exit(self, p, px, t, kind):
        pnl = (px - p.entry) * p.units
        if p.side == "short":
            pnl = -pnl
        pnl -= p.units * self.commission
        self._book(pnl)
        self.trades.append((pnl, p.open_time, t, kind))
        if pnl < 0:
            self.day_consec_losses += 1
        else:
            self.day_consec_losses = 0
        self.pos = None

    def _open_pending(self, i, t, o):
        sig = self.pending
        self.pending = None
        side = sig["side"]
        sl_dist = sig["sl_dist"]
        if sl_dist <= 0:
            return
        entry = o + self.spread / 2.0 if side == "long" \
            else o - self.spread / 2.0
        risk_usd = self.equity * self.risk_pct / 100.0
        units = risk_usd / sl_dist
        tp1_r = sig.get("tp1_r", 0.0)
        ftp_r = sig.get("final_tp_r", 0.0)
        if side == "long":
            sl = entry - sl_dist
            tp1 = entry + tp1_r * sl_dist if tp1_r else 0.0
            ftp = entry + ftp_r * sl_dist if ftp_r else 0.0
        else:
            sl = entry + sl_dist
            tp1 = entry - tp1_r * sl_dist if tp1_r else 0.0
            ftp = entry - ftp_r * sl_dist if ftp_r else 0.0
        self.pos = Position(side, units, entry, sl, tp1, ftp, sl_dist,
                            sig.get("tp1_frac", 0.5), t, i)
        self.day_trades += 1

    def _close_at_end(self):
        if self.pos:
            p = self.pos
            last = self.m5[-1]
            px = last[4] - self.spread / 2.0 if p.side == "long" \
                else last[4] + self.spread / 2.0
            self._exit(p, px, last[0], "eod")

    def _book(self, pnl):
        self.equity += pnl
        self.day_pnl += pnl

    def _stats(self):
        rows = self.trades
        pnls = [t[0] for t in rows]
        if not pnls:
            return {"trades": 0, "total_return_pct": 0.0}
        wins = [x for x in pnls if x > 0]
        losses = [x for x in pnls if x <= 0]
        gross_w, gross_l = sum(wins), -sum(losses)
        maxdd = 0.0
        run_peak = START_EQUITY
        for _, e in self.equity_curve:
            run_peak = max(run_peak, e)
            maxdd = max(maxdd, (run_peak - e) / run_peak)
        closed = [t for t in rows if t[3] != "tp1"]
        return {
            "trades": len(closed),
            "win_rate_pct": 100.0 * len(wins) / len(pnls),
            "profit_factor": gross_w / gross_l if gross_l > 0 else float("inf"),
            "max_drawdown_pct": maxdd * 100,
            "total_return_pct": (self.equity / START_EQUITY - 1) * 100,
        }


def weekly_stats(equity_curve):
    weeks = {}
    for t, eq in equity_curve:
        monday = t.date() - timedelta(days=t.weekday())
        weeks[monday] = eq
    keys = sorted(weeks)
    rets = [weeks[b] / weeks[a] - 1.0 for a, b in zip(keys, keys[1:])
            if weeks[a] > 0]
    if not rets:
        return {}
    n = len(rets)
    s = sorted(rets)
    mean = sum(rets) / n
    med = s[n // 2] if n % 2 else (s[n // 2 - 1] + s[n // 2]) / 2
    return {
        "weeks": n,
        "mean_weekly_pct": mean * 100,
        "median_weekly_pct": med * 100,
        "pct_weeks_positive": 100.0 * sum(1 for r in rets if r > 0) / n,
        "pct_weeks_ge_2pct": 100.0 * sum(1 for r in rets if r >= 0.02) / n,
        "pct_weeks_le_neg2pct": 100.0 * sum(1 for r in rets if r <= -0.02) / n,
        "worst_week_pct": s[0] * 100,
        "best_week_pct": s[-1] * 100,
    }


def fmt_stats(tag, st, wk):
    if st.get("trades", 0) == 0:
        return f"{tag:<30}  no trades"
    return (f"{tag:<30} ret {st['total_return_pct']:7.1f}%  "
            f"trades {st['trades']:5d}  WR {st['win_rate_pct']:5.1f}%  "
            f"PF {st['profit_factor']:5.2f}  DD {st['max_drawdown_pct']:5.1f}%"
            f" | wk mean {wk.get('mean_weekly_pct', 0):6.2f}%"
            f"  med {wk.get('median_weekly_pct', 0):6.2f}%"
            f"  + {wk.get('pct_weeks_positive', 0):5.1f}%"
            f"  >=2% {wk.get('pct_weeks_ge_2pct', 0):5.1f}%"
            f"  <=-2% {wk.get('pct_weeks_le_neg2pct', 0):5.1f}%")


# ==========================================================================
class TrendPullback:
    """1H trend bias; M15 pullback to EMA20 with rejection candle + RSI."""
    name = "trend_pullback"

    def __init__(self, sl_atr=1.8, adx_min=18.0, session=(7, 17),
                 rsi_buy=45.0, trail_atr=2.0, session_close=True):
        self.sl_atr = sl_atr
        self.adx_min = adx_min
        self.session = session
        self.rsi_buy = rsi_buy
        self.trail_atr = trail_atr
        self.session_close = session_close

    def h1_setup(self, h1):
        closes = [b[4] for b in h1]
        e20 = ema_series(closes, 20)
        e50 = ema_series(closes, 50)
        return list(zip(e20, e50))

    def m15_setup(self, m15):
        closes = [b[4] for b in m15]
        return {
            "ema20": ema_series(closes, 20),
            "rsi": rsi_series(closes, 14),
            "adx": adx_series(m15, 14),
            "atr": atr_series(m15, 14),
        }

    def on_bar(self, j, m15, f, h1f, t):
        if j < 60 or h1f is None:
            return None
        atr, adx, rsi = f["atr"][j], f["adx"][j], f["rsi"][j]
        if atr is None or adx is None or rsi is None:
            return None
        if not (self.session[0] <= t.hour < self.session[1]):
            return None
        if adx < self.adx_min:
            return None
        e20h, e50h = h1f
        if e20h is None or e50h is None:
            return None
        e20 = f["ema20"][j]
        c, o = m15[j][4], m15[j][1]
        rng = m15[j][2] - m15[j][3]
        if rng <= 0:
            return None
        if e20h > e50h and c > e50h and m15[j][3] <= e20 and c > o \
                and (c - m15[j][3]) / rng > 0.6 and rsi > self.rsi_buy:
            return {"side": "long", "sl_dist": self.sl_atr * atr,
                    "tp1_r": 1.0, "tp1_frac": 0.5}
        if e20h < e50h and c < e50h and m15[j][2] >= e20 and c < o \
                and (m15[j][2] - c) / rng > 0.6 and rsi < 100 - self.rsi_buy:
            return {"side": "short", "sl_dist": self.sl_atr * atr,
                    "tp1_r": 1.0, "tp1_frac": 0.5}
        return None

    def trail(self, pos, m15, f, j, m5, i5):
        if not pos.partial_done or j < 14 or f["atr"][j] is None:
            return None
        atr = f["atr"][j]
        if pos.side == "long":
            hh = max(m15[k][2] for k in range(max(0, j - 32), j + 1))
            return hh - self.trail_atr * atr
        ll = min(m15[k][3] for k in range(max(0, j - 32), j + 1))
        return ll + self.trail_atr * atr

    def time_exit(self, pos, t):
        if not self.session_close:
            return False
        return t.hour >= self.session[1]


class DonchianBreakout:
    """Close-based N-bar breakout with EMA200 bias and ATR chandelier exit."""
    name = "donchian_breakout"

    def __init__(self, lookback=40, sl_atr=4.0, trail_atr=3.0,
                 session=(7, 19), max_chase_atr=1.0, min_range_atr=0.8):
        self.lookback = lookback
        self.sl_atr = sl_atr
        self.trail_atr = trail_atr
        self.session = session
        self.max_chase_atr = max_chase_atr
        self.min_range_atr = min_range_atr

    def h1_setup(self, h1):
        return ema_series([b[4] for b in h1], 50)

    def m15_setup(self, m15):
        closes = [b[4] for b in m15]
        return {"ema200": ema_series(closes, 200), "atr": atr_series(m15, 14)}

    def on_bar(self, j, m15, f, h1f, t):
        if j < max(self.lookback + 1, 200) or f["atr"][j] is None:
            return None
        if not (self.session[0] <= t.hour < self.session[1]):
            return None
        if h1f is None:
            return None
        atr = f["atr"][j]
        c = m15[j][4]
        if m15[j][2] - m15[j][3] < self.min_range_atr * atr:
            return None
        hh = max(m15[k][2] for k in range(j - self.lookback, j))
        ll = min(m15[k][3] for k in range(j - self.lookback, j))
        e200 = f["ema200"][j]
        if e200 is None:
            return None
        if c > hh and c - hh <= self.max_chase_atr * atr and c > e200 \
                and c > h1f:
            return {"side": "long", "sl_dist": self.sl_atr * atr,
                    "tp1_r": 0.0, "tp1_frac": 0.0}
        if c < ll and ll - c <= self.max_chase_atr * atr and c < e200:
            return {"side": "short", "sl_dist": self.sl_atr * atr,
                    "tp1_r": 0.0, "tp1_frac": 0.0}
        return None

    def trail(self, pos, m15, f, j, m5, i5):
        if j < 14 or f["atr"][j] is None:
            return None
        atr = f["atr"][j]
        if pos.side == "long":
            hh = max(m15[k][2] for k in range(max(0, j - 96), j + 1))
            return hh - self.trail_atr * atr
        ll = min(m15[k][3] for k in range(max(0, j - 96), j + 1))
        return ll + self.trail_atr * atr

    def time_exit(self, pos, t):
        return t.weekday() == 4 and t.hour >= 20 and t.minute >= 30


class LondonBreakout:
    """Break of the 00:00-07:00 UTC Asian range during the London session."""
    name = "london_breakout"

    def __init__(self, range_end=7, buffer_atr=0.10, sl_atr=1.5,
                 max_range_atr=3.0, tp1_r=1.0, session_close=16):
        self.range_end = range_end
        self.buffer_atr = buffer_atr
        self.sl_atr = sl_atr
        self.max_range_atr = max_range_atr
        self.tp1_r = tp1_r
        self.session_close = session_close

    def h1_setup(self, h1):
        return [None] * len(h1)

    def m15_setup(self, m15):
        ranges = {}
        for t, o, h, l, c in m15:
            if t.hour < self.range_end:
                d = t.date()
                r = ranges.setdefault(d, [None, None])
                r[0] = h if r[0] is None else max(r[0], h)
                r[1] = l if r[1] is None else min(r[1], l)
        return {"ranges": ranges, "atr": atr_series(m15, 14)}

    def on_bar(self, j, m15, f, h1f, t):
        if j < 30:
            return None
        if not (self.range_end <= t.hour < self.session_close):
            return None
        d = t.date()
        rng = f["ranges"].get(d)
        atr = f["atr"][j]
        if not rng or rng[0] is None or atr is None:
            return None
        if rng[0] - rng[1] > self.max_range_atr * atr:
            return None
        c = m15[j][4]
        buf = self.buffer_atr * atr
        if c > rng[0] + buf:
            return {"side": "long", "sl_dist": self.sl_atr * atr,
                    "tp1_r": self.tp1_r, "tp1_frac": 0.5}
        if c < rng[1] - buf:
            return {"side": "short", "sl_dist": self.sl_atr * atr,
                    "tp1_r": self.tp1_r, "tp1_frac": 0.5}
        return None

    def trail(self, pos, m15, f, j, m5, i5):
        return None

    def time_exit(self, pos, t):
        return t.hour >= self.session_close


class MeanReversion:
    """RSI(2) extreme fade toward the mean, only with the M15 trend."""
    name = "mean_reversion"

    def __init__(self, rsi_len=2, rsi_buy=8.0, bb=20, bb_k=2.0,
                 sl_atr=2.0, target_r=1.5, session=(7, 20), trend_ema=200):
        self.rsi_len = rsi_len
        self.rsi_buy = rsi_buy
        self.bb = bb
        self.bb_k = bb_k
        self.sl_atr = sl_atr
        self.target_r = target_r
        self.session = session
        self.trend_ema = trend_ema

    def h1_setup(self, h1):
        return [None] * len(h1)

    def m15_setup(self, m15):
        closes = [b[4] for b in m15]
        n = self.bb
        means = [None] * len(closes)
        sds = [None] * len(closes)
        for i in range(n - 1, len(closes)):
            w = closes[i - n + 1:i + 1]
            m = sum(w) / n
            v = sum((x - m) ** 2 for x in w) / n
            means[i] = m
            sds[i] = math.sqrt(v)
        return {"rsi": rsi_series(closes, self.rsi_len),
                "mid": means, "sd": sds,
                "ema200": ema_series(closes, self.trend_ema),
                "atr": atr_series(m15, 14)}

    def on_bar(self, j, m15, f, h1f, t):
        if j < 210:
            return None
        if not (self.session[0] <= t.hour < self.session[1]):
            return None
        rsi, atr = f["rsi"][j], f["atr"][j]
        mid, sd = f["mid"][j], f["sd"][j]
        e200, c = f["ema200"][j], m15[j][4]
        if rsi is None or atr is None or e200 is None:
            return None
        lower = mid - self.bb_k * sd
        upper = mid + self.bb_k * sd
        if c > e200 and rsi < self.rsi_buy and c < lower:
            return {"side": "long", "sl_dist": self.sl_atr * atr,
                    "tp1_r": self.target_r, "tp1_frac": 1.0}
        if c < e200 and rsi > 100 - self.rsi_buy and c > upper:
            return {"side": "short", "sl_dist": self.sl_atr * atr,
                    "tp1_r": self.target_r, "tp1_frac": 1.0}
        return None

    def trail(self, pos, m15, f, j, m5, i5):
        return None

    def time_exit(self, pos, t):
        return False


# --------------------------------------------------------------------------
def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--csv", default="research/data/XAUUSD_M5.csv")
    ap.add_argument("--risk", type=float, default=RISK_PCT)
    ap.add_argument("--sweep", action="store_true",
                    help="risk sweep + Donchian parameter grid instead of the "
                         "default strategy comparison")
    args = ap.parse_args()

    m5 = load_m5(args.csv)
    print(f"Loaded {len(m5)} M5 bars: {m5[0][0]} -> {m5[-1][0]}")
    m15 = aggregate(m5, 15)
    h1 = aggregate(m5, 60)

    split = datetime.strptime(IS_END, "%Y-%m-%d")
    is_data = ([b for b in m5 if b[0] < split],
               [b for b in m15 if b[0] < split],
               [b for b in h1 if b[0] < split])
    oos_data = ([b for b in m5 if b[0] >= split],
                [b for b in m15 if b[0] >= split],
                [b for b in h1 if b[0] >= split])
    print(f"IS  : {is_data[0][0][0].date()} -> {is_data[0][-1][0].date()}")
    print(f"OOS : {oos_data[0][0][0].date()} -> {oos_data[0][-1][0].date()}")
    print(f"Costs: spread ${SPREAD_USD} + ${COMMISSION_PER_OZ_RT}/oz RT | "
          f"risk {args.risk}%/trade | daily stop {DAILY_LOSS_LIMIT_PCT}%")
    print()

    strategies = [TrendPullback(), DonchianBreakout(),
                  LondonBreakout(), MeanReversion()]
    if args.sweep:
        print("=== Donchian risk sweep ===")
        for r in (0.5, 0.7, 1.0, 1.5, 2.0):
            for tag, data in (("IS ", is_data), ("OOS", oos_data)):
                sim = Sim(data[0], data[1], data[2], DonchianBreakout(),
                          risk_pct=r)
                st = sim.run()
                print(fmt_stats(f"donchian r={r} {tag}", st,
                                weekly_stats(sim.equity_curve)))
            print()
        print("=== Donchian parameter grid (risk 1.5) ===")
        for lb in (30, 40, 50):
            for tr in (2.5, 3.0, 3.5):
                strat = DonchianBreakout(lookback=lb, trail_atr=tr)
                line = []
                for tag, data in (("IS ", is_data), ("OOS", oos_data)):
                    sim = Sim(data[0], data[1], data[2], strat, risk_pct=1.5)
                    st = sim.run()
                    wk = weekly_stats(sim.equity_curve)
                    line.append(f"{tag.strip()} ret {st['total_return_pct']:6.1f}% "
                                f"PF {st['profit_factor']:4.2f} "
                                f"DD {st['max_drawdown_pct']:4.1f}% "
                                f"wk>=2% {wk.get('pct_weeks_ge_2pct', 0):4.1f}% "
                                f"wk<=-2% {wk.get('pct_weeks_le_neg2pct', 0):4.1f}%")
                print(f"lb={lb} trail={tr}: " + " | ".join(line))
        return

    for strat in strategies:
        for tag, data in (("IS ", is_data), ("OOS", oos_data)):
            sim = Sim(data[0], data[1], data[2], strat, risk_pct=args.risk)
            st = sim.run()
            wk = weekly_stats(sim.equity_curve)
            print(fmt_stats(f"{strat.name} {tag}", st, wk))
        print()


if __name__ == "__main__":
    main()
