// ============================================================================
//  GoldScalpBot (XAUUSD) - cTrader Automate - Pepperstone Razor
//
//  Scalping pullback on the chart timeframe (M5 recommended):
//
//   - BIAS:   EMA50 trend + EMA20 aligned (long-only above, short-only below)
//   - ENTRY:  pullback touches EMA20, then close back beyond it with a
//             momentum candle (close in the direction of the trend)
//   - TP:     moderately tight, ATR-based (default 1.0 x ATR14) -> this is
//             the high-winrate leg; payoff ~0.6 is expected and sufficient
//   - SL:     1.6 x ATR14, breakeven at 0.6R (server-side, covers costs),
//             time stop after MaxMinutes if neither TP nor SL hit
//   - SIZING: fixed fractional risk (default 0.5% per trade)
//   - GUARDS: spread cap as % of TP distance (scalping killer #1),
//             session filter (default 07-20 UTC = London + NY, best gold
//             liquidity), daily loss kill switch, consecutive-loss daily
//             halt, exit cooldown
//
//  Expect winrate 50-60% with small average wins. Judge on expectancy and
//  equity curve, not win rate alone. Backtest on tick data with the real
//  Razor spread + commission ($3.50/lot/side) before any live use.
// ============================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using cAlgo.API;
using cAlgo.API.Indicators;
using cAlgo.API.Internals;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class GoldScalpBot : Robot
    {
        // ------------------------- Parameters -------------------------

        [Parameter("Label", DefaultValue = "GoldScalp", Group = "General")]
        public string TradeLabel { get; set; }

        [Parameter("EMA Fast", DefaultValue = 20, MinValue = 5, Group = "Entries")]
        public int EmaFastPeriod { get; set; }

        [Parameter("EMA Slow", DefaultValue = 50, MinValue = 10, Group = "Entries")]
        public int EmaSlowPeriod { get; set; }

        [Parameter("Use RSI Momentum Filter", DefaultValue = true, Group = "Entries")]
        public bool UseRsiFilter { get; set; }

        [Parameter("RSI Period", DefaultValue = 14, MinValue = 2, Group = "Entries")]
        public int RsiPeriod { get; set; }

        [Parameter("Pullback Depth (x ATR)", DefaultValue = 0.5, MinValue = 0.0, Group = "Entries")]
        public double PullbackDepthAtrMult { get; set; }

        [Parameter("Pullback Valid Bars", DefaultValue = 5, MinValue = 1, Group = "Entries")]
        public int PullbackValidBars { get; set; }

        [Parameter("Max Trades Per Day", DefaultValue = 8, MinValue = 1, Group = "Entries")]
        public int MaxTradesPerDay { get; set; }

        [Parameter("Allow Both Directions", DefaultValue = true, Group = "Entries")]
        public bool BothDirections { get; set; }

        [Parameter("Cooldown Bars After Exit", DefaultValue = 2, MinValue = 0, Group = "Entries")]
        public int ExitCooldownBars { get; set; }

        [Parameter("ATR Period", DefaultValue = 14, Group = "Risk")]
        public int AtrPeriod { get; set; }

        [Parameter("TP ATR Multiplier", DefaultValue = 1.0, MinValue = 0.3, Group = "Risk")]
        public double TpAtrMult { get; set; }

        [Parameter("SL ATR Multiplier", DefaultValue = 1.6, MinValue = 0.5, Group = "Risk")]
        public double SlAtrMult { get; set; }

        [Parameter("Breakeven Trigger (R)", DefaultValue = 0.6, MinValue = 0.1, Group = "Risk")]
        public double BreakevenTriggerR { get; set; }

        [Parameter("Time Stop (minutes), 0 = off", DefaultValue = 120, MinValue = 0, Group = "Risk")]
        public int MaxMinutesInTrade { get; set; }

        [Parameter("Risk % Per Trade", DefaultValue = 0.5, MinValue = 0.1, MaxValue = 5.0, Group = "Risk")]
        public double RiskPercent { get; set; }

        [Parameter("Max Spread (% of TP)", DefaultValue = 15.0, MinValue = 1.0, Group = "Risk")]
        public double MaxSpreadTpPercent { get; set; }

        [Parameter("Daily Loss Limit %", DefaultValue = 2.0, MinValue = 0.5, MaxValue = 10.0, Group = "Risk")]
        public double DailyLossLimitPercent { get; set; }

        [Parameter("Max Consecutive Losses (per day)", DefaultValue = 4, MinValue = 1, Group = "Risk")]
        public int MaxConsecutiveLosses { get; set; }

        [Parameter("Session Start Hour (UTC), 0 = always", DefaultValue = 7, MinValue = 0, MaxValue = 23, Group = "Session")]
        public int SessionStartHour { get; set; }

        [Parameter("Session End Hour (UTC)", DefaultValue = 20, MinValue = 1, MaxValue = 24, Group = "Session")]
        public int SessionEndHour { get; set; }

        // ------------------------- State -------------------------

        private AverageTrueRange _atr;
        private ExponentialMovingAverage _emaFast;
        private ExponentialMovingAverage _emaSlow;
        private RelativeStrengthIndex _rsi;

        private readonly Dictionary<long, double> _initialRiskPrice = new Dictionary<long, double>();
        private readonly Dictionary<long, bool> _breakevenDone = new Dictionary<long, bool>();

        private int _longPullbackAge = int.MaxValue;
        private int _shortPullbackAge = int.MaxValue;

        private DateTime _currentDate = DateTime.MinValue;
        private double _dayStartBalance;

        // ------------------------- Lifecycle -------------------------

        protected override void OnStart()
        {
            _atr = Indicators.AverageTrueRange(AtrPeriod, MovingAverageType.Exponential);
            _emaFast = Indicators.ExponentialMovingAverage(Bars.ClosePrices, EmaFastPeriod);
            _emaSlow = Indicators.ExponentialMovingAverage(Bars.ClosePrices, EmaSlowPeriod);
            _rsi = Indicators.RelativeStrengthIndex(Bars.ClosePrices, RsiPeriod);

            _currentDate = Server.Time.Date;
            _dayStartBalance = Account.Balance;
            Positions.Closed += OnOwnPositionClosed;

            double spreadPrice = Symbol.Ask - Symbol.Bid;
            Print("Calibration: PipSize={0}, spread={1:F1} pips, ATR={2:F1} pips, TP target={3:F1} pips, spread/TP={4:F1}%",
                Symbol.PipSize, spreadPrice / Symbol.PipSize, _atr.Result.Last(1) / Symbol.PipSize,
                TpAtrMult * _atr.Result.Last(1) / Symbol.PipSize,
                100.0 * spreadPrice / (TpAtrMult * _atr.Result.Last(1)));
        }

        protected override void OnTick()
        {
            ResetDailyCounters();
            ManageOpenPositions();
        }

        protected override void OnBar()
        {
            if (Bars.Count < EmaSlowPeriod + 20)
                return;

            if (!InSession(Server.Time)) return;

            if (DailyLossExceeded() && Positions.FindAll(TradeLabel, SymbolName).Length == 0) return;
            if (ConsecutiveLossesToday() >= MaxConsecutiveLosses)
            {
                Print("Entries halted until next UTC day: {0} consecutive losses today", MaxConsecutiveLosses);
                return;
            }
            if (Positions.FindAll(TradeLabel, SymbolName).Length > 0) return;
            if (InCooldown()) return;

            double atrVal = _atr.Result.Last(1);
            if (atrVal <= 0) return;

            double tpDist = TpAtrMult * atrVal;
            double slDist = SlAtrMult * atrVal;
            double spreadPrice = Symbol.Ask - Symbol.Bid;

            if (spreadPrice > tpDist * MaxSpreadTpPercent / 100.0)
                return;
            if (slDist < Math.Max(Symbol.TickSize, Symbol.MinStopLossDistance) ||
                tpDist < Math.Max(Symbol.TickSize, Symbol.MinTakeProfitDistance))
                return;

            double emaF = _emaFast.Result.Last(1);
            double emaS = _emaSlow.Result.Last(1);
            double close = Bars.ClosePrices.Last(1);
            double open = Bars.OpenPrices.Last(1);
            double low = Bars.LowPrices.Last(1);
            double high = Bars.HighPrices.Last(1);

            bool upTrend = close > emaS && emaF > emaS;
            bool downTrend = close < emaS && emaF < emaS;
            if (!upTrend && !downTrend) return;

            bool rsiOk = !UseRsiFilter ||
                (upTrend ? _rsi.Result.Last(1) > 50 : _rsi.Result.Last(1) < 50);
            if (!rsiOk) return;

            int signal = 0;
            if (upTrend && low <= emaF && close > emaF && close > open && _longPullbackAge <= PullbackValidBars)
                signal = 1;
            else if (downTrend && BothDirections && high >= emaF && close < emaF && close < open && _shortPullbackAge <= PullbackValidBars)
                signal = -1;

            _longPullbackAge = upTrend && low <= emaF - PullbackDepthAtrMult * atrVal ? 0 : _longPullbackAge + 1;
            _shortPullbackAge = downTrend && high >= emaF + PullbackDepthAtrMult * atrVal ? 0 : _shortPullbackAge + 1;

            if (signal != 0 && TradesOpenedToday() < MaxTradesPerDay)
                OpenTrade(signal, atrVal, tpDist, slDist);
            if (signal != 0)
            {
                _longPullbackAge = int.MaxValue;
                _shortPullbackAge = int.MaxValue;
            }
        }

        private int TradesOpenedToday()
        {
            int count = 0;
            for (int i = History.Count - 1; i >= 0; i--)
            {
                var h = History[i];
                if (h.Label != TradeLabel || h.SymbolName != SymbolName) continue;
                if (h.OpeningTime.Date == Server.Time.Date) count++;
                else break;
            }
            return count;
        }

        // ------------------------- Trade execution -------------------------

        private void OpenTrade(int signal, double atrVal, double tpDist, double slDist)
        {
            bool isBuy = signal > 0;
            double entry = isBuy ? Symbol.Ask : Symbol.Bid;
            double sl = isBuy ? entry - slDist : entry + slDist;
            double tp = isBuy ? entry + tpDist : entry - tpDist;

            double slPips = slDist / Symbol.PipSize;
            double tpPips = tpDist / Symbol.PipSize;
            if (slPips <= 0 || tpPips <= 0) return;

            double riskAmount = Account.Equity * RiskPercent / 100.0;
            double pipValuePerUnit = Symbol.PipValue;
            if (pipValuePerUnit <= 0) return;

            double rawVolume = riskAmount / (slPips * pipValuePerUnit);
            double volume = Symbol.NormalizeVolumeInUnits(rawVolume, RoundingMode.Down);
            volume = Math.Max(Symbol.VolumeInUnitsMin, Math.Min(Symbol.VolumeInUnitsMax, volume));

            double actualRisk = volume * slPips * pipValuePerUnit;
            if (actualRisk > riskAmount * 1.5)
            {
                Print("Trade skipped: min volume risk {0:F2} exceeds target {1:F2}", actualRisk, riskAmount);
                return;
            }

            var tradeType = isBuy ? TradeType.Buy : TradeType.Sell;
            var result = ExecuteMarketOrder(tradeType, SymbolName, volume, TradeLabel, slPips, tpPips);

            if (result.IsSuccessful && result.Position != null)
            {
                var pos = result.Position;
                _initialRiskPrice[pos.Id] = Math.Abs(pos.EntryPrice - sl);
                _breakevenDone[pos.Id] = false;
                Print("Opened {0} {1} units @ {2}, SL {3}, TP {4}, risk {5:F2}",
                    tradeType, volume, entry, sl, tp, actualRisk);
            }
            else
            {
                Print("Order failed: {0}", result.Error);
            }
        }

        // ------------------------- Position management -------------------------

        private void ManageOpenPositions()
        {
            foreach (var pos in Positions.FindAll(TradeLabel, SymbolName))
            {
                bool isBuy = pos.TradeType == TradeType.Buy;
                double dir = isBuy ? 1 : -1;

                if (MaxMinutesInTrade > 0 && (Server.Time - pos.EntryTime).TotalMinutes >= MaxMinutesInTrade)
                {
                    var t = ClosePosition(pos);
                    if (t.IsSuccessful) Print("Time stop #{0} after {1} min", pos.Id, MaxMinutesInTrade);
                    else Print("Time stop failed #{0}: {1}", pos.Id, t.Error);
                    continue;
                }

                if (!_breakevenDone.TryGetValue(pos.Id, out var beDone) || beDone) continue;
                if (!_initialRiskPrice.TryGetValue(pos.Id, out var riskPrice) || riskPrice <= 0) continue;
                if (!pos.StopLoss.HasValue) continue;

                double profitPrice = dir * (Symbol.Bid - pos.EntryPrice);
                if (profitPrice < riskPrice * BreakevenTriggerR) continue;

                double costs = Math.Max(0, pos.GrossProfit - pos.NetProfit);
                double perPip = pos.VolumeInUnits * Symbol.PipValue;
                double bePrice = pos.EntryPrice + dir * (costs / Math.Max(perPip, 1e-9)) * Symbol.PipSize;
                bePrice = Math.Round(isBuy ? bePrice + Symbol.TickSize : bePrice - Symbol.TickSize, Symbol.Digits);

                double minDist = Math.Max(Symbol.TickSize, Symbol.MinStopLossDistance);
                bool valid = isBuy
                    ? bePrice > pos.StopLoss.Value && Symbol.Bid - bePrice >= minDist
                    : bePrice < pos.StopLoss.Value && bePrice - Symbol.Ask >= minDist;
                if (!valid) continue;

                var modify = ModifyPosition(pos, bePrice, pos.TakeProfit, ProtectionType.Absolute);
                if (modify.IsSuccessful)
                {
                    _breakevenDone[pos.Id] = true;
                    Print("Breakeven #{0} -> {1}", pos.Id, bePrice);
                }
                else
                {
                    Print("Breakeven modify failed #{0}: {1}", pos.Id, modify.Error);
                }
            }
        }

        // ------------------------- Guards -------------------------

        private bool InSession(DateTime timeUtc)
        {
            if (SessionStartHour == 0 && SessionEndHour == 24) return true;
            int hour = timeUtc.Hour;
            return hour >= SessionStartHour && hour < SessionEndHour;
        }

        private bool InCooldown()
        {
            if (ExitCooldownBars <= 0 || History.Count == 0 || Bars.Count < 4) return false;
            TimeSpan tf = Bars.OpenTimes.Last(2) - Bars.OpenTimes.Last(3);
            if (tf <= TimeSpan.Zero) return false;
            DateTime limit = Bars.OpenTimes.Last(1) - TimeSpan.FromTicks(tf.Ticks * ExitCooldownBars);
            for (int i = History.Count - 1; i >= 0; i--)
            {
                var h = History[i];
                if (h.Label != TradeLabel || h.SymbolName != SymbolName) continue;
                return h.ClosingTime > limit;
            }
            return false;
        }

        private void ResetDailyCounters()
        {
            var today = Server.Time.Date;
            if (today == _currentDate) return;

            _currentDate = today;
            _dayStartBalance = Account.Balance;
        }

        private bool DailyLossExceeded()
        {
            double realized = 0.0;
            foreach (var h in History)
            {
                if (h.Label != TradeLabel || h.SymbolName != SymbolName) continue;
                if (h.ClosingTime.Date != _currentDate) continue;
                realized += h.NetProfit;
            }

            double floating = 0.0;
            foreach (var p in Positions.FindAll(TradeLabel, SymbolName))
                floating += p.NetProfit;

            double limit = _dayStartBalance * DailyLossLimitPercent / 100.0;
            return (realized + floating) <= -limit;
        }

        private int ConsecutiveLossesToday()
        {
            int count = 0;
            for (int i = History.Count - 1; i >= 0; i--)
            {
                var h = History[i];
                if (h.Label != TradeLabel || h.SymbolName != SymbolName) continue;
                if (h.ClosingTime.Date != Server.Time.Date) break;
                if (h.NetProfit < 0) count++;
                else break;
            }
            return count;
        }

        private void OnOwnPositionClosed(PositionClosedEventArgs args)
        {
            var p = args.Position;
            if (p.Label != TradeLabel || p.SymbolName != SymbolName) return;
            _initialRiskPrice.Remove(p.Id);
            _breakevenDone.Remove(p.Id);
            Print("CLOSED {0} #{1} net {2:F2} {3}", p.TradeType, p.Id, p.NetProfit, Account.Asset.Name);
        }

        protected override void OnStop()
        {
            Positions.Closed -= OnOwnPositionClosed;
            Print("Bot stopped. Open bot positions: {0}", Positions.FindAll(TradeLabel, SymbolName).Length);
        }
    }
}
