// ============================================================================
//  Volume / TPO / Delta cBot - cTrader Automate
//  Works on Pepperstone Razor demo (and live). No external dependencies.
//
//  Strategy:
//   - Session volume profile (tick volume on a fixed pip-size price grid)
//     with POC and Value Area (default 70%) computed by standard expansion
//   - TPO (market profile) counting on 30m periods, TPO POC drawn on chart
//   - Delta from live tick direction (upticks - downticks per bar), with a
//     candle-strength fallback when tick data is unavailable (bar backtests)
//   - Entry: Value Area breakout (close beyond VAH/VAL + buffer) confirmed
//     by the breakout bar delta exceeding Min Delta x average bar delta
//   - SL by mode: POC, opposite Value Area edge, or ATR multiple
//   - TP1 partial close at 1R + breakeven, rest at TP2 (R multiple)
//   - Risk-based position sizing, daily loss kill switch, loss-streak halt
//
//  Notes:
//   - Acts only on closed candles (OnBar), so no intrabar repainting
//   - Delta is most accurate with tick-data backtesting / live feeds; on
//     bar data it falls back to a candle-strength estimate automatically
//
//  Install: cTrader Desktop -> Automate -> New cBot -> replace all code
//           with this file -> Build -> add to a 15m chart on demo.
// ============================================================================

using System;
using System.Collections.Generic;
using cAlgo.API;
using cAlgo.API.Indicators;
using cAlgo.API.Internals;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class VolumeTpoDeltaBot : Robot
    {
        public enum StopMode { Poc, ValueAreaOpposite, Atr }

        // ------------------------- Parameters -------------------------

        [Parameter("Label", DefaultValue = "VolTpoDelta", Group = "General")]
        public string TradeLabel { get; set; }

        [Parameter("Risk % Per Trade", DefaultValue = 0.7, MinValue = 0.1, MaxValue = 5.0, Group = "Risk")]
        public double RiskPercent { get; set; }

        [Parameter("Daily Loss Limit %", DefaultValue = 2.0, MinValue = 0.5, MaxValue = 10.0, Group = "Risk")]
        public double DailyLossLimitPercent { get; set; }

        [Parameter("Max Trades Per Day", DefaultValue = 2, MinValue = 1, Group = "Risk")]
        public int MaxTradesPerDay { get; set; }

        [Parameter("Max Consecutive Losses", DefaultValue = 2, MinValue = 1, Group = "Risk")]
        public int MaxConsecutiveLosses { get; set; }

        [Parameter("Max Spread (Pips)", DefaultValue = 5.0, MinValue = 1.0, Group = "Risk")]
        public double MaxSpreadPips { get; set; }

        [Parameter("Value Area %", DefaultValue = 70.0, MinValue = 50.0, MaxValue = 99.0, Group = "Profile")]
        public double ValueAreaPercent { get; set; }

        [Parameter("Profile Bin Size (Pips)", DefaultValue = 2.0, MinValue = 0.5, Group = "Profile")]
        public double BinSizePips { get; set; }

        [Parameter("TPO Period (Minutes)", DefaultValue = 30, MinValue = 5, Group = "Profile")]
        public int TpoPeriodMinutes { get; set; }

        [Parameter("Warm-up Bars", DefaultValue = 5, MinValue = 1, Group = "Profile")]
        public int WarmupBars { get; set; }

        [Parameter("Require Delta Confirmation", DefaultValue = true, Group = "Entries")]
        public bool RequireDeltaConfirm { get; set; }

        [Parameter("Min Delta vs Average (x)", DefaultValue = 1.2, MinValue = 0.1, Group = "Entries")]
        public double MinDeltaStrength { get; set; }

        [Parameter("Breakout Buffer (Pips)", DefaultValue = 1.0, MinValue = 0.0, Group = "Entries")]
        public double BreakoutBufferPips { get; set; }

        [Parameter("Stop Mode", DefaultValue = StopMode.Poc, Group = "Entries")]
        public StopMode StopModeSelection { get; set; }

        [Parameter("ATR Period", DefaultValue = 14, Group = "Indicators")]
        public int AtrPeriod { get; set; }

        [Parameter("ATR Stop Multiplier", DefaultValue = 1.5, MinValue = 0.1, Group = "Indicators")]
        public double SlAtrMult { get; set; }

        [Parameter("TP1 (R) - Partial", DefaultValue = 1.0, MinValue = 0.3, Group = "Exits")]
        public double Tp1R { get; set; }

        [Parameter("TP2 (R) - Final", DefaultValue = 2.5, MinValue = 0.5, Group = "Exits")]
        public double Tp2R { get; set; }

        [Parameter("Partial Close % At TP1", DefaultValue = 50, MinValue = 10, MaxValue = 90, Group = "Exits")]
        public int PartialClosePercent { get; set; }

        [Parameter("Breakeven Buffer (Pips)", DefaultValue = 2.0, Group = "Exits")]
        public double BreakevenBufferPips { get; set; }

        [Parameter("Draw Levels", DefaultValue = true, Group = "General")]
        public bool DrawLevels { get; set; }

        // ------------------------- State -------------------------

        private AverageTrueRange _atr;

        private readonly Dictionary<DateTime, double> _barDelta = new Dictionary<DateTime, double>();
        private readonly Dictionary<long, bool> _tp1Done = new Dictionary<long, bool>();
        private readonly Dictionary<long, double> _initialRisk = new Dictionary<long, double>();

        private SessionProfile _session;
        private double _lastBid;
        private bool _bidInitialized;

        private DateTime _currentDate = DateTime.MinValue;
        private int _tradesToday;
        private double _dayStartBalance;

        // ------------------------- Lifecycle -------------------------

        protected override void OnStart()
        {
            _atr = Indicators.AverageTrueRange(AtrPeriod, MovingAverageType.Exponential);

            _currentDate = Server.Time.Date;
            _dayStartBalance = Account.Balance;
            _lastBid = Symbol.Bid;
        }

        protected override void OnTick()
        {
            double bid = Symbol.Bid;
            if (!_bidInitialized)
            {
                _lastBid = bid;
                _bidInitialized = true;
                return;
            }
            if (bid == _lastBid)
                return;

            var key = Bars.OpenTimes.Last(0);
            _barDelta[key] = (_barDelta.TryGetValue(key, out var d) ? d : 0.0) + (bid > _lastBid ? 1.0 : -1.0);
            _lastBid = bid;
        }

        protected override void OnBar()
        {
            if (Bars.Count < 100)
                return;

            ManageOpenPositions();
            ResetDailyCounters();

            if (_tradesToday >= MaxTradesPerDay)
                return;
            if (DailyLossExceeded() && Positions.FindAll(TradeLabel, SymbolName).Length == 0)
                return;
            if (ConsecutiveLosses() >= MaxConsecutiveLosses)
                return;

            double spreadPips = (Symbol.Ask - Symbol.Bid) / Symbol.PipSize;
            if (spreadPips > MaxSpreadPips)
                return;

            UpdateProfile();

            if (DrawLevels && _session != null && _session.Poc > 0)
                DrawProfileLevels();

            int signal = EntrySignal();
            if (signal == 0)
                return;
            if (Positions.FindAll(TradeLabel, SymbolName).Length > 0)
                return;

            OpenTrade(signal);
        }

        // ------------------------- Profile -------------------------

        private void UpdateProfile()
        {
            int i = Bars.Count - 2; // last closed bar
            if (i < 1)
                return;

            var openTime = Bars.OpenTimes[i];
            var sessionKey = openTime.Date;

            if (_session == null || _session.StartDate != sessionKey)
            {
                if (_session != null)
                    _session.FlushPendingTpo();
                _session = new SessionProfile(sessionKey, BinSizePips * Symbol.PipSize, TpoPeriodMinutes);
                BackfillSession(i, sessionKey);
            }

            double delta = _barDelta.TryGetValue(openTime, out var d) && d != 0.0
                ? d
                : EstimateDelta(i);

            _session.AddBar(Bars, i, delta);
            _session.ComputeLevels(ValueAreaPercent);
        }

        private void BackfillSession(int lastIndex, DateTime sessionKey)
        {
            int start = lastIndex;
            while (start > 0 && Bars.OpenTimes[start - 1].Date == sessionKey)
                start--;
            for (int j = start; j < lastIndex; j++)
            {
                double delta = _barDelta.TryGetValue(Bars.OpenTimes[j], out var d) ? d : EstimateDelta(j);
                _session.AddBar(Bars, j, delta);
            }
        }

        private double EstimateDelta(int i)
        {
            double range = Bars.HighPrices[i] - Bars.LowPrices[i];
            if (range <= 0)
                return 0.0;
            return Bars.TickVolumes[i] * ((Bars.ClosePrices[i] - Bars.OpenPrices[i]) / range);
        }

        private void DrawProfileLevels()
        {
            Chart.DrawHorizontalLine("vtd_poc", _session.Poc, Color.Orange, 1, LineStyle.Solid);
            Chart.DrawHorizontalLine("vtd_vah", _session.VaHigh, Color.DodgerBlue, 1, LineStyle.DotsRare);
            Chart.DrawHorizontalLine("vtd_val", _session.VaLow, Color.DodgerBlue, 1, LineStyle.DotsRare);
            if (_session.TpoPoc > 0)
                Chart.DrawHorizontalLine("vtd_tpo_poc", _session.TpoPoc, Color.Goldenrod, 1, LineStyle.Dots);
        }

        // ------------------------- Signal logic -------------------------

        private int EntrySignal()
        {
            if (_session == null || _session.BarCount < WarmupBars)
                return 0;
            if (_session.Poc <= 0 || _session.VaHigh <= _session.VaLow)
                return 0;

            double close = Bars.ClosePrices.Last(1);
            double prevClose = Bars.ClosePrices.Last(2);
            double buffer = BreakoutBufferPips * Symbol.PipSize;

            bool longSignal = prevClose <= _session.VaHigh && close > _session.VaHigh + buffer;
            bool shortSignal = prevClose >= _session.VaLow && close < _session.VaLow - buffer;
            if (!longSignal && !shortSignal)
                return 0;

            if (RequireDeltaConfirm)
            {
                double threshold = MinDeltaStrength * _session.AverageAbsBarDelta;
                if (longSignal && _session.LastBarDelta < threshold)
                    return 0;
                if (shortSignal && -_session.LastBarDelta < threshold)
                    return 0;
            }

            return longSignal ? 1 : -1;
        }

        // ------------------------- Trade execution -------------------------

        private void OpenTrade(int signal)
        {
            bool isBuy = signal > 0;
            double entry = isBuy ? Symbol.Ask : Symbol.Bid;
            double buffer = BreakoutBufferPips * Symbol.PipSize;
            double atrVal = _atr.Result.Last(1);
            if (atrVal <= 0)
                return;

            double stop;
            if (StopModeSelection == StopMode.Atr)
                stop = isBuy ? entry - SlAtrMult * atrVal : entry + SlAtrMult * atrVal;
            else if (StopModeSelection == StopMode.Poc)
                stop = isBuy ? Math.Min(_session.Poc, entry) - buffer : Math.Max(_session.Poc, entry) + buffer;
            else
                stop = isBuy ? _session.VaLow - buffer : _session.VaHigh + buffer;

            if (isBuy && stop >= entry - Symbol.PipSize)
                stop = entry - SlAtrMult * atrVal;
            if (!isBuy && stop <= entry + Symbol.PipSize)
                stop = entry + SlAtrMult * atrVal;

            double riskPerUnit = Math.Abs(entry - stop);
            if (riskPerUnit <= 0)
                return;

            double tp2 = isBuy ? entry + Tp2R * riskPerUnit : entry - Tp2R * riskPerUnit;

            double slPips = riskPerUnit / Symbol.PipSize;
            double tpPips = Math.Abs(tp2 - entry) / Symbol.PipSize;

            double riskAmount = Account.Equity * RiskPercent / 100.0;
            double pipValuePerUnit = Symbol.PipValue;
            if (pipValuePerUnit <= 0 || slPips <= 0)
                return;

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
                Print("Opened {0} {1} units @ {2}, SL {3:F5}, TP {4:F5} (VA {5:F5}-{6:F5}, POC {7:F5}, delta {8:F0})",
                    tradeType, volume, entry, stop, tp2, _session.VaLow, _session.VaHigh, _session.Poc, _session.LastBarDelta);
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
                        Print("Partial close failed: {0}", partial.Error);
                }

                _tp1Done[pos.Id] = true;
                Print("TP1 reached: SL moved to breakeven, {0}% closed", PartialClosePercent);
            }
        }

        // ------------------------- Risk guards -------------------------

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

        // ------------------------- Profile engine -------------------------

        private sealed class ProfileBin
        {
            public double Volume { get; set; }
            public double BuyVolume { get; set; }
            public double SellVolume { get; set; }
            public int TpoCount { get; set; }
        }

        private sealed class SessionProfile
        {
            private readonly Dictionary<long, ProfileBin> _bins = new Dictionary<long, ProfileBin>();
            private readonly double _binSize;
            private readonly int _tpoMinutes;
            private int _currentTpoPeriod = -1;
            private long _tpoLowBin = long.MaxValue;
            private long _tpoHighBin = long.MinValue;
            private double _absDeltaSum;

            public SessionProfile(DateTime startDate, double binSize, int tpoMinutes)
            {
                StartDate = startDate;
                _binSize = binSize;
                _tpoMinutes = tpoMinutes;
            }

            public DateTime StartDate { get; private set; }
            public int BarCount { get; private set; }
            public double TotalVolume { get; private set; }
            public double LastBarDelta { get; private set; }
            public double Poc { get; private set; }
            public double VaHigh { get; private set; }
            public double VaLow { get; private set; }
            public double TpoPoc { get; private set; }
            public double AverageAbsBarDelta { get { return BarCount > 0 ? _absDeltaSum / BarCount : 0.0; } }

            public void AddBar(Bars bars, int i, double delta)
            {
                double high = bars.HighPrices[i];
                double low = bars.LowPrices[i];
                double close = bars.ClosePrices[i];
                double volume = Math.Max(bars.TickVolumes[i], 1.0);
                double buyRatio = high > low ? Math.Max(0.1, Math.Min(0.9, (close - low) / (high - low))) : 0.5;
                double buyVolume = volume * buyRatio;
                double sellVolume = volume - buyVolume;

                BarCount++;
                TotalVolume += volume;
                LastBarDelta = delta;
                _absDeltaSum += Math.Abs(delta);

                long lowBin = (long)Math.Floor(low / _binSize);
                long highBin = (long)Math.Floor(high / _binSize);
                double share = volume / (highBin - lowBin + 1);
                double buyShare = buyVolume / (highBin - lowBin + 1);
                double sellShare = sellVolume / (highBin - lowBin + 1);
                for (long b = lowBin; b <= highBin; b++)
                {
                    ProfileBin bin;
                    if (!_bins.TryGetValue(b, out bin))
                    {
                        bin = new ProfileBin();
                        _bins[b] = bin;
                    }
                    bin.Volume += share;
                    bin.BuyVolume += buyShare;
                    bin.SellVolume += sellShare;
                }

                int period = (int)(bars.OpenTimes[i].TimeOfDay.TotalMinutes / _tpoMinutes);
                if (_currentTpoPeriod == -1)
                    _currentTpoPeriod = period;
                if (period != _currentTpoPeriod)
                {
                    StampPendingTpo();
                    _currentTpoPeriod = period;
                }
                _tpoLowBin = Math.Min(_tpoLowBin, lowBin);
                _tpoHighBin = Math.Max(_tpoHighBin, highBin);
            }

            public void FlushPendingTpo()
            {
                StampPendingTpo();
            }

            private void StampPendingTpo()
            {
                if (_tpoLowBin > _tpoHighBin)
                    return;
                for (long b = _tpoLowBin; b <= _tpoHighBin; b++)
                {
                    ProfileBin bin;
                    if (!_bins.TryGetValue(b, out bin))
                    {
                        bin = new ProfileBin();
                        _bins[b] = bin;
                    }
                    bin.TpoCount++;
                }
                _tpoLowBin = long.MaxValue;
                _tpoHighBin = long.MinValue;
            }

            public void ComputeLevels(double vaPercent)
            {
                if (_bins.Count == 0)
                    return;

                long pocBin = 0;
                double maxVolume = -1;
                foreach (var kv in _bins)
                {
                    if (kv.Value.Volume > maxVolume)
                    {
                        maxVolume = kv.Value.Volume;
                        pocBin = kv.Key;
                    }
                }

                long tpoPocBin = pocBin;
                int maxTpo = -1;
                foreach (var kv in _bins)
                {
                    if (kv.Value.TpoCount > maxTpo)
                    {
                        maxTpo = kv.Value.TpoCount;
                        tpoPocBin = kv.Key;
                    }
                }

                double target = TotalVolume * vaPercent / 100.0;
                long lo = pocBin;
                long hi = pocBin;
                double accumulated = _bins[pocBin].Volume;
                while (accumulated < target)
                {
                    ProfileBin lowerBin;
                    ProfileBin upperBin;
                    bool hasLower = _bins.TryGetValue(lo - 1, out lowerBin);
                    bool hasUpper = _bins.TryGetValue(hi + 1, out upperBin);
                    if (!hasLower && !hasUpper)
                        break;
                    double lowerVolume = hasLower ? lowerBin.Volume : -1;
                    double upperVolume = hasUpper ? upperBin.Volume : -1;
                    if (upperVolume >= lowerVolume)
                    {
                        hi++;
                        accumulated += upperVolume;
                    }
                    else
                    {
                        lo--;
                        accumulated += lowerVolume;
                    }
                }

                Poc = (pocBin + 0.5) * _binSize;
                VaLow = lo * _binSize;
                VaHigh = (hi + 1) * _binSize;
                TpoPoc = (tpoPocBin + 0.5) * _binSize;
            }
        }
    }
}
