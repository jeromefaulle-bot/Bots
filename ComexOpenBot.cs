// ============================================================================
//  ComexOpenBot (XAUUSD) - cTrader Automate - Pepperstone Razor
//
//  Invented strategy, two real market mechanisms combined:
//
//  1) COMEX OPEN (time-based): the gold trading day really starts at the
//     New York / COMEX open (13:30 UTC), the most liquid and directional
//     hour of the metal. The bot measures the pre-open range (12:00 -> 13:30
//     UTC) and trades its breakout at the open, with hard time exits.
//     Max 1 trade per day, nothing before the open, everything flat at
//     16:30 UTC.
//
//  2) USD PROXY (cross-market): gold is priced in dollars. Entries are only
//     allowed when EURUSD (dollar proxy, always available) momentum confirms
//     the direction: EURUSD falling (dollar up) gates gold BUYs, EURUSD
//     rising gates gold SELLs.
//
//  Risk model: SL beyond the opposite side of the pre-open range (+ ATR
//  buffer, capped), TP = 2R by default, breakeven at 1R (server-side).
//  Same validated guard set as DonchianBreakoutBot: spread cap % ATR,
//  daily loss kill switch, consecutive-loss daily halt, PnL logging.
//
//  Few parameters, one trade per day: hard to over-fit. Validate on tick
//  data with real spread + commission, on at least two distinct years
//  (in-sample AND out-of-sample) before any live use.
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
    public class ComexOpenBot : Robot
    {
        // ------------------------- Parameters -------------------------

        [Parameter("Label", DefaultValue = "ComexOpen", Group = "General")]
        public string TradeLabel { get; set; }

        [Parameter("Pre-Open Start Hour (UTC)", DefaultValue = 12, MinValue = 0, MaxValue = 23, Group = "Fenetres")]
        public int PreOpenStartHour { get; set; }

        [Parameter("Ouverture COMEX (heure UTC)", DefaultValue = 13, MinValue = 0, MaxValue = 23, Group = "Fenetres")]
        public int ComexOpenHour { get; set; }

        [Parameter("Ouverture COMEX (minute)", DefaultValue = 30, MinValue = 0, MaxValue = 59, Group = "Fenetres")]
        public int ComexOpenMinute { get; set; }

        [Parameter("Derniere entree (heure UTC)", DefaultValue = 15, MinValue = 0, MaxValue = 23, Group = "Fenetres")]
        public int EntriesUntilHour { get; set; }

        [Parameter("Flat force (heure UTC)", DefaultValue = 16, MinValue = 0, MaxValue = 23, Group = "Fenetres")]
        public int FlatHour { get; set; }

        [Parameter("Flat force (minute)", DefaultValue = 30, MinValue = 0, MaxValue = 59, Group = "Fenetres")]
        public int FlatMinute { get; set; }

        [Parameter("Bougies mini dans la pre-ouverture", DefaultValue = 2, MinValue = 1, Group = "Range")]
        public int RangeMinBars { get; set; }

        [Parameter("Activer filtre USD Proxy", DefaultValue = true, Group = "USD Proxy")]
        public bool UseUsdProxyFilter { get; set; }

        [Parameter("Symbole proxy dollar", DefaultValue = "EURUSD", Group = "USD Proxy")]
        public string ProxySymbol { get; set; }

        [Parameter("Momentum proxy (bougies)", DefaultValue = 4, MinValue = 1, Group = "USD Proxy")]
        public int ProxyLookbackBars { get; set; }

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

        [Parameter("Allow Both Directions", DefaultValue = true, Group = "Risk")]
        public bool BothDirections { get; set; }

        [Parameter("Risk % Per Trade", DefaultValue = 0.5, MinValue = 0.1, MaxValue = 5.0, Group = "Risk")]
        public double RiskPercent { get; set; }

        [Parameter("Max Spread (% of ATR)", DefaultValue = 25.0, MinValue = 1.0, Group = "Risk")]
        public double MaxSpreadAtrPercent { get; set; }

        [Parameter("Daily Loss Limit %", DefaultValue = 2.0, MinValue = 0.5, MaxValue = 10.0, Group = "Risk")]
        public double DailyLossLimitPercent { get; set; }

        [Parameter("Max Consecutive Losses (per day)", DefaultValue = 4, MinValue = 1, Group = "Risk")]
        public int MaxConsecutiveLosses { get; set; }

        // ------------------------- State -------------------------

        private AverageTrueRange _atr;
        private Bars _proxy;

        private DateTime _dayDate = DateTime.MinValue;
        private bool _tradeTakenToday;
        private bool _proxyWarned;

        private readonly Dictionary<long, double> _initialRiskPrice = new Dictionary<long, double>();
        private readonly Dictionary<long, bool> _breakevenDone = new Dictionary<long, bool>();

        private DateTime _currentDate = DateTime.MinValue;
        private double _dayStartBalance;

        // ------------------------- Lifecycle -------------------------

        protected override void OnStart()
        {
            _atr = Indicators.AverageTrueRange(AtrPeriod, MovingAverageType.Exponential);
            try
            {
                _proxy = MarketData.GetBars(Bars.TimeFrame, ProxySymbol);
                if (_proxy == null || _proxy.Count < ProxyLookbackBars + 3)
                    Print("[ComexOpen] ATTENTION : donnees {0} indisponibles ou courtes - filtre USD inoperant (fail-open).", ProxySymbol);
            }
            catch (Exception ex)
            {
                _proxy = null;
                Print("[ComexOpen] ATTENTION : symbole proxy {0} inaccessible ({1}) - filtre USD inoperant (fail-open).", ProxySymbol, ex.Message);
            }

            _currentDate = Server.Time.Date;
            _dayStartBalance = Account.Balance;
            Positions.Closed += OnOwnPositionClosed;

            Print("[ComexOpen] Demarrage : pre-ouverture {0}:00-{1}:{2:D2} UTC, entrees jusqu'a {3}:00, flat {4}:{5:D2} | proxy {6} {7}",
                PreOpenStartHour, ComexOpenHour, ComexOpenMinute, EntriesUntilHour, FlatHour, FlatMinute,
                UseUsdProxyFilter ? ProxySymbol : "OFF");
        }

        protected override void OnTick()
        {
            ResetDailyCounters();
            FlatCheck();
            ManageOpenPositions();
        }

        protected override void OnBar()
        {
            var now = Server.Time;
            var today = now.Date;

            if (today != _dayDate)
            {
                _dayDate = today;
                _tradeTakenToday = false;
            }

            if (Bars.Count < 30) return;
            if (DailyLossExceeded() && Positions.FindAll(TradeLabel, SymbolName).Length == 0) return;
            if (ConsecutiveLossesToday() >= MaxConsecutiveLosses)
            {
                Print("[ComexOpen] Entrees suspendues aujourd'hui : {0} pertes consecutives", MaxConsecutiveLosses);
                return;
            }
            if (_tradeTakenToday || Positions.FindAll(TradeLabel, SymbolName).Length > 0) return;

            var openTime = today.AddHours(ComexOpenHour).AddMinutes(ComexOpenMinute);
            var entriesUntil = today.AddHours(EntriesUntilHour);
            if (now < openTime || now >= entriesUntil) return;

            double atrVal = _atr.Result.Last(1);
            if (atrVal <= 0) return;

            double spreadPips = (Symbol.Ask - Symbol.Bid) / Symbol.PipSize;
            if (spreadPips > atrVal / Symbol.PipSize * MaxSpreadAtrPercent / 100.0) return;

            double rangeHigh, rangeLow;
            int barsInWindow;
            if (!BuildPreOpenRange(openTime, out rangeHigh, out rangeLow, out barsInWindow)) return;

            double close = Bars.ClosePrices.Last(1);
            int signal = 0;
            if (close > rangeHigh) signal = 1;
            else if (BothDirections && close < rangeLow) signal = -1;
            if (signal == 0) return;

            if (UseUsdProxyFilter && !ProxyConfirms(signal))
            {
                Print("[ComexOpen] Cassure {0} ignoree : momentum {1} ne confirme pas la direction",
                    signal > 0 ? "HAUSSIERE" : "BAISSIERE", ProxySymbol);
                return;
            }

            OpenTrade(signal, atrVal, rangeHigh, rangeLow);
        }

        // ------------------------- Range / proxy -------------------------

        private bool BuildPreOpenRange(DateTime openTime, out double rangeHigh, out double rangeLow, out int barsInWindow)
        {
            var preStart = _dayDate.AddHours(PreOpenStartHour);
            rangeHigh = double.MinValue;
            rangeLow = double.MaxValue;
            barsInWindow = 0;

            for (int i = Bars.Count - 2; i >= 0; i--)
            {
                var t = Bars.OpenTimes[i];
                if (t < preStart) break;
                if (t >= openTime) continue;
                rangeHigh = barsInWindow == 0 ? Bars.HighPrices[i] : Math.Max(rangeHigh, Bars.HighPrices[i]);
                rangeLow = barsInWindow == 0 ? Bars.LowPrices[i] : Math.Min(rangeLow, Bars.LowPrices[i]);
                barsInWindow++;
            }

            if (barsInWindow < RangeMinBars || rangeHigh <= rangeLow)
            {
                rangeHigh = 0; rangeLow = 0;
                return false;
            }
            return true;
        }

        private bool ProxyConfirms(int signal)
        {
            if (_proxy == null || _proxy.Count < ProxyLookbackBars + 3)
            {
                if (!_proxyWarned)
                {
                    _proxyWarned = true;
                    Print("[ComexOpen] Filtre USD inoperant (donnees {0} manquantes) - signaux acceptes sans confirmation", ProxySymbol);
                }
                return true;
            }

            double recent = _proxy.ClosePrices.Last(1);
            double older = _proxy.ClosePrices.Last(1 + ProxyLookbackBars);
            if (double.IsNaN(recent) || double.IsNaN(older)) return true;

            double momentum = recent - older;
            if (double.IsNaN(momentum) || Math.Abs(momentum) < 1e-9) return false;

            // gold priced in USD: EURUSD falling = dollar up = gold buys allowed
            return signal > 0 ? momentum < 0 : momentum > 0;
        }

        // ------------------------- Trade execution -------------------------

        private void OpenTrade(int signal, double atrVal, double rangeHigh, double rangeLow)
        {
            bool isBuy = signal > 0;
            double entry = isBuy ? Symbol.Ask : Symbol.Bid;
            double sl = isBuy
                ? rangeLow - SlBufferAtrMult * atrVal
                : rangeHigh + SlBufferAtrMult * atrVal;

            double risk = isBuy ? entry - sl : sl - entry;
            if (risk <= 0 || risk > MaxSlAtrMult * atrVal)
            {
                Print("[ComexOpen] Trade skippe : SL {0:F1} pips hors plafond {1:F1}",
                    risk / Symbol.PipSize, MaxSlAtrMult * atrVal / Symbol.PipSize);
                return;
            }

            double slPips = risk / Symbol.PipSize;
            double tpPips = TpRMultiple * slPips;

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
                _tradeTakenToday = true;
                _initialRiskPrice[pos.Id] = risk;
                _breakevenDone[pos.Id] = false;
                Print("[ComexOpen] Ouvert {0} {1} unites @ {2} | range [{3} - {4}] | SL {5:F1}p TP {6:F1}p | risque {7:F2}",
                    tradeType, volume, entry, Price(rangeLow), Price(rangeHigh), slPips, tpPips, actualRisk);
            }
            else
            {
                Print("Order failed: {0}", result.Error);
            }
        }

        // ------------------------- Position management -------------------------

        private void FlatCheck()
        {
            var now = Server.Time;
            var flatTime = now.Date.AddHours(FlatHour).AddMinutes(FlatMinute);
            if (now < flatTime) return;

            foreach (var pos in Positions.FindAll(TradeLabel, SymbolName))
            {
                var r = ClosePosition(pos);
                if (r.IsSuccessful)
                    Print("[ComexOpen] Flat de fin de session #{0}", pos.Id);
                else
                    Print("[ComexOpen] Flat rate #{0} : {1} (nouvel essai au prochain tick)", pos.Id, r.Error);
            }
        }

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
