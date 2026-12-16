// ============================================================================
//  DonchianFadeSl (XAUUSD / BTCUSD) - cTrader Automate
//
//  - BREAKOUT MODE: Enters on N-bar Donchian close breakout, ONLY when price
//    is NOT overextended in the sliding Fibo swing (prevents buying tops &
//    selling bottoms). Uses Chandelier trailing + M-bar channel exit.
//  - FADE MODE: When price stretches into the outer sliding Fibo extremes
//    (e.g. >= 88.6% or <= 11.4%) and prints a rejection candle, fades back
//    toward the 50% Fibo equilibrium with a fixed TP and tight ATR SL.
//  - ORDERBLOCKMAX: Optional co-management of OBMAX01 positions preserved.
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
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class DonchianFadeSl : Robot
    {
        // ------------------------- General -------------------------

        [Parameter("Label", DefaultValue = "DonchianBrk", Group = "General")]
        public string TradeLabel { get; set; }

        // ------------------------- Entries (Breakout) -------------------------

        [Parameter("Breakout Lookback N", DefaultValue = 40, MinValue = 5, Group = "Entries")]
        public int EntryLookback { get; set; }

        [Parameter("Use EMA Trend Filter", DefaultValue = true, Group = "Entries")]
        public bool UseTrendFilter { get; set; }

        [Parameter("Trend EMA Period", DefaultValue = 200, MinValue = 20, Group = "Entries")]
        public int TrendEmaPeriod { get; set; }

        [Parameter("Allow Both Directions", DefaultValue = true, Group = "Entries")]
        public bool BothDirections { get; set; }

        [Parameter("ATR Regime Min Percentile %, 0 = off", DefaultValue = 0.0, MinValue = 0.0, MaxValue = 95.0, Group = "Entries")]
        public double AtrRegimePercentile { get; set; }

        [Parameter("Expansion Bar Min (% ATR), 0 = off", DefaultValue = 80.0, MinValue = 0.0, Group = "Entries")]
        public double ExpansionAtrPercent { get; set; }

        [Parameter("Max Entry Distance (x ATR), 0 = off", DefaultValue = 1.0, MinValue = 0.0, Group = "Entries")]
        public double MaxEntryDistanceAtr { get; set; }

        [Parameter("Cooldown Bars After Exit", DefaultValue = 3, MinValue = 0, Group = "Entries")]
        public int ExitCooldownBars { get; set; }

        // ------------------------- Sliding Fibo & Fade -------------------------

        [Parameter("Sliding Fibo Lookback (Candles)", DefaultValue = 120, MinValue = 20, Group = "Sliding Fibo & Fade")]
        public int FiboLookback { get; set; }

        [Parameter("Min Fibo Span (x ATR), 0 = off", DefaultValue = 2.0, MinValue = 0.0, Group = "Sliding Fibo & Fade")]
        public double MinFiboSpanAtr { get; set; }

        [Parameter("Breakout Max Long Fibo % (No Buy Top)", DefaultValue = 78.6, MinValue = 50.0, MaxValue = 100.0, Group = "Sliding Fibo & Fade")]
        public double BreakoutMaxLongFibo { get; set; }

        [Parameter("Breakout Min Short Fibo % (No Sell Bottom)", DefaultValue = 21.4, MinValue = 0.0, MaxValue = 50.0, Group = "Sliding Fibo & Fade")]
        public double BreakoutMinShortFibo { get; set; }

        [Parameter("Enable Fade Module at Extremes", DefaultValue = true, Group = "Sliding Fibo & Fade")]
        public bool EnableFadeModule { get; set; }

        [Parameter("Fade Short Min Fibo % (Top Zone)", DefaultValue = 88.6, MinValue = 70.0, MaxValue = 100.0, Group = "Sliding Fibo & Fade")]
        public double FadeShortMinFibo { get; set; }

        [Parameter("Fade Long Max Fibo % (Bottom Zone)", DefaultValue = 11.4, MinValue = 0.0, MaxValue = 30.0, Group = "Sliding Fibo & Fade")]
        public double FadeLongMaxFibo { get; set; }

        [Parameter("Fade Target Fibo % (50 = Midline)", DefaultValue = 50.0, MinValue = 20.0, MaxValue = 80.0, Group = "Sliding Fibo & Fade")]
        public double FadeTargetFibo { get; set; }

        [Parameter("Fade SL Buffer (x ATR beyond Swing)", DefaultValue = 1.2, MinValue = 0.2, Group = "Sliding Fibo & Fade")]
        public double FadeSlAtrMult { get; set; }

        [Parameter("Fade Min Rejection Wick % of Bar", DefaultValue = 35.0, MinValue = 0.0, MaxValue = 80.0, Group = "Sliding Fibo & Fade")]
        public double FadeMinWickPercent { get; set; }

        // ------------------------- Risk -------------------------

        [Parameter("ATR Period", DefaultValue = 20, Group = "Risk")]
        public int AtrPeriod { get; set; }

        [Parameter("SL ATR Multiplier (Breakout)", DefaultValue = 4.0, MinValue = 0.5, Group = "Risk")]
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

        // ------------------------- Exits -------------------------

        [Parameter("Opposite Exit Lookback M", DefaultValue = 10, MinValue = 3, Group = "Exits")]
        public int ExitLookback { get; set; }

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

        // ------------------------- Session -------------------------

        [Parameter("Session Start Hour (UTC), 0 = always", DefaultValue = 0, MinValue = 0, MaxValue = 23, Group = "Session")]
        public int SessionStartHour { get; set; }

        [Parameter("Session End Hour (UTC)", DefaultValue = 24, MinValue = 1, MaxValue = 24, Group = "Session")]
        public int SessionEndHour { get; set; }

        // ------------------------- OrderBlockMax -------------------------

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
            public int Version = 2;
            public DateTime HaltDate;
            public List<PositionRow> Rows = new List<PositionRow>();
        }

        public class PositionRow
        {
            public int PositionId;
            public double RiskPerUnit;
            public double BestMove;
            public bool PartialDone;
            public bool IsFade;
        }

        private AverageTrueRange _atr;
        private ExponentialMovingAverage _trendEma;

        private readonly XmlSerializer _serializer = new XmlSerializer(typeof(DonchianState));
        private DonchianState _state = new DonchianState();

        private DateTime _currentDate = DateTime.MinValue;
        private double _dayStartBalance;
        private DateTime _lastSkipLog = DateTime.MinValue;

        private string StorageKey
        {
            get { return "DonchianFadeSl " + SymbolName + " " + TradeLabel; }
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

            Print("Calibration: PipSize={0}, PipValue={1}, spread={2:F1} pips, ATR={3:F1} pips | FiboLookback={4}, Fade={5}",
                Symbol.PipSize, Symbol.PipValue, (Symbol.Ask - Symbol.Bid) / Symbol.PipSize,
                _atr.Result.Last(1) / Symbol.PipSize, FiboLookback, EnableFadeModule ? "ON" : "OFF");
        }

        protected override void OnTick()
        {
            ResetDailyCounters();
            ManageOpenPositions();
            ManageObMaxPositions();
        }

        protected override void OnBar()
        {
            int minBars = Math.Max(Math.Max(EntryLookback, TrendEmaPeriod), FiboLookback) + 10;
            if (Bars.Count < minBars) return;

            if (!InSession(Server.Time)) return;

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

            if (MaxHeatPercent > 0 && OpenHeatPercent() + RiskPercent > MaxHeatPercent + 1e-9)
            {
                SkipLog(string.Format("trade skipped: portfolio heat {0:F2}% + new {1:F2}% > cap {2:F2}%",
                    OpenHeatPercent(), RiskPercent, MaxHeatPercent));
                return;
            }

            // 1. Sliding Fibonacci Range over FiboLookback bars
            int fiboStart = Bars.Count - 1 - FiboLookback;
            if (fiboStart < 0) return;

            double fiboHigh = double.MinValue;
            double fiboLow = double.MaxValue;
            for (int i = fiboStart; i <= Bars.Count - 2; i++)
            {
                fiboHigh = Math.Max(fiboHigh, Bars.HighPrices[i]);
                fiboLow = Math.Min(fiboLow, Bars.LowPrices[i]);
            }
            double fiboSpan = fiboHigh - fiboLow;
            if (fiboSpan <= Symbol.PipSize) return;

            int sigIdx = Bars.Count - 2;
            double open = Bars.OpenPrices[sigIdx];
            double high = Bars.HighPrices[sigIdx];
            double low = Bars.LowPrices[sigIdx];
            double close = Bars.ClosePrices[sigIdx];
            double barRange = high - low;

            double fiboPos = 100.0 * (close - fiboLow) / fiboSpan;

            // 2. FADE Module at outer Fibo extremes
            if (EnableFadeModule && barRange > 0 && (MinFiboSpanAtr <= 0 || fiboSpan >= MinFiboSpanAtr * atrVal))
            {
                double upperWickPct = 100.0 * (high - Math.Max(open, close)) / barRange;
                double lowerWickPct = 100.0 * (Math.Min(open, close) - low) / barRange;

                if (BothDirections && fiboPos >= FadeShortMinFibo && close < open && upperWickPct >= FadeMinWickPercent)
                {
                    double targetPrice = fiboLow + (FadeTargetFibo / 100.0) * fiboSpan;
                    double stopPrice = fiboHigh + FadeSlAtrMult * atrVal;
                    if (targetPrice < Symbol.Bid && stopPrice > Symbol.Bid)
                    {
                        OpenFadeTrade(TradeType.Sell, stopPrice, targetPrice, fiboPos);
                        return;
                    }
                }
                else if (fiboPos <= FadeLongMaxFibo && close > open && lowerWickPct >= FadeMinWickPercent)
                {
                    double targetPrice = fiboLow + (FadeTargetFibo / 100.0) * fiboSpan;
                    double stopPrice = fiboLow - FadeSlAtrMult * atrVal;
                    if (targetPrice > Symbol.Ask && stopPrice < Symbol.Ask)
                    {
                        OpenFadeTrade(TradeType.Buy, stopPrice, targetPrice, fiboPos);
                        return;
                    }
                }
            }

            // 3. Donchian Breakout (Guarded against buying tops & selling bottoms)
            int start = Bars.Count - 2 - EntryLookback;
            if (start < 0) return;

            double highest = double.MinValue;
            double lowest = double.MaxValue;
            for (int i = start; i <= Bars.Count - 3; i++)
            {
                highest = Math.Max(highest, Bars.HighPrices[i]);
                lowest = Math.Min(lowest, Bars.LowPrices[i]);
            }

            int signal = 0;
            if (close > highest)
            {
                if (fiboPos > BreakoutMaxLongFibo)
                {
                    SkipLog(string.Format("long breakout blocked: Fibo {0:F1}% > max {1:F1}%", fiboPos, BreakoutMaxLongFibo));
                    return;
                }
                bool trendOk = !UseTrendFilter || close > _trendEma.Result.Last(1);
                if (trendOk) signal = 1;
            }
            else if (BothDirections && close < lowest)
            {
                if (fiboPos < BreakoutMinShortFibo)
                {
                    SkipLog(string.Format("short breakout blocked: Fibo {0:F1}% < min {1:F1}%", fiboPos, BreakoutMinShortFibo));
                    return;
                }
                bool trendOk = !UseTrendFilter || close < _trendEma.Result.Last(1);
                if (trendOk) signal = -1;
            }

            if (signal == 0) return;

            if (AtrRegimePercentile > 0)
            {
                int regimeBars = Math.Min(100, _atr.Result.Count - 1);
                if (regimeBars >= 10)
                {
                    var recent = new List<double>(regimeBars);
                    for (int i = 1; i <= regimeBars; i++) recent.Add(_atr.Result.Last(i));
                    recent.Sort();
                    int percentileIdx = Math.Max(0, (int)Math.Ceiling(recent.Count * AtrRegimePercentile / 100.0) - 1);
                    if (atrVal < recent[percentileIdx])
                    {
                        SkipLog(string.Format("breakout ignored: ATR {0:F1} pips below {1:F0}th percentile",
                            atrVal / Symbol.PipSize, AtrRegimePercentile));
                        return;
                    }
                }
            }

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

            OpenBreakoutTrade(signal, atrVal, fiboPos);
        }

        // ------------------------- Trade Execution -------------------------

        private void OpenBreakoutTrade(int signal, double atrVal, double fiboPos)
        {
            bool isBuy = signal > 0;
            double entry = isBuy ? Symbol.Ask : Symbol.Bid;
            double sl = isBuy ? entry - SlAtrMult * atrVal : entry + SlAtrMult * atrVal;
            double riskPerUnit = Math.Abs(entry - sl);
            if (riskPerUnit <= 0) return;

            double slPips = riskPerUnit / Symbol.PipSize;
            double volume = CalculatePositionVolume(slPips);
            if (volume <= 0) return;

            var tradeType = isBuy ? TradeType.Buy : TradeType.Sell;
            var result = ExecuteMarketOrder(tradeType, SymbolName, volume, TradeLabel, slPips, null);

            if (result.IsSuccessful && result.Position != null)
            {
                var row = Row(result.Position.Id);
                row.RiskPerUnit = riskPerUnit;
                row.PartialDone = false;
                row.BestMove = result.Position.EntryPrice;
                row.IsFade = false;
                SaveState();
                Print("BREAKOUT {0} {1} units @ {2} (Fibo {3:F1}%), SL {4}",
                    tradeType, volume, entry, fiboPos, sl);
            }
            else
            {
                Print("Breakout order failed: {0}", result.Error);
            }
        }

        private void OpenFadeTrade(TradeType tradeType, double stopPrice, double targetPrice, double fiboPos)
        {
            bool isBuy = tradeType == TradeType.Buy;
            double entry = isBuy ? Symbol.Ask : Symbol.Bid;
            double riskPerUnit = Math.Abs(entry - stopPrice);
            double rewardPerUnit = Math.Abs(targetPrice - entry);
            if (riskPerUnit <= 0 || rewardPerUnit <= 0) return;

            double slPips = riskPerUnit / Symbol.PipSize;
            double tpPips = rewardPerUnit / Symbol.PipSize;
            double volume = CalculatePositionVolume(slPips);
            if (volume <= 0) return;

            var result = ExecuteMarketOrder(tradeType, SymbolName, volume, TradeLabel, slPips, tpPips);

            if (result.IsSuccessful && result.Position != null)
            {
                var row = Row(result.Position.Id);
                row.RiskPerUnit = riskPerUnit;
                row.PartialDone = false;
                row.BestMove = result.Position.EntryPrice;
                row.IsFade = true;
                SaveState();
                Print("FADE {0} {1} units @ {2} (Fibo {3:F1}%), SL {4:F2} pips, TP {5:F2} pips",
                    tradeType, volume, entry, fiboPos, slPips, tpPips);
            }
            else
            {
                Print("Fade order failed: {0}", result.Error);
            }
        }

        private double CalculatePositionVolume(double slPips)
        {
            double riskAmount = Account.Equity * RiskPercent / 100.0;
            double pipValuePerUnit = Symbol.PipValue;
            if (pipValuePerUnit <= 0 || slPips <= 0) return 0;

            double rawVolume = riskAmount / (slPips * pipValuePerUnit);
            double volume = Symbol.NormalizeVolumeInUnits(rawVolume, RoundingMode.Down);
            volume = Math.Max(Symbol.VolumeInUnitsMin, Math.Min(Symbol.VolumeInUnitsMax, volume));

            double actualRisk = volume * slPips * pipValuePerUnit;
            if (actualRisk > riskAmount * 1.5)
            {
                Print("Trade skipped: min volume risk {0:F2} exceeds target {1:F2}", actualRisk, riskAmount);
                return 0;
            }
            return volume;
        }

        // ------------------------- Exits & Trailing -------------------------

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
                if (Row(pos.Id).IsFade) continue;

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

                if (row.IsFade)
                {
                    if (row.RiskPerUnit > 0)
                    {
                        double favorable = isBuy ? row.BestMove - pos.EntryPrice : pos.EntryPrice - row.BestMove;
                        if (favorable >= row.RiskPerUnit && pos.StopLoss.HasValue)
                        {
                            bool needsBe = isBuy ? pos.StopLoss.Value < pos.EntryPrice : pos.StopLoss.Value > pos.EntryPrice;
                            if (needsBe)
                                ModifyPosition(pos, Math.Round(pos.EntryPrice, Symbol.Digits), pos.TakeProfit, ProtectionType.Absolute);
                        }
                    }
                    continue;
                }

                double trail = isBuy
                    ? Symbol.Bid - ChandelierAtrMult * atrVal
                    : Symbol.Ask + ChandelierAtrMult * atrVal;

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

                var modify = ModifyPosition(pos, trail, pos.TakeProfit, ProtectionType.Absolute);
                if (modify.IsSuccessful)
                    Print("OBMax trailing SL #{0} -> {1}", pos.Id, trail);
                else
                    Print("OBMax trailing modify failed #{0}: {1}", pos.Id, modify.Error);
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
