// ============================================================================
//  DonchianBreakoutBot (XAUUSD / BTCUSD) - cTrader Automate
//
//  Replaces the pullback strategy (too few trades). Classic volatility
//  breakout ("Turtle"-style), tuned for modern costs:
//
//   - ENTRY: close breaks the highest high / lowest low of N bars
//     (default 20). Optional EMA trend filter to skip counter-trend breaks.
//   - EXIT:  ATR chandelier trailing stop, plus optional opposite-side
//     M-bar (default 10) channel exit. Partial close of P% at 1R.
//   - SIZING: fixed fractional risk (default 0.7%/trade), ATR-based stop.
//   - GUARDS: spread cap, daily loss kill switch, consecutive-loss halt,
//     optional session filter (off by default so gold/crypto trade more).
//
//  Expect many more trades than the pullback bot: typically several per week
//  per symbol on 15m, dozens per month. Win rate will be LOW (~30-40%);
//  the money is made by the trailing stop on big trends. Do not judge it
//  on win rate, judge on expectancy and equity curve over 2+ years.
//
//  Works on any chart timeframe; recommended backtest: 15m or 1h, tick data.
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
    public class DonchianBreakoutBot : Robot
    {
        // ------------------------- Parameters -------------------------

        [Parameter("Label", DefaultValue = "DonchianBrk", Group = "General")]
        public string TradeLabel { get; set; }

        [Parameter("Breakout Lookback N", DefaultValue = 20, MinValue = 5, Group = "Entries")]
        public int EntryLookback { get; set; }

        [Parameter("Opposite Exit Lookback M", DefaultValue = 10, MinValue = 3, Group = "Exits")]
        public int ExitLookback { get; set; }

        [Parameter("Use EMA Trend Filter", DefaultValue = true, Group = "Entries")]
        public bool UseTrendFilter { get; set; }

        [Parameter("Trend EMA Period", DefaultValue = 200, MinValue = 20, Group = "Entries")]
        public int TrendEmaPeriod { get; set; }

        [Parameter("Allow Both Directions", DefaultValue = true, Group = "Entries")]
        public bool BothDirections { get; set; }

        [Parameter("ATR Period", DefaultValue = 20, Group = "Risk")]
        public int AtrPeriod { get; set; }

        [Parameter("SL ATR Multiplier", DefaultValue = 2.0, MinValue = 0.5, Group = "Risk")]
        public double SlAtrMult { get; set; }

        [Parameter("Risk % Per Trade", DefaultValue = 0.7, MinValue = 0.1, MaxValue = 5.0, Group = "Risk")]
        public double RiskPercent { get; set; }

        [Parameter("Daily Loss Limit %", DefaultValue = 2.0, MinValue = 0.5, MaxValue = 10.0, Group = "Risk")]
        public double DailyLossLimitPercent { get; set; }

        [Parameter("Max Consecutive Losses", DefaultValue = 4, MinValue = 1, Group = "Risk")]
        public int MaxConsecutiveLosses { get; set; }

        [Parameter("Max Spread (Pips)", DefaultValue = 250.0, MinValue = 1.0, Group = "Risk")]
        public double MaxSpreadPips { get; set; }

        [Parameter("Max Spread (% of ATR)", DefaultValue = 25.0, MinValue = 1.0, Group = "Risk")]
        public double MaxSpreadAtrPercent { get; set; }

        [Parameter("Partial Close % At 1R", DefaultValue = 40, MinValue = 0, MaxValue = 90, Group = "Exits")]
        public int PartialClosePercent { get; set; }

        [Parameter("Chandelier ATR Multiplier", DefaultValue = 3.0, MinValue = 0.5, Group = "Exits")]
        public double ChandelierAtrMult { get; set; }

        [Parameter("Use Channel Exit (M bars)", DefaultValue = true, Group = "Exits")]
        public bool UseChannelExit { get; set; }

        [Parameter("Session Start Hour (UTC), 0 = always", DefaultValue = 0, MinValue = 0, MaxValue = 23, Group = "Session")]
        public int SessionStartHour { get; set; }

        [Parameter("Session End Hour (UTC)", DefaultValue = 24, MinValue = 1, MaxValue = 24, Group = "Session")]
        public int SessionEndHour { get; set; }

        // ------------------------- State -------------------------

        private AverageTrueRange _atr;
        private ExponentialMovingAverage _trendEma;

        private readonly HashSet<long> _partialDone = new HashSet<long>();
        private readonly Dictionary<long, double> _initialRisk = new Dictionary<long, double>();

        private DateTime _currentDate = DateTime.MinValue;
        private double _dayStartBalance;

        // ------------------------- Lifecycle -------------------------

        protected override void OnStart()
        {
            _atr = Indicators.AverageTrueRange(AtrPeriod, MovingAverageType.Exponential);
            _trendEma = Indicators.ExponentialMovingAverage(Bars.ClosePrices, TrendEmaPeriod);

            _currentDate = Server.Time.Date;
            _dayStartBalance = Account.Balance;

            Print("Calibration: PipSize={0}, PipValue={1}, spread={2:F1} pips, minVol={3}, ATR(15m)={4:F1} pips",
                Symbol.PipSize, Symbol.PipValue, (Symbol.Ask - Symbol.Bid) / Symbol.PipSize,
                Symbol.VolumeInUnitsMin, _atr.Result.Last(1) / Symbol.PipSize);

            double sp = (Symbol.Ask - Symbol.Bid) / Symbol.PipSize;
            double spAtrPct = 100.0 * sp / (_atr.Result.Last(1) / Symbol.PipSize);
            if (sp > MaxSpreadPips || spAtrPct > MaxSpreadAtrPercent)
                Print("WARNING: current spread {0:F1} pips ({1:F1}% of ATR) exceeds caps ({2:F0} pips / {3:F0}% ATR). No trades until spread or caps allow it.",
                    sp, spAtrPct, MaxSpreadPips, MaxSpreadAtrPercent);
        }

        protected override void OnTick()
        {
            ResetDailyCounters();
            ManageOpenPositions();
        }

        protected override void OnBar()
        {
            if (Bars.Count < Math.Max(EntryLookback, TrendEmaPeriod) + 10)
                return;

            if (!InSession(Server.Time)) return;

            // channel exit on closed bar (works even without tick moves)
            if (UseChannelExit && CheckChannelExit())
                return;

            if (DailyLossExceeded() && Positions.FindAll(TradeLabel, SymbolName).Length == 0) return;
            if (ConsecutiveLosses() >= MaxConsecutiveLosses) return;
            if (Positions.FindAll(TradeLabel, SymbolName).Length > 0) return;

            double atrVal = _atr.Result.Last(1);
            if (atrVal <= 0) return;

            double spreadPips = (Symbol.Ask - Symbol.Bid) / Symbol.PipSize;
            double spreadAtrPct = 100.0 * spreadPips / (atrVal / Symbol.PipSize);
            if (spreadPips > MaxSpreadPips || spreadAtrPct > MaxSpreadAtrPercent) return;

            int start = Bars.Count - 1 - EntryLookback;
            if (start < 1) return;

            double highest = double.MinValue;
            double lowest = double.MaxValue;
            for (int i = start; i < Bars.Count - 1; i++)
            {
                highest = Math.Max(highest, Bars.HighPrices[i]);
                lowest = Math.Min(lowest, Bars.LowPrices[i]);
            }

            double close = Bars.ClosePrices.Last(1);
            int signal = 0;

            // breakout above N-bar high (close-based: avoids wick fakeouts)
            if (close > highest)
            {
                bool trendOk = !UseTrendFilter || close > _trendEma.Result.Last(1);
                if (trendOk) signal = 1;
            }
            else if (BothDirections && close < lowest)
            {
                bool trendOk = !UseTrendFilter || close < _trendEma.Result.Last(1);
                if (trendOk) signal = -1;
            }

            if (signal != 0)
                OpenTrade(signal, atrVal);
        }

        // ------------------------- Trade execution -------------------------

        private void OpenTrade(int signal, double atrVal)
        {
            bool isBuy = signal > 0;
            double entry = isBuy ? Symbol.Ask : Symbol.Bid;
            double sl = isBuy ? entry - SlAtrMult * atrVal : entry + SlAtrMult * atrVal;
            double riskPerUnit = Math.Abs(entry - sl);
            if (riskPerUnit <= 0) return;

            double slPips = riskPerUnit / Symbol.PipSize;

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
            // no take profit: exit is trailing/channel based
            var result = ExecuteMarketOrder(tradeType, SymbolName, volume, TradeLabel, slPips, null);

            if (result.IsSuccessful && result.Position != null)
            {
                _partialDone.Remove(result.Position.Id);
                _initialRisk[result.Position.Id] = riskPerUnit;
                Print("Opened {0} {1} units @ {2}, SL {3}, risk {4:F2}",
                    tradeType, volume, entry, sl, actualRisk);
            }
            else
            {
                Print("Order failed: {0}", result.Error);
            }
        }

        // ------------------------- Exits -------------------------

        private bool CheckChannelExit()
        {
            bool closed = false;
            int start = Bars.Count - 1 - ExitLookback;
            if (start < 1) return false;

            foreach (var pos in Positions.FindAll(TradeLabel, SymbolName))
            {
                if (pos.TradeType == TradeType.Buy)
                {
                    double lowest = double.MaxValue;
                    for (int i = start; i < Bars.Count - 1; i++)
                        lowest = Math.Min(lowest, Bars.LowPrices[i]);
                    if (Bars.ClosePrices.Last(1) < lowest)
                    {
                        var r = ClosePosition(pos);
                        if (r.IsSuccessful) closed = true;
                        else Print("Channel exit failed: {0}", r.Error);
                    }
                }
                else
                {
                    double highest = double.MinValue;
                    for (int i = start; i < Bars.Count - 1; i++)
                        highest = Math.Max(highest, Bars.HighPrices[i]);
                    if (Bars.ClosePrices.Last(1) > highest)
                    {
                        var r = ClosePosition(pos);
                        if (r.IsSuccessful) closed = true;
                        else Print("Channel exit failed: {0}", r.Error);
                    }
                }
            }
            return closed;
        }

        private void ManageOpenPositions()
        {
            double atrVal = _atr.Result.Last(1);
            if (atrVal <= 0) return;

            foreach (var pos in Positions.FindAll(TradeLabel, SymbolName))
            {
                bool isBuy = pos.TradeType == TradeType.Buy;

                // chandelier trailing stop
                double trail = isBuy
                    ? Symbol.Bid - ChandelierAtrMult * atrVal
                    : Symbol.Ask + ChandelierAtrMult * atrVal;

                if (pos.StopLoss.HasValue)
                {
                    bool improves = isBuy ? trail > pos.StopLoss.Value + Symbol.PipSize
                                          : trail < pos.StopLoss.Value - Symbol.PipSize;
                    if (improves)
                    {
                        var modify = ModifyPosition(pos, trail, pos.TakeProfit, ProtectionType.Absolute);
                        if (!modify.IsSuccessful)
                            Print("Trailing modify failed: {0}", modify.Error);
                    }
                }

                // partial at 1R
                if (PartialClosePercent > 0 && !_partialDone.Contains(pos.Id) &&
                    _initialRisk.TryGetValue(pos.Id, out var riskPerUnit) && riskPerUnit > 0)
                {
                    bool hit = isBuy ? Symbol.Bid >= pos.EntryPrice + riskPerUnit
                                     : Symbol.Ask <= pos.EntryPrice - riskPerUnit;
                    if (!hit) continue;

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

                    _partialDone.Add(pos.Id);
                    Print("1R reached: {0}% closed", PartialClosePercent);
                }
            }
        }

        // ------------------------- Risk guards -------------------------

        private bool InSession(DateTime timeUtc)
        {
            if (SessionStartHour == 0 && SessionEndHour == 24) return true;
            int hour = timeUtc.Hour;
            return hour >= SessionStartHour && hour < SessionEndHour;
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
