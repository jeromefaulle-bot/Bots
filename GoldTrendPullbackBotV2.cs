// ============================================================================
//  Gold Trend Pullback cBot v2 (XAUUSD) - cTrader Automate
//
//  Changes vs v1 (aimed at better backtest results without overfitting tricks):
//   1. ATR trailing stop after TP1 instead of fixed TP2 -> lets winners run
//   2. TP1 breakeven + partial close handled in OnTick (less slippage)
//   3. Trend quality filter: 1H EMA slope + DI direction agreement
//   4. Minimum volatility filter (skip dead markets)
//   5. Wick rejection filter (skip false rejections)
//   6. Optional breakout continuation entry (trend + range expansion)
//
//  IMPORTANT: validate on a period you did NOT tune on. Suggested workflow:
//   - Backtest raw version 2023-2025 on 15m, tick data
//   - Optimize (Genetic) a few key params: SlAtrMult, TrailAtrMult, AdxMin
//   - Re-test optimized params on 2020-2022 (out of sample)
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
    public class GoldTrendPullbackBot : Robot
    {
        // ------------------------- Parameters -------------------------

        [Parameter("Label", DefaultValue = "GoldTPv2", Group = "General")]
        public string TradeLabel { get; set; }

        [Parameter("Risk % Per Trade", DefaultValue = 0.7, MinValue = 0.1, MaxValue = 5.0, Group = "Risk")]
        public double RiskPercent { get; set; }

        [Parameter("Daily Loss Limit %", DefaultValue = 2.0, MinValue = 0.5, MaxValue = 10.0, Group = "Risk")]
        public double DailyLossLimitPercent { get; set; }

        [Parameter("Max Trades Per Day", DefaultValue = 4, MinValue = 1, Group = "Risk")]
        public int MaxTradesPerDay { get; set; }

        [Parameter("Max Consecutive Losses", DefaultValue = 2, MinValue = 1, Group = "Risk")]
        public int MaxConsecutiveLosses { get; set; }

        [Parameter("Max Spread (Pips)", DefaultValue = 5.0, MinValue = 1.0, Group = "Risk")]
        public double MaxSpreadPips { get; set; }

        [Parameter("SL ATR Multiplier", DefaultValue = 1.8, MinValue = 0.5, Group = "Entries")]
        public double SlAtrMult { get; set; }

        [Parameter("Enable Breakout Entries", DefaultValue = true, Group = "Entries")]
        public bool EnableBreakout { get; set; }

        [Parameter("Breakout Lookback (bars)", DefaultValue = 20, MinValue = 5, Group = "Entries")]
        public int BreakoutLookback { get; set; }

        [Parameter("Min ADX", DefaultValue = 22.0, MinValue = 10.0, Group = "Trend")]
        public double AdxMin { get; set; }

        [Parameter("Min HTF EMA Slope (ATR/10 bars)", DefaultValue = 0.15, MinValue = 0.0, Group = "Trend")]
        public double MinHtfSlope { get; set; }

        [Parameter("Entry EMA Period (15m)", DefaultValue = 20, Group = "Trend")]
        public int EmaPeriod { get; set; }

        [Parameter("HTF EMA Fast (1H)", DefaultValue = 20, Group = "Trend")]
        public int HtfEmaFastPeriod { get; set; }

        [Parameter("HTF EMA Slow (1H)", DefaultValue = 50, Group = "Trend")]
        public int HtfEmaSlowPeriod { get; set; }

        [Parameter("ATR Period", DefaultValue = 14, Group = "Indicators")]
        public int AtrPeriod { get; set; }

        [Parameter("Min ATR (pips)", DefaultValue = 12.0, MinValue = 0.0, Group = "Indicators")]
        public double MinAtrPips { get; set; }

        [Parameter("RSI Period", DefaultValue = 14, Group = "Indicators")]
        public int RsiPeriod { get; set; }

        [Parameter("ADX Period", DefaultValue = 14, Group = "Indicators")]
        public int AdxPeriod { get; set; }

        [Parameter("Session Start Hour (UTC)", DefaultValue = 7, MinValue = 0, MaxValue = 23, Group = "Session")]
        public int SessionStartHour { get; set; }

        [Parameter("Session End Hour (UTC)", DefaultValue = 17, MinValue = 1, MaxValue = 24, Group = "Session")]
        public int SessionEndHour { get; set; }

        [Parameter("Close Positions At Session End", DefaultValue = true, Group = "Session")]
        public bool CloseAtSessionEnd { get; set; }

        [Parameter("Partial Close % At TP1", DefaultValue = 50, MinValue = 10, MaxValue = 90, Group = "Exits")]
        public int PartialClosePercent { get; set; }

        [Parameter("TP1 (R) - Partial", DefaultValue = 1.0, MinValue = 0.3, Group = "Exits")]
        public double Tp1R { get; set; }

        [Parameter("Use ATR Trailing After TP1", DefaultValue = true, Group = "Exits")]
        public bool UseAtrTrailing { get; set; }

        [Parameter("Trail ATR Multiplier", DefaultValue = 2.0, MinValue = 0.5, Group = "Exits")]
        public double TrailAtrMult { get; set; }

        [Parameter("Final TP (R), 0 = none", DefaultValue = 0.0, MinValue = 0.0, Group = "Exits")]
        public double FinalTpR { get; set; }

        [Parameter("Breakeven Buffer (Pips)", DefaultValue = 2.0, Group = "Exits")]
        public double BreakevenBufferPips { get; set; }

        // ------------------------- State -------------------------

        private Bars _htfBars;
        private ExponentialMovingAverage _ema;
        private AverageTrueRange _atr;
        private RelativeStrengthIndex _rsi;
        private DirectionalMovementSystem _dms;
        private ExponentialMovingAverage _htfEmaFast;
        private ExponentialMovingAverage _htfEmaSlow;

        private readonly HashSet<long> _tp1Done = new HashSet<long>();
        private readonly HashSet<long> _initialSlLogged = new HashSet<long>();
        private readonly Dictionary<long, double> _initialRisk = new Dictionary<long, double>();

        private DateTime _currentDate = DateTime.MinValue;
        private int _tradesToday;
        private double _dayStartBalance;

        // ------------------------- Lifecycle -------------------------

        protected override void OnStart()
        {
            _htfBars = MarketData.GetBars(TimeFrame.Hour);

            _ema = Indicators.ExponentialMovingAverage(Bars.ClosePrices, EmaPeriod);
            _atr = Indicators.AverageTrueRange(AtrPeriod, MovingAverageType.Exponential);
            _rsi = Indicators.RelativeStrengthIndex(Bars.ClosePrices, RsiPeriod);
            _dms = Indicators.DirectionalMovementSystem(AdxPeriod);
            _htfEmaFast = Indicators.ExponentialMovingAverage(_htfBars.ClosePrices, HtfEmaFastPeriod);
            _htfEmaSlow = Indicators.ExponentialMovingAverage(_htfBars.ClosePrices, HtfEmaSlowPeriod);

            _currentDate = Server.Time.Date;
            _dayStartBalance = Account.Balance;

            if (SymbolName.IndexOf("XAU", StringComparison.OrdinalIgnoreCase) < 0)
                Print("Warning: bot is tuned for XAUUSD but running on {0}", SymbolName);
        }

        protected override void OnTick()
        {
            ResetDailyCounters();
            ManageOpenPositions(); // tick-level: BE + partial + trailing react fast
        }

        protected override void OnBar()
        {
            if (Bars.Count < 100 || _htfBars.Count < 100)
                return;

            if (CloseAtSessionEnd && !InSession(Server.Time))
            {
                CloseAllBotPositions();
                return;
            }

            if (!InSession(Server.Time)) return;
            if (_tradesToday >= MaxTradesPerDay) return;
            if (DailyLossExceeded() && Positions.FindAll(TradeLabel, SymbolName).Length == 0) return;
            if (ConsecutiveLosses() >= MaxConsecutiveLosses) return;

            double spreadPips = (Symbol.Ask - Symbol.Bid) / Symbol.PipSize;
            if (spreadPips > MaxSpreadPips) return;

            // Volatility floor: dead markets produce false pullback signals
            double atrPips = _atr.Result.Last(1) / Symbol.PipSize;
            if (atrPips < MinAtrPips) return;

            int bias = GetHtfBias();
            if (bias == 0) return;
            if (Positions.FindAll(TradeLabel, SymbolName).Length > 0) return;

            int signal = PullbackSignal(bias);
            if (signal == 0 && EnableBreakout)
                signal = BreakoutSignal(bias);
            if (signal == 0) return;

            OpenTrade(signal);
        }

        // ------------------------- Trend quality -------------------------

        private int GetHtfBias()
        {
            int j = _htfBars.Count - 2; // last closed 1H bar
            if (j < HtfEmaSlowPeriod + 10) return 0;

            if (_dms.ADX.Last(1) < AdxMin)
                return 0;

            double close = _htfBars.ClosePrices[j];
            double fast = _htfEmaFast.Result[j];
            double slow = _htfEmaSlow.Result[j];
            double slowPrev = _htfEmaSlow.Result[j - 10];

            // 1H slow EMA slope must agree with direction (trend strength filter)
            double slope = (slow - slowPrev) / (10.0 * _atr.Result.Last(1) + double.Epsilon);
            double atrPips = _atr.Result.Last(1) / Symbol.PipSize;
            if (atrPips < MinAtrPips) return 0;

            if (close > slow && fast > slow && slope > MinHtfSlope && _dms.DIPlus.Last(1) > _dms.DIMinus.Last(1))
                return 1;

            if (close < slow && fast < slow && slope < -MinHtfSlope && _dms.DIMinus.Last(1) > _dms.DIPlus.Last(1))
                return -1;

            return 0;
        }

        // ------------------------- Entries -------------------------

        private int PullbackSignal(int bias)
        {
            double atrVal = _atr.Result.Last(1);
            double emaVal = _ema.Result.Last(1);
            double low = Bars.LowPrices.Last(1);
            double high = Bars.HighPrices.Last(1);
            double open = Bars.OpenPrices.Last(1);
            double close = Bars.ClosePrices.Last(1);
            double range = high - low;
            if (range <= 0 || atrVal <= 0) return 0;

            double rsiNow = _rsi.Result.Last(1);
            double rsiPrev = _rsi.Result.Last(2);

            if (bias > 0)
            {
                bool pulledBack = low <= emaVal + 0.25 * atrVal;
                bool bullishRejection = close > open && (close - low) > 0.66 * range;
                // wick rejection: a huge upper wick means sellers already showed up
                bool noBigUpperWick = (high - Math.Max(open, close)) < 0.35 * range;
                bool rsiOk = rsiNow > 45 || (rsiPrev <= 40 && rsiNow > rsiPrev);

                if (pulledBack && bullishRejection && noBigUpperWick && rsiOk)
                    return 1;
            }
            else
            {
                bool pulledBack = high >= emaVal - 0.25 * atrVal;
                bool bearishRejection = close < open && (high - close) > 0.66 * range;
                bool noBigLowerWick = (Math.Min(open, close) - low) < 0.35 * range;
                bool rsiOk = rsiNow < 55 || (rsiPrev >= 60 && rsiNow < rsiPrev);

                if (pulledBack && bearishRejection && noBigLowerWick && rsiOk)
                    return -1;
            }

            return 0;
        }

        private int BreakoutSignal(int bias)
        {
            // Continuation entry: close beyond the N-bar extreme in trend direction
            int start = Bars.Count - 1 - BreakoutLookback;
            if (start < 1) return 0;

            double atrVal = _atr.Result.Last(1);
            double close = Bars.ClosePrices.Last(1);
            double body = Math.Abs(Bars.ClosePrices.Last(1) - Bars.OpenPrices.Last(1));
            if (atrVal <= 0) return 0;

            if (bias > 0)
            {
                double highest = double.MinValue;
                for (int i = start; i < Bars.Count - 1; i++)
                    highest = Math.Max(highest, Bars.HighPrices[i]);

                bool brokeOut = close > highest;
                bool strongBody = body > 0.5 * atrVal;
                bool rsiOk = _rsi.Result.Last(1) > 55;
                if (brokeOut && strongBody && rsiOk)
                    return 1;
            }
            else
            {
                double lowest = double.MaxValue;
                for (int i = start; i < Bars.Count - 1; i++)
                    lowest = Math.Min(lowest, Bars.LowPrices[i]);

                bool brokeOut = close < lowest;
                bool strongBody = body > 0.5 * atrVal;
                bool rsiOk = _rsi.Result.Last(1) < 45;
                if (brokeOut && strongBody && rsiOk)
                    return -1;
            }

            return 0;
        }

        // ------------------------- Trade execution -------------------------

        private void OpenTrade(int signal)
        {
            bool isBuy = signal > 0;
            double atrVal = _atr.Result.Last(1);
            if (atrVal <= 0) return;

            double entry = isBuy ? Symbol.Ask : Symbol.Bid;
            double sl = isBuy ? entry - SlAtrMult * atrVal : entry + SlAtrMult * atrVal;
            double riskPerUnit = Math.Abs(entry - sl);
            if (riskPerUnit <= 0) return;

            // Final TP optional: 0 means trail-only after TP1
            double? tp2 = FinalTpR > 0
                ? (double?)(isBuy ? entry + FinalTpR * riskPerUnit : entry - FinalTpR * riskPerUnit)
                : null;

            double slPips = riskPerUnit / Symbol.PipSize;
            double? tpPips = tp2.HasValue ? (double?)(Math.Abs(tp2.Value - entry) / Symbol.PipSize) : null;

            double riskAmount = Account.Equity * RiskPercent / 100.0;
            double pipValuePerUnit = Symbol.PipValue;
            if (pipValuePerUnit <= 0 || slPips <= 0) return;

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
            TradeResult result = tpPips.HasValue
                ? ExecuteMarketOrder(tradeType, SymbolName, volume, TradeLabel, slPips, tpPips.Value)
                : ExecuteMarketOrder(tradeType, SymbolName, volume, TradeLabel, slPips, null);

            if (result.IsSuccessful && result.Position != null)
            {
                _tp1Done.Remove(result.Position.Id);
                _initialSlLogged.Remove(result.Position.Id);
                _initialRisk[result.Position.Id] = riskPerUnit;
                _tradesToday++;
                Print("Opened {0} {1} units @ {2}, SL {3}, TP {4}, risk {5:F2}",
                    tradeType, volume, entry, sl, tp2.HasValue ? (object)tp2.Value : "trail-only", actualRisk);
            }
            else
            {
                Print("Order failed: {0}", result.Error);
            }
        }

        // ------------------------- Position management (tick level) -------------------------

        private void ManageOpenPositions()
        {
            foreach (var pos in Positions.FindAll(TradeLabel, SymbolName))
            {
                if (!_initialRisk.TryGetValue(pos.Id, out var riskPerUnit) || riskPerUnit <= 0)
                    continue;

                bool isBuy = pos.TradeType == TradeType.Buy;
                double tp1 = isBuy ? pos.EntryPrice + Tp1R * riskPerUnit
                                   : pos.EntryPrice - Tp1R * riskPerUnit;

                bool tp1Hit = isBuy ? Symbol.Bid >= tp1 : Symbol.Ask <= tp1;

                if (!tp1Hit)
                {
                    if (!_initialSlLogged.Contains(pos.Id))
                        _initialSlLogged.Add(pos.Id);
                    continue;
                }

                // ---- Phase 1: partial close + breakeven ----
                if (!_tp1Done.Contains(pos.Id))
                {
                    double buffer = BreakevenBufferPips * Symbol.PipSize;
                    double breakeven = isBuy ? pos.EntryPrice + buffer : pos.EntryPrice - buffer;

                    var modify = ModifyPosition(pos, breakeven, pos.TakeProfit, ProtectionType.Absolute);
                    if (!modify.IsSuccessful)
                    {
                        Print("Breakeven modify failed: {0}", modify.Error);
                        continue;
                    }

                    double closeVolume = Symbol.NormalizeVolumeInUnits(
                        pos.VolumeInUnits * PartialClosePercent / 100.0, RoundingMode.Down);

                    if (closeVolume >= Symbol.VolumeInUnitsMin && closeVolume < pos.VolumeInUnits)
                    {
                        var partial = ClosePosition(pos, closeVolume);
                        if (!partial.IsSuccessful)
                        {
                            Print("Partial close failed: {0}", partial.Error);
                            continue;
                        }
                    }

                    _tp1Done.Add(pos.Id);
                    Print("TP1 reached: SL at breakeven, {0}% closed", PartialClosePercent);
                }
                // ---- Phase 2: ATR trailing stop on the runner ----
                else if (UseAtrTrailing)
                {
                    double atrVal = _atr.Result.Last(1);
                    if (atrVal <= 0) continue;

                    double trailStop = isBuy
                        ? Symbol.Bid - TrailAtrMult * atrVal
                        : Symbol.Ask + TrailAtrMult * atrVal;

                    // only move the stop in the trade's favor
                    if (pos.StopLoss.HasValue)
                    {
                        bool improves = isBuy ? trailStop > pos.StopLoss.Value + Symbol.PipSize
                                              : trailStop < pos.StopLoss.Value - Symbol.PipSize;
                        if (!improves) continue;
                    }

                    var modify = ModifyPosition(pos, trailStop, pos.TakeProfit, ProtectionType.Absolute);
                    if (!modify.IsSuccessful)
                        Print("Trailing modify failed: {0}", modify.Error);
                }
            }
        }

        private void CloseAllBotPositions()
        {
            foreach (var pos in Positions.FindAll(TradeLabel, SymbolName))
                ClosePosition(pos);
        }

        // ------------------------- Risk guards -------------------------

        private bool InSession(DateTime timeUtc)
        {
            int hour = timeUtc.Hour;
            return hour >= SessionStartHour && hour < SessionEndHour;
        }

        private void ResetDailyCounters()
        {
            var today = Server.Time.Date;
            if (today == _currentDate) return;

            _currentDate = today;
            _tradesToday = 0;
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

        private int ConsecutiveLosses()
        {
            int count = 0;
            for (int i = History.Count - 1; i >= 0; i--)
            {
                var h = History[i];
                if (h.Label != TradeLabel || h.SymbolName != SymbolName) continue;
                if (h.NetProfit < 0) count++;
                else break;
            }
            return count;
        }

        protected override void OnStop()
        {
            Print("Bot stopped. Open bot positions: {0}", Positions.FindAll(TradeLabel, SymbolName).Length);
        }
    }
}
