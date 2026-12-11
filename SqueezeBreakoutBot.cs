// ============================================================================
//  SqueezeBreakoutBot (XAUUSD / BTCUSD) - cTrader Automate - Pepperstone Razor
//
//  Volatility compression -> expansion breakout ("inside bar squeeze"):
//
//   - SETUP:  N consecutive bars (default 3) fully trapped inside the range
//             of the mother bar = volatility compression
//   - ENTRY:  close breaks the mother bar high (long) / low (short),
//             close-based to avoid wick fakeouts
//   - FILTER: mother bar range must be tight vs ATR (compression quality),
//             optional EMA200 trend filter
//   - TP:     default 2R (twice the risk) -> better payoff than a raw
//             Donchian entry; SL just beyond the opposite end of the mother
//             bar + ATR buffer
//   - MGMT:   breakeven at 1R (server-side, covers costs), one position,
//             fixed TP/SL
//   - GUARDS: spread cap (% of ATR), session filter (default 07-20 UTC),
//             daily loss kill switch, consecutive-loss daily halt, exit
//             cooldown, max risk per trade in ATR units
//
//  Far fewer trades than a 20-bar Donchian channel: only compressed ranges
//  qualify. Expect winrate ~35-45% with payoff ~2. Backtest on tick data
//  with real Razor spread + commission.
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
    public class SqueezeBreakoutBot : Robot
    {
        // ------------------------- Parameters -------------------------

        [Parameter("Label", DefaultValue = "Squeeze", Group = "General")]
        public string TradeLabel { get; set; }

        [Parameter("Inside Bars Required", DefaultValue = 3, MinValue = 1, Group = "Entries")]
        public int InsideBarsRequired { get; set; }

        [Parameter("Max Mother Range (x ATR)", DefaultValue = 1.0, MinValue = 0.2, Group = "Entries")]
        public double MaxMotherRangeAtrMult { get; set; }

        [Parameter("Use EMA Trend Filter", DefaultValue = true, Group = "Entries")]
        public bool UseTrendFilter { get; set; }

        [Parameter("Trend EMA Period", DefaultValue = 200, MinValue = 20, Group = "Entries")]
        public int TrendEmaPeriod { get; set; }

        [Parameter("Allow Both Directions", DefaultValue = true, Group = "Entries")]
        public bool BothDirections { get; set; }

        [Parameter("Cooldown Bars After Exit", DefaultValue = 3, MinValue = 0, Group = "Entries")]
        public int ExitCooldownBars { get; set; }

        [Parameter("ATR Period", DefaultValue = 14, Group = "Risk")]
        public int AtrPeriod { get; set; }

        [Parameter("SL Buffer (x ATR)", DefaultValue = 0.25, MinValue = 0.0, Group = "Risk")]
        public double SlBufferAtrMult { get; set; }

        [Parameter("Max SL (x ATR)", DefaultValue = 2.0, MinValue = 0.5, Group = "Risk")]
        public double MaxSlAtrMult { get; set; }

        [Parameter("TP (R multiple)", DefaultValue = 2.0, MinValue = 0.5, Group = "Risk")]
        public double TpRMultiple { get; set; }

        [Parameter("Breakeven Trigger (R)", DefaultValue = 1.0, MinValue = 0.1, Group = "Risk")]
        public double BreakevenTriggerR { get; set; }

        [Parameter("Risk % Per Trade", DefaultValue = 0.5, MinValue = 0.1, MaxValue = 5.0, Group = "Risk")]
        public double RiskPercent { get; set; }

        [Parameter("Max Spread (% of ATR)", DefaultValue = 25.0, MinValue = 1.0, Group = "Risk")]
        public double MaxSpreadAtrPercent { get; set; }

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
        private ExponentialMovingAverage _trendEma;

        private double _motherHigh = double.MinValue;
        private double _motherLow = double.MaxValue;
        private int _insideDepth;

        private readonly Dictionary<long, double> _initialRiskPrice = new Dictionary<long, double>();
        private readonly Dictionary<long, bool> _breakevenDone = new Dictionary<long, bool>();

        private DateTime _currentDate = DateTime.MinValue;
        private double _dayStartBalance;

        // ------------------------- Lifecycle -------------------------

        protected override void OnStart()
        {
            _atr = Indicators.AverageTrueRange(AtrPeriod, MovingAverageType.Exponential);
            _trendEma = Indicators.ExponentialMovingAverage(Bars.ClosePrices, TrendEmaPeriod);

            _currentDate = Server.Time.Date;
            _dayStartBalance = Account.Balance;
            Positions.Closed += OnOwnPositionClosed;

            Print("Calibration: PipSize={0}, spread={1:F1} pips, ATR={2:F1} pips",
                Symbol.PipSize, (Symbol.Ask - Symbol.Bid) / Symbol.PipSize, _atr.Result.Last(1) / Symbol.PipSize);
        }

        protected override void OnTick()
        {
            ResetDailyCounters();
            ManageOpenPositions();
        }

        protected override void OnBar()
        {
            if (Bars.Count < Math.Max(InsideBarsRequired + 2, TrendEmaPeriod) + 10)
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

            double spreadPips = (Symbol.Ask - Symbol.Bid) / Symbol.PipSize;
            if (spreadPips > atrVal / Symbol.PipSize * MaxSpreadAtrPercent / 100.0) return;

            double close = Bars.ClosePrices.Last(1);

            // entry is evaluated against the mother range BEFORE this bar
            // updates the chain (a breakout bar cannot be an inside bar)
            int signal = 0;
            if (_insideDepth >= InsideBarsRequired && _motherHigh > _motherLow)
            {
                bool compressionOk = (_motherHigh - _motherLow) <= MaxMotherRangeAtrMult * atrVal;
                if (compressionOk && close > _motherHigh)
                {
                    bool trendOk = !UseTrendFilter || close > _trendEma.Result.Last(1);
                    if (trendOk) signal = 1;
                }
                else if (compressionOk && BothDirections && close < _motherLow)
                {
                    bool trendOk = !UseTrendFilter || close < _trendEma.Result.Last(1);
                    if (trendOk) signal = -1;
                }
            }

            // update the chain with the just-closed bar
            double h = Bars.HighPrices.Last(1);
            double l = Bars.LowPrices.Last(1);
            if (h <= _motherHigh && l >= _motherLow)
            {
                _insideDepth++;
            }
            else
            {
                _insideDepth = 0;
                _motherHigh = h;
                _motherLow = l;
            }

            if (signal != 0)
            {
                _insideDepth = 0;
                _motherHigh = h;
                _motherLow = l;
                OpenTrade(signal, atrVal);
            }
        }

        // ------------------------- Trade execution -------------------------

        private void OpenTrade(int signal, double atrVal)
        {
            bool isBuy = signal > 0;
            double entry = isBuy ? Symbol.Ask : Symbol.Bid;
            double sl = isBuy
                ? _motherLow - SlBufferAtrMult * atrVal
                : _motherHigh + SlBufferAtrMult * atrVal;

            double risk = isBuy ? entry - sl : sl - entry;
            if (risk <= 0 || risk > MaxSlAtrMult * atrVal) return;

            double slPips = risk / Symbol.PipSize;
            double tpPips = TpRMultiple * slPips;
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
                _initialRiskPrice[pos.Id] = risk;
                _breakevenDone[pos.Id] = false;
                Print("Opened {0} {1} units @ {2}, SL {3}, TP {4}, risk {5:F2} (squeeze {6} bars, mother {7:F1} pips)",
                    tradeType, volume, entry, sl, isBuy ? entry + TpRMultiple * risk : entry - TpRMultiple * risk,
                    actualRisk, InsideBarsRequired + _insideDepth, (_motherHigh - _motherLow) / Symbol.PipSize);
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
