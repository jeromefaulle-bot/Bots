// ============================================================================
//  DonchianBreakoutBot (XAUUSD / BTCUSD) - cTrader Automate
//
//   - ENTRY: close breaks the highest high / lowest low of the N bars BEFORE
//     the signal bar (default 20). Optional EMA trend filter.
//   - EXIT:  ATR chandelier trailing stop, plus optional opposite-side
//     M-bar (default 10) channel exit. Partial close of P% at 1R.
//   - ORDERBLOCKMAX: optionally manages the positions opened by the
//     OrderBlockMax cBot (label param, default OBMAX01) on the same symbol:
//     applies its own chandelier trailing stop-loss (server-side SL, never
//     widened, TP untouched) and can close them on the opposite M-bar channel.
//   - SPREAD: pip cap is OFF by default. On Pepperstone cTrader, XAUUSD
//     PipSize = 0.01 so a ~0.12-0.25 spread already prints 12-25 "pips", and
//     BTCUSD prints 1000-4000 "pips"; the ATR-% cap handles all symbols.
//
//  Validated defaults (1-year backtest, Pepperstone Razor tick data):
//  XAUUSD 15m +16% net, BTCUSD 15m +17% net (N=40, SL 4xATR, no partial,
//  trail step 10% ATR). Re-optimize before changing them.
//
//  Recommended backtest: 15m or 1h, tick data.
// ============================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using cAlgo.API;
using cAlgo.API.Indicators;
using cAlgo.API.Internals;

namespace cAlgo.Robots
{
    public enum RangeReferenceMode
    {
        PrevDay,
        Rolling
    }
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class DonchianBreakoutBot : Robot
    {
        // ------------------------- Parameters -------------------------

        [Parameter("Label", DefaultValue = "DonchianBrk", Group = "General")]
        public string TradeLabel { get; set; }

        [Parameter("Breakout Lookback N", DefaultValue = 40, MinValue = 5, Group = "Entries")]
        public int EntryLookback { get; set; }

        [Parameter("Opposite Exit Lookback M", DefaultValue = 10, MinValue = 3, Group = "Exits")]
        public int ExitLookback { get; set; }

        [Parameter("Use EMA Trend Filter", DefaultValue = true, Group = "Entries")]
        public bool UseTrendFilter { get; set; }

        [Parameter("Trend EMA Period", DefaultValue = 200, MinValue = 20, Group = "Entries")]
        public int TrendEmaPeriod { get; set; }

        [Parameter("Allow Both Directions", DefaultValue = true, Group = "Entries")]
        public bool BothDirections { get; set; }

        [Parameter("ATR Regime Min Percentile %, 0 = off", DefaultValue = 25.0, MinValue = 0.0, MaxValue = 95.0, Group = "Entries")]
        public double AtrRegimePercentile { get; set; }

        [Parameter("Expansion Bar Min (% ATR), 0 = off", DefaultValue = 80.0, MinValue = 0.0, Group = "Entries")]
        public double ExpansionAtrPercent { get; set; }

        [Parameter("Max Entry Distance (x ATR), 0 = off", DefaultValue = 1.0, MinValue = 0.0, Group = "Entries")]
        public double MaxEntryDistanceAtr { get; set; }

        [Parameter("Cooldown Bars After Exit", DefaultValue = 3, MinValue = 0, Group = "Entries")]
        public int ExitCooldownBars { get; set; }

        [Parameter("ATR Period", DefaultValue = 20, Group = "Risk")]
        public int AtrPeriod { get; set; }

        [Parameter("SL ATR Multiplier", DefaultValue = 4.0, MinValue = 0.5, Group = "Risk")]
        public double SlAtrMult { get; set; }

        [Parameter("Risk % Per Trade", DefaultValue = 0.7, MinValue = 0.1, MaxValue = 5.0, Group = "Risk")]
        public double RiskPercent { get; set; }

        [Parameter("Daily Loss Limit %", DefaultValue = 2.0, MinValue = 0.5, MaxValue = 10.0, Group = "Risk")]
        public double DailyLossLimitPercent { get; set; }

        [Parameter("Max Consecutive Losses", DefaultValue = 4, MinValue = 1, Group = "Risk")]
        public int MaxConsecutiveLosses { get; set; }

        [Parameter("Max Spread (Pips), 0 = off", DefaultValue = 0.0, MinValue = 0.0, Group = "Risk")]
        public double MaxSpreadPips { get; set; }

        [Parameter("Max Spread (% of ATR)", DefaultValue = 25.0, MinValue = 1.0, Group = "Risk")]
        public double MaxSpreadAtrPercent { get; set; }

        [Parameter("Max Heat Total % (own + OBMax), 0 = off", DefaultValue = 3.0, MinValue = 0.0, Group = "Risk")]
        public double MaxHeatPercent { get; set; }

        [Parameter("Partial Close % At 1R", DefaultValue = 0, MinValue = 0, MaxValue = 90, Group = "Exits")]
        public int PartialClosePercent { get; set; }

        [Parameter("Chandelier ATR Multiplier", DefaultValue = 3.0, MinValue = 0.5, Group = "Exits")]
        public double ChandelierAtrMult { get; set; }

        [Parameter("Use Channel Exit (M bars)", DefaultValue = true, Group = "Exits")]
        public bool UseChannelExit { get; set; }

        [Parameter("Trail Step Min (% of ATR)", DefaultValue = 10.0, MinValue = 0.0, Group = "Exits")]
        public double TrailStepAtrPercent { get; set; }

        [Parameter("Resserrer suivi a 2R (style OBMax)", DefaultValue = true, Group = "Exits")]
        public bool TightenAt2R { get; set; }

        [Parameter("Gap suivi serre (pips)", DefaultValue = 7.0, MinValue = 0.1, Group = "Exits")]
        public double TightTrailGapPips { get; set; }

        [Parameter("Session Start Hour (UTC), 0 = always", DefaultValue = 0, MinValue = 0, MaxValue = 23, Group = "Session")]
        public int SessionStartHour { get; set; }

        [Parameter("Session End Hour (UTC)", DefaultValue = 24, MinValue = 1, MaxValue = 24, Group = "Session")]
        public int SessionEndHour { get; set; }

        [Parameter("Activer filtre limites de range", DefaultValue = true, Group = "Session")]
        public bool EnableRangeEdgeFilter { get; set; }

        [Parameter("Mode range de reference", DefaultValue = RangeReferenceMode.PrevDay, Group = "Session")]
        public RangeReferenceMode RangeMode { get; set; }

        [Parameter("Fenetre range glissant (bougies)", DefaultValue = 96, MinValue = 20, Group = "Session")]
        public int RollingRangeBars { get; set; }

        [Parameter("Marge bord bas du range (%) - bloque les SHORTS", DefaultValue = 15.0, MinValue = 0.0, MaxValue = 45.0, Group = "Session")]
        public double RangeEdgeLowPct { get; set; }

        [Parameter("Marge bord haut du range (%) - bloque les LONGS", DefaultValue = 15.0, MinValue = 0.0, MaxValue = 45.0, Group = "Session")]
        public double RangeEdgeHighPct { get; set; }

        [Parameter("Contre-sens aux extremes (fade)", DefaultValue = false, Group = "Session")]
        public bool EnableRangeFade { get; set; }

        [Parameter("Fade : marge SL sous l'extreme (x ATR)", DefaultValue = 0.5, MinValue = 0.1, Group = "Session")]
        public double FadeSlBufferAtr { get; set; }

        [Parameter("Fade : SL max (x ATR)", DefaultValue = 2.0, MinValue = 0.5, Group = "Session")]
        public double FadeMaxSlAtr { get; set; }

        [Parameter("Fade : TP fixe milieu range (sinon sortie suiveur)", DefaultValue = true, Group = "Session")]
        public bool FadeTpMidline { get; set; }

        [Parameter("Gerer les positions OrderBlockMax", DefaultValue = true, Group = "OrderBlockMax")]
        public bool EnableObMaxManagement { get; set; }

        [Parameter("Label OrderBlockMax", DefaultValue = "OBMAX01", Group = "OrderBlockMax")]
        public string ObMaxLabel { get; set; }

        [Parameter("Chandelier ATR x (OrderBlockMax)", DefaultValue = 3.0, MinValue = 0.5, Group = "OrderBlockMax")]
        public double ObMaxChandelierAtrMult { get; set; }

        [Parameter("Pas mini amelioration SL (pips)", DefaultValue = 5.0, MinValue = 0.0, Group = "OrderBlockMax")]
        public double ObMaxTrailStepPips { get; set; }

        [Parameter("Sortie canal oppose (OrderBlockMax)", DefaultValue = false, Group = "OrderBlockMax")]
        public bool ObMaxUseChannelExit { get; set; }

        // ------------------------- State -------------------------

        public class DonchianState
        {
            public int Version = 1;
            public DateTime HaltDate;
            public List<PositionRow> Rows = new List<PositionRow>();
        }

        public class PositionRow
        {
            public int PositionId;
            public double RiskPerUnit;
            public double BestMove;
            public bool PartialDone;
        }

        private AverageTrueRange _atr;
        private ExponentialMovingAverage _trendEma;

        private readonly XmlSerializer _serializer = new XmlSerializer(typeof(DonchianState));
        private DonchianState _state = new DonchianState();

        private DateTime _currentDate = DateTime.MinValue;
        private double _dayStartBalance;
        private DateTime _lastSkipLog = DateTime.MinValue;
        private DateTime _prevDayCached = DateTime.MinValue;
        private double _prevDayHigh, _prevDayLow;

        private string StorageKey
        {
            get { return "DonchianBreakoutBot " + SymbolName + " " + TradeLabel; }
        }

        private void LoadState()
        {
            try
            {
                string saved = LocalStorage.GetString(StorageKey, LocalStorageScope.Instance);
                if (!string.IsNullOrEmpty(saved))
                {
                    using (var rd = new StringReader(saved))
                        _state = (DonchianState)_serializer.Deserialize(rd) ?? new DonchianState();
                }
            }
            catch (Exception ex) { Print("State load failed: {0}", ex.Message); _state = new DonchianState(); }
            if (_state.Rows == null) _state.Rows = new List<PositionRow>();
            var open = new HashSet<int>(Positions.FindAll(TradeLabel, SymbolName).Select(p => p.Id));
            _state.Rows.RemoveAll(r => !open.Contains(r.PositionId));
            SaveState();
        }

        private bool SaveState()
        {
            try
            {
                using (var wr = new StringWriter())
                {
                    _serializer.Serialize(wr, _state);
                    LocalStorage.SetString(StorageKey, wr.ToString(), LocalStorageScope.Instance);
                    LocalStorage.Flush(LocalStorageScope.Instance);
                }
                return true;
            }
            catch (Exception ex) { Print("State save failed: {0}", ex.Message); return false; }
        }

        private PositionRow Row(int positionId)
        {
            var row = _state.Rows.FirstOrDefault(r => r.PositionId == positionId);
            if (row == null)
            {
                row = new PositionRow { PositionId = positionId };
                _state.Rows.Add(row);
            }
            return row;
        }

        private void SkipLog(string message)
        {
            if ((Server.Time - _lastSkipLog).TotalHours < 1) return;
            _lastSkipLog = Server.Time;
            Print("[Skip] " + message);
        }

        // ------------------------- Lifecycle -------------------------

        protected override void OnStart()
        {
            _atr = Indicators.AverageTrueRange(AtrPeriod, MovingAverageType.Exponential);
            _trendEma = Indicators.ExponentialMovingAverage(Bars.ClosePrices, TrendEmaPeriod);

            _currentDate = Server.Time.Date;
            _dayStartBalance = Account.Balance;
            LoadState();
            Positions.Closed += OnOwnPositionClosed;

            Print("Calibration: PipSize={0}, PipValue={1}, spread={2:F1} pips, minVol={3}, ATR={4:F1} pips",
                Symbol.PipSize, Symbol.PipValue, (Symbol.Ask - Symbol.Bid) / Symbol.PipSize,
                Symbol.VolumeInUnitsMin, _atr.Result.Last(1) / Symbol.PipSize);

            double sp = (Symbol.Ask - Symbol.Bid) / Symbol.PipSize;
            double spAtrPct = 100.0 * sp / (_atr.Result.Last(1) / Symbol.PipSize);
            bool pipCapOn = MaxSpreadPips > 0;
            if ((pipCapOn && sp > MaxSpreadPips) || spAtrPct > MaxSpreadAtrPercent)
                Print("WARNING: current spread {0:F1} pips ({1:F1}% of ATR) exceeds caps ({2} / {3:F0}% ATR). No trades until spread or caps allow it.",
                    sp, spAtrPct, pipCapOn ? MaxSpreadPips.ToString("F0") + " pips" : "OFF", MaxSpreadAtrPercent);

            if (EnableObMaxManagement)
                Print("OrderBlockMax management ON: label '{0}', chandelier x{1}, step {2} pips, channel exit {3}",
                    ObMaxLabel, ObMaxChandelierAtrMult, ObMaxTrailStepPips, ObMaxUseChannelExit ? "ON" : "OFF");
        }

        protected override void OnTick()
        {
            ResetDailyCounters();
            ManageOpenPositions();
            ManageObMaxPositions();
        }

        protected override void OnBar()
        {
            if (Bars.Count < Math.Max(EntryLookback, TrendEmaPeriod) + 10)
                return;

            if (!InSession(Server.Time)) return;

            // channel exits on closed bar (work even without tick moves)
            bool ownChannelClosed = UseChannelExit && CheckChannelExit();
            CheckObMaxChannelExit();
            if (ownChannelClosed) return;

            if (DailyLossExceeded() && Positions.FindAll(TradeLabel, SymbolName).Length == 0) return;
            if (ConsecutiveLossesToday() >= MaxConsecutiveLosses)
            {
                if (_state.HaltDate != Server.Time.Date)
                {
                    _state.HaltDate = Server.Time.Date;
                    SaveState();
                    Print("Entries halted until next UTC day: {0} consecutive losses today", MaxConsecutiveLosses);
                }
                return;
            }
            if (Positions.FindAll(TradeLabel, SymbolName).Length > 0) return;
            if (InCooldown()) return;

            double atrVal = _atr.Result.Last(1);
            if (atrVal <= 0) return;

            double spreadPips = (Symbol.Ask - Symbol.Bid) / Symbol.PipSize;
            double spreadAtrPct = 100.0 * spreadPips / (atrVal / Symbol.PipSize);
            if ((MaxSpreadPips > 0 && spreadPips > MaxSpreadPips) || spreadAtrPct > MaxSpreadAtrPercent) return;

            // channel over the EntryLookback bars BEFORE the signal bar
            // (the signal bar itself must be excluded, otherwise close can
            // never exceed its own high and no entry is ever possible)
            int start = Bars.Count - 2 - EntryLookback;
            if (start < 0) return;

            double highest = double.MinValue;
            double lowest = double.MaxValue;
            for (int i = start; i <= Bars.Count - 3; i++)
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

            if (signal == 0) return;

            string rangeReason;
            double refHi, refLo; string refLabel;
            bool hasRange = EnableRangeEdgeFilter && GetRangeBounds(out refHi, out refLo, out refLabel);
            if (hasRange && !RangeEdgePass(signal, close, refHi, refLo, refLabel, out rangeReason))
            {
                SkipLog("breakout ignored: " + rangeReason);
                if (EnableRangeFade) TryRangeFade(-signal, close, atrVal, refHi, refLo);
                return;
            }

            if (AtrRegimePercentile > 0)
            {
                int regimeBars = Math.Min(100, _atr.Result.Count - 1);
                if (regimeBars >= 10)
                {
                    var recent = new List<double>(regimeBars);
                    for (int i = 1; i <= regimeBars; i++) recent.Add(_atr.Result.Last(i));
                    recent.Sort();
                    int idx = Math.Max(0, (int)Math.Ceiling(recent.Count * AtrRegimePercentile / 100.0) - 1);
                    if (atrVal < recent[idx])
                    {
                        SkipLog(string.Format("breakout ignored: ATR {0:F1} pips below {1:F0}th percentile ({2:F1} pips)",
                            atrVal / Symbol.PipSize, AtrRegimePercentile, recent[idx] / Symbol.PipSize));
                        return;
                    }
                }
            }

            double barRange = Bars.HighPrices[Bars.Count - 2] - Bars.LowPrices[Bars.Count - 2];
            if (ExpansionAtrPercent > 0 && barRange < ExpansionAtrPercent / 100.0 * atrVal)
            {
                SkipLog(string.Format("breakout ignored: signal bar range {0:F0}% of ATR < {1:F0}%",
                    100.0 * barRange / atrVal, ExpansionAtrPercent));
                return;
            }

            if (MaxEntryDistanceAtr > 0)
            {
                double chase = signal > 0 ? close - highest : lowest - close;
                if (chase > MaxEntryDistanceAtr * atrVal)
                {
                    SkipLog(string.Format("breakout ignored: entry {0:F2} ATR beyond channel > {1:F2}",
                        chase / atrVal, MaxEntryDistanceAtr));
                    return;
                }
            }

            if (MaxHeatPercent > 0)
            {
                double heat = OpenHeatPercent();
                if (heat + RiskPercent > MaxHeatPercent + 1e-9)
                {
                    SkipLog(string.Format("trade skipped: portfolio heat {0:F2}% + new {1:F2}% > cap {2:F2}%",
                        heat, RiskPercent, MaxHeatPercent));
                    return;
                }
            }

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
                var row = Row(result.Position.Id);
                row.RiskPerUnit = riskPerUnit;
                row.PartialDone = false;
                row.BestMove = result.Position.EntryPrice;
                SaveState();
                Print("Opened {0} {1} units @ {2}, SL {3}, risk {4:F2}",
                    tradeType, volume, entry, sl, actualRisk);
            }
            else
            {
                Print("Order failed: {0}", result.Error);
            }
        }

        // ------------------------- Exits -------------------------

        private bool CloseBelowChannel(int lookback)
        {
            int start = Bars.Count - 2 - lookback;
            if (start < 0) return false;
            double lowest = double.MaxValue;
            for (int i = start; i <= Bars.Count - 3; i++)
                lowest = Math.Min(lowest, Bars.LowPrices[i]);
            return Bars.ClosePrices.Last(1) < lowest;
        }

        private bool CloseAboveChannel(int lookback)
        {
            int start = Bars.Count - 2 - lookback;
            if (start < 0) return false;
            double highest = double.MinValue;
            for (int i = start; i <= Bars.Count - 3; i++)
                highest = Math.Max(highest, Bars.HighPrices[i]);
            return Bars.ClosePrices.Last(1) > highest;
        }

        private bool CheckChannelExit()
        {
            bool closed = false;

            foreach (var pos in Positions.FindAll(TradeLabel, SymbolName))
            {
                bool exit = pos.TradeType == TradeType.Buy
                    ? CloseBelowChannel(ExitLookback)
                    : CloseAboveChannel(ExitLookback);
                if (!exit) continue;

                var r = ClosePosition(pos);
                if (r.IsSuccessful) closed = true;
                else Print("Channel exit failed: {0}", r.Error);
            }
            return closed;
        }

        private void CheckObMaxChannelExit()
        {
            if (!EnableObMaxManagement || !ObMaxUseChannelExit) return;

            foreach (var pos in Positions.FindAll(ObMaxLabel, SymbolName))
            {
                bool exit = pos.TradeType == TradeType.Buy
                    ? CloseBelowChannel(ExitLookback)
                    : CloseAboveChannel(ExitLookback);
                if (!exit) continue;

                var r = ClosePosition(pos);
                if (r.IsSuccessful)
                    Print("OBMax channel exit #{0} closed", pos.Id);
                else
                    Print("OBMax channel exit failed #{0}: {1}", pos.Id, r.Error);
            }
        }

        private void ManageOpenPositions()
        {
            double atrVal = _atr.Result.Last(1);
            if (atrVal <= 0) return;

            bool stateChanged = false;
            foreach (var pos in Positions.FindAll(TradeLabel, SymbolName))
            {
                bool isBuy = pos.TradeType == TradeType.Buy;
                var row = Row(pos.Id);

                double quote = isBuy ? Symbol.Bid : Symbol.Ask;
                if (row.BestMove == 0)
                {
                    row.BestMove = quote;
                    stateChanged = true;
                }
                else if (isBuy ? quote > row.BestMove : quote < row.BestMove)
                {
                    row.BestMove = quote;
                    stateChanged = true;
                }

                // stage 1: chandelier trailing stop
                double trail = isBuy
                    ? Symbol.Bid - ChandelierAtrMult * atrVal
                    : Symbol.Ask + ChandelierAtrMult * atrVal;

                // stage 2: OBMax-style fixed-gap trail once +2R (tighten only)
                if (TightenAt2R && row.RiskPerUnit > 0 && row.BestMove > 0)
                {
                    double favorable = isBuy ? row.BestMove - pos.EntryPrice
                                             : pos.EntryPrice - row.BestMove;
                    if (favorable >= 2.0 * row.RiskPerUnit)
                    {
                        double gap = TightTrailGapPips * Symbol.PipSize;
                        double raw = isBuy ? row.BestMove - gap : row.BestMove + gap;
                        double candidate = isBuy ? Math.Max(raw, pos.EntryPrice)
                                                 : Math.Min(raw, pos.EntryPrice);
                        candidate = Math.Round(candidate, Symbol.Digits);
                        if (isBuy ? candidate < trail : candidate > trail)
                            trail = candidate;
                    }
                }

                if (pos.StopLoss.HasValue)
                {
                    double minImprove = Math.Max(Symbol.PipSize, atrVal * TrailStepAtrPercent / 100.0);
                    bool improves = isBuy ? trail > pos.StopLoss.Value + minImprove
                                          : trail < pos.StopLoss.Value - minImprove;
                    if (improves)
                    {
                        var modify = ModifyPosition(pos, trail, pos.TakeProfit, ProtectionType.Absolute);
                        if (!modify.IsSuccessful)
                            Print("Trailing modify failed: {0}", modify.Error);
                    }
                }
                else
                {
                    if (isBuy ? trail >= Symbol.Bid : trail <= Symbol.Ask) continue;
                    var modify = ModifyPosition(pos, trail, pos.TakeProfit, ProtectionType.Absolute);
                    if (!modify.IsSuccessful)
                        Print("Trailing SL set failed: {0}", modify.Error);
                }

                // partial at 1R
                if (PartialClosePercent > 0 && !row.PartialDone && row.RiskPerUnit > 0)
                {
                    bool hit = isBuy ? Symbol.Bid >= pos.EntryPrice + row.RiskPerUnit
                                     : Symbol.Ask <= pos.EntryPrice - row.RiskPerUnit;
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

                    row.PartialDone = true;
                    stateChanged = true;
                    Print("1R reached: {0}% closed", PartialClosePercent);
                }
            }
            if (stateChanged) SaveState();
        }

        private double OpenHeatPercent()
        {
            double equity = Account.Equity;
            if (equity <= 0) return double.MaxValue;
            double heat = 0.0;
            foreach (var pos in Positions.FindAll(TradeLabel, SymbolName)
                .Concat(Positions.FindAll(ObMaxLabel, SymbolName)))
            {
                if (!pos.StopLoss.HasValue) continue;
                double dist = Math.Abs(pos.EntryPrice - pos.StopLoss.Value);
                heat += dist * pos.VolumeInUnits * Symbol.PipValue / equity * 100.0;
            }
            return heat;
        }

        // --------------------- OrderBlockMax trailing ---------------------

        private void ManageObMaxPositions()
        {
            if (!EnableObMaxManagement) return;

            double atrVal = _atr.Result.Last(1);
            if (atrVal <= 0) return;

            foreach (var pos in Positions.FindAll(ObMaxLabel, SymbolName))
            {
                bool isBuy = pos.TradeType == TradeType.Buy;

                double trail = Math.Round(isBuy
                    ? Symbol.Bid - ObMaxChandelierAtrMult * atrVal
                    : Symbol.Ask + ObMaxChandelierAtrMult * atrVal, Symbol.Digits);

                double minImprove = Math.Max(ObMaxTrailStepPips * Symbol.PipSize, atrVal * TrailStepAtrPercent / 100.0);
                if (pos.StopLoss.HasValue)
                {
                    bool improves = isBuy ? trail > pos.StopLoss.Value + minImprove
                                          : trail < pos.StopLoss.Value - minImprove;
                    if (!improves) continue;
                }
                else if (isBuy ? trail >= Symbol.Bid : trail <= Symbol.Ask)
                {
                    continue;
                }

                // SL only, never widened, TP untouched (OrderBlockMax v86 runs
                // without TP and tightens its own trailing SL; both only improve)
                var modify = ModifyPosition(pos, trail, pos.TakeProfit, ProtectionType.Absolute);
                if (modify.IsSuccessful)
                    Print("OBMax trailing SL #{0} -> {1}", pos.Id, trail);
                else
                    Print("OBMax trailing modify failed #{0}: {1}", pos.Id, modify.Error);
            }
        }

        // ------------------------- Risk guards -------------------------

        // Recalcule (une fois par jour UTC, en cache) le range de la veille :
        // le dernier jour calendrier avant aujourd'hui qui contient des bougies.
        private void UpdatePrevDayRange()
        {
            if (RangeMode != RangeReferenceMode.PrevDay) return;
            DateTime today = Server.Time.Date;
            if (_prevDayCached == today) return;

            double hi = double.MinValue, lo = double.MaxValue;
            DateTime day = DateTime.MinValue;
            bool found = false;
            for (int i = Bars.Count - 2; i >= 0; i--)
            {
                DateTime d = Bars.OpenTimes[i].Date;
                if (d >= today) continue;
                if (day != DateTime.MinValue && d != day) break;
                day = d;
                hi = Math.Max(hi, Bars.HighPrices[i]);
                lo = Math.Min(lo, Bars.LowPrices[i]);
                found = true;
            }
            if (!found) return;

            _prevDayCached = today;
            _prevDayHigh = hi;
            _prevDayLow = lo;
        }

        // Bornes 0/100 du range de reference selon le mode :
        //  - PrevDay : range du dernier jour UTC complet (cache quotidien)
        //  - Rolling : plus haut/bas des RollingRangeBars dernieres bougies fermees,
        //    recalcule a chaque signal - suit le marche en continu, sans artefact
        //    de minuit ni week-end
        private bool GetRangeBounds(out double hi, out double lo, out string label)
        {
            hi = 0; lo = 0; label = null;
            if (RangeMode == RangeReferenceMode.PrevDay)
            {
                UpdatePrevDayRange();
                if (_prevDayHigh <= _prevDayLow) return false;
                hi = _prevDayHigh; lo = _prevDayLow;
                label = "veille";
                return true;
            }

            int start = Bars.Count - 1 - RollingRangeBars;
            if (start < 0) return false;
            hi = double.MinValue; lo = double.MaxValue;
            for (int i = start; i <= Bars.Count - 2; i++)
            {
                hi = Math.Max(hi, Bars.HighPrices[i]);
                lo = Math.Min(lo, Bars.LowPrices[i]);
            }
            label = RollingRangeBars + " dernieres bougies";
            return hi > lo;
        }

        // Position du prix de declenchement dans le range de reference
        // (0 = bord bas, 100 = bord haut).
        // Bloque les SHORTS pris dans le bas du range et les LONGS dans le haut
        // (fade des extremes interieurs). Une cassure qui SORT franchement du
        // range (posPct < 0 ou > 100) reste autorisee : c'est une vraie
        // expansion, pas un trigger au bord du range.
        private bool RangeEdgePass(int signal, double price, double hi, double lo, string label, out string reason)
        {
            reason = null;
            if (!EnableRangeEdgeFilter || hi <= lo) return true;
            double posPct = 100.0 * (price - lo) / (hi - lo);
            if (signal < 0 && posPct >= 0 && posPct < RangeEdgeLowPct)
            {
                reason = string.Format("SHORT au bord bas du range {0} [{1} - {2}] ({3:F0}% du range < marge {4:F0}%)",
                    label, lo, hi, posPct, RangeEdgeLowPct);
                return false;
            }
            if (signal > 0 && posPct <= 100 && posPct > 100.0 - RangeEdgeHighPct)
            {
                reason = string.Format("LONG au bord haut du range {0} [{1} - {2}] ({3:F0}% du range > {4:F0}%)",
                    label, lo, hi, posPct, 100.0 - RangeEdgeHighPct);
                return false;
            }
            return true;
        }

        // ------------------------- Fade aux extremes -------------------------

        // Un signal de tendance bloque au bord du range (short au plancher /
        // long au plafond) devient un trade CONTRE-SENS vers le milieu du range :
        //  - SL de l'autre cote de l'extreme (plus bas/plus haut de la bougie
        //    signal et du range, marge ATR, plafonne a FadeMaxSlAtr)
        //  - TP a la ligne mediane du range (le "fibo 0.5")
        // La position porte le meme label : chandelier, sortie canal M, partial
        // 1R et logging PnL s'appliquent identiquement. A activer apres
        // validation en backtest : profil risque oppose au suivi de tendance.
        private void TryRangeFade(int fadeSignal, double close, double atrVal, double rangeHigh, double rangeLow)
        {
            bool isBuy = fadeSignal > 0;
            double entry = isBuy ? Symbol.Ask : Symbol.Bid;

            double signalBarLow = Bars.LowPrices[Bars.Count - 2];
            double signalBarHigh = Bars.HighPrices[Bars.Count - 2];
            double sl = isBuy
                ? Math.Min(signalBarLow, rangeLow) - FadeSlBufferAtr * atrVal
                : Math.Max(signalBarHigh, rangeHigh) + FadeSlBufferAtr * atrVal;

            double riskPerUnit = Math.Abs(entry - sl);
            if (riskPerUnit <= 0 || riskPerUnit > FadeMaxSlAtr * atrVal)
            {
                Print("[FADE] skip: SL {0:F1} pips hors plafond {1:F1}",
                    riskPerUnit / Symbol.PipSize, FadeMaxSlAtr * atrVal / Symbol.PipSize);
                return;
            }

            double tp = (rangeHigh + rangeLow) / 2.0;
            double tpDist = isBuy ? tp - entry : entry - tp;
            if (FadeTpMidline && tpDist <= Math.Max(3 * Symbol.PipSize, Symbol.Ask - Symbol.Bid))
            {
                Print("[FADE] skip: TP milieu range a {0:F1} pips, trop proche", tpDist / Symbol.PipSize);
                return;
            }

            double slPips = riskPerUnit / Symbol.PipSize;
            double? tpPips = FadeTpMidline ? (double?)(tpDist / Symbol.PipSize) : null;

            double riskAmount = Account.Equity * RiskPercent / 100.0;
            double pipValuePerUnit = Symbol.PipValue;
            if (pipValuePerUnit <= 0 || slPips <= 0) return;
            double rawVolume = riskAmount / (slPips * pipValuePerUnit);
            double volume = Symbol.NormalizeVolumeInUnits(rawVolume, RoundingMode.Down);
            volume = Math.Max(Symbol.VolumeInUnitsMin, Math.Min(Symbol.VolumeInUnitsMax, volume));
            double actualRisk = volume * slPips * pipValuePerUnit;
            if (actualRisk > riskAmount * 1.5)
            {
                Print("[FADE] skip: risque volume min {0:F2} > cible {1:F2}", actualRisk, riskAmount);
                return;
            }

            var tradeType = isBuy ? TradeType.Buy : TradeType.Sell;
            var result = ExecuteMarketOrder(tradeType, SymbolName, volume, TradeLabel, slPips, tpPips);
            if (result.IsSuccessful && result.Position != null)
            {
                var row = Row(result.Position.Id);
                row.RiskPerUnit = riskPerUnit;
                row.PartialDone = false;
                row.BestMove = result.Position.EntryPrice;
                SaveState();
                Print("[FADE] {0} {1} unites @ {2} | SL {3:F1}p / TP {4} | range [{5} - {6}] | risque {7:F2}",
                    tradeType, volume, entry, slPips,
                    tpPips.HasValue ? string.Format("milieu range {0:F1}p", tpPips.Value) : "suiveur (aucun)",
                    rangeLow, rangeHigh, actualRisk);
            }
            else
            {
                Print("[FADE] ordre echoue: {0}", result.Error);
            }
        }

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

        private void OnOwnPositionClosed(PositionClosedEventArgs args)
        {
            var p = args.Position;
            if (p.Label != TradeLabel || p.SymbolName != SymbolName) return;
            if (_state.Rows.RemoveAll(r => r.PositionId == p.Id) > 0) SaveState();
            Print("CLOSED {0} #{1} net {2:F2} {3}", p.TradeType, p.Id, p.NetProfit, Account.Asset.Name);
        }

        protected override void OnStop()
        {
            Positions.Closed -= OnOwnPositionClosed;
            SaveState();
            Print("Bot stopped. Open bot positions: {0}, OBMax positions: {1}",
                Positions.FindAll(TradeLabel, SymbolName).Length, Positions.FindAll(ObMaxLabel, SymbolName).Length);
        }
    }
}
