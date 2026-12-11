// ObmaxProBot - improved momentum cBot for cTrader (cAlgo API, .NET 6)
// Baseline being improved: SMA(50) + fast MACD cross + big volume candle trigger, no TP.
//
// Upgrades over baseline:
//  1. Trend filter: EMA fast/slow + optional higher-timeframe EMA bias (smoother than SMA50).
//  2. MACD: signal-line cross on the closed bar + histogram slope + optional zero-line filter.
//  3. Volume trigger: relative tick-volume (vol vs SMA of volume) + body/range quality check, instead of
//     an arbitrary "big candle" that fires on wicks and news spikes.
//  4. Stops: ATR-based; position size derived from risk %, not fixed lots.
//  5. No take profit (Obmax style): exit via chandelier trailing stop (ATR from extreme), breakeven move,
//     opposite-signal exit, max trade duration and Friday close-out.
//  6. Spread filter in points, session windows (Asia/London/NY) in UTC, day-of-week switches.
//  7. Protections: max spread, max slippage, loss cooldown after N consecutive losses, daily loss cap.

using System;
using System.Collections.Generic;
using System.Linq;
using cAlgo.API;
using cAlgo.API.Indicators;
using cAlgo.API.Internals;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class ObmaxProBot : Robot
    {
        // ------------------------------------------------------------------ Entry
        [Parameter("Enable Long", Group = "Entry", DefaultValue = true)]
        public bool EnableLong { get; set; }

        [Parameter("Enable Short", Group = "Entry", DefaultValue = true)]
        public bool EnableShort { get; set; }

        [Parameter("Volume SMA Period", Group = "Entry", DefaultValue = 20, MinValue = 5)]
        public int VolumeSmaPeriod { get; set; }

        [Parameter("Volume Spike Factor", Group = "Entry", DefaultValue = 1.8, MinValue = 1.0, Step = 0.1)]
        public double VolumeSpikeFactor { get; set; }

        [Parameter("Min Body % of Range", Group = "Entry", DefaultValue = 55, MinValue = 10, MaxValue = 95)]
        public double MinBodyPercent { get; set; }

        // ------------------------------------------------------------------ Trend
        [Parameter("Use EMA Cross Filter", Group = "Trend", DefaultValue = true)]
        public bool UseEmaCrossFilter { get; set; }

        [Parameter("EMA Fast", Group = "Trend", DefaultValue = 20, MinValue = 2)]
        public int EmaFastPeriod { get; set; }

        [Parameter("EMA Slow", Group = "Trend", DefaultValue = 50, MinValue = 5)]
        public int EmaSlowPeriod { get; set; }

        [Parameter("Use HTF Bias Filter", Group = "Trend", DefaultValue = true)]
        public bool UseHtfBias { get; set; }

        [Parameter("HTF Bias Timeframe", Group = "Trend", DefaultValue = "Hour")]
        public TimeFrame HtfBiasTimeFrame { get; set; }

        [Parameter("HTF EMA Period", Group = "Trend", DefaultValue = 50, MinValue = 5)]
        public int HtfEmaPeriod { get; set; }

        // ------------------------------------------------------------------ MACD
        [Parameter("MACD Fast", Group = "MACD", DefaultValue = 9, MinValue = 2)]
        public int MacdFast { get; set; }

        [Parameter("MACD Slow", Group = "MACD", DefaultValue = 21, MinValue = 3)]
        public int MacdSlow { get; set; }

        [Parameter("MACD Signal", Group = "MACD", DefaultValue = 6, MinValue = 2)]
        public int MacdSignalPeriod { get; set; }

        [Parameter("Require Histogram Slope", Group = "MACD", DefaultValue = true)]
        public bool RequireHistogramSlope { get; set; }

        [Parameter("MACD Zero-Line Filter", Group = "MACD", DefaultValue = false)]
        public bool RequireZeroLine { get; set; }

        // ------------------------------------------------------------------ Risk
        [Parameter("Risk % Per Trade", Group = "Risk", DefaultValue = 1.0, MinValue = 0.1, MaxValue = 10, Step = 0.1)]
        public double RiskPercent { get; set; }

        [Parameter("ATR Period", Group = "Risk", DefaultValue = 14, MinValue = 2)]
        public int AtrPeriod { get; set; }

        [Parameter("Stop = ATR x", Group = "Risk", DefaultValue = 2.0, MinValue = 0.5, Step = 0.1)]
        public double StopAtrMultiplier { get; set; }

        [Parameter("Max Spread (points)", Group = "Risk", DefaultValue = 30, MinValue = 1)]
        public double MaxSpreadPoints { get; set; }

        [Parameter("Max Slippage (pips)", Group = "Risk", DefaultValue = 3, MinValue = 0)]
        public double MaxSlippagePips { get; set; }

        [Parameter("Loss Cooldown (bars)", Group = "Risk", DefaultValue = 10, MinValue = 0)]
        public int LossCooldownBars { get; set; }

        [Parameter("Max Consecutive Losses", Group = "Risk", DefaultValue = 3, MinValue = 1)]
        public int MaxConsecutiveLosses { get; set; }

        [Parameter("Daily Loss Cap %", Group = "Risk", DefaultValue = 4.0, MinValue = 0.5, Step = 0.5)]
        public double DailyLossCapPercent { get; set; }

        [Parameter("Max Open Positions", Group = "Risk", DefaultValue = 1, MinValue = 1, MaxValue = 5)]
        public int MaxOpenPositions { get; set; }

        [Parameter("Label", Group = "Risk", DefaultValue = "ObmaxPro")]
        public string TradeLabel { get; set; }

        // ------------------------------------------------------------------ Exits (no TP)
        [Parameter("Trailing = ATR x", Group = "Exit", DefaultValue = 2.5, MinValue = 0.5, Step = 0.1)]
        public double TrailAtrMultiplier { get; set; }

        [Parameter("Breakeven Trigger (R)", Group = "Exit", DefaultValue = 1.0, MinValue = 0.2, Step = 0.1)]
        public double BreakevenTriggerR { get; set; }

        [Parameter("Breakeven Offset (points)", Group = "Exit", DefaultValue = 5, MinValue = 0)]
        public double BreakevenOffsetPoints { get; set; }

        [Parameter("Exit On Opposite Signal", Group = "Exit", DefaultValue = true)]
        public bool ExitOnOppositeSignal { get; set; }

        [Parameter("Max Trade Duration (bars, 0=off)", Group = "Exit", DefaultValue = 60, MinValue = 0)]
        public int MaxTradeDurationBars { get; set; }

        // ------------------------------------------------------------------ Sessions
        [Parameter("Trade London", Group = "Sessions", DefaultValue = true)]
        public bool TradeLondon { get; set; }

        [Parameter("London Start (UTC)", Group = "Sessions", DefaultValue = "07:00")]
        public string LondonStart { get; set; }

        [Parameter("London End (UTC)", Group = "Sessions", DefaultValue = "16:00")]
        public string LondonEnd { get; set; }

        [Parameter("Trade New York", Group = "Sessions", DefaultValue = true)]
        public bool TradeNewYork { get; set; }

        [Parameter("NY Start (UTC)", Group = "Sessions", DefaultValue = "12:00")]
        public string NewYorkStart { get; set; }

        [Parameter("NY End (UTC)", Group = "Sessions", DefaultValue = "21:00")]
        public string NewYorkEnd { get; set; }

        [Parameter("Trade Asia", Group = "Sessions", DefaultValue = false)]
        public bool TradeAsia { get; set; }

        [Parameter("Asia Start (UTC)", Group = "Sessions", DefaultValue = "23:00")]
        public string AsiaStart { get; set; }

        [Parameter("Asia End (UTC)", Group = "Sessions", DefaultValue = "08:00")]
        public string AsiaEnd { get; set; }

        [Parameter("Close All Friday (UTC)", Group = "Sessions", DefaultValue = "20:30")]
        public string FridayClose { get; set; }

        [Parameter("Trade Monday", Group = "Sessions", DefaultValue = true)]
        public bool TradeMonday { get; set; }

        [Parameter("Trade Tuesday", Group = "Sessions", DefaultValue = true)]
        public bool TradeTuesday { get; set; }

        [Parameter("Trade Wednesday", Group = "Sessions", DefaultValue = true)]
        public bool TradeWednesday { get; set; }

        [Parameter("Trade Thursday", Group = "Sessions", DefaultValue = true)]
        public bool TradeThursday { get; set; }

        [Parameter("Trade Friday", Group = "Sessions", DefaultValue = true)]
        public bool TradeFriday { get; set; }

        // ------------------------------------------------------------------ state
        private AverageTrueRange _atr;
        private MacdCrossOver _macd;
        private ExponentialMovingAverage _emaFast, _emaSlow;
        private ExponentialMovingAverage _htfEma;
        private Bars _htfBars;
        private IndicatorDataSeries _volSmaInput;
        private SimpleMovingAverage _volSma;
        private int _consecutiveLosses;
        private int _cooldownUntilBar;
        private DateTime _currentDay;
        private double _dayStartEquity;
        private const int MinBars = 60;

        protected override void OnStart()
        {
            _atr = Indicators.AverageTrueRange(AtrPeriod, MovingAverageType.Exponential);
            _macd = Indicators.MacdCrossOver(MacdSlow, MacdFast, MacdSignalPeriod);
            _emaFast = Indicators.ExponentialMovingAverage(Bars.ClosePrices, EmaFastPeriod);
            _emaSlow = Indicators.ExponentialMovingAverage(Bars.ClosePrices, EmaSlowPeriod);

            if (UseHtfBias)
            {
                _htfBars = MarketData.GetBars(HtfBiasTimeFrame);
                _htfEma = Indicators.ExponentialMovingAverage(_htfBars.ClosePrices, HtfEmaPeriod);
            }

            _volSmaInput = CreateDataSeries();
            _volSma = Indicators.SimpleMovingAverage(_volSmaInput, VolumeSmaPeriod);

            Positions.Closed += OnPositionClosed;
            _currentDay = Server.Time.Date;
            _dayStartEquity = Account.Equity;
        }

        protected override void OnBar()
        {
            int closed = Bars.Count - 2;
            if (closed < MinBars)
                return;

            // Keep volume SMA aligned: this bar's value uses the bar that just closed.
            _volSmaInput[closed] = Bars.TickVolumes[closed];

            HandleFridayClose();
            RollDailyWindow();
            ManageOpenPositions(closed);

            if (DailyLossHit() || InCooldown() || OpenBotPositions().Count >= MaxOpenPositions)
                return;

            if (!DayEnabled(Server.Time.DayOfWeek))
                return;

            if (!InSession(Server.Time))
                return;

            if (!SpreadOk())
                return;

            int signal = EntrySignal(closed);
            if (signal == 0)
                return;

            if (ExitOnOppositeSignal)
                CloseOppositePositions(signal);

            OpenPosition(signal, closed);
        }

        // ------------------------------------------------------------- signal
        private int EntrySignal(int i)
        {
            double vol = Bars.TickVolumes[i];
            double volAvg = _volSma.Result[i];
            if (double.IsNaN(volAvg) || volAvg <= 0 || vol < volAvg * VolumeSpikeFactor)
                return 0;

            double open = Bars.OpenPrices[i];
            double close = Bars.ClosePrices[i];
            double range = Bars.HighPrices[i] - Bars.LowPrices[i];
            if (range <= 0)
                return 0;

            double bodyPct = Math.Abs(close - open) / range * 100.0;
            if (bodyPct < MinBodyPercent)
                return 0;

            bool bullCandle = close > open;
            bool bearCandle = close < open;

            bool macdUp = _macd.MACD[i] > _macd.Signal[i] && _macd.MACD[i - 1] <= _macd.Signal[i - 1];
            bool macdDown = _macd.MACD[i] < _macd.Signal[i] && _macd.MACD[i - 1] >= _macd.Signal[i - 1];

            if (RequireHistogramSlope)
            {
                macdUp &= _macd.MACD[i] > _macd.MACD[i - 1];
                macdDown &= _macd.MACD[i] < _macd.MACD[i - 1];
            }

            if (RequireZeroLine)
            {
                macdUp &= _macd.MACD[i] > 0;
                macdDown &= _macd.MACD[i] < 0;
            }

            bool trendUp = !UseEmaCrossFilter || _emaFast[i] > _emaSlow[i];
            bool trendDown = !UseEmaCrossFilter || _emaFast[i] < _emaSlow[i];

            if (UseHtfBias && _htfEma != null)
            {
                double bias = HtfBiasValue(Bars.OpenTimes[i]);
                if (!double.IsNaN(bias))
                {
                    trendUp &= close > bias;
                    trendDown &= close < bias;
                }
            }

            if (bullCandle && macdUp && trendUp && EnableLong)
                return 1;

            if (bearCandle && macdDown && trendDown && EnableShort)
                return -1;

            return 0;
        }

        private double HtfBiasValue(DateTime chartBarOpenTime)
        {
            int idx = _htfBars.OpenTimes.GetIndexByTime(chartBarOpenTime);
            if (idx < 0)
                return double.NaN;
            return _htfEma.Result[idx];
        }

        // ------------------------------------------------------------- entries
        private void OpenPosition(int direction, int closedBar)
        {
            double atr = _atr.Result[closedBar];
            if (atr <= 0)
                return;

            double stopDistance = atr * StopAtrMultiplier;
            double volume = VolumeForRisk(stopDistance);
            if (volume < Symbol.VolumeInUnitsMin)
                return;
            volume = Symbol.NormalizeVolumeInUnits(volume, RoundingMode.Down);

            double slPips = stopDistance / Symbol.PipSize;
            string name = direction > 0 ? "Buy" : "Sell";
            var result = ExecuteMarketOrder(
                direction > 0 ? TradeType.Buy : TradeType.Sell,
                SymbolName, volume, TradeLabel + " " + name,
                slPips, null, MaxSlippagePips);

            if (result.IsSuccessful && result.Position != null)
                Print("Opened {0} {1} units, SL {2:F5}", name, volume, result.Position.StopLoss);
        }

        private double VolumeForRisk(double stopDistance)
        {
            double riskAmount = Account.Balance * RiskPercent / 100.0;
            double tickValue = Symbol.TickValue;
            if (tickValue <= 0 || double.IsNaN(tickValue) || stopDistance <= 0)
                return Symbol.VolumeInUnitsMin;
            double ticks = stopDistance / Symbol.TickSize;
            if (ticks <= 0)
                return Symbol.VolumeInUnitsMin;
            double units = riskAmount / (ticks * tickValue);
            return units;
        }

        // ------------------------------------------------------------- exits
        private void ManageOpenPositions(int closedBar)
        {
            var botPositions = OpenBotPositions();
            if (botPositions.Count == 0)
                return;

            double atr = _atr.Result[closedBar];

            foreach (var pos in botPositions)
            {
                if (MaxTradeDurationBars > 0)
                {
                    double barMinutes = TimeSpan.FromTicks(Bars.OpenTimes[Bars.Count - 1] - Bars.OpenTimes[Bars.Count - 2]).TotalMinutes;
                    if (barMinutes > 0)
                    {
                        double ageBars = (Server.Time - pos.EntryTime).TotalMinutes / barMinutes;
                        if (ageBars >= MaxTradeDurationBars)
                        {
                            ClosePosition(pos);
                            continue;
                        }
                    }
                }

                double rDistance = pos.StopLoss.HasValue
                    ? Math.Abs(pos.EntryPrice - pos.StopLoss.Value)
                    : atr * StopAtrMultiplier;

                if (BreakevenTriggerR > 0 && rDistance > 0)
                {
                    double offset = BreakevenOffsetPoints * Symbol.PointSize;
                    double bePrice = pos.TradeType == TradeType.Buy
                        ? pos.EntryPrice + offset
                        : pos.EntryPrice - offset;

                    bool reached = pos.TradeType == TradeType.Buy
                        ? Symbol.Bid >= pos.EntryPrice + rDistance * BreakevenTriggerR
                        : Symbol.Ask <= pos.EntryPrice - rDistance * BreakevenTriggerR;

                    if (reached)
                    {
                        bool needsMove = pos.TradeType == TradeType.Buy
                            ? !pos.StopLoss.HasValue || pos.StopLoss.Value < pos.EntryPrice
                            : !pos.StopLoss.HasValue || pos.StopLoss.Value > pos.EntryPrice;
                        if (needsMove)
                            ModifyPosition(pos, bePrice, pos.TakeProfit, ProtectionType.Absolute);
                    }
                }

                if (atr > 0)
                {
                    double trailDistance = atr * TrailAtrMultiplier;
                    if (pos.TradeType == TradeType.Buy)
                    {
                        double newSl = Symbol.Bid - trailDistance;
                        if (!pos.StopLoss.HasValue || newSl > pos.StopLoss.Value)
                            ModifyPosition(pos, newSl, pos.TakeProfit, ProtectionType.Absolute);
                    }
                    else
                    {
                        double newSl = Symbol.Ask + trailDistance;
                        if (!pos.StopLoss.HasValue || newSl < pos.StopLoss.Value)
                            ModifyPosition(pos, newSl, pos.TakeProfit, ProtectionType.Absolute);
                    }
                }
            }
        }

        private void CloseOppositePositions(int signal)
        {
            var opposite = signal > 0 ? TradeType.Sell : TradeType.Buy;
            foreach (var pos in OpenBotPositions().Where(p => p.TradeType == opposite).ToList())
                ClosePosition(pos);
        }

        // ------------------------------------------------------------- filters
        private bool SpreadOk()
        {
            if (Symbol.PointSize <= 0)
                return false;
            double spreadPoints = (Symbol.Ask - Symbol.Bid) / Symbol.PointSize;
            return spreadPoints <= MaxSpreadPoints;
        }

        private bool InSession(DateTime t)
        {
            if (TradeLondon && InWindow(t, LondonStart, LondonEnd))
                return true;
            if (TradeNewYork && InWindow(t, NewYorkStart, NewYorkEnd))
                return true;
            if (TradeAsia && InWindow(t, AsiaStart, AsiaEnd))
                return true;
            return false;
        }

        private static bool InWindow(DateTime t, string start, string end)
        {
            TimeSpan s = ParseTime(start);
            TimeSpan e = ParseTime(end);
            TimeSpan cur = t.TimeOfDay;
            if (s <= e)
                return cur >= s && cur < e;
            return cur >= s || cur < e;
        }

        private static TimeSpan ParseTime(string text)
        {
            var parts = text.Split(':');
            int h = int.Parse(parts[0]);
            int m = parts.Length > 1 ? int.Parse(parts[1]) : 0;
            return new TimeSpan(h, m, 0);
        }

        private bool DayEnabled(DayOfWeek day)
        {
            switch (day)
            {
                case DayOfWeek.Monday: return TradeMonday;
                case DayOfWeek.Tuesday: return TradeTuesday;
                case DayOfWeek.Wednesday: return TradeWednesday;
                case DayOfWeek.Thursday: return TradeThursday;
                case DayOfWeek.Friday: return TradeFriday;
                default: return false;
            }
        }

        // ------------------------------------------------------------- protections
        private void HandleFridayClose()
        {
            if (Server.Time.DayOfWeek != DayOfWeek.Friday)
                return;
            if (Server.Time.TimeOfDay < ParseTime(FridayClose))
                return;

            foreach (var pos in OpenBotPositions().ToList())
                ClosePosition(pos);
        }

        private void RollDailyWindow()
        {
            if (Server.Time.Date != _currentDay)
            {
                _currentDay = Server.Time.Date;
                _dayStartEquity = Account.Equity;
            }
        }

        private bool DailyLossHit()
        {
            if (DailyLossCapPercent <= 0 || _dayStartEquity <= 0)
                return false;
            double drop = (_dayStartEquity - Account.Equity) / _dayStartEquity * 100.0;
            return drop >= DailyLossCapPercent;
        }

        private bool InCooldown()
        {
            if (LossCooldownBars <= 0)
                return false;
            if (_consecutiveLosses < MaxConsecutiveLosses)
                return false;
            return Bars.Count < _cooldownUntilBar;
        }

        private void OnPositionClosed(PositionClosedEventArgs args)
        {
            var pos = args.Position;
            if (pos.Label == null || !pos.Label.StartsWith(TradeLabel))
                return;

            if (pos.NetProfit < 0)
            {
                _consecutiveLosses++;
                if (_consecutiveLosses >= MaxConsecutiveLosses)
                    _cooldownUntilBar = Bars.Count + LossCooldownBars;
            }
            else
            {
                _consecutiveLosses = 0;
            }
        }

        private List<Position> OpenBotPositions()
        {
            return Positions
                .Where(p => p.SymbolName == SymbolName && p.Label != null && p.Label.StartsWith(TradeLabel))
                .ToList();
        }
    }
}
