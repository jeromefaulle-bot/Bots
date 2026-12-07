// ============================================================================
//  Gold Trend Pullback cBot (XAUUSD) - cTrader Automate
//  Works on Pepperstone Razor demo (and live). No external dependencies.
//
//  Strategy:
//   - 1H trend filter: price vs EMA(50) + EMA(20) vs EMA(50), ADX(14) >= Min
//   - 15m pullback to EMA(20) with rejection candle + RSI confirmation
//   - Session filter (default London + NY, 07:00-17:00 UTC)
//   - SL = 1.5 x ATR, partial close 50% at TP1 (1R) + breakeven, rest at TP2
//   - Risk-based position sizing, daily loss kill switch, loss-streak halt
//
//  Fixes applied:
//   - Positions.Find with 4 args removed (CS1501): close pos directly
//   - History.Reversed replaced by reverse index loop (CS1061)
//   - ModifyPosition now uses ProtectionType parameter (CS0618)
//
//  Install: cTrader Desktop -> Automate -> New cBot -> replace all code
//           with this file -> Build -> add to XAUUSD (15m) chart on demo.
// ============================================================================

using System;
using System.Collections.Generic;
using cAlgo.API;
using cAlgo.API.Indicators;
using cAlgo.API.Internals;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class GoldTrendPullbackBot : Robot
    {
        // ------------------------- Parameters -------------------------

        [Parameter("Label", DefaultValue = "GoldTrendPullback", Group = "General")]
        public string TradeLabel { get; set; }

        [Parameter("Risk % Per Trade", DefaultValue = 0.7, MinValue = 0.1, MaxValue = 5.0, Group = "Risk")]
        public double RiskPercent { get; set; }

        [Parameter("Daily Loss Limit %", DefaultValue = 2.0, MinValue = 0.5, MaxValue = 10.0, Group = "Risk")]
        public double DailyLossLimitPercent { get; set; }

        [Parameter("Max Trades Per Day", DefaultValue = 3, MinValue = 1, Group = "Risk")]
        public int MaxTradesPerDay { get; set; }

        [Parameter("Max Consecutive Losses", DefaultValue = 2, MinValue = 1, Group = "Risk")]
        public int MaxConsecutiveLosses { get; set; }

        [Parameter("Max Spread (Pips)", DefaultValue = 5.0, MinValue = 1.0, Group = "Risk")]
        public double MaxSpreadPips { get; set; }

        [Parameter("SL ATR Multiplier", DefaultValue = 1.5, MinValue = 0.5, Group = "Entries")]
        public double SlAtrMult { get; set; }

        [Parameter("TP1 (R) - Partial", DefaultValue = 1.0, MinValue = 0.3, Group = "Entries")]
        public double Tp1R { get; set; }

        [Parameter("TP2 (R) - Final", DefaultValue = 2.5, MinValue = 0.5, Group = "Entries")]
        public double Tp2R { get; set; }

        [Parameter("Min ADX", DefaultValue = 20.0, MinValue = 10.0, Group = "Entries")]
        public double AdxMin { get; set; }

        [Parameter("Entry EMA Period (15m)", DefaultValue = 20, Group = "Entries")]
        public int EmaPeriod { get; set; }

        [Parameter("HTF EMA Fast (1H)", DefaultValue = 20, Group = "Trend")]
        public int HtfEmaFastPeriod { get; set; }

        [Parameter("HTF EMA Slow (1H)", DefaultValue = 50, Group = "Trend")]
        public int HtfEmaSlowPeriod { get; set; }

        [Parameter("ATR Period", DefaultValue = 14, Group = "Indicators")]
        public int AtrPeriod { get; set; }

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

        private readonly Dictionary<long, bool> _tp1Done = new Dictionary<long, bool>();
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

        protected override void OnBar()
        {
            if (Bars.Count < 100 || _htfBars.Count < 100)
                return;

            ManageOpenPositions();
            ResetDailyCounters();

            if (CloseAtSessionEnd && !InSession(Server.Time))
            {
                CloseAllBotPositions();
                return;
            }

            if (!InSession(Server.Time)) return;
            if (_tradesToday >= MaxTradesPerDay) return;
            if (DailyLossExceeded())
            {
                if (Positions.FindAll(TradeLabel, SymbolName).Length == 0)
                    return;
            }
            if (ConsecutiveLosses() >= MaxConsecutiveLosses) return;

            double spreadPips = (Symbol.Ask - Symbol.Bid) / Symbol.PipSize;
            if (spreadPips > MaxSpreadPips) return;

            int signal = EntrySignal();
            if (signal == 0) return;
            if (Positions.FindAll(TradeLabel, SymbolName).Length > 0) return;

            OpenTrade(signal);
        }

        // ------------------------- Signal logic -------------------------

        private int GetHtfBias()
        {
            int j = _htfBars.Count - 2; // last closed 1H bar

            if (_dms.ADX.Last(1) < AdxMin)
                return 0;

            double close = _htfBars.ClosePrices[j];
            double fast = _htfEmaFast.Result[j];
            double slow = _htfEmaSlow.Result[j];

            if (close > slow && fast > slow) return 1;
            if (close < slow && fast < slow) return -1;
            return 0;
        }

        private int EntrySignal()
        {
            int bias = GetHtfBias();
            if (bias == 0) return 0;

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
                bool rsiOk = rsiNow > 50 || (rsiPrev <= 40 && rsiNow > rsiPrev);
                if (pulledBack && bullishRejection && rsiOk)
                    return 1;
            }
            else
            {
                bool pulledBack = high >= emaVal - 0.25 * atrVal;
                bool bearishRejection = close < open && (high - close) > 0.66 * range;
                bool rsiOk = rsiNow < 50 || (rsiPrev >= 60 && rsiNow < rsiPrev);
                if (pulledBack && bearishRejection && rsiOk)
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

            double tp2 = isBuy ? entry + Tp2R * riskPerUnit : entry - Tp2R * riskPerUnit;

            double slPips = riskPerUnit / Symbol.PipSize;
            double tpPips = Math.Abs(tp2 - entry) / Symbol.PipSize;

            double riskAmount = Account.Equity * RiskPercent / 100.0;
            double pipValuePerUnit = Symbol.PipValue;
            if (pipValuePerUnit <= 0 || slPips <= 0) return;

            double rawVolume = riskAmount / (slPips * pipValuePerUnit);
            double volume = Symbol.NormalizeVolumeInUnits(rawVolume, RoundingMode.Down);
            volume = Math.Max(Symbol.VolumeInUnitsMin, Math.Min(Symbol.VolumeInUnitsMax, volume));

            double actualRisk = volume * slPips * pipValuePerUnit;
            if (actualRisk > riskAmount * 1.5)
            {
                Print("Trade skipped: minimum volume risk {0:F2} exceeds target {1:F2}", actualRisk, riskAmount);
                return;
            }

            var tradeType = isBuy ? TradeType.Buy : TradeType.Sell;
            var result = ExecuteMarketOrder(tradeType, SymbolName, volume, TradeLabel, slPips, tpPips);

            if (result.IsSuccessful && result.Position != null)
            {
                _tp1Done[result.Position.Id] = false;
                _initialRisk[result.Position.Id] = riskPerUnit;
                _tradesToday++;
                Print("Opened {0} {1} units @ {2}, SL {3}, TP {4}, risk {5:F2}",
                    tradeType, volume, entry, sl, tp2, actualRisk);
            }
            else
            {
                Print("Order failed: {0}", result.Error);
            }
        }

        private void ManageOpenPositions()
        {
            foreach (var pos in Positions.FindAll(TradeLabel, SymbolName))
            {
                if (_tp1Done.TryGetValue(pos.Id, out var done) && done)
                    continue;

                if (!_initialRisk.TryGetValue(pos.Id, out var riskPerUnit) || riskPerUnit <= 0)
                    continue;

                bool isBuy = pos.TradeType == TradeType.Buy;
                double tp1 = isBuy ? pos.EntryPrice + Tp1R * riskPerUnit
                                   : pos.EntryPrice - Tp1R * riskPerUnit;

                bool hit = isBuy ? Symbol.Bid >= tp1 : Symbol.Ask <= tp1;
                if (!hit) continue;

                double buffer = BreakevenBufferPips * Symbol.PipSize;
                double breakeven = isBuy ? pos.EntryPrice + buffer : pos.EntryPrice - buffer;

                // FIX CS0618: use the ModifyPosition overload with ProtectionType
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
                    // FIX CS1501: close 'pos' directly instead of Positions.Find with 4 args
                    var partial = ClosePosition(pos, closeVolume);
                    if (!partial.IsSuccessful)
                        Print("Partial close failed: {0}", partial.Error);
                }

                _tp1Done[pos.Id] = true;
                Print("TP1 reached: SL moved to breakeven, {0}% closed", PartialClosePercent);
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
            // FIX CS1061: History.Reversed does not exist; iterate by index in reverse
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
