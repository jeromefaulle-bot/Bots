// ============================================================================
//  ApexMultiAssetBot — multi-asset, multi-symbol cTrader Automate cBot
//
//  One instance trades a whole portfolio of symbols (FX, metals, indices,
//  crypto, energy) on the chart timeframe. It fuses the validated mechanics
//  of the other bots in this repo into a single portfolio engine:
//
//   ENTRIES (selectable strategy mode):
//     - Donchian   : close-based N-bar channel breakout (DonchianBreakoutBot)
//     - Momentum   : MACD cross + EMA cross state + HTF EMA bias + tick-volume
//                    spike + body-quality candle (ObmaxProBot)
//     - Confluence : Donchian breakout confirmed by momentum agreement
//
//   QUALITY FILTERS: ATR regime percentile, expansion bar (% ATR), max chase
//   distance beyond the channel, ATR-% spread cap (works on every symbol,
//   unlike fixed-pip caps), rollover blackout, session windows, day switches.
//
//   PORTFOLIO RISK:
//     - Risk-% sizing per trade from the actual SL distance (per-symbol pip
//       value, auto-normalized volume)
//     - Portfolio heat cap (sum of SL-based risk of ALL open bot positions)
//     - Correlation bucket caps (Metals / FX / Indices / Crypto / Commodities)
//     - Basket daily loss limit (optional flatten-all on breach)
//     - Basket consecutive-loss halt
//     - Equity trailing drawdown stop from the persisted equity peak
//     - Basket profit lock: closes everything once floating PnL reaches X %
//       of the day's starting balance (captures equity spikes)
//     - Max positions total / per symbol
//
//   EXITS:
//     - ATR stop at entry, ATR chandelier trailing (server-side SL, never
//       widened), 2-stage OBMax-style fixed-gap tighten at +2R floored at
//       breakeven, optional BE move at 1R, optional partial at 1R, opposite
//       M-bar channel exit, max trade duration, Friday close-out.
//
//   STATE: per-position risk / best-move / partial-done and the equity peak
//   are persisted in LocalStorage (XML), so a restart mid-trade does not
//   re-fire partials or lose the drawdown anchor.
//
//  Multi-symbol notes:
//   - Attach to ONE chart (any of the traded symbols); the bot subscribes to
//     every symbol in the list via MarketData.GetBars and reacts to each
//     symbol's closed bars plus a 1-second timer for trade management.
//   - Symbol names must match your broker (e.g. Pepperstone: XAUUSD, EURUSD,
//     BTCUSD, NAS100). Unknown names are skipped with a warning.
//   - Recommended: 15m chart, tick-data backtest, multi-symbol cTrader
//     backtesting. Crypto ignores session windows by default (24/7 markets).
//
//  This bot is the portfolio layer. The single-symbol bots remain the best
//  tool for deep per-strategy optimization; Apex is the allocator on top.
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
    public class ApexMultiAssetBot : Robot
    {
        public enum ApexStrategy
        {
            Donchian,
            Momentum,
            Confluence,
            OrderBlockSMC
        }

        // ------------------------- Parameters -------------------------

        [Parameter("Symbols (comma separated)", DefaultValue = "XAUUSD,EURUSD,GBPUSD,USDJPY,BTCUSD,NAS100", Group = "General")]
        public string SymbolsCsv { get; set; }

        [Parameter("Label", DefaultValue = "APEX", Group = "General")]
        public string TradeLabel { get; set; }

        [Parameter("Entry Timeframe", DefaultValue = "Minute15", Group = "General")]
        public TimeFrame EntryTimeframe { get; set; }

        [Parameter("Strategy Mode", DefaultValue = ApexStrategy.Confluence, Group = "Strategy")]
        public ApexStrategy StrategyMode { get; set; }

        // ----- Donchian engine -----

        [Parameter("Breakout Lookback N", DefaultValue = 40, MinValue = 5, Group = "Donchian Engine")]
        public int EntryLookback { get; set; }

        [Parameter("Opposite Exit Lookback M", DefaultValue = 10, MinValue = 3, Group = "Donchian Engine")]
        public int ExitLookback { get; set; }

        [Parameter("Use EMA Trend Filter", DefaultValue = true, Group = "Donchian Engine")]
        public bool UseTrendFilter { get; set; }

        [Parameter("Trend EMA Period", DefaultValue = 200, MinValue = 20, Group = "Donchian Engine")]
        public int TrendEmaPeriod { get; set; }

        [Parameter("Allow Both Directions", DefaultValue = true, Group = "Donchian Engine")]
        public bool BothDirections { get; set; }

        // ----- Momentum engine -----

        [Parameter("EMA Fast", DefaultValue = 20, MinValue = 2, Group = "Momentum Engine")]
        public int EmaFastPeriod { get; set; }

        [Parameter("EMA Slow", DefaultValue = 50, MinValue = 5, Group = "Momentum Engine")]
        public int EmaSlowPeriod { get; set; }

        [Parameter("MACD Fast", DefaultValue = 9, MinValue = 2, Group = "Momentum Engine")]
        public int MacdFast { get; set; }

        [Parameter("MACD Slow", DefaultValue = 21, MinValue = 3, Group = "Momentum Engine")]
        public int MacdSlow { get; set; }

        [Parameter("MACD Signal", DefaultValue = 6, MinValue = 2, Group = "Momentum Engine")]
        public int MacdSignalPeriod { get; set; }

        [Parameter("Volume Spike Factor", DefaultValue = 1.8, MinValue = 1.0, Group = "Momentum Engine")]
        public double VolumeSpikeFactor { get; set; }

        [Parameter("Volume SMA Period", DefaultValue = 20, MinValue = 5, Group = "Momentum Engine")]
        public int VolumeSmaPeriod { get; set; }

        [Parameter("Min Body % of Range", DefaultValue = 55.0, MinValue = 10, MaxValue = 95, Group = "Momentum Engine")]
        public double MinBodyPercent { get; set; }

        [Parameter("Use HTF Bias Filter", DefaultValue = true, Group = "Momentum Engine")]
        public bool UseHtfBias { get; set; }

        [Parameter("HTF Bias Timeframe", DefaultValue = "Hour", Group = "Momentum Engine")]
        public TimeFrame HtfBiasTimeframe { get; set; }

        [Parameter("HTF EMA Period", DefaultValue = 50, MinValue = 5, Group = "Momentum Engine")]
        public int HtfEmaPeriod { get; set; }

        // ----- Quality filters -----

        [Parameter("ATR Regime Min Percentile %, 0 = off", DefaultValue = 25.0, MinValue = 0.0, MaxValue = 95.0, Group = "Quality Filters")]
        public double AtrRegimePercentile { get; set; }

        [Parameter("Expansion Bar Min (% ATR), 0 = off", DefaultValue = 80.0, MinValue = 0.0, Group = "Quality Filters")]
        public double ExpansionAtrPercent { get; set; }

        [Parameter("Max Entry Distance (x ATR), 0 = off", DefaultValue = 1.0, MinValue = 0.0, Group = "Quality Filters")]
        public double MaxEntryDistanceAtr { get; set; }

        [Parameter("Cooldown Bars After Exit (per symbol)", DefaultValue = 3, MinValue = 0, Group = "Quality Filters")]
        public int ExitCooldownBars { get; set; }

        // ----- Order Block (SMC) engine -----

        [Parameter("OB Trigger Timeframe", DefaultValue = "Minute1", Group = "Order Block (SMC)")]
        public TimeFrame ObTriggerTimeframe { get; set; }

        [Parameter("Min OB Quality Score (0-4)", DefaultValue = 3, MinValue = 0, MaxValue = 4, Group = "Order Block (SMC)")]
        public int MinObScore { get; set; }

        [Parameter("Impulse Min (x ATR)", DefaultValue = 1.5, MinValue = 0.5, Group = "Order Block (SMC)")]
        public double ObImpulseAtrMult { get; set; }

        [Parameter("Impulse Min Body % of Range", DefaultValue = 60.0, MinValue = 10, MaxValue = 95, Group = "Order Block (SMC)")]
        public double ObImpulseBodyPercent { get; set; }

        [Parameter("Max Zone Age (bars), 0 = off", DefaultValue = 60, MinValue = 0, Group = "Order Block (SMC)")]
        public int ObMaxZoneAgeBars { get; set; }

        [Parameter("CHoCH Swing Lookback (bars)", DefaultValue = 12, MinValue = 4, Group = "Order Block (SMC)")]
        public int ObSwingLookback { get; set; }

        [Parameter("SL Buffer Beyond Zone (x ATR)", DefaultValue = 0.5, MinValue = 0.0, Group = "Order Block (SMC)")]
        public double ObSlBufferAtrMult { get; set; }

        // ----- Risk -----

        [Parameter("Risk % Per Trade", DefaultValue = 0.5, MinValue = 0.1, MaxValue = 5.0, Group = "Risk")]
        public double RiskPercent { get; set; }

        [Parameter("SL ATR Multiplier", DefaultValue = 3.0, MinValue = 0.5, Group = "Risk")]
        public double SlAtrMult { get; set; }

        [Parameter("ATR Period", DefaultValue = 20, Group = "Risk")]
        public int AtrPeriod { get; set; }

        [Parameter("Portfolio Heat Cap %, 0 = off", DefaultValue = 4.0, MinValue = 0.0, Group = "Risk")]
        public double MaxHeatPercent { get; set; }

        [Parameter("Bucket Heat Cap %, 0 = off", DefaultValue = 3.0, MinValue = 0.0, Group = "Risk")]
        public double MaxBucketHeatPercent { get; set; }

        [Parameter("Daily Loss Limit %", DefaultValue = 2.0, MinValue = 0.5, MaxValue = 10.0, Group = "Risk")]
        public double DailyLossLimitPercent { get; set; }

        [Parameter("Flatten All On Daily Loss", DefaultValue = true, Group = "Risk")]
        public bool CloseAllOnDailyLoss { get; set; }

        [Parameter("Max Consecutive Losses (basket)", DefaultValue = 6, MinValue = 1, Group = "Risk")]
        public int MaxConsecutiveLosses { get; set; }

        [Parameter("Max Spread (% of ATR)", DefaultValue = 25.0, MinValue = 1.0, Group = "Risk")]
        public double MaxSpreadAtrPercent { get; set; }

        [Parameter("Max Positions Total", DefaultValue = 6, MinValue = 1, Group = "Risk")]
        public int MaxPositionsTotal { get; set; }

        [Parameter("Max Positions Per Symbol", DefaultValue = 1, MinValue = 1, Group = "Risk")]
        public int MaxPositionsPerSymbol { get; set; }

        // ----- Exits -----

        [Parameter("Chandelier ATR Multiplier", DefaultValue = 3.0, MinValue = 0.5, Group = "Exits")]
        public double ChandelierAtrMult { get; set; }

        [Parameter("Trail Step Min (% of ATR)", DefaultValue = 10.0, MinValue = 0.0, Group = "Exits")]
        public double TrailStepAtrPercent { get; set; }

        [Parameter("Use Channel Exit (M bars)", DefaultValue = true, Group = "Exits")]
        public bool UseChannelExit { get; set; }

        [Parameter("Tighten Trail At 2R (fixed gap)", DefaultValue = true, Group = "Exits")]
        public bool TightenAt2R { get; set; }

        [Parameter("Tight Trail Gap (pips)", DefaultValue = 7.0, MinValue = 0.1, Group = "Exits")]
        public double TightTrailGapPips { get; set; }

        [Parameter("Breakeven Trigger (R), 0 = off", DefaultValue = 1.0, MinValue = 0.0, Group = "Exits")]
        public double BreakevenTriggerR { get; set; }

        [Parameter("Partial Close % At 1R", DefaultValue = 0, MinValue = 0, MaxValue = 90, Group = "Exits")]
        public int PartialClosePercent { get; set; }

        [Parameter("Max Trade Duration (bars, 0 = off)", DefaultValue = 0, MinValue = 0, Group = "Exits")]
        public int MaxTradeDurationBars { get; set; }

        // ----- Sessions -----

        [Parameter("Trade London", DefaultValue = true, Group = "Sessions")]
        public bool TradeLondon { get; set; }

        [Parameter("London Start (UTC)", DefaultValue = "07:00", Group = "Sessions")]
        public string LondonStart { get; set; }

        [Parameter("London End (UTC)", DefaultValue = "16:00", Group = "Sessions")]
        public string LondonEnd { get; set; }

        [Parameter("Trade New York", DefaultValue = true, Group = "Sessions")]
        public bool TradeNewYork { get; set; }

        [Parameter("NY Start (UTC)", DefaultValue = "12:00", Group = "Sessions")]
        public string NewYorkStart { get; set; }

        [Parameter("NY End (UTC)", DefaultValue = "21:00", Group = "Sessions")]
        public string NewYorkEnd { get; set; }

        [Parameter("Trade Asia", DefaultValue = false, Group = "Sessions")]
        public bool TradeAsia { get; set; }

        [Parameter("Asia Start (UTC)", DefaultValue = "23:00", Group = "Sessions")]
        public string AsiaStart { get; set; }

        [Parameter("Asia End (UTC)", DefaultValue = "08:00", Group = "Sessions")]
        public string AsiaEnd { get; set; }

        [Parameter("Crypto Ignores Sessions", DefaultValue = true, Group = "Sessions")]
        public bool CryptoIgnoresSessions { get; set; }

        [Parameter("Trade Monday", DefaultValue = true, Group = "Sessions")]
        public bool TradeMonday { get; set; }

        [Parameter("Trade Tuesday", DefaultValue = true, Group = "Sessions")]
        public bool TradeTuesday { get; set; }

        [Parameter("Trade Wednesday", DefaultValue = true, Group = "Sessions")]
        public bool TradeWednesday { get; set; }

        [Parameter("Trade Thursday", DefaultValue = true, Group = "Sessions")]
        public bool TradeThursday { get; set; }

        [Parameter("Trade Friday", DefaultValue = true, Group = "Sessions")]
        public bool TradeFriday { get; set; }

        [Parameter("Friday Close All (UTC), blank = off", DefaultValue = "20:30", Group = "Sessions")]
        public string FridayClose { get; set; }

        [Parameter("Rollover Blackout Start (UTC)", DefaultValue = "21:55", Group = "Sessions")]
        public string RolloverStart { get; set; }

        [Parameter("Rollover Blackout End (UTC)", DefaultValue = "22:15", Group = "Sessions")]
        public string RolloverEnd { get; set; }

        // ----- Basket safety -----

        [Parameter("Basket Profit Lock %, 0 = off", DefaultValue = 2.0, MinValue = 0.0, Group = "Basket Safety")]
        public double BasketProfitLockPercent { get; set; }

        [Parameter("Equity Trailing Stop %, 0 = off", DefaultValue = 6.0, MinValue = 0.0, Group = "Basket Safety")]
        public double EquityTrailingStopPercent { get; set; }

        // ------------------------- State -------------------------

        public class ApexState
        {
            public int Version = 1;
            public double PeakEquity;
            public DateTime HaltDate;
            public List<ApexPositionRow> Rows = new List<ApexPositionRow>();
        }

        public class ApexPositionRow
        {
            public int PositionId;
            public string SymbolName;
            public double RiskPerUnit;
            public double BestMove;
            public bool PartialDone;
        }

        public class ObZone
        {
            public bool Bullish;
            public double Top;
            public double Bottom;
            public DateTime CreatedTime;
            public bool Retested;
        }

        private class SymbolCtx
        {
            public readonly List<ObZone> ObZones = new List<ObZone>();

            public string Name;
            public string Bucket;
            public Symbol Sym;
            public Bars Bars;
            public AverageTrueRange Atr;
            public ExponentialMovingAverage TrendEma;
            public ExponentialMovingAverage EmaFast;
            public ExponentialMovingAverage EmaSlow;
            public MacdCrossOver Macd;
            public Bars HtfBars;
            public ExponentialMovingAverage HtfEma;
            public DateTime LastClosedBarTime = DateTime.MinValue;
            public DateTime LastTrigBarTime = DateTime.MinValue;
            public DateTime CooldownUntil = DateTime.MinValue;
            public Bars TrigBars;
        }

        private readonly List<SymbolCtx> _contexts = new List<SymbolCtx>();
        private readonly Dictionary<string, SymbolCtx> _byName = new Dictionary<string, SymbolCtx>();
        private readonly XmlSerializer _serializer = new XmlSerializer(typeof(ApexState));
        private ApexState _state = new ApexState();

        private DateTime _currentDate = DateTime.MinValue;
        private double _dayStartEquity;
        private DateTime _lastGuardLog = DateTime.MinValue;

        private string StorageKey
        {
            get { return "ApexMultiAssetBot " + TradeLabel; }
        }

        // ------------------------- Persistence -------------------------

        private void LoadState()
        {
            try
            {
                string saved = LocalStorage.GetString(StorageKey, LocalStorageScope.Instance);
                if (!string.IsNullOrEmpty(saved))
                {
                    using (var rd = new StringReader(saved))
                        _state = (ApexState)_serializer.Deserialize(rd) ?? new ApexState();
                }
            }
            catch (Exception ex) { Print("State load failed: {0}", ex.Message); _state = new ApexState(); }
            if (_state.Rows == null) _state.Rows = new List<ApexPositionRow>();
            if (_state.PeakEquity <= 0) _state.PeakEquity = Account.Equity;
            var open = new HashSet<int>(BotPositions().Select(p => p.Id));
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

        private ApexPositionRow Row(int positionId, string symbolName)
        {
            var row = _state.Rows.FirstOrDefault(r => r.PositionId == positionId);
            if (row == null)
            {
                row = new ApexPositionRow { PositionId = positionId, SymbolName = symbolName };
                _state.Rows.Add(row);
            }
            return row;
        }

        // ------------------------- Lifecycle -------------------------

        protected override void OnStart()
        {
            LoadState();
            Positions.Closed += OnBotPositionClosed;

            _currentDate = Server.Time.Date;
            _dayStartEquity = Account.Equity;
            if (_state.PeakEquity <= 0) _state.PeakEquity = Account.Equity;

            var names = (SymbolsCsv ?? string.Empty)
                .Split(',')
                .Select(s => s.Trim())
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var name in names)
            {
                if (!Symbols.Exists(name))
                {
                    Print("WARNING: symbol '{0}' not found at this broker — skipped", name);
                    continue;
                }

                var ctx = new SymbolCtx
                {
                    Name = name,
                    Sym = Symbols.GetSymbol(name),
                    Bucket = ClassifyBucket(name)
                };

                ctx.Bars = MarketData.GetBars(EntryTimeframe, name);
                ctx.Atr = Indicators.AverageTrueRange(ctx.Bars, AtrPeriod, MovingAverageType.Exponential);
                ctx.TrendEma = Indicators.ExponentialMovingAverage(ctx.Bars.ClosePrices, TrendEmaPeriod);
                ctx.EmaFast = Indicators.ExponentialMovingAverage(ctx.Bars.ClosePrices, EmaFastPeriod);
                ctx.EmaSlow = Indicators.ExponentialMovingAverage(ctx.Bars.ClosePrices, EmaSlowPeriod);
                ctx.Macd = Indicators.MacdCrossOver(ctx.Bars.ClosePrices, MacdSlow, MacdFast, MacdSignalPeriod);

                if (UseHtfBias)
                {
                    ctx.HtfBars = MarketData.GetBars(HtfBiasTimeframe, name);
                    ctx.HtfEma = Indicators.ExponentialMovingAverage(ctx.HtfBars.ClosePrices, HtfEmaPeriod);
                }

                if (StrategyMode == ApexStrategy.OrderBlockSMC)
                {
                    ctx.TrigBars = MarketData.GetBars(ObTriggerTimeframe, name);
                    var capturedTrig = ctx;
                    ctx.TrigBars.BarOpened += args => ProcessObTrigger(capturedTrig);
                }

                var captured = ctx;
                ctx.Bars.BarOpened += args => ProcessSymbolBar(captured);

                _contexts.Add(ctx);
                _byName[name.ToUpperInvariant()] = ctx;

                Print("Watching {0} [{1}] — pip {2}, pip value {3:F4}, min volume {4}",
                    name, ctx.Bucket, ctx.Sym.PipSize, ctx.Sym.PipValue, ctx.Sym.VolumeInUnitsMin);
            }

            if (_contexts.Count == 0)
            {
                Print("FATAL: no valid symbols to trade. Check the Symbols parameter.");
                return;
            }

            Timer.Start(TimeSpan.FromSeconds(1));

            Print("ApexMultiAssetBot started: {0} symbols, mode {1}, risk {2}%/trade, heat cap {3}%, bucket cap {4}%, daily loss {5}%, equity stop {6}%",
                _contexts.Count, StrategyMode, RiskPercent, MaxHeatPercent, MaxBucketHeatPercent,
                DailyLossLimitPercent, EquityTrailingStopPercent);
            Print("Equity {0:F2} {1}, peak {2:F2}", Account.Equity, Account.Asset.Name, _state.PeakEquity);
        }

        protected override void OnTick()
        {
            ManageAll();
        }

        protected override void OnTimer()
        {
            ManageAll();
        }

        protected override void OnStop()
        {
            Timer.Stop();
            SaveState();
            Print("Apex stopped. Open bot positions: {0}", BotPositions().Count);
        }

        // ------------------------- Bar pipeline -------------------------

        private void ProcessSymbolBar(SymbolCtx ctx)
        {
            int warmup = Math.Max(EntryLookback, Math.Max(TrendEmaPeriod, Math.Max(EmaSlowPeriod, VolumeSmaPeriod))) + 10;
            int closed = ctx.Bars.Count - 2;
            if (closed < warmup)
                return;

            var closedTime = ctx.Bars.OpenTimes[closed];
            if (closedTime == ctx.LastClosedBarTime)
                return;
            ctx.LastClosedBarTime = closedTime;

            if (UseChannelExit && ChannelExitClosed(ctx))
                return;

            TryEnter(ctx, closed);
        }

        private bool ChannelExitClosed(SymbolCtx ctx)
        {
            int start = ctx.Bars.Count - 2 - ExitLookback;
            if (start < 0) return false;

            double highest = double.MinValue;
            double lowest = double.MaxValue;
            for (int i = start; i <= ctx.Bars.Count - 3; i++)
            {
                highest = Math.Max(highest, ctx.Bars.HighPrices[i]);
                lowest = Math.Min(lowest, ctx.Bars.LowPrices[i]);
            }
            double close = ctx.Bars.ClosePrices.Last(1);

            bool anyClosed = false;
            foreach (var pos in BotPositions(ctx.Name).ToList())
            {
                bool exit = pos.TradeType == TradeType.Buy ? close < lowest : close > highest;
                if (!exit) continue;
                var r = ClosePosition(pos);
                if (r.IsSuccessful)
                {
                    anyClosed = true;
                    Print("[{0}] channel exit #{1}", ctx.Name, pos.Id);
                }
                else
                    Print("[{0}] channel exit failed #{1}: {2}", ctx.Name, pos.Id, r.Error);
            }
            return anyClosed;
        }

        // ------------------------- Entry pipeline -------------------------

        private void TryEnter(SymbolCtx ctx, int closed)
        {
            if (!EntriesAllowedNow(ctx))
                return;

            if (BotPositions(ctx.Name).Count >= MaxPositionsPerSymbol) return;
            if (BotPositions().Count >= MaxPositionsTotal) return;
            if (Server.Time < ctx.CooldownUntil) return;

            double atr = ctx.Atr.Result.Last(1);
            if (atr <= 0) return;

            double spreadPips = (ctx.Sym.Ask - ctx.Sym.Bid) / ctx.Sym.PipSize;
            double spreadAtrPct = 100.0 * spreadPips / (atr / ctx.Sym.PipSize);
            if (spreadAtrPct > MaxSpreadAtrPercent)
            {
                GuardLog(string.Format("[{0}] spread {1:F1}% of ATR > cap {2:F0}%", ctx.Name, spreadAtrPct, MaxSpreadAtrPercent));
                return;
            }

            int signal = 0;
            double structuralSl = 0;
            if (StrategyMode == ApexStrategy.OrderBlockSMC)
            {
                UpdateObZones(ctx, closed, ctx.Bars);
                DetectOrderBlock(ctx, closed, atr);
                return;
            }
            else
            {
                if (StrategyMode == ApexStrategy.Donchian || StrategyMode == ApexStrategy.Confluence)
                {
                    signal = DonchianSignal(ctx, closed);
                    if (signal != 0 && StrategyMode == ApexStrategy.Confluence && !MomentumAgrees(ctx, closed, signal))
                        signal = 0;
                }
                if (signal == 0 && StrategyMode == ApexStrategy.Momentum)
                    signal = MomentumSignal(ctx, closed);

                if (signal == 0) return;

                if (StrategyMode != ApexStrategy.Momentum && !QualityFiltersPass(ctx, closed, signal, atr))
                    return;
            }

            if (!HeatAllows(ctx, RiskPercent))
                return;

            OpenTrade(ctx, signal, atr, structuralSl);
        }

        private bool EntriesAllowedNow(SymbolCtx ctx)
        {
            if (_state.HaltDate == Server.Time.Date)
                return false;

            if (IsRolloverBlackout(Server.Time))
                return false;

            if (Server.Time.DayOfWeek == DayOfWeek.Friday && !string.IsNullOrEmpty(FridayClose)
                && Server.Time.TimeOfDay >= ParseTime(FridayClose))
                return false;

            if (!DayEnabled(Server.Time.DayOfWeek))
                return false;

            bool sessionOk = (CryptoIgnoresSessions && ctx.Bucket == "Crypto") || InSession(Server.Time);
            if (!sessionOk)
                return false;

            if (DailyLossExceeded())
                return false;

            if (EquityStopBreached())
                return false;

            return true;
        }

        // ------------------------- Signals -------------------------

        private int DonchianSignal(SymbolCtx ctx, int closed)
        {
            int start = closed - EntryLookback;
            if (start < 0) return 0;

            double highest = double.MinValue;
            double lowest = double.MaxValue;
            for (int i = start; i < closed; i++)
            {
                highest = Math.Max(highest, ctx.Bars.HighPrices[i]);
                lowest = Math.Min(lowest, ctx.Bars.LowPrices[i]);
            }

            double close = ctx.Bars.ClosePrices[closed];
            if (close > highest)
            {
                bool trendOk = !UseTrendFilter || close > ctx.TrendEma.Result.Last(1);
                if (trendOk) return 1;
            }
            else if (BothDirections && close < lowest)
            {
                bool trendOk = !UseTrendFilter || close < ctx.TrendEma.Result.Last(1);
                if (trendOk) return -1;
            }
            return 0;
        }

        private int MomentumSignal(SymbolCtx ctx, int closed)
        {
            int signal = RawMomentumDirection(ctx, closed);
            if (signal == 0) return 0;
            return MomentumAgrees(ctx, closed, signal) ? signal : 0;
        }

        private int RawMomentumDirection(SymbolCtx ctx, int closed)
        {
            double open = ctx.Bars.OpenPrices[closed];
            double close = ctx.Bars.ClosePrices[closed];
            double range = ctx.Bars.HighPrices[closed] - ctx.Bars.LowPrices[closed];
            if (range <= 0) return 0;

            bool bull = close > open;
            bool bear = close < open;
            if (!bull && !bear) return 0;

            bool macdUp = ctx.Macd.MACD[closed] > ctx.Macd.Signal[closed]
                && ctx.Macd.MACD[closed - 1] <= ctx.Macd.Signal[closed - 1];
            bool macdDown = ctx.Macd.MACD[closed] < ctx.Macd.Signal[closed]
                && ctx.Macd.MACD[closed - 1] >= ctx.Macd.Signal[closed - 1];

            bool trendUp = ctx.EmaFast.Result[closed] > ctx.EmaSlow.Result[closed];
            bool trendDown = ctx.EmaFast.Result[closed] < ctx.EmaSlow.Result[closed];

            if (UseHtfBias && ctx.HtfEma != null)
            {
                double bias = HtfBiasValue(ctx, ctx.Bars.OpenTimes[closed]);
                if (!double.IsNaN(bias))
                {
                    trendUp &= close > bias;
                    trendDown &= close < bias;
                }
            }

            if (bull && macdUp && trendUp) return 1;
            if (bear && macdDown && trendDown) return -1;
            return 0;
        }

        private bool MomentumAgrees(SymbolCtx ctx, int closed, int signal)
        {
            double vol = ctx.Bars.TickVolumes[closed];
            double volAvg = 0.0;
            for (int i = closed - VolumeSmaPeriod; i < closed; i++)
            {
                if (i < 0) return false;
                volAvg += ctx.Bars.TickVolumes[i];
            }
            volAvg /= VolumeSmaPeriod;
            if (volAvg <= 0 || vol < volAvg * VolumeSpikeFactor) return false;

            double open = ctx.Bars.OpenPrices[closed];
            double close = ctx.Bars.ClosePrices[closed];
            double range = ctx.Bars.HighPrices[closed] - ctx.Bars.LowPrices[closed];
            if (range <= 0) return false;
            double bodyPct = Math.Abs(close - open) / range * 100.0;
            if (bodyPct < MinBodyPercent) return false;

            if (signal > 0 && ctx.Macd.MACD[closed] <= ctx.Macd.Signal[closed]) return false;
            if (signal < 0 && ctx.Macd.MACD[closed] >= ctx.Macd.Signal[closed]) return false;
            return true;
        }

        private double HtfBiasValue(SymbolCtx ctx, DateTime chartBarOpenTime)
        {
            int idx = ctx.HtfBars.OpenTimes.GetIndexByTime(chartBarOpenTime);
            if (idx < 0) return double.NaN;
            return ctx.HtfEma.Result[idx];
        }

        private bool QualityFiltersPass(SymbolCtx ctx, int closed, int signal, double atr)
        {
            if (AtrRegimePercentile > 0)
            {
                int regimeBars = Math.Min(100, closed);
                if (regimeBars >= 10)
                {
                    var recent = new List<double>(regimeBars);
                    for (int i = 1; i <= regimeBars; i++) recent.Add(ctx.Atr.Result.Last(i));
                    recent.Sort();
                    int idx = Math.Max(0, (int)Math.Ceiling(recent.Count * AtrRegimePercentile / 100.0) - 1);
                    if (atr < recent[idx])
                    {
                        GuardLog(string.Format("[{0}] signal ignored: ATR below {1:F0}th percentile", ctx.Name, AtrRegimePercentile));
                        return false;
                    }
                }
            }

            double barRange = ctx.Bars.HighPrices[closed] - ctx.Bars.LowPrices[closed];
            if (ExpansionAtrPercent > 0 && barRange < ExpansionAtrPercent / 100.0 * atr)
            {
                GuardLog(string.Format("[{0}] signal ignored: bar range {1:F0}% of ATR < {2:F0}%",
                    ctx.Name, 100.0 * barRange / atr, ExpansionAtrPercent));
                return false;
            }

            if (MaxEntryDistanceAtr > 0)
            {
                int start = closed - EntryLookback;
                double highest = double.MinValue;
                double lowest = double.MaxValue;
                for (int i = Math.Max(0, start); i < closed; i++)
                {
                    highest = Math.Max(highest, ctx.Bars.HighPrices[i]);
                    lowest = Math.Min(lowest, ctx.Bars.LowPrices[i]);
                }
                double close = ctx.Bars.ClosePrices[closed];
                double chase = signal > 0 ? close - highest : lowest - close;
                if (chase > MaxEntryDistanceAtr * atr)
                {
                    GuardLog(string.Format("[{0}] signal ignored: chase {1:F2} ATR > {2:F2}",
                        ctx.Name, chase / atr, MaxEntryDistanceAtr));
                    return false;
                }
            }
            return true;
        }

        // ------------------------- Order Block (SMC) engine -------------------------
        // Two-timeframe port of OrderBlockMax: zones (B1-B2-B3 + FVG) are
        // detected on the entry timeframe; the CHoCH trigger fires on the
        // faster OB trigger timeframe (default M1) as soon as price retests
        // the zone and closes beyond the most recent trigger-TF swing point.
        // SL is structural (beyond the zone); exits stay with the shared
        // trailing engine.

        private void ProcessObTrigger(SymbolCtx ctx)
        {
            if (StrategyMode != ApexStrategy.OrderBlockSMC || ctx.TrigBars == null) return;

            int closed = ctx.TrigBars.Count - 2;
            if (closed < ObSwingLookback + 5) return;

            var closedTime = ctx.TrigBars.OpenTimes[closed];
            if (closedTime == ctx.LastTrigBarTime) return;
            ctx.LastTrigBarTime = closedTime;

            UpdateObZones(ctx, closed, ctx.TrigBars);

            TryEnterOb(ctx, closed);
        }

        private void TryEnterOb(SymbolCtx ctx, int closed)
        {
            if (!EntriesAllowedNow(ctx))
                return;

            if (BotPositions(ctx.Name).Count >= MaxPositionsPerSymbol) return;
            if (BotPositions().Count >= MaxPositionsTotal) return;
            if (Server.Time < ctx.CooldownUntil) return;

            double atr = ctx.Atr.Result.Last(1);
            if (atr <= 0) return;

            double spreadPips = (ctx.Sym.Ask - ctx.Sym.Bid) / ctx.Sym.PipSize;
            double spreadAtrPct = 100.0 * spreadPips / (atr / ctx.Sym.PipSize);
            if (spreadAtrPct > MaxSpreadAtrPercent) return;

            double structuralSl;
            int signal = ObCheckEntry(ctx, closed, atr, ctx.TrigBars, out structuralSl);
            if (signal == 0) return;

            if (!HeatAllows(ctx, RiskPercent))
                return;

            OpenTrade(ctx, signal, atr, structuralSl);
        }

        private int ObCheckEntry(SymbolCtx ctx, int closed, double atr, Bars bars, out double structuralSl)
        {
            structuralSl = 0;
            double close = bars.ClosePrices[closed];

            foreach (var zone in ctx.ObZones)
            {
                if (!zone.Retested) continue;

                if (zone.Bullish)
                {
                    if (!BothDirections) continue;
                    bool trendOk = !UseTrendFilter || close > ctx.TrendEma.Result.Last(1);
                    double swing = ObSwingHigh(bars, closed);
                    if (trendOk && close > swing)
                    {
                        structuralSl = Math.Round(zone.Bottom - ObSlBufferAtrMult * atr, ctx.Sym.Digits);
                        ctx.ObZones.Remove(zone);
                        return 1;
                    }
                }
                else
                {
                    if (!BothDirections) continue;
                    bool trendOk = !UseTrendFilter || close < ctx.TrendEma.Result.Last(1);
                    double swing = ObSwingLow(bars, closed);
                    if (trendOk && close < swing)
                    {
                        structuralSl = Math.Round(zone.Top + ObSlBufferAtrMult * atr, ctx.Sym.Digits);
                        ctx.ObZones.Remove(zone);
                        return -1;
                    }
                }
            }
            return 0;
        }

        private void UpdateObZones(SymbolCtx ctx, int closed, Bars bars)
        {
            double zoneTfMinutes = ctx.Bars.Count > 2
                ? (ctx.Bars.OpenTimes.Last(1) - ctx.Bars.OpenTimes.Last(2)).TotalMinutes
                : 0.0;

            for (int i = ctx.ObZones.Count - 1; i >= 0; i--)
            {
                var z = ctx.ObZones[i];

                if (ObMaxZoneAgeBars > 0 && zoneTfMinutes > 0
                    && (bars.OpenTimes[closed] - z.CreatedTime).TotalMinutes > ObMaxZoneAgeBars * zoneTfMinutes)
                {
                    ctx.ObZones.RemoveAt(i);
                    continue;
                }

                if (z.Bullish && bars.ClosePrices[closed] < z.Bottom)
                {
                    ctx.ObZones.RemoveAt(i);
                    continue;
                }
                if (!z.Bullish && bars.ClosePrices[closed] > z.Top)
                {
                    ctx.ObZones.RemoveAt(i);
                    continue;
                }

                if (!z.Retested)
                {
                    double low = bars.LowPrices[closed];
                    double high = bars.HighPrices[closed];
                    if (z.Bullish && low <= z.Top && low >= z.Bottom) z.Retested = true;
                    if (!z.Bullish && high >= z.Bottom && high <= z.Top) z.Retested = true;
                }
            }
        }

        private void DetectOrderBlock(SymbolCtx ctx, int closed, double atr)
        {
            if (closed < 3 || atr <= 0) return;
            if (ctx.ObZones.Count > 0) return;

            var b = ctx.Bars;
            int b1 = closed - 2;

            bool bullOb = b.ClosePrices[b1] < b.OpenPrices[b1]
                && b.ClosePrices[closed] > b.OpenPrices[closed]
                && b.HighPrices[b1] < b.LowPrices[closed];
            bool bearOb = b.ClosePrices[b1] > b.OpenPrices[b1]
                && b.ClosePrices[closed] < b.OpenPrices[closed]
                && b.LowPrices[b1] > b.HighPrices[closed];
            if (!bullOb && !bearOb) return;

            double impulseRange = b.HighPrices[closed] - b.LowPrices[closed];
            if (impulseRange <= 0) return;
            double impulseBodyPct = Math.Abs(b.ClosePrices[closed] - b.OpenPrices[closed]) / impulseRange * 100.0;

            int score = 0;
            double close = b.ClosePrices[closed];
            if (UseTrendFilter)
            {
                if (bullOb && close > ctx.TrendEma.Result.Last(1)) score++;
                if (bearOb && close < ctx.TrendEma.Result.Last(1)) score++;
            }
            else score++;
            if (impulseRange >= ObImpulseAtrMult * atr) score++;
            if (impulseBodyPct >= ObImpulseBodyPercent) score++;
            if (DisplacementBeyondRange(ctx, closed, bullOb)) score++;

            if (score < MinObScore) return;

            ctx.ObZones.Add(new ObZone
            {
                Bullish = bullOb,
                Top = b.HighPrices[b1],
                Bottom = b.LowPrices[b1],
                CreatedTime = b.OpenTimes[closed],
                Retested = false
            });
            Print("[{0}] OB zone {1} ({2}/4 stars): {3} - {4}",
                ctx.Name, bullOb ? "bullish" : "bearish", score, b.LowPrices[b1], b.HighPrices[b1]);
        }

        private bool DisplacementBeyondRange(SymbolCtx ctx, int closed, bool bullish)
        {
            int start = Math.Max(0, closed - 20);
            double highest = double.MinValue;
            double lowest = double.MaxValue;
            for (int i = start; i < closed; i++)
            {
                highest = Math.Max(highest, ctx.Bars.HighPrices[i]);
                lowest = Math.Min(lowest, ctx.Bars.LowPrices[i]);
            }
            double close = ctx.Bars.ClosePrices[closed];
            return bullish ? close > highest : close < lowest;
        }

        private double ObSwingHigh(Bars bars, int closed)
        {
            var h = bars.HighPrices;
            for (int i = closed - 2; i >= closed - ObSwingLookback && i >= 2; i--)
            {
                if (h[i] > h[i - 1] && h[i] > h[i - 2] && h[i] > h[i + 1] && h[i] > h[i + 2])
                    return h[i];
            }
            return double.MaxValue;
        }

        private double ObSwingLow(Bars bars, int closed)
        {
            var l = bars.LowPrices;
            for (int i = closed - 2; i >= closed - ObSwingLookback && i >= 2; i--)
            {
                if (l[i] < l[i - 1] && l[i] < l[i - 2] && l[i] < l[i + 1] && l[i] < l[i + 2])
                    return l[i];
            }
            return double.MinValue;
        }

        // ------------------------- Trade execution -------------------------

        private void OpenTrade(SymbolCtx ctx, int signal, double atr, double structuralSl = 0)
        {
            bool isBuy = signal > 0;
            Symbol sym = ctx.Sym;
            double entry = isBuy ? sym.Ask : sym.Bid;
            double sl = structuralSl != 0
                ? structuralSl
                : (isBuy ? entry - SlAtrMult * atr : entry + SlAtrMult * atr);
            double riskPerUnit = Math.Abs(entry - sl);
            if (riskPerUnit <= 0) return;

            double slPips = riskPerUnit / sym.PipSize;
            double riskAmount = Account.Equity * RiskPercent / 100.0;
            if (sym.PipValue <= 0 || slPips <= 0) return;

            double rawVolume = riskAmount / (slPips * sym.PipValue);
            double volume = sym.NormalizeVolumeInUnits(rawVolume, RoundingMode.Down);
            volume = Math.Max(sym.VolumeInUnitsMin, Math.Min(sym.VolumeInUnitsMax, volume));

            double actualRisk = volume * slPips * sym.PipValue;
            if (actualRisk > riskAmount * 1.5)
            {
                GuardLog(string.Format("[{0}] trade skipped: min volume risk {1:F2} > target {2:F2}",
                    ctx.Name, actualRisk, riskAmount));
                return;
            }

            var result = ExecuteMarketOrder(isBuy ? TradeType.Buy : TradeType.Sell, ctx.Name, volume, TradeLabel, slPips, null);
            if (result.IsSuccessful && result.Position != null)
            {
                var row = Row(result.Position.Id, ctx.Name);
                row.RiskPerUnit = riskPerUnit;
                row.BestMove = entry;
                row.PartialDone = false;
                SaveState();
                Print("[{0}] Opened {1} {2} units @ {3}, SL {4}, risk {5:F2} {6}",
                    ctx.Name, result.Position.TradeType, volume, entry, sl, actualRisk, Account.Asset.Name);
            }
            else
            {
                Print("[{0}] Order failed: {1}", ctx.Name, result.Error);
            }
        }

        // ------------------------- Management -------------------------

        private void ManageAll()
        {
            UpdateDailyWindow();
            TrackEquityPeak();

            var bot = BotPositions();
            if (bot.Count == 0) return;

            if (HandleFridayClose(bot)) return;
            if (HandleBasketGuards(bot)) return;

            foreach (var pos in bot.ToList())
                ManagePosition(pos);
        }

        private void ManagePosition(Position pos)
        {
            SymbolCtx ctx;
            if (!_byName.TryGetValue(pos.SymbolName.ToUpperInvariant(), out ctx))
                return;

            Symbol sym = ctx.Sym;
            bool isBuy = pos.TradeType == TradeType.Buy;
            var row = Row(pos.Id, pos.SymbolName);

            double atr = ctx.Atr.Result.Last(1);
            if (atr <= 0) return;

            if (MaxTradeDurationBars > 0 && ctx.Bars.Count > 2)
            {
                double barMinutes = (ctx.Bars.OpenTimes.Last(1) - ctx.Bars.OpenTimes.Last(2)).TotalMinutes;
                if (barMinutes > 0 && (Server.Time - pos.EntryTime).TotalMinutes / barMinutes >= MaxTradeDurationBars)
                {
                    var r = ClosePosition(pos);
                    if (r.IsSuccessful) Print("[{0}] max duration exit #{1}", ctx.Name, pos.Id);
                    return;
                }
            }

            if (row.RiskPerUnit <= 0)
            {
                row.RiskPerUnit = pos.StopLoss.HasValue
                    ? Math.Abs(pos.EntryPrice - pos.StopLoss.Value)
                    : atr * SlAtrMult;
            }

            double quote = isBuy ? sym.Bid : sym.Ask;
            if (row.BestMove <= 0) row.BestMove = quote;
            else if (isBuy ? quote > row.BestMove : quote < row.BestMove) row.BestMove = quote;

            if (BreakevenTriggerR > 0 && pos.StopLoss.HasValue)
            {
                bool reached = isBuy
                    ? sym.Bid >= pos.EntryPrice + row.RiskPerUnit * BreakevenTriggerR
                    : sym.Ask <= pos.EntryPrice - row.RiskPerUnit * BreakevenTriggerR;
                bool behind = isBuy
                    ? pos.StopLoss.Value < pos.EntryPrice
                    : pos.StopLoss.Value > pos.EntryPrice;
                if (reached && behind)
                {
                    double be = Math.Round(isBuy ? pos.EntryPrice + sym.PipSize : pos.EntryPrice - sym.PipSize, sym.Digits);
                    var m = ModifyPosition(pos, be, pos.TakeProfit, ProtectionType.Absolute);
                    if (!m.IsSuccessful) Print("[{0}] BE modify failed #{1}: {2}", ctx.Name, pos.Id, m.Error);
                }
            }

            if (PartialClosePercent > 0 && !row.PartialDone && row.RiskPerUnit > 0)
            {
                bool hit = isBuy
                    ? sym.Bid >= pos.EntryPrice + row.RiskPerUnit
                    : sym.Ask <= pos.EntryPrice - row.RiskPerUnit;
                if (hit)
                {
                    double closeVolume = sym.NormalizeVolumeInUnits(pos.VolumeInUnits * PartialClosePercent / 100.0, RoundingMode.Down);
                    if (closeVolume >= sym.VolumeInUnitsMin && closeVolume < pos.VolumeInUnits)
                    {
                        var p = ClosePosition(pos, closeVolume);
                        if (!p.IsSuccessful)
                        {
                            Print("[{0}] partial close failed #{1}: {2}", ctx.Name, pos.Id, p.Error);
                            return;
                        }
                    }
                    row.PartialDone = true;
                    Print("[{0}] 1R partial: closed {1}%", ctx.Name, PartialClosePercent);
                }
            }

            double trail = isBuy ? sym.Bid - ChandelierAtrMult * atr : sym.Ask + ChandelierAtrMult * atr;

            if (TightenAt2R && row.BestMove > 0)
            {
                double favorable = isBuy ? row.BestMove - pos.EntryPrice : pos.EntryPrice - row.BestMove;
                if (row.RiskPerUnit > 0 && favorable >= 2.0 * row.RiskPerUnit)
                {
                    double gap = TightTrailGapPips * sym.PipSize;
                    double raw = isBuy ? row.BestMove - gap : row.BestMove + gap;
                    double candidate = isBuy ? Math.Max(raw, pos.EntryPrice) : Math.Min(raw, pos.EntryPrice);
                    candidate = Math.Round(candidate, sym.Digits);
                    if (isBuy ? candidate < trail : candidate > trail)
                        trail = candidate;
                }
            }

            if (pos.StopLoss.HasValue)
            {
                double minImprove = Math.Max(sym.PipSize, atr * TrailStepAtrPercent / 100.0);
                bool improves = isBuy ? trail > pos.StopLoss.Value + minImprove
                                      : trail < pos.StopLoss.Value - minImprove;
                if (improves)
                {
                    var m = ModifyPosition(pos, trail, pos.TakeProfit, ProtectionType.Absolute);
                    if (!m.IsSuccessful) Print("[{0}] trail modify failed #{1}: {2}", ctx.Name, pos.Id, m.Error);
                }
            }
            else
            {
                if (isBuy ? trail >= sym.Bid : trail <= sym.Ask) return;
                var m = ModifyPosition(pos, trail, pos.TakeProfit, ProtectionType.Absolute);
                if (!m.IsSuccessful) Print("[{0}] trail set failed #{1}: {2}", ctx.Name, pos.Id, m.Error);
            }
        }

        // ------------------------- Basket guards -------------------------

        private bool HandleFridayClose(List<Position> bot)
        {
            if (Server.Time.DayOfWeek != DayOfWeek.Friday) return false;
            if (string.IsNullOrEmpty(FridayClose)) return false;
            if (Server.Time.TimeOfDay < ParseTime(FridayClose)) return false;

            foreach (var pos in bot.ToList())
                ClosePosition(pos);
            return bot.Count > 0;
        }

        private bool HandleBasketGuards(List<Position> bot)
        {
            double floating = bot.Sum(p => p.NetProfit);

            if (BasketProfitLockPercent > 0 && _dayStartEquity > 0
                && floating >= _dayStartEquity * BasketProfitLockPercent / 100.0)
            {
                Print("Basket profit lock hit: floating {0:F2} >= {1:F2} — closing all", floating, _dayStartEquity * BasketProfitLockPercent / 100.0);
                foreach (var pos in bot.ToList()) ClosePosition(pos);
                return true;
            }

            if (DailyLossExceeded())
            {
                if (CloseAllOnDailyLoss)
                {
                    Print("Daily loss limit breached — flattening basket");
                    foreach (var pos in bot.ToList()) ClosePosition(pos);
                }
                return true;
            }

            if (EquityStopBreached())
            {
                Print("Equity trailing stop breached — flattening basket and halting until next day");
                foreach (var pos in bot.ToList()) ClosePosition(pos);
                _state.HaltDate = Server.Time.Date;
                _state.PeakEquity = Account.Equity;
                SaveState();
                return true;
            }
            return false;
        }

        private void TrackEquityPeak()
        {
            if (Account.Equity > _state.PeakEquity)
            {
                _state.PeakEquity = Account.Equity;
                if ((Server.Time - _lastGuardLog).TotalMinutes > 5)
                {
                    SaveState();
                    _lastGuardLog = Server.Time;
                }
            }
        }

        private bool EquityStopBreached()
        {
            if (EquityTrailingStopPercent <= 0 || _state.PeakEquity <= 0) return false;
            return Account.Equity <= _state.PeakEquity * (1.0 - EquityTrailingStopPercent / 100.0);
        }

        private bool DailyLossExceeded()
        {
            if (DailyLossLimitPercent <= 0 || _dayStartEquity <= 0) return false;

            double realized = 0.0;
            foreach (var h in History)
            {
                if (h.Label != TradeLabel) continue;
                if (h.ClosingTime.Date != _currentDate) continue;
                realized += h.NetProfit;
            }

            double floating = BotPositions().Sum(p => p.NetProfit);
            double limit = _dayStartEquity * DailyLossLimitPercent / 100.0;
            return (realized + floating) <= -limit;
        }

        private bool HeatAllows(SymbolCtx ctx, double newRiskPercent)
        {
            if (MaxHeatPercent <= 0 && MaxBucketHeatPercent <= 0) return true;

            double totalHeat = 0.0;
            double bucketHeat = 0.0;
            double equity = Account.Equity;
            if (equity <= 0) return false;

            foreach (var pos in BotPositions())
            {
                if (!pos.StopLoss.HasValue) continue;
                Symbol sym = pos.SymbolName == ctx.Name ? ctx.Sym : SymbolFor(pos.SymbolName);
                if (sym == null) continue;

                double dist = Math.Abs(pos.EntryPrice - pos.StopLoss.Value);
                double riskMoney = dist / sym.PipSize * sym.PipValue * pos.VolumeInUnits;
                double pct = riskMoney / equity * 100.0;
                totalHeat += pct;
                if (ClassifyBucket(pos.SymbolName) == ctx.Bucket) bucketHeat += pct;
            }

            if (MaxHeatPercent > 0 && totalHeat + newRiskPercent > MaxHeatPercent + 1e-9)
            {
                GuardLog(string.Format("[{0}] skipped: heat {1:F2}% + {2:F2}% > cap {3:F2}%",
                    ctx.Name, totalHeat, newRiskPercent, MaxHeatPercent));
                return false;
            }
            if (MaxBucketHeatPercent > 0 && bucketHeat + newRiskPercent > MaxBucketHeatPercent + 1e-9)
            {
                GuardLog(string.Format("[{0}] skipped: {1} bucket heat {2:F2}% + {3:F2}% > cap {4:F2}%",
                    ctx.Name, ctx.Bucket, bucketHeat, newRiskPercent, MaxBucketHeatPercent));
                return false;
            }
            return true;
        }

        private Symbol SymbolFor(string name)
        {
            SymbolCtx ctx;
            return _byName.TryGetValue(name.ToUpperInvariant(), out ctx) ? ctx.Sym : null;
        }

        // ------------------------- Events / helpers -------------------------

        private void OnBotPositionClosed(PositionClosedEventArgs args)
        {
            var p = args.Position;
            if (p.Label != TradeLabel) return;

            if (_state.Rows.RemoveAll(r => r.PositionId == p.Id) > 0) SaveState();

            SymbolCtx ctx;
            if (_byName.TryGetValue(p.SymbolName.ToUpperInvariant(), out ctx) && ExitCooldownBars > 0 && ctx.Bars.Count > 2)
            {
                double tfMinutes = (ctx.Bars.OpenTimes.Last(1) - ctx.Bars.OpenTimes.Last(2)).TotalMinutes;
                if (tfMinutes > 0)
                    ctx.CooldownUntil = Server.Time.AddMinutes(tfMinutes * ExitCooldownBars);
            }

            Print("CLOSED {0} {1} #{2} net {3:F2} {4}", p.SymbolName, p.TradeType, p.Id, p.NetProfit, Account.Asset.Name);
        }

        private List<Position> BotPositions(string symbolName = null)
        {
            return Positions
                .Where(p => p.Label == TradeLabel && (symbolName == null || p.SymbolName == symbolName))
                .ToList();
        }

        private void UpdateDailyWindow()
        {
            var today = Server.Time.Date;
            if (today == _currentDate) return;
            _currentDate = today;
            _dayStartEquity = Account.Balance;
            if (_state.HaltDate != DateTime.MinValue && _state.HaltDate < today)
            {
                _state.HaltDate = DateTime.MinValue;
                SaveState();
            }
        }

        private bool InSession(DateTime t)
        {
            if (TradeLondon && InWindow(t, LondonStart, LondonEnd)) return true;
            if (TradeNewYork && InWindow(t, NewYorkStart, NewYorkEnd)) return true;
            if (TradeAsia && InWindow(t, AsiaStart, AsiaEnd)) return true;
            return false;
        }

        private static bool InWindow(DateTime t, string start, string end)
        {
            TimeSpan s = ParseTime(start);
            TimeSpan e = ParseTime(end);
            TimeSpan cur = t.TimeOfDay;
            if (s <= e) return cur >= s && cur < e;
            return cur >= s || cur < e;
        }

        private bool IsRolloverBlackout(DateTime t)
        {
            if (string.IsNullOrEmpty(RolloverStart) || string.IsNullOrEmpty(RolloverEnd)) return false;
            return InWindow(t, RolloverStart, RolloverEnd);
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

        private static TimeSpan ParseTime(string text)
        {
            try
            {
                var parts = text.Split(':');
                int h = int.Parse(parts[0]);
                int m = parts.Length > 1 ? int.Parse(parts[1]) : 0;
                return new TimeSpan(h, m, 0);
            }
            catch { return new TimeSpan(0, 0, 0); }
        }

        private static string ClassifyBucket(string symbolName)
        {
            string s = symbolName.ToUpperInvariant();
            if (s.Contains("XAU") || s.Contains("XAG") || s.Contains("GOLD") || s.Contains("SILVER") || s.Contains("PLAT") || s.Contains("PALL"))
                return "Metals";
            if (s.Contains("BTC") || s.Contains("ETH") || s.Contains("XRP") || s.Contains("SOL") || s.Contains("ADA")
                || s.Contains("DOGE") || s.Contains("LTC") || s.Contains("CRYPTO") || s.Contains("BCH")
                || s.Contains("DOT") || s.Contains("AVAX") || s.Contains("LINK"))
                return "Crypto";
            if (s.Contains("NAS") || s.Contains("NDX") || s.Contains("US30") || s.Contains("US500") || s.Contains("USTEC")
                || s.Contains("SPX") || s.Contains("DJI") || s.Contains("DAX") || s.Contains("GER") || s.Contains("DE40")
                || s.Contains("UK100") || s.Contains("FTSE") || s.Contains("CAC") || s.Contains("JPN") || s.Contains("NIKKEI")
                || s.Contains("HK50") || s.Contains("AUS200") || s.Contains("EU50") || s.Contains("ESP35"))
                return "Indices";
            if (s.Contains("OIL") || s.Contains("WTI") || s.Contains("BRENT") || s.Contains("XBR") || s.Contains("XTB")
                || s.Contains("NATGAS") || s.Contains("NGAS") || s.Contains("COPPER") || s.Contains("COCOA") || s.Contains("COFFEE"))
                return "Commodities";
            return "FX";
        }

        private void GuardLog(string message)
        {
            Print("[Skip] {0}", message);
        }
    }
}
