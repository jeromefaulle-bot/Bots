// ============================================================================
//  GoldWeeklyTargetBot (XAUUSD) - cTrader Automate
//
//  Donchian breakout engine selected by walk-forward backtest (see
//  research/RESULTS.md), wrapped in a weekly target governor aimed at the
//  "2% per week" goal:
//
//   - ENGINE (validated on ~12 months out-of-sample, PF 2.3, DD 6.3%):
//       close breaks the 40-bar high/low (close-based, no wick fakeout)
//       + EMA(200) M15 filter + H1 EMA(50) bias + expansion bar >= 80% ATR
//       + max chase 1.0 ATR + ATR regime percentile >= 25
//       SL 4xATR server-side, chandelier 3xATR trail, tighten to fixed gap
//       at +2R, no TP. Session 07:00-19:00 UTC, Friday close 20:30.
//   - WEEKLY GOVERNOR (new):
//       Weekly Target % (default 2.0): once realized + floating P/L for the
//       week (since Monday 00:00 UTC) reaches the target, new entries stop
//       until next Monday - the gain is banked instead of given back.
//       Weekly Loss Limit % (default 4.0): week is over if the account is
//       down that much since Monday.
//   - RISK: default 1.5% per trade (backtest: mean ~1.6-1.9%/week at max
//       drawdown ~6-7%). 2.0% raises the mean above 2%/week but roughly
//       doubles the share of weeks worse than -2% - see research/RESULTS.md.
//   - DAILY GUARDS: 2% daily loss limit, halt after 3 consecutive losses
//       in a day, spread cap as % of ATR, one position at a time.
//
//  IMPORTANT: backtest on tick data (cTrader: Backtesting -> Tick data from
//  server) with commission enabled before demo use. The research harness
//  numbers use bar data with modeled costs; tick data is the ground truth.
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
    public class GoldWeeklyTargetBot : Robot
    {
        // ------------------------- Parameters -------------------------

        [Parameter("Label", DefaultValue = "GoldWeekly", Group = "General")]
        public string TradeLabel { get; set; }

        [Parameter("Risk % Per Trade", DefaultValue = 1.5, MinValue = 0.1, MaxValue = 5.0, Group = "Risk")]
        public double RiskPercent { get; set; }

        [Parameter("Weekly Target %, 0 = off", DefaultValue = 2.0, MinValue = 0.0, MaxValue = 20.0, Group = "Weekly Governor")]
        public double WeeklyTargetPercent { get; set; }

        [Parameter("Weekly Loss Limit %, 0 = off", DefaultValue = 4.0, MinValue = 0.0, MaxValue = 20.0, Group = "Weekly Governor")]
        public double WeeklyLossLimitPercent { get; set; }

        [Parameter("Keep Trading After Target", DefaultValue = false, Group = "Weekly Governor")]
        public bool KeepTradingAfterTarget { get; set; }

        [Parameter("Daily Loss Limit %", DefaultValue = 2.0, MinValue = 0.5, MaxValue = 10.0, Group = "Risk")]
        public double DailyLossLimitPercent { get; set; }

        [Parameter("Max Consecutive Losses (per day)", DefaultValue = 3, MinValue = 1, Group = "Risk")]
        public int MaxConsecutiveLosses { get; set; }

        [Parameter("Max Trades Per Day, 0 = off", DefaultValue = 4, MinValue = 0, Group = "Risk")]
        public int MaxTradesPerDay { get; set; }

        [Parameter("Max Spread (% of ATR)", DefaultValue = 25.0, MinValue = 1.0, Group = "Risk")]
        public double MaxSpreadAtrPercent { get; set; }

        [Parameter("Max Spread (Pips), 0 = off", DefaultValue = 0.0, MinValue = 0.0, Group = "Risk")]
        public double MaxSpreadPips { get; set; }

        [Parameter("ATR Period", DefaultValue = 14, Group = "Engine")]
        public int AtrPeriod { get; set; }

        [Parameter("Breakout Lookback N", DefaultValue = 40, MinValue = 5, Group = "Engine")]
        public int EntryLookback { get; set; }

        [Parameter("Trend EMA Period (M15)", DefaultValue = 200, MinValue = 20, Group = "Engine")]
        public int TrendEmaPeriod { get; set; }

        [Parameter("Use H1 EMA(50) Bias Filter", DefaultValue = true, Group = "Engine")]
        public bool UseHtfBias { get; set; }

        [Parameter("H1 Bias EMA Period", DefaultValue = 50, MinValue = 5, Group = "Engine")]
        public int HtfEmaPeriod { get; set; }

        [Parameter("Allow Both Directions", DefaultValue = true, Group = "Engine")]
        public bool BothDirections { get; set; }

        [Parameter("Expansion Bar Min (% ATR), 0 = off", DefaultValue = 80.0, MinValue = 0.0, Group = "Engine")]
        public double ExpansionAtrPercent { get; set; }

        [Parameter("Max Entry Distance (x ATR), 0 = off", DefaultValue = 1.0, MinValue = 0.0, Group = "Engine")]
        public double MaxEntryDistanceAtr { get; set; }

        [Parameter("ATR Regime Min Percentile %, 0 = off", DefaultValue = 25.0, MinValue = 0.0, MaxValue = 95.0, Group = "Engine")]
        public double AtrRegimePercentile { get; set; }

        [Parameter("Cooldown Bars After Exit", DefaultValue = 3, MinValue = 0, Group = "Engine")]
        public int ExitCooldownBars { get; set; }

        [Parameter("SL ATR Multiplier", DefaultValue = 4.0, MinValue = 0.5, Group = "Exits")]
        public double SlAtrMult { get; set; }

        [Parameter("Chandelier ATR Multiplier", DefaultValue = 3.0, MinValue = 0.5, Group = "Exits")]
        public double ChandelierAtrMult { get; set; }

        [Parameter("Use Opposite Channel Exit (M bars)", DefaultValue = false, Group = "Exits")]
        public bool UseChannelExit { get; set; }

        [Parameter("Channel Exit Lookback M", DefaultValue = 10, MinValue = 3, Group = "Exits")]
        public int ExitLookback { get; set; }

        [Parameter("Tighten Trail At +2R", DefaultValue = true, Group = "Exits")]
        public bool TightenAt2R { get; set; }

        [Parameter("Tight Trail Gap (Pips)", DefaultValue = 7.0, MinValue = 0.1, Group = "Exits")]
        public double TightTrailGapPips { get; set; }

        [Parameter("Trail Step Min (% of ATR)", DefaultValue = 10.0, MinValue = 0.0, Group = "Exits")]
        public double TrailStepAtrPercent { get; set; }

        [Parameter("Session Start Hour (UTC), 0 = always", DefaultValue = 7, MinValue = 0, MaxValue = 23, Group = "Session")]
        public int SessionStartHour { get; set; }

        [Parameter("Session End Hour (UTC)", DefaultValue = 19, MinValue = 1, MaxValue = 24, Group = "Session")]
        public int SessionEndHour { get; set; }

        [Parameter("Friday Close-Out (UTC hour.min)", DefaultValue = 20.5, MinValue = 0.0, MaxValue = 23.99, Group = "Session")]
        public double FridayCloseHour { get; set; }

        // ------------------------- State -------------------------

        public class WTState
        {
            public int Version = 1;
            public List<PositionRow> Rows = new List<PositionRow>();
        }

        public class PositionRow
        {
            public int PositionId;
            public double RiskPerUnit;
            public double BestMove;
        }

        private AverageTrueRange _atr;
        private ExponentialMovingAverage _trendEma;
        private ExponentialMovingAverage _htfEma;

        private readonly XmlSerializer _serializer = new XmlSerializer(typeof(WTState));
        private WTState _state = new WTState();

        private DateTime _currentDate = DateTime.MinValue;
        private double _dayStartBalance;
        private int _dayTradeCount;
        private DateTime _weekStart = DateTime.MinValue;
        private double _weekStartBalance;
        private bool _weeklyHaltLogged;
        private DateTime _lastSkipLog = DateTime.MinValue;

        private string StorageKey
        {
            get { return "GoldWeeklyTargetBot " + SymbolName + " " + TradeLabel; }
        }

        private void LoadState()
        {
            try
            {
                string saved = LocalStorage.GetString(StorageKey, LocalStorageScope.Instance);
                if (!string.IsNullOrEmpty(saved))
                {
                    using (var rd = new StringReader(saved))
                        _state = (WTState)_serializer.Deserialize(rd) ?? new WTState();
                }
            }
            catch (Exception ex) { Print("State load failed: {0}", ex.Message); _state = new WTState(); }
            if (_state.Rows == null) _state.Rows = new List<PositionRow>();
            var open = new HashSet<int>(Positions.FindAll(TradeLabel, SymbolName).Select(p => p.Id));
            _state.Rows.RemoveAll(r => !open.Contains(r.PositionId));
            SaveState();
        }

        private void SaveState()
        {
            try
            {
                using (var wr = new StringWriter())
                {
                    _serializer.Serialize(wr, _state);
                    LocalStorage.SetString(StorageKey, wr.ToString(), LocalStorageScope.Instance);
                    LocalStorage.Flush(LocalStorageScope.Instance);
                }
            }
            catch (Exception ex) { Print("State save failed: {0}", ex.Message); }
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
            if (UseHtfBias)
            {
                var htfBars = MarketData.GetBars(TimeFrame.Hour);
                _htfEma = Indicators.ExponentialMovingAverage(htfBars.ClosePrices, HtfEmaPeriod);
            }

            _currentDate = Server.Time.Date;
            _dayStartBalance = Account.Balance;
            _weekStart = StartOfWeek(Server.Time);
            _weekStartBalance = Account.Balance;
            LoadState();
            Positions.Closed += OnOwnPositionClosed;

            Print("Calibration: PipSize={0}, PipValue={1}, spread={2:F1} pips, ATR={3:F1} pips, risk {4}%/trade, weekly target {5}%",
                Symbol.PipSize, Symbol.PipValue, (Symbol.Ask - Symbol.Bid) / Symbol.PipSize,
                _atr.Result.Last(1) / Symbol.PipSize, RiskPercent, WeeklyTargetPercent);
        }

        protected override void OnTick()
        {
            ResetCounters();
            ManageOpenPositions();
            if (IsFridayCloseOut())
                CloseAll("Friday close-out");
        }

        protected override void OnBar()
        {
            if (Bars.Count < Math.Max(EntryLookback, TrendEmaPeriod) + 10)
                return;

            if (IsFridayCloseOut()) return;
            if (!InSession(Server.Time)) return;
            if (UseChannelExit && CheckChannelExit()) return;

            if (Positions.FindAll(TradeLabel, SymbolName).Length > 0) return;
            if (InCooldown()) return;
            if (MaxTradesPerDay > 0 && _dayTradeCount >= MaxTradesPerDay) return;
            if (DailyHalted()) return;
            if (ConsecutiveLossesToday() >= MaxConsecutiveLosses)
            {
                SkipLog(string.Format("entries halted: {0} consecutive losses today", MaxConsecutiveLosses));
                return;
            }

            string weeklyBlock;
            if (WeeklyHalted(out weeklyBlock))
            {
                if (!_weeklyHaltLogged)
                {
                    _weeklyHaltLogged = true;
                    Print("[Weekly] {0}", weeklyBlock);
                }
                return;
            }

            double atrVal = _atr.Result.Last(1);
            if (atrVal <= 0) return;

            double spreadPips = (Symbol.Ask - Symbol.Bid) / Symbol.PipSize;
            double spreadAtrPct = 100.0 * spreadPips / (atrVal / Symbol.PipSize);
            if ((MaxSpreadPips > 0 && spreadPips > MaxSpreadPips) || spreadAtrPct > MaxSpreadAtrPercent)
            {
                SkipLog(string.Format("spread {0:F1} pips = {1:F0}% of ATR", spreadPips, spreadAtrPct));
                return;
            }

            // channel over the EntryLookback bars BEFORE the signal bar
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

            if (close > highest)
            {
                bool trendOk = close > _trendEma.Result.Last(1);
                bool htfOk = !UseHtfBias || HtfBiasAllows(TradeType.Buy);
                if (trendOk && htfOk) signal = 1;
            }
            else if (BothDirections && close < lowest)
            {
                bool trendOk = close < _trendEma.Result.Last(1);
                bool htfOk = !UseHtfBias || HtfBiasAllows(TradeType.Sell);
                if (trendOk && htfOk) signal = -1;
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
                    int idx = Math.Max(0, (int)Math.Ceiling(recent.Count * AtrRegimePercentile / 100.0) - 1);
                    if (atrVal < recent[idx])
                    {
                        SkipLog(string.Format("breakout ignored: ATR {0:F1} pips below {1:F0}th percentile",
                            atrVal / Symbol.PipSize, AtrRegimePercentile));
                        return;
                    }
                }
            }

            double barRange = Bars.HighPrices[Bars.Count - 2] - Bars.LowPrices[Bars.Count - 2];
            if (ExpansionAtrPercent > 0 && barRange < ExpansionAtrPercent / 100.0 * atrVal)
            {
                SkipLog(string.Format("breakout ignored: range {0:F0}% of ATR", 100.0 * barRange / atrVal));
                return;
            }

            if (MaxEntryDistanceAtr > 0)
            {
                double chase = signal > 0 ? close - highest : lowest - close;
                if (chase > MaxEntryDistanceAtr * atrVal)
                {
                    SkipLog(string.Format("breakout ignored: {0:F2} ATR beyond channel", chase / atrVal));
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
            // no take profit: exits are trailing-based (chandelier / 2R tighten)
            var result = ExecuteMarketOrder(tradeType, SymbolName, volume, TradeLabel, slPips, null);

            if (result.IsSuccessful && result.Position != null)
            {
                var row = Row(result.Position.Id);
                row.RiskPerUnit = riskPerUnit;
                row.BestMove = result.Position.EntryPrice;
                SaveState();
                _dayTradeCount++;
                Print("Opened {0} {1} units @ {2}, SL {3}, risk {4:F2} ({5:F1}% equity) | week P/L {6:F2}",
                    tradeType, volume, entry, sl, actualRisk,
                    100.0 * actualRisk / Account.Equity, WeekProfit());
            }
            else
            {
                Print("Order failed: {0}", result.Error);
            }
        }

        // ------------------------- Exits -------------------------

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

                // stage 1: chandelier trailing stop (never widened)
                double trail = isBuy
                    ? Symbol.Bid - ChandelierAtrMult * atrVal
                    : Symbol.Ask + ChandelierAtrMult * atrVal;

                // stage 2: fixed-gap tighten once +2R (floored at breakeven)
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
            }
            if (stateChanged) SaveState();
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

        private void CloseAll(string reason)
        {
            foreach (var pos in Positions.FindAll(TradeLabel, SymbolName))
            {
                var r = ClosePosition(pos);
                if (r.IsSuccessful) Print("{0}: closed #{1}", reason, pos.Id);
                else Print("{0} failed #{1}: {2}", reason, pos.Id, r.Error);
            }
        }

        // ------------------------- Weekly governor -------------------------

        private static DateTime StartOfWeek(DateTime t)
        {
            var d = t.Date;
            return d.AddDays(-(int)d.DayOfWeek + (d.DayOfWeek == DayOfWeek.Sunday ? -6 : 1));
        }

        private double WeekProfit()
        {
            double realized = 0.0;
            foreach (var h in History)
            {
                if (h.Label != TradeLabel || h.SymbolName != SymbolName) continue;
                if (h.ClosingTime < _weekStart) continue;
                realized += h.NetProfit;
            }
            double floating = 0.0;
            foreach (var p in Positions.FindAll(TradeLabel, SymbolName))
                floating += p.NetProfit;
            return realized + floating;
        }

        private bool WeeklyHalted(out string reason)
        {
            reason = null;
            if (WeeklyTargetPercent <= 0 && WeeklyLossLimitPercent <= 0) return false;
            double weekPnl = WeekProfit();
            if (WeeklyTargetPercent > 0 && !KeepTradingAfterTarget &&
                weekPnl >= _weekStartBalance * WeeklyTargetPercent / 100.0)
            {
                reason = string.Format("target banked: week P/L {0:F2} >= {1:F1}% of {2:F2}. No new entries until Monday.",
                    weekPnl, WeeklyTargetPercent, _weekStartBalance);
                return true;
            }
            if (WeeklyLossLimitPercent > 0 &&
                weekPnl <= -_weekStartBalance * WeeklyLossLimitPercent / 100.0)
            {
                reason = string.Format("weekly loss limit hit: week P/L {0:F2} <= -{1:F1}%. No new entries until Monday.",
                    weekPnl, WeeklyLossLimitPercent);
                return true;
            }
            return false;
        }

        // ------------------------- Risk guards -------------------------

        private bool HtfBiasAllows(TradeType side)
        {
            if (_htfEma == null) return true;
            double ema = _htfEma.Result.Last(1);
            if (double.IsNaN(ema)) return true;
            return side == TradeType.Buy
                ? Bars.ClosePrices.Last(1) > ema
                : Bars.ClosePrices.Last(1) < ema;
        }

        private bool InSession(DateTime timeUtc)
        {
            if (SessionStartHour == 0 && SessionEndHour == 24) return true;
            int hour = timeUtc.Hour;
            return hour >= SessionStartHour && hour < SessionEndHour;
        }

        private bool IsFridayCloseOut()
        {
            if (Server.Time.DayOfWeek != DayOfWeek.Friday) return false;
            double hour = Server.Time.Hour + Server.Time.Minute / 60.0;
            return hour >= FridayCloseHour;
        }

        private void ResetCounters()
        {
            var today = Server.Time.Date;
            if (today != _currentDate)
            {
                _currentDate = today;
                _dayStartBalance = Account.Balance;
                _dayTradeCount = 0;
            }
            var week = StartOfWeek(Server.Time);
            if (week != _weekStart)
            {
                _weekStart = week;
                _weekStartBalance = Account.Balance;
                _weeklyHaltLogged = false;
                Print("[Weekly] new week: anchor balance {0:F2}, target {1:F1}% = {2:F2}, loss limit {3:F1}%",
                    _weekStartBalance, WeeklyTargetPercent,
                    _weekStartBalance * WeeklyTargetPercent / 100.0, WeeklyLossLimitPercent);
            }
        }

        private bool DailyHalted()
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
            if ((realized + floating) <= -limit)
            {
                SkipLog(string.Format("daily loss limit {0:F1}% hit ({1:F2} of {2:F2})", DailyLossLimitPercent, realized + floating, -limit));
                return true;
            }
            return false;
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
            Print("CLOSED {0} #{1} net {2:F2} {3} | week P/L {4:F2}",
                p.TradeType, p.Id, p.NetProfit, Account.Asset.Name, WeekProfit());
        }

        protected override void OnStop()
        {
            Positions.Closed -= OnOwnPositionClosed;
            SaveState();
            Print("Bot stopped. Open bot positions: {0}", Positions.FindAll(TradeLabel, SymbolName).Length);
        }
    }
}
