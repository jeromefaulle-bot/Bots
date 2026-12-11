using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using cAlgo.API;

namespace cAlgo.Robots
{
    public enum TrendStarSource
    {
        Ema200M5,
        EmaCustomM5,
        H1Candle
    }

    public enum BrokerProfile
    {
        Custom,
        PepperstoneRazor,
        ICMarketsRaw,
        StandardNoCommission
    }

    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class OrderBlockMax : Robot
    {
        [Parameter("Scan OB uniquement", DefaultValue = false)] public bool RawOnly { get; set; }
        [Parameter("Afficher OB M5", DefaultValue = true)] public bool RawM5 { get; set; }
        [Parameter("Afficher OB M15", DefaultValue = true)] public bool RawM15 { get; set; }
        [Parameter("Extension rectangles", DefaultValue = 30, MinValue = 1)] public int Extension { get; set; }
        [Parameter("Afficher B1 B2 B3", DefaultValue = true)] public bool RawLabels { get; set; }
        [Parameter("Historique initial M1", DefaultValue = 10000, MinValue = 300, MaxValue = 100000)]
        public int HistoryM1 { get; set; }
        [Parameter("Afficher imbalances", DefaultValue = true)] public bool ShowGap { get; set; }
        [Parameter("Afficher qualification", DefaultValue = true)] public bool ShowQualification { get; set; }
        [Parameter("Afficher EMA 200 M5", DefaultValue = true)] public bool ShowEma { get; set; }
        [Parameter("Afficher Fibonacci 0.5", DefaultValue = true)] public bool ShowFibo { get; set; }
        [Parameter("Intervalle Fibo (minutes)", DefaultValue = 60, MinValue = 15, MaxValue = 1440)]
        public int FiboIntervalMinutes { get; set; }
        [Parameter("Afficher CHoCH en attente", DefaultValue = true)] public bool ShowChoch { get; set; }
        [Parameter("Journal detaille", DefaultValue = false)] public bool DebugLog { get; set; }
        [Parameter("Journal audit signaux", DefaultValue = false)] public bool AuditLog { get; set; }
        [Parameter("Conserver etat local", DefaultValue = true)] public bool Persist { get; set; }

        [Parameter("Autoriser les entrees", Group = "01 - Execution", DefaultValue = true)] public bool EnableOrders { get; set; }
        [Parameter("Autoriser compte reel", Group = "01 - Execution", DefaultValue = false)] public bool AllowLive { get; set; }
        [Parameter("Positions simultanees max", Group = "01 - Execution", DefaultValue = 3, MinValue = 1, MaxValue = 5)] public int MaxPositions { get; set; }
        [Parameter("Trader OB 3 etoiles", Group = "01 - Execution", DefaultValue = true)] public bool Trade3Stars { get; set; }
        [Parameter("Trader OB 4 etoiles", Group = "01 - Execution", DefaultValue = true)] public bool Trade4Stars { get; set; }
        [Parameter("Trader OB 5 etoiles", Group = "01 - Execution", DefaultValue = true)] public bool Trade5Stars { get; set; }
        [Parameter("Identifiant unique", Group = "01 - Execution", DefaultValue = "OBMAX01")] public string BotLabel { get; set; }

        [Parameter("Lot plancher (0 = aucun)", Group = "02 - Volume", DefaultValue = 0.0, MinValue = 0)] public double FloorLots { get; set; }

        [Parameter("Risque maximal par trade %", Group = "03 - Risque", DefaultValue = 2.0, MinValue = 0.01, MaxValue = 5.0)] public double RiskPct { get; set; }
        [Parameter("Marge SL - multiplicateur spread", Group = "03 - Risque", DefaultValue = 2.0, MinValue = 0.1)] public double SlSpreadMultiplier { get; set; }
        [Parameter("Budget pertes par OB %", Group = "03 - Risque", DefaultValue = 2.0, MinValue = 0.01, MaxValue = 100.0)] public double ObLossPct { get; set; }
        [Parameter("Reserve frais fixe (devise compte)", Group = "03 - Risque", DefaultValue = 0.0, MinValue = 0)] public double FeeReserve { get; set; }

        [Parameter("Activer sortie suiveuse", Group = "04 - Sortie suiveuse", DefaultValue = true)] public bool EnableTrailing { get; set; }
        [Parameter("Distance suivi (pips)", Group = "04 - Sortie suiveuse", DefaultValue = 7.0, MinValue = 0.1)] public double TrailGapPips { get; set; }
        [Parameter("Armer suivi des que net >= 0 (BE + frais)", Group = "04 - Sortie suiveuse", DefaultValue = true)] public bool TrailArmAtBreakeven { get; set; }

        [Parameter("Profil courtier", Group = "06 - Broker", DefaultValue = BrokerProfile.PepperstoneRazor)] public BrokerProfile ActiveBrokerProfile { get; set; }
        [Parameter("Commission / lot (devise compte)", Group = "06 - Broker", DefaultValue = 7.0, MinValue = 0)] public double CommissionPerLot { get; set; }
        [Parameter("Levier de reference (1:X)", Group = "06 - Broker", DefaultValue = 30.0, MinValue = 1.0)] public double ReferenceLeverage { get; set; }
        [Parameter("Spread max prix (0 = off)", Group = "06 - Broker", DefaultValue = 0.0, MinValue = 0)] public double MaxSpreadPrice { get; set; }
        [Parameter("Spread max en pips (0 = off)", Group = "06 - Broker", DefaultValue = 0.0, MinValue = 0)] public double MaxSpreadPips { get; set; }
        [Parameter("Retard signal max secondes", Group = "06 - Broker", DefaultValue = 60, MinValue = 1, MaxValue = 60)] public int MaxDelay { get; set; }

        [Parameter("Tableau de bord", Group = "07 - Affichage", DefaultValue = true)] public bool ShowDashboard { get; set; }
        [Parameter("Activer objectif journalier", Group = "08 - Objectif journalier", DefaultValue = true)] public bool EnableDailyTarget { get; set; }
        [Parameter("Objectif journalier % du solde", Group = "08 - Objectif journalier", DefaultValue = 1.0, MinValue = 0.01, MaxValue = 100.0)] public double DailyTargetPct { get; set; }

        [Parameter("Filtrer sessions", Group = "10 - Sessions", DefaultValue = true)] public bool EnableSessions { get; set; }
        [Parameter("Session 1 debut (UTC HH:mm)", Group = "10 - Sessions", DefaultValue = "07:00")] public string Session1Start { get; set; }
        [Parameter("Session 1 fin (UTC HH:mm)", Group = "10 - Sessions", DefaultValue = "11:00")] public string Session1End { get; set; }
        [Parameter("Session 2 debut (UTC HH:mm)", Group = "10 - Sessions", DefaultValue = "13:30")] public string Session2Start { get; set; }
        [Parameter("Session 2 fin (UTC HH:mm)", Group = "10 - Sessions", DefaultValue = "16:30")] public string Session2End { get; set; }
        [Parameter("Bloquer rollover 21:55-22:15", Group = "10 - Sessions", DefaultValue = true)] public bool BlockRollover { get; set; }

        [Parameter("Filtre tendance EMA 200 M5", Group = "09 - Filtres OB", DefaultValue = true)] public bool RequireEma { get; set; }
        [Parameter("Filtre Fibonacci 0.5", Group = "09 - Filtres OB", DefaultValue = true)] public bool RequireFibo { get; set; }
        [Parameter("Filtre tendance derniere bougie H1 (ON/OFF)", Group = "09 - Filtres OB", DefaultValue = true)] public bool RequireH1Candle { get; set; }
        [Parameter("Autoriser si bougie H1 neutre (Doji)", Group = "09 - Filtres OB", DefaultValue = false)] public bool AllowNeutralH1 { get; set; }

        [Parameter("Etoile : Imbalance", Group = "09 - Filtres OB", DefaultValue = true)] public bool StarImbalance { get; set; }
        [Parameter("Etoile : Fibonacci 0.5", Group = "09 - Filtres OB", DefaultValue = true)] public bool StarFibo { get; set; }
        [Parameter("Etoile : Source tendance", Group = "09 - Filtres OB", DefaultValue = TrendStarSource.Ema200M5)] public TrendStarSource StarTrendMode { get; set; }
        [Parameter("Etoile : Periode EMA M5 (si EMA perso)", Group = "09 - Filtres OB", DefaultValue = 200, MinValue = 2, MaxValue = 2000)] public int StarEmaPeriod { get; set; }
        [Parameter("Etoile : Virginite", Group = "09 - Filtres OB", DefaultValue = true)] public bool StarVirginity { get; set; }
        [Parameter("Etoile : Liquidite", Group = "09 - Filtres OB", DefaultValue = true)] public bool StarLiquidity { get; set; }

        public class TradeState
        {
            public int PositionId, Stars, Minutes;
            public bool Buy, ForceClose, TrailArmed;
            public DateTime Origin, SignalTime;
            public double Low, High, Capital, Risk, Reserve, Units;
            public double InitialRisk, StructuralStop, ObBudget, ObPriorLoss;
            public double BestStop = double.NaN, BestMove = double.NaN;
            public double StopBeforeRequest = double.NaN, LastConfirmedRequest = double.NaN;
            public double LastStopRequest = double.NaN;
            public int StopRequestCount;
            public DateTime LastStopRequestAt;
            public bool StopRequestUnconfirmed;
            public string Comment;
        }

        private StackPanel dashboard;
        private TextBlock dashMarket, dashEngine, dashPosition;
        private Button pauseButton, nextPositionButton;
        private int selectedPosition;
        private bool paused, tradingFault, recoveryChecked;
        private string tradeStatus = "Initialisation";
        private Signal pendingSignal;
        private DateTime lastDash;
        private DateTime dailyDate, lastDailyRefresh = DateTime.MinValue;
        private double dailyNet;
        private bool dailyHistoryReady;
        private string dailyHistoryError = "";
        private string lastDailyErrorPrinted = "";

        public class DailyClose
        {
            public int PositionId;
            public long DealOrder;
            public DateTime Closed;
            public double Net;
        }

        private readonly Dictionary<int, DateTime> closeAttempts = new Dictionary<int, DateTime>();
        private readonly List<TradeState> resetAfterReplay = new List<TradeState>();
        private bool mustResetAfterReplay;

        private const int MaxChoch = 15, EmaPeriod = 200;

        private string CurrentStorageKey
        {
            get
            {
                string raw = "OrderBlockMax " + SymbolName + " " + BotLabel;
                var chars = raw.Where(c => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == ' ').ToArray();
                return new string(chars).Trim();
            }
        }

        private readonly string prefix = "OBMAX_" + Guid.NewGuid().ToString("N") + "_";
        private static readonly Color ChochColor = Color.FromArgb(255, 75, 170, 255);
        private static readonly Color FiboColor = Color.FromArgb(255, 221, 175, 45);
        private static readonly Color EmaColor = Color.FromArgb(255, 173, 120, 240);
        private Bars m1, m5, m15, h1;
        private State s;
        private bool started, blocked, replaying, storageError;
        private string error = "";
        private DateTime liveFrom;
        private bool rawBusy, busy;
        private DateTime rawFirst5 = DateTime.MaxValue, rawFirst15 = DateTime.MaxValue;
        private DateTime rawLast5 = DateTime.MinValue, rawLast15 = DateTime.MinValue;
        private int rawBuy5, rawSell5, rawBuy15, rawSell15;
        private double customEma = double.NaN, customEmaSum;
        private int customEmaCount;
        private DateTime lastCustomEmaBar = DateTime.MinValue;
        private readonly XmlSerializer serializer = new XmlSerializer(typeof(State));

        public class State
        {
            public int Version = 86;
            public TradeState Trade;
            public List<TradeState> Trades = new List<TradeState>();
            public DateTime LastExit;
            public DateTime DailyLockedDate;
            public List<DailyClose> DailyCloses = new List<DailyClose>();
            public int Orders, Wins, Losses;
            public double Realized;
            public string Symbol, AccountId, Label;
            public DateTime Anchor, NextFibo, LastFibo, Start, Last1, Last5, Last15;
            public double Fibo = double.NaN, Ema = double.NaN, EmaSum;
            public int EmaCount, Sequence1, Motifs, Refused, Signals, Retests, Rejections, Expired, Broken, SuspendedCross, NoStructure;
            public Structure M1 = new Structure(), M5 = new Structure();
            public List<Sweep> Sweeps = new List<Sweep>();
            public List<Zone> Zones = new List<Zone>();
            public List<Signal> History = new List<Signal>();
            public List<EmaSegment> EmaHistory = new List<EmaSegment>();
            public List<FiboSegment> FiboHistory = new List<FiboSegment>();
        }

        public class FiboSegment
        {
            public DateTime From, To;
            public double Value;
        }

        public class EmaSegment
        {
            public DateTime From, To;
            public double First, Last;
        }

        public class Zone
        {
            public int Minutes, Stars;
            public bool Buy, Trend, Liquidity, InitialFiboOK, Virgin = true, Broken, Touching, Waiting, DiscardTouch;
            public double Low, High, GapLow, GapHigh, InitialFibo, InitialEma, Level, B2Low, B3Low;
            public int LevelSeq;
            public DateTime Origin, GapStart, B3Start, Formed, BrokenAt, LevelTime;
            public DateTime LastTradeExit;
            public double RiskCapital, LossBudget, CumulativeLoss;
        }

        public class Sweep
        {
            public DateTime Time;
            public bool LowTaken, HighTaken;
        }

        public class Signal
        {
            public DateTime Open, Closed, Pivot;
            public double Level, Y;
            public bool Buy, Historical;
            public int Stars, Minutes;
            public DateTime Origin;
            [XmlIgnore] public Swing StopSwing;
        }

        public class Swing
        {
            public double Price;
            public DateTime Time;
            public int Seq;
        }

        public class Structure
        {
            public Swing High, Low;
            public Swing LastBull, LastBear, CandidateHigh, CandidateLow;
            public double LastBullLow, LastBearHigh;
            public bool BullConsumed, BearConsumed;

            public void Step(double o, double h, double l, double c, DateTime t, int seq)
            {
                if (LastBull != null && !BullConsumed && (CandidateHigh == null || h >= CandidateHigh.Price))
                    CandidateHigh = new Swing { Price = h, Time = t, Seq = seq };
                if (LastBear != null && !BearConsumed && (CandidateLow == null || l <= CandidateLow.Price))
                    CandidateLow = new Swing { Price = l, Time = t, Seq = seq };
                if (c < o)
                {
                    if (LastBull != null && !BullConsumed && c < LastBullLow)
                    { High = CandidateHigh; BullConsumed = true; }
                    LastBear = new Swing { Price = l, Time = t, Seq = seq };
                    CandidateLow = LastBear;
                    LastBearHigh = h; BearConsumed = false;
                }
                else if (c > o)
                {
                    if (LastBear != null && !BearConsumed && c > LastBearHigh)
                    { Low = CandidateLow; BearConsumed = true; }
                    LastBull = new Swing { Price = h, Time = t, Seq = seq };
                    CandidateHigh = LastBull;
                    LastBullLow = l; BullConsumed = false;
                }
            }
        }

        protected override void OnStart()
        {
            if (string.IsNullOrWhiteSpace(BotLabel) || string.IsNullOrWhiteSpace(CurrentStorageKey) ||
                (EnableTrailing && TrailGapPips <= 0) ||
                StarEmaPeriod < 2 || FiboIntervalMinutes < 15 || !ParseSessions())
            {
                Print("Parametres invalides : verifier label, distance de suivi et fenetres de session (HH:mm, 00:00-23:59).");
                Stop();
                return;
            }
            if (!Persist && EnableOrders && !RawOnly) { Print("Activer Conserver etat local pour trader."); Stop(); return; }
            if (RawOnly && Owned().Length > 0) { Print("Une position du cBot existe : desactiver Scan OB uniquement pour maintenir la gestion."); Stop(); return; }
            if (ShowDashboard) BuildDashboard();
            Positions.Closed += OnPositionClosed;
            if (!RawOnly) m1 = Bars.TimeFrame == TimeFrame.Minute ? Bars : MarketData.GetBars(TimeFrame.Minute, SymbolName);
            if (!RawOnly || RawM5) m5 = Bars.TimeFrame == TimeFrame.Minute5 ? Bars : MarketData.GetBars(TimeFrame.Minute5, SymbolName);
            if (!RawOnly || RawM15) m15 = Bars.TimeFrame == TimeFrame.Minute15 ? Bars : MarketData.GetBars(TimeFrame.Minute15, SymbolName);
            if (!RawOnly) h1 = Bars.TimeFrame == TimeFrame.Hour ? Bars : MarketData.GetBars(TimeFrame.Hour, SymbolName);
            liveFrom = Server.Time;
            Print("[OrderBlockMax] Demarrage sur " + SymbolName + " (" + ActiveBrokerProfile + ") : objectif " +
                (EnableDailyTarget ? DailyTargetPct + "%/jour" : "OFF") +
                " | Fibo " + FiboIntervalMinutes + "m | label " + BotLabel + " | etoiles " + AllowedStarsText() + " | " + FilterText() +
                " | " + SpreadFilterText() +
                " | dimensionnement risque " + RiskPct + "% (lot plancher " + Num(FloorLots) + ")" +
                " | suivi " + (EnableTrailing ? "ON (gap " + TrailGapPips + " pips, armement " + (TrailArmAtBreakeven ? "BE+frais" : "des l'ouverture") + ")" : "OFF") +
                " | sessions " + SessionText() +
                " | SL swing M1 + spread x" + Num(SlSpreadMultiplier) + " | budget OB " + ObLossPct + "%" +
                " | autorisation " + (EntryGate() ?? "OK"));
            Pulse();
        }

        private void Trace(string message) { if (DebugLog) Print("[OrderBlockMax] " + message); }
        private void Audit(string message) { if (AuditLog && !DebugLog && !replaying) Print("[OrderBlockMax AUDIT] " + message); }

        private void Fail(string message)
        {
            blocked = true; error = message; Print("[OrderBlockMax] " + message);
            Chart.DrawStaticText(prefix + "status", "OrderBlockMax - BLOQUE\n" + message,
                VerticalAlignment.Top, HorizontalAlignment.Right, Color.Red);
        }

        private static int After(Bars b, DateTime t)
        {
            int l = 0, r = b.Count;
            while (l < r) { int m = l + (r - l) / 2; if (b.OpenTimes[m] <= t) l = m + 1; else r = m; }
            return l;
        }

        private static void LoadCount(Bars b, int n)
        { for (int k = 0; k < 150 && b.Count < n; k++) if (b.LoadMoreHistory() <= 0) break; }

        private static void LoadUntil(Bars b, DateTime t)
        { for (int k = 0; k < 150 && b.Count > 0 && b.OpenTimes[0] > t; k++) if (b.LoadMoreHistory() <= 0) break; }

        private static DateTime Closed(Bars b, int i, int minutes) { return b.OpenTimes[i].AddMinutes(minutes); }

        private static bool Has(Bars b, DateTime t)
        { int i = After(b, t) - 1; return i >= 0 && b.OpenTimes[i] == t; }

        private bool Setup()
        {
            if (m1.Count < 2 || m5.Count < 3 || m15.Count < 3 || (h1 != null && h1.Count < 2)) return false;
            if (Persist)
            {
                string saved = LocalStorage.GetString(CurrentStorageKey, LocalStorageScope.Instance);
                if (!string.IsNullOrEmpty(saved))
                {
                    using (var rd = new StringReader(saved)) s = (State)serializer.Deserialize(rd);
                    if (s.Version != 86 || s.Symbol != SymbolName || s.AccountId != Account.Number.ToString() || s.Label != BotLabel || s.Last1 >= Server.Time)
                    { Fail("Etat incompatible : ne pas le remplacer automatiquement."); return false; }
                    LoadUntil(m1, s.Last1); LoadUntil(m5, s.Last5.AddMinutes(-180)); LoadUntil(m15, s.Last15.AddMinutes(-30));
                    if (h1 != null) LoadUntil(h1, s.Last1.AddHours(-3));
                    if (!Has(m1, s.Last1) || !Has(m5, s.Last5) || !Has(m15, s.Last15))
                    { Fail("Historique de reprise incomplet. Etat sauvegarde conserve."); return false; }
                    if (s.Trades == null) s.Trades = new List<TradeState>();
                    if (s.Trade != null) { s.Trades.Add(s.Trade); s.Trade = null; }
                    s.Refused = s.Zones.Count(z => !Eligible(z));
                    foreach (var z in s.Zones)
                    {
                        if (!Eligible(z)) Reset(z);
                        DrawSavedRaw(z);
                    }
                    var eligibleIds = new HashSet<string>(s.Zones.Where(z => Eligible(z)).Select(z => Id(z)));
                    foreach (var sig in s.History)
                        if (eligibleIds.Contains("M" + sig.Minutes + "_" + sig.Origin.Ticks)) DrawSignal(sig);
                    if (ShowEma) foreach (var e in s.EmaHistory) DrawEma(e);
                    if (ShowFibo) foreach (var f in s.FiboHistory) DrawFibo(f);
                    return true;
                }
            }
            LoadCount(m1, HistoryM1 + 301);
            int first = Math.Max(1, m1.Count - 1 - HistoryM1);
            DateTime start = m1.OpenTimes[first];
            LoadUntil(m5, start.AddDays(-14));
            LoadUntil(m15, start.AddMinutes(-45));
            if (h1 != null) LoadUntil(h1, start.AddHours(-3));
            int p5 = After(m5, start.AddMinutes(-5).AddTicks(-1)) - 1;
            int p15 = After(m15, start.AddMinutes(-15).AddTicks(-1)) - 1;
            if (p5 < EmaPeriod || p15 < 2)
            { Fail("Historique M5/M15 insuffisant pour initialiser EMA et OB."); return false; }
            s = new State
            {
                Symbol = SymbolName,
                AccountId = Account.Number.ToString(),
                Label = BotLabel,
                Anchor = liveFrom,
                Start = start,
                Last1 = m1.OpenTimes[first - 1],
                Last5 = m5.OpenTimes[p5],
                Last15 = m15.OpenTimes[p15]
            };
            long cycle = TimeSpan.FromMinutes(FiboIntervalMinutes).Ticks;
            long n = (long)Math.Floor((start.Ticks - s.Anchor.Ticks) / (double)cycle);
            s.NextFibo = s.Anchor.AddTicks(n * cycle);
            for (int i = Math.Max(0, first - 300); i < first; i++) StepM1(i);
            for (int i = 0; i <= p5; i++) StepM5(i, false);
            return true;
        }

        private bool Save()
        {
            if (!Persist || s == null) return false;
            try
            {
                using (var wr = new StringWriter())
                {
                    serializer.Serialize(wr, s);
                    LocalStorage.SetString(CurrentStorageKey, wr.ToString(), LocalStorageScope.Instance);
                    LocalStorage.Flush(LocalStorageScope.Instance);
                }
                storageError = false; return true;
            }
            catch (Exception ex) { storageError = true; Print("[OrderBlockMax] Sauvegarde impossible: " + ex.Message); return false; }
        }

        protected override void OnTick() { Pulse(); }

        protected override void OnStop()
        {
            Positions.Closed -= OnPositionClosed;
            if (started && !blocked) Save();
        }

        private void Pulse()
        {
            if (busy) return;
            busy = true;
            try
            {
                if (recoveryChecked)
                {
                    try { ManageTrade(); }
                    catch (Exception ex) { LockTrading("Erreur gestion position : " + ex.Message); }
                }
                try { RawCalculate(); }
                catch (Exception ex) { Print("[OrderBlockMax] Erreur dessin brut : " + ex.Message); }
                if (RawOnly || blocked) return;
                if (s != null) RefreshDailyTarget();
                try { RunEngine(); }
                catch (Exception ex) { Fail("Erreur moteur : " + ex.Message); }
                try { RawCalculate(); }
                catch (Exception ex) { Print("[OrderBlockMax] Erreur dessin brut : " + ex.Message); }
            }
            finally { busy = false; try { UpdateDashboard(); } catch (Exception ex) { Trace("Dashboard : " + ex.Message); } }
        }

        private void RunEngine()
        {
            bool firstRender = !started;
            if (!started)
            {
                if (!Setup()) return;
                started = true;
                RecoverTrade();
                RefreshDailyTarget(true);
            }
            int end1 = m1.Count - 2;
            int first1 = After(m1, s.Last1);
            int next5 = After(m5, s.Last5), next15 = After(m15, s.Last15);
            bool changed = false;
            pendingSignal = null;
            for (int i = first1; i <= end1; i++)
            {
                DateTime t = Closed(m1, i, 1);
                if (next5 == m5.Count - 1 && Closed(m5, next5, 5) <= t) break;
                if (next15 == m15.Count - 1 && Closed(m15, next15, 15) <= t) break;
                while (true)
                {
                    DateTime t5 = next5 < m5.Count - 1 ? Closed(m5, next5, 5) : DateTime.MaxValue;
                    DateTime t15 = next15 < m15.Count - 1 ? Closed(m15, next15, 15) : DateTime.MaxValue;
                    DateTime e = t5 <= t15 ? t5 : t15;
                    if (e > t) break;
                    UpdateFibo(e);
                    if (t5 <= t15)
                    {
                        StepM5(next5, true); ProcessOB(m5, next5, 5); s.Last5 = m5.OpenTimes[next5++];
                    }
                    else { ProcessOB(m15, next15, 15); s.Last15 = m15.OpenTimes[next15++]; }
                }
                UpdateFibo(t);
                replaying = firstRender || t <= liveFrom;
                pendingSignal = null;
                ProcessM1(i, t); StepM1(i); s.Last1 = m1.OpenTimes[i]; changed = true;
                if (EffectiveLimit == 1 && s.LastExit != default(DateTime) && m1.OpenTimes[i] < s.LastExit)
                { ResetAllSetups(); pendingSignal = null; }
                else if (EffectiveLimit > 1)
                {
                    foreach (var z in s.Zones)
                        if (openedBeforeExit(z, m1.OpenTimes[i]))
                        {
                            ResetZoneSetup(z);
                            if (pendingSignal != null && pendingSignal.Minutes == z.Minutes && pendingSignal.Origin == z.Origin)
                                pendingSignal = null;
                        }
                }
            }
            if (After(m1, s.Last1) > end1 && s.NextFibo <= Server.Time &&
                After(m5, s.Last5) >= m5.Count - 1 && After(m15, s.Last15) >= m15.Count - 1 &&
                Closed(m1, m1.Count - 1, 1) > Server.Time &&
                Closed(m5, m5.Count - 1, 5) > Server.Time && Closed(m15, m15.Count - 1, 15) > Server.Time)
            { UpdateFibo(Server.Time); changed = true; }
            if (mustResetAfterReplay) { ResetAllSetups(); mustResetAfterReplay = false; pendingSignal = null; changed = true; }
            foreach (var tr in resetAfterReplay) { ResetTradeSetup(tr, Server.Time); changed = true; }
            if (resetAfterReplay.Count > 0) pendingSignal = null;
            resetAfterReplay.Clear();
            if (changed) PruneState();
            bool durable = true;
            if (changed || firstRender) durable = Save();
            if (changed || firstRender) Render(Server.Time);
            if (durable && pendingSignal != null && !firstRender && s.Last1 == m1.OpenTimes[end1]) TryEnter(pendingSignal);
            pendingSignal = null;
        }

        private void UpdateFibo(DateTime until)
        {
            while (s.NextFibo <= until)
            {
                DateTime t = s.NextFibo;
                long intervalTicks = TimeSpan.FromMinutes(FiboIntervalMinutes).Ticks;
                DateTime boundary = new DateTime(t.Ticks - t.Ticks % intervalTicks, t.Kind);
                DateTime from = boundary.AddMinutes(-FiboIntervalMinutes);
                int end = After(m5, boundary.AddMinutes(-5)) - 1;
                double hi = double.NegativeInfinity, lo = double.PositiveInfinity;
                for (int j = end; j >= 0 && m5.OpenTimes[j] >= from; j--)
                {
                    if (j >= m5.Count - 1 || Closed(m5, j, 5) > t) continue;
                    hi = Math.Max(hi, m5.HighPrices[j]); lo = Math.Min(lo, m5.LowPrices[j]);
                }
                s.Fibo = double.IsInfinity(hi) || double.IsInfinity(lo) ? double.NaN : (hi + lo) / 2;
                s.LastFibo = t; s.NextFibo = t.AddMinutes(FiboIntervalMinutes);
                if (!double.IsNaN(s.Fibo))
                {
                    var f = new FiboSegment { From = t, To = s.NextFibo, Value = s.Fibo };
                    s.FiboHistory.Add(f);
                    if (ShowFibo) DrawFibo(f);
                }
                Trace("FIBO (" + FiboIntervalMinutes + "m) " + t.ToString("O") + " = " + s.Fibo);
            }
        }

        private void DrawFibo(FiboSegment f)
        {
            var line = Chart.DrawTrendLine(prefix + "fibo_" + f.From.Ticks, f.From, f.Value, f.To, f.Value, FiboColor, 2);
            line.ExtendToInfinity = false;
        }

        private bool FiboOK(Zone z)
        { return !double.IsNaN(s.Fibo) && (z.Buy ? z.High < s.Fibo : z.Low > s.Fibo); }

        private bool Eligible(Zone z)
        { return z.Stars >= 3 && (!RequireFibo || z.InitialFiboOK) && (!RequireEma || z.Trend); }

        private bool FiboPass(Zone z)
        { return !RequireFibo || FiboOK(z); }

        private int LastClosedH1TrendAt(DateTime atTime)
        {
            if (h1 == null || h1.Count < 2) return 0;
            int idx = After(h1, atTime.AddMinutes(-60)) - 1;
            if (idx < 0 || idx >= h1.Count - 1) return 0;
            if (Closed(h1, idx, 60) > atTime) idx--;
            if (idx < 0) return 0;
            double open = h1.OpenPrices[idx];
            double close = h1.ClosePrices[idx];
            if (close > open) return 1;
            if (close < open) return -1;
            return 0;
        }

        private void SyncCustomEmaUpTo(DateTime atTime)
        {
            if (m5 == null || m5.Count == 0) return;
            int endIdx = After(m5, atTime.AddMinutes(-5)) - 1;
            if (endIdx < 0 || endIdx >= m5.Count - 1) return;
            for (int j = 0; j <= endIdx; j++)
            {
                DateTime openTime = m5.OpenTimes[j];
                if (openTime <= lastCustomEmaBar) continue;
                lastCustomEmaBar = openTime;
                double c = m5.ClosePrices[j];
                if (customEmaCount < StarEmaPeriod)
                {
                    customEmaCount++;
                    customEmaSum += c;
                    if (customEmaCount == StarEmaPeriod)
                        customEma = customEmaSum / StarEmaPeriod;
                }
                else
                {
                    customEma += (2.0 / (StarEmaPeriod + 1)) * (c - customEma);
                }
            }
        }

        private bool TrendStarCondition(Zone z, DateTime atTime)
        {
            if (StarTrendMode == TrendStarSource.Ema200M5)
                return !double.IsNaN(s.Ema) && (z.Buy ? z.High < s.Ema : z.Low > s.Ema);
            if (StarTrendMode == TrendStarSource.EmaCustomM5)
            {
                SyncCustomEmaUpTo(atTime);
                return !double.IsNaN(customEma) && (z.Buy ? z.High < customEma : z.Low > customEma);
            }
            int h1Trend = LastClosedH1TrendAt(atTime);
            return z.Buy ? h1Trend > 0 : h1Trend < 0;
        }

        private int ComputeZoneStars(Zone z, bool hasImbalance, DateTime atTime)
        {
            int stars = 0;
            if (StarImbalance && hasImbalance) stars++;
            if (StarFibo && z.InitialFiboOK) stars++;
            if (TrendStarCondition(z, atTime)) stars++;
            if (StarVirginity && z.Virgin) stars++;
            if (StarLiquidity && z.Liquidity) stars++;
            return stars;
        }

        private bool H1CandlePass(bool isBuy, DateTime atTime)
        {
            if (!RequireH1Candle) return true;
            int trend = LastClosedH1TrendAt(atTime);
            if (trend == 0) return AllowNeutralH1;
            return isBuy ? trend > 0 : trend < 0;
        }

        private string H1StatusText(DateTime atTime)
        {
            if (!RequireH1Candle) return "H1 OFF";
            int trend = LastClosedH1TrendAt(atTime);
            if (trend > 0) return "H1 BUY";
            if (trend < 0) return "H1 SELL";
            return AllowNeutralH1 ? "H1 DOJI (OK)" : "H1 DOJI";
        }

        private string RefusalReason(Zone z)
        {
            bool f = RequireFibo && !z.InitialFiboOK, e = RequireEma && !z.Trend;
            return f && e ? "REFUS FIBO + EMA" : f ? "REFUS FIBO" : e ? "REFUS EMA" : "REFUS < 3 ETOILES";
        }

        private string FilterText()
        {
            return "Filtres : Fibo " + (RequireFibo ? "ON" : "OFF") + " | EMA200 " + (RequireEma ? "ON" : "OFF") +
                " | Bougie H1 " + (RequireH1Candle ? "ON" : "OFF") + " | EtoileTendance " + StarTrendMode;
        }

        private void StepM1(int i)
        {
            s.Sequence1++;
            s.M1.Step(m1.OpenPrices[i], m1.HighPrices[i], m1.LowPrices[i], m1.ClosePrices[i], m1.OpenTimes[i], s.Sequence1);
        }

        private void StepM5(int i, bool draw)
        {
            double c = m5.ClosePrices[i], h = m5.HighPrices[i], l = m5.LowPrices[i];
            DateTime t = m5.OpenTimes[i];
            s.Sweeps.Add(new Sweep
            {
                Time = t,
                LowTaken = s.M5.Low != null && l < s.M5.Low.Price,
                HighTaken = s.M5.High != null && h > s.M5.High.Price
            });
            s.Sweeps.RemoveAll(x => x.Time < t.AddHours(-2));
            s.M5.Step(m5.OpenPrices[i], h, l, c, t, 0);
            double previous = s.Ema;
            if (s.EmaCount < EmaPeriod)
            {
                s.EmaCount++; s.EmaSum += c;
                if (s.EmaCount == EmaPeriod) s.Ema = s.EmaSum / EmaPeriod;
            }
            else s.Ema += (2.0 / (EmaPeriod + 1)) * (c - s.Ema);
            if (draw && !double.IsNaN(previous) && i > 0)
            {
                var e = new EmaSegment { From = Closed(m5, i - 1, 5), To = t.AddMinutes(5), First = previous, Last = s.Ema };
                s.EmaHistory.Add(e);
                if (ShowEma) DrawEma(e);
                if (s.EmaHistory.Count > 3000)
                {
                    Chart.RemoveObject(prefix + "ema_" + s.EmaHistory[0].To.Ticks);
                    s.EmaHistory.RemoveAt(0);
                }
            }
        }

        private void DrawEma(EmaSegment e)
        {
            Chart.DrawTrendLine(prefix + "ema_" + e.To.Ticks, e.From, e.First, e.To, e.Last, EmaColor, 2).ExtendToInfinity = false;
        }

        private static Zone DetectPattern(Bars b, int i, int minutes)
        {
            if (i < 2 || i >= b.Count - 1) return null;
            int b1 = i - 2;
            double low = b.LowPrices[b1], high = b.HighPrices[b1];
            bool buy = b.ClosePrices[b1] < b.OpenPrices[b1] && high < b.LowPrices[i];
            bool sell = b.ClosePrices[b1] > b.OpenPrices[b1] && low > b.HighPrices[i];
            if (!buy && !sell) return null;
            return new Zone
            {
                Minutes = minutes, Buy = buy, Low = low, High = high,
                Origin = b.OpenTimes[b1], GapStart = b.OpenTimes[i - 1], B3Start = b.OpenTimes[i],
                B2Low = b.LowPrices[i - 1], B3Low = b.LowPrices[i], Formed = Closed(b, i, minutes),
                GapLow = buy ? high : b.HighPrices[i], GapHigh = buy ? b.LowPrices[i] : low
            };
        }

        private void RawCalculate()
        {
            if (rawBusy) return;
            rawBusy = true;
            try
            {
                if (RawM5) RawScan(m5, 5, ref rawFirst5, ref rawLast5, ref rawBuy5, ref rawSell5);
                if (RawM15) RawScan(m15, 15, ref rawFirst15, ref rawLast15, ref rawBuy15, ref rawSell15);
                if (RawOnly)
                    Chart.DrawStaticText(prefix + "status", "OrderBlockMax (" + SymbolName + ") - SCAN BRUT\n" +
                        "M5 BUY " + rawBuy5 + " / SELL " + rawSell5 + " | M15 BUY " + rawBuy15 + " / SELL " + rawSell15,
                        VerticalAlignment.Top, HorizontalAlignment.Right, Color.Gray);
            }
            finally { rawBusy = false; }
        }

        private void RawScan(Bars b, int minutes, ref DateTime first, ref DateTime last, ref int buys, ref int sells)
        {
            int end = b.Count - 2;
            if (end < 2) return;
            int olderEnd = first == DateTime.MaxValue ? -1 : Math.Min(end, After(b, first.AddTicks(-1)) - 1);
            int newerStart = last == DateTime.MinValue ? 2 : Math.Max(2, After(b, last));
            for (int i = 2; i <= olderEnd; i++) ScanOne(b, i, minutes, ref buys, ref sells);
            for (int i = Math.Max(newerStart, olderEnd + 1); i <= end; i++) ScanOne(b, i, minutes, ref buys, ref sells);
            first = b.OpenTimes[2]; last = b.OpenTimes[end];
        }

        private void ScanOne(Bars b, int i, int minutes, ref int buys, ref int sells)
        {
            Zone z = DetectPattern(b, i, minutes);
            if (z == null) return;
            if (z.Buy) buys++; else sells++;
            DrawSavedRaw(z);
        }

        private void DrawSavedRaw(Zone z)
        {
            if (z.Minutes == 5 ? !RawM5 : !RawM15) return;
            string id = prefix + "RAW_" + Id(z);
            DateTime end = z.B3Start.AddMinutes((double)z.Minutes * Extension);
            Color color = z.Buy ? Color.Green : Color.Red;
            var rectangle = Chart.DrawRectangle(id, z.Origin, z.High, end, z.Low, Color.FromArgb(65, color));
            rectangle.IsFilled = true;
            if (ShowGap)
            {
                var imbalance = Chart.DrawRectangle(id + "_FVG", z.GapStart, z.GapHigh, end, z.GapLow, Color.FromArgb(65, Color.Orange));
                imbalance.IsFilled = true;
            }
            if (RawLabels)
            {
                Chart.DrawText(id + "_B1", "B1", z.Origin, z.Low, color);
                Chart.DrawText(id + "_B2", "B2", z.GapStart, z.B2Low, color);
                Chart.DrawText(id + "_B3", "B3", z.B3Start, z.B3Low, color);
            }
        }

        private void ProcessOB(Bars b, int i, int minutes)
        {
            DateTime t = Closed(b, i, minutes);
            double c = b.ClosePrices[i];
            foreach (var z in s.Zones)
            {
                if (z.Broken || z.Minutes != minutes) continue;
                if (z.Buy ? c < z.Low : c > z.High)
                { z.Broken = true; z.BrokenAt = t; z.Touching = false; z.Waiting = false; s.Broken++; Trace("CASSE " + Id(z)); }
            }
            if (i < 2 || t < s.Start) return;
            Zone znew = DetectPattern(b, i, minutes);
            if (znew == null) return;
            s.Motifs++;
            int b1 = i - 2;
            bool buy = znew.Buy;
            znew.InitialFibo = s.Fibo; znew.InitialEma = s.Ema;
            znew.InitialFiboOK = FiboOK(znew);
            znew.Trend = !double.IsNaN(s.Ema) && (buy ? znew.High < s.Ema : znew.Low > s.Ema);
            DateTime limit1 = b.OpenTimes[b1].AddMinutes(minutes);
            DateTime begin2 = b.OpenTimes[i - 1], limit2 = begin2.AddMinutes(minutes);
            foreach (var sw in s.Sweeps)
                if (((sw.Time >= znew.Origin && sw.Time < limit1) || (sw.Time >= begin2 && sw.Time < limit2)) &&
                    (buy ? sw.LowTaken : sw.HighTaken)) { znew.Liquidity = true; break; }
            bool hasImbalance = buy ? znew.High < b.LowPrices[i] : znew.Low > b.HighPrices[i];
            znew.Stars = ComputeZoneStars(znew, hasImbalance, t);
            if (!Eligible(znew))
            {
                s.Refused++;
                Trace(RefusalReason(znew) + " " + Id(znew));
            }
            s.Zones.Add(znew); DrawSavedRaw(znew); Trace("OB " + Id(znew) + " " + znew.Stars + " etoiles");
        }

        private static string Id(Zone z) { return "M" + z.Minutes + "_" + z.Origin.Ticks; }
        private static void Reset(Zone z) { z.Waiting = false; z.Level = 0; z.LevelSeq = 0; z.LevelTime = default(DateTime); }

        private void ProcessM1(int i, DateTime t)
        {
            DateTime opened = m1.OpenTimes[i];
            double o = m1.OpenPrices[i], h = m1.HighPrices[i], l = m1.LowPrices[i], c = m1.ClosePrices[i];
            int seq = s.Sequence1 + 1;
            var candidates = new List<Zone>();
            foreach (var z in s.Zones)
            {
                if (z.Broken || opened < z.Formed) continue;
                bool touch = l <= z.High && h >= z.Low;
                bool reject = z.Buy ? c > z.High : c < z.Low;
                if (z.Waiting && seq - z.LevelSeq > MaxChoch)
                {
                    Reset(z); s.Expired++; Trace("EXPIRE " + Id(z));
                    if (z.Touching) z.DiscardTouch = true;
                }
                if (z.DiscardTouch)
                {
                    if (reject) { z.Touching = false; z.Virgin = false; z.DiscardTouch = false; }
                    continue;
                }
                if (touch && !z.Touching)
                { z.Touching = true; s.Retests++; Trace("RETEST " + Id(z)); }
                if (z.Touching && reject)
                {
                    z.Touching = false; z.Virgin = false; s.Rejections++;
                    if (Eligible(z) && !z.Waiting)
                    {
                        Swing p = z.Buy ? s.M1.High : s.M1.Low;
                        if (p != null && seq - p.Seq >= 1 && seq - p.Seq <= MaxChoch)
                        { z.Waiting = true; z.Level = p.Price; z.LevelSeq = p.Seq; z.LevelTime = p.Time; Trace("CHOCH fixe " + Id(z) + " " + p.Price); }
                        else { s.NoStructure++; Trace("SANS STRUCTURE " + Id(z)); }
                    }
                }
                if (!Eligible(z) || !z.Waiting || z.Touching || !reject) continue;
                bool cross = z.Buy ? o <= z.Level && c > z.Level : o >= z.Level && c < z.Level;
                if (!cross) continue;
                if (FiboPass(z) && H1CandlePass(z.Buy, t)) candidates.Add(z);
                else { s.SuspendedCross++; Reset(z); }
            }
            if (candidates.Count == 0) return;
            candidates.Sort((a, b) =>
            {
                int x = a.Minutes.CompareTo(b.Minutes); if (x != 0) return x;
                x = b.Stars.CompareTo(a.Stars); return x != 0 ? x : a.Origin.CompareTo(b.Origin);
            });
            Zone winner = candidates.Find(z => StarsAllowed(z.Stars));
            if (winner == null)
            {
                foreach (var z in candidates) Reset(z);
                if (!replaying) Status("Signal filtre : etoiles non autorisees");
                return;
            }
            double offset = Math.Max(Symbol.TickSize * 5, (h - l) * 0.20);
            var sig = new Signal
            {
                Open = opened, Closed = t, Pivot = winner.LevelTime, Level = winner.Level,
                Y = winner.Buy ? l - offset : h + offset, Buy = winner.Buy, Minutes = winner.Minutes,
                Stars = winner.Stars, Origin = winner.Origin, Historical = replaying,
                StopSwing = replaying ? null : (winner.Buy ? s.M1.Low : s.M1.High)
            };
            s.History.Add(sig); s.Signals++; DrawSignal(sig);
            if (!replaying) pendingSignal = sig;
            Trace((replaying ? "HIST " : "SIGNAL ") + (sig.Buy ? "BUY " : "SELL ") + Id(winner) + " " + t.ToString("O"));
            Audit("SIGNAL RETENU " + Id(winner) + " | swing SL=" + SwingPrice(sig.StopSwing) + " | pivot=" + sig.Pivot.ToString("O"));
            foreach (var z in candidates) { Reset(z); }
        }

        private string SwingPrice(Swing p) { return p == null ? "ND" : Price(p.Price); }

        private void DrawSignal(Signal x)
        {
            if (x.Minutes == 5 ? !RawM5 : !RawM15) return;
            string id = prefix + "S_" + x.Closed.Ticks;
            Color color = x.Buy ? Color.LimeGreen : Color.Red;
            Chart.DrawIcon(id + "a", x.Buy ? ChartIconType.UpArrow : ChartIconType.DownArrow, x.Open, x.Y, color);
            Chart.DrawText(id + "txt", (x.Historical ? "HIST " : "") + (x.Buy ? "BUY " : "SELL ") + "M" + x.Minutes + " " + new string('★', x.Stars) + "" + (EnableTrailing ? " SUIVI " + TrailGapPips + "p" : ""), x.Open, x.Y, color);
            if (ShowChoch) Chart.DrawTrendLine(id + "ch", x.Pivot, x.Level, x.Closed, x.Level, ChochColor, 2).ExtendToInfinity = false;
        }

        private void Render(DateTime now)
        {
            int active = 0, suspended = 0, waiting = 0;
            foreach (var z in s.Zones)
            {
                string id = prefix + Id(z);
                bool ok = FiboPass(z) && H1CandlePass(z.Buy, now);
                if (!z.Broken && Eligible(z)) { if (ok) active++; else suspended++; if (z.Waiting) waiting++; }
                if (z.Minutes == 5 ? !RawM5 : !RawM15) continue;
                Color col = z.Broken || !Eligible(z) ? Color.Gray : !ok ? FiboColor : z.Buy ? Color.Green : Color.Red;
                string state = z.Broken ? "CASSE" : !Eligible(z) ? RefusalReason(z) : !ok ? "SUSPENDU" : z.Waiting ? "CHOCH" : z.Touching ? "RETEST" : "ACTIF";
                double offset = Math.Max(Symbol.TickSize * 10, (z.High - z.Low) * 0.20);
                if (ShowQualification)
                {
                    string checks = " I+ F" + (z.InitialFiboOK ? "+" : "-") + " E" + (z.Trend ? "+" : "-") + " Vi+ L" + (z.Liquidity ? "+" : "-");
                    Chart.DrawText(id + "text", "M" + z.Minutes + " " + (z.Buy ? "BUY " : "SELL ") + new string('★', z.Stars) + checks + " | " + (z.Virgin ? "VIERGE" : "NON VIERGE") + " | " + state, z.Origin, z.Buy ? z.High + offset : z.Low - offset, col);
                }
                else Chart.RemoveObject(id + "text");
                if (ShowChoch && !z.Broken && z.Waiting && Eligible(z))
                {
                    Chart.DrawTrendLine(id + "ch", z.LevelTime, z.Level, now.AddMinutes(1), z.Level, ChochColor, 2).ExtendToInfinity = false;
                    Chart.DrawText(id + "cht", "CHoCH M1 (" + (s.Sequence1 + 1 - z.LevelSeq) + "/15)", now, z.Level, ChochColor);
                }
                else { Chart.RemoveObject(id + "ch"); Chart.RemoveObject(id + "cht"); }
            }
            Chart.DrawStaticText(prefix + "status", "OB Stars CHoCH | OrderBlockMax (" + SymbolName + ")\n" +
                "Actifs " + active + " | Suspendus " + suspended + " | Casses " + s.Broken + " | CHoCH " + waiting + "\n" +
                "Motifs evalues " + s.Motifs + " | Refus " + s.Refused + " | Retests " + s.Retests + " | Rejets " + s.Rejections + "\n" +
                "Signaux " + s.Signals + " | Expires " + s.Expired + " | Sans structure " + s.NoStructure + "\n" +
                FilterText() + " | " + H1StatusText(now) + "\n" +
                "Fibo (" + FiboIntervalMinutes + "m) " + s.Fibo.ToString("F" + Symbol.Digits) + " | prochain " + s.NextFibo.ToString("HH:mm:ss") + " UTC\n" +
                "Qualification depuis " + s.Start.ToString("yyyy-MM-dd HH:mm") + " UTC (avant : scan seul)" +
                (storageError ? "\nATTENTION : sauvegarde en echec" : ""),
                VerticalAlignment.Top, HorizontalAlignment.Right, Color.Gray);
        }

        private bool StarsAllowed(int stars)
        {
            return (stars == 3 && Trade3Stars) || (stars == 4 && Trade4Stars) || (stars == 5 && Trade5Stars);
        }

        private string AllowedStarsText()
        {
            var values = new List<string>();
            if (Trade3Stars) values.Add("3");
            if (Trade4Stars) values.Add("4");
            if (Trade5Stars) values.Add("5");
            return values.Count == 0 ? "AUCUNE (entrees bloquees)" : string.Join(" / ", values);
        }

        private double EffectiveCommissionPerLot()
        {
            switch (ActiveBrokerProfile)
            {
                case BrokerProfile.StandardNoCommission:
                    return 0.0;
                case BrokerProfile.PepperstoneRazor:
                    return CommissionPerLot > 0 ? CommissionPerLot : 7.0;
                case BrokerProfile.ICMarketsRaw:
                    return CommissionPerLot > 0 ? CommissionPerLot : 7.0;
                default:
                    return Math.Max(0.0, CommissionPerLot);
            }
        }

        private double EstimatedTradeReserve(double units)
        {
            double lots = Symbol.VolumeInUnitsToQuantity(units);
            return FeeReserve + Math.Max(0.0, lots * EffectiveCommissionPerLot());
        }

        private string SpreadFilterText()
        {
            double spreadPips = Symbol.PipSize > 0 ? SpreadPrice / Symbol.PipSize : 0;
            return "Spread actuel " + Price(SpreadPrice) + " (" + Num(spreadPips) + " pips) | Max prix " +
                (MaxSpreadPrice > 0 ? Price(MaxSpreadPrice) : "OFF") + " / Max pips " + (MaxSpreadPips > 0 ? Num(MaxSpreadPips) : "OFF");
        }

        private bool SpreadExceeded(out string reason)
        {
            reason = null;
            if (SpreadPrice < 0 || double.IsNaN(SpreadPrice)) { reason = "spread negatif/invalide"; return true; }
            if (MaxSpreadPrice > 0 && SpreadPrice > MaxSpreadPrice)
            { reason = "spread prix " + Price(SpreadPrice) + " > " + Price(MaxSpreadPrice); return true; }
            if (MaxSpreadPips > 0 && Symbol.PipSize > 0)
            {
                double pips = SpreadPrice / Symbol.PipSize;
                if (pips > MaxSpreadPips)
                { reason = "spread pips " + pips.ToString("F1") + " > " + MaxSpreadPips.ToString("F1"); return true; }
            }
            return false;
        }

        private double ReferenceMargin(double units, double price)
        {
            if (units <= 0 || price <= 0 || Symbol.PipSize <= 0 || Symbol.PipValue <= 0 || ReferenceLeverage <= 0)
                return double.NaN;
            return units * Symbol.PipValue * price / Symbol.PipSize / ReferenceLeverage;
        }

        private double Cash(double capital, double pct) { return capital * pct / 100.0; }
        private double SpreadPrice { get { return Symbol.Ask - Symbol.Bid; } }

        private double UnitsForRisk(double slPips, double money)
        {
            if (slPips <= 0 || Symbol.PipValue <= 0 || money <= 0) return 0;
            return Symbol.NormalizeVolumeInUnits(money / (slPips * Symbol.PipValue), RoundingMode.Down);
        }

        private TimeSpan session1Start, session1End, session2Start, session2End;

        private bool ParseSessions()
        {
            if (!TimeSpan.TryParse(Session1Start, out session1Start) || !TimeSpan.TryParse(Session1End, out session1End) ||
                !TimeSpan.TryParse(Session2Start, out session2Start) || !TimeSpan.TryParse(Session2End, out session2End))
                return false;
            TimeSpan max = TimeSpan.FromHours(24);
            return session1Start >= TimeSpan.Zero && session1Start < max && session1End > TimeSpan.Zero && session1End <= max &&
                session2Start >= TimeSpan.Zero && session2Start < max && session2End > TimeSpan.Zero && session2End <= max;
        }

        private static bool InWindow(TimeSpan t, TimeSpan start, TimeSpan end)
        { return start <= end ? t >= start && t < end : t >= start || t < end; }

        private bool InTradingSession(DateTime t)
        {
            if (!EnableSessions) return true;
            if (BlockRollover)
            {
                TimeSpan tod = t.TimeOfDay;
                if (tod >= new TimeSpan(21, 55, 0) && tod < new TimeSpan(22, 15, 0)) return false;
            }
            return InWindow(t.TimeOfDay, session1Start, session1End) || InWindow(t.TimeOfDay, session2Start, session2End);
        }

        private string SessionText()
        {
            return EnableSessions ? Session1Start + "-" + Session1End + " / " + Session2Start + "-" + Session2End + " UTC" + (BlockRollover ? " (rollover bloque)" : "") : "OFF";
        }

        private void PruneState()
        {
            var openKeys = new HashSet<string>(s.Trades.Select(tr => "M" + tr.Minutes + "_" + tr.Origin.Ticks));
            DateTime cutoff = Server.Time.AddDays(-2);
            var kept = new List<Zone>();
            foreach (var z in s.Zones)
            {
                string id = Id(z);
                if (!openKeys.Contains(id) && (z.Broken || z.Formed < cutoff))
                {
                    bool draw = z.Minutes == 5 ? RawM5 : RawM15;
                    string rawId = prefix + "RAW_" + id;
                    Chart.RemoveObject(rawId);
                    Chart.RemoveObject(rawId + "_FVG");
                    Chart.RemoveObject(rawId + "_B1");
                    Chart.RemoveObject(rawId + "_B2");
                    Chart.RemoveObject(rawId + "_B3");
                    if (draw)
                    {
                        Chart.RemoveObject(prefix + id + "text");
                        Chart.RemoveObject(prefix + id + "ch");
                        Chart.RemoveObject(prefix + id + "cht");
                    }
                    continue;
                }
                kept.Add(z);
            }
            s.Zones = kept;
            if (s.History.Count > 500) s.History.RemoveRange(0, s.History.Count - 500);
            if (s.FiboHistory.Count > 500)
            {
                for (int i = 0; i < s.FiboHistory.Count - 500; i++)
                    Chart.RemoveObject(prefix + "fibo_" + s.FiboHistory[i].From.Ticks);
                s.FiboHistory.RemoveRange(0, s.FiboHistory.Count - 500);
            }
            if (s.EmaHistory.Count > 3000)
            {
                for (int i = 0; i < s.EmaHistory.Count - 3000; i++)
                    Chart.RemoveObject(prefix + "ema_" + s.EmaHistory[i].To.Ticks);
                s.EmaHistory.RemoveRange(0, s.EmaHistory.Count - 3000);
            }
        }

        private double MinPriceDistance(double value, double price)
        {
            return Symbol.MinDistanceType == SymbolMinDistanceType.Pips ? value * Symbol.PipSize : value * price / 100.0;
        }

        private double FloorTick(double price) { return Math.Round(Math.Floor(price / Symbol.TickSize + 1e-8) * Symbol.TickSize, Symbol.Digits); }
        private double CeilTick(double price) { return Math.Round(Math.Ceiling(price / Symbol.TickSize - 1e-8) * Symbol.TickSize, Symbol.Digits); }
        private int EffectiveLimit { get { return Account.AccountType == cAlgo.API.Internals.AccountType.Netted ? 1 : MaxPositions; } }
        private Position[] Owned() { return Positions.FindAll(BotLabel, SymbolName); }
        private void Status(string x) { tradeStatus = x; Print("[OrderBlockMax] " + x); }
        private void LockTrading(string x) { tradingFault = true; Status("BLOQUE : " + x); }

        private void ResetAllSetups()
        {
            foreach (var z in s.Zones)
            {
                if (z.Touching) z.DiscardTouch = true;
                Reset(z);
            }
        }

        private static bool openedBeforeExit(Zone z, DateTime opened)
        { return z.LastTradeExit != default(DateTime) && opened < z.LastTradeExit; }

        private static void ResetZoneSetup(Zone z)
        { if (z.Touching) z.DiscardTouch = true; Reset(z); }

        private void ResetTradeSetup(TradeState tr, DateTime exit)
        {
            var z = s.Zones.Find(x => x.Minutes == tr.Minutes && x.Origin == tr.Origin);
            if (z != null) { z.LastTradeExit = exit; ResetZoneSetup(z); }
        }

        private static bool Matches(TradeState tr, Position p)
        {
            return (tr.PositionId == 0 || p.Id == tr.PositionId) && p.Comment == tr.Comment &&
                p.TradeType == (tr.Buy ? TradeType.Buy : TradeType.Sell);
        }

        private Zone TradeZone(TradeState tr) { return s.Zones.Find(z => z.Minutes == tr.Minutes && z.Origin == tr.Origin); }

        private bool EnsureObBudget(TradeState tr)
        {
            var z = TradeZone(tr);
            if (z == null) { LockTrading("OB d'origine absent pour le budget"); return false; }
            if (z.RiskCapital <= 0) { z.RiskCapital = tr.Capital; z.LossBudget = tr.ObBudget; }
            if (z.LossBudget <= 0 || Math.Abs(z.LossBudget - tr.ObBudget) > 1e-6)
            { LockTrading("Budget OB incoherent"); return false; }
            return true;
        }

        private bool AccountObClose(TradeState tr, double net)
        {
            if (!EnsureObBudget(tr)) return false;
            var z = TradeZone(tr);
            z.CumulativeLoss += Math.Max(0, -net);
            Status("BUDGET OB " + Id(z) + " | pertes=" + Num(z.CumulativeLoss) + " / " + Num(z.LossBudget) + " | net trade=" + Num(net));
            return true;
        }

        private bool PlanStructuralStopPrice(Signal sig, double entry, out double stop, out double pips)
        {
            stop = pips = 0;
            var sw = sig.StopSwing;
            if (sw == null || sw.Time >= sig.Open || sw.Price <= 0 || double.IsNaN(sw.Price) || double.IsInfinity(sw.Price))
            { Status("Signal refuse : aucun swing M1 confirme avant cassure"); return false; }
            double spread = SpreadPrice, dir = sig.Buy ? 1 : -1;
            if (spread < 0 || double.IsNaN(spread) || double.IsInfinity(spread)) return false;
            double raw = sw.Price - dir * spread * SlSpreadMultiplier;
            stop = sig.Buy ? FloorTick(raw) : CeilTick(raw);
            double dist = dir * (entry - stop), exit = sig.Buy ? Symbol.Bid : Symbol.Ask;
            if (stop <= 0 || dist <= 0 || dir * (exit - stop) < Math.Max(Symbol.TickSize, MinPriceDistance(Symbol.MinStopLossDistance, exit)))
            { Status("Signal refuse : SL swing du mauvais cote / trop proche du courtier"); return false; }
            pips = Math.Ceiling(dist / Symbol.TickSize - 1e-8) * Symbol.TickSize / Symbol.PipSize;
            return true;
        }

        private bool RiskPlanOk(Zone z, double cap, double units, double reserve, double pips,
            out double initialRisk, out double budget)
        {
            initialRisk = pips * units * Symbol.PipValue + reserve;
            budget = z.RiskCapital > 0 ? z.LossBudget : Cash(cap, ObLossPct);
            if (initialRisk <= 0 || double.IsNaN(initialRisk) || double.IsInfinity(initialRisk) || initialRisk > Cash(cap, RiskPct) + 1e-6)
            { Status("Signal refuse : risque swing " + Num(initialRisk) + " > plafond " + Num(Cash(cap, RiskPct))); return false; }
            if (budget <= 0 || z.CumulativeLoss + initialRisk > budget + 1e-6)
            { Status("Signal refuse : budget OB " + Id(z) + " | pertes=" + Num(z.CumulativeLoss) + " + risque=" + Num(initialRisk) + " > " + Num(budget)); return false; }
            return true;
        }

        private bool ValidateInitialProtection(TradeState tr, Position p)
        {
            if (!EnsureObBudget(tr) || !p.StopLoss.HasValue || p.VolumeInUnits != tr.Units) return false;
            double dir = tr.Buy ? 1 : -1, pp = p.VolumeInUnits * Symbol.PipValue;
            double actual = p.StopLoss.Value, quote = tr.Buy ? Symbol.Bid : Symbol.Ask;
            double costs = Math.Max(tr.Reserve, Math.Max(0, p.GrossProfit - p.NetProfit));
            double actualRisk = dir * (p.EntryPrice - actual) / Symbol.PipSize * pp + costs;
            if (actualRisk <= 0 || actualRisk > tr.Risk + 1e-6 || tr.ObPriorLoss + actualRisk > tr.ObBudget + 1e-6) return false;
            if (dir * (actual - tr.StructuralStop) < -ConfirmationTolerance())
            {
                if (dir * (quote - tr.StructuralStop) < Math.Max(Symbol.TickSize, MinPriceDistance(Symbol.MinStopLossDistance, quote))) return false;
                var result = ModifyPosition(p, tr.StructuralStop, p.TakeProfit, ProtectionType.Absolute);
                var live = Owned().FirstOrDefault(x => x.Id == p.Id);
                if (!result.IsSuccessful || live == null || !live.StopLoss.HasValue) return false;
                actual = live.StopLoss.Value;
            }
            if (Math.Abs(actual - tr.StructuralStop) > ConfirmationTolerance()) return false;
            actualRisk = dir * (p.EntryPrice - actual) / Symbol.PipSize * pp + costs;
            if (actualRisk <= 0 || actualRisk > tr.Risk + 1e-6 || tr.ObPriorLoss + actualRisk > tr.ObBudget + 1e-6) return false;
            tr.InitialRisk = actualRisk; tr.BestStop = actual; tr.EntryProtectionValidated = true;
            Status("SL INITIAL #" + p.Id + " | swing+marge=" + Price(tr.StructuralStop) + " | SL serveur=" + Price(actual) + " | R reel=" + Num(tr.InitialRisk) + " | budget OB disponible avant cette entree=" + Num(tr.ObBudget - tr.ObPriorLoss));
            return Save();
        }

        private void RecoverTrade()
        {
            recoveryChecked = true;
            var owned = Owned();
            foreach (var tr in s.Trades.ToArray())
            {
                var matches = owned.Where(p => Matches(tr, p)).ToArray();
                if (matches.Length > 1) { LockTrading("Plusieurs positions pour une intention; intervention manuelle."); continue; }
                if (matches.Length == 0)
                {
                    try
                    {
                        var closed = History.FindAll(BotLabel, SymbolName).Where(h => tr.PositionId != 0 && h.PositionId == tr.PositionId).ToArray();
                        if (closed.Length == 0) { LockTrading("Reprise : position absente et cloture non verifiable; budget preserve"); continue; }
                        double net = closed.Sum(h => h.NetProfit);
                        if (!AccountObClose(tr, net)) continue;
                        s.Realized += net; if (net > 0) s.Wins++; else if (net < 0) s.Losses++;
                        s.Trades.Remove(tr); s.LastExit = Server.Time;
                        if (EffectiveLimit == 1) mustResetAfterReplay = true;
                        resetAfterReplay.Add(tr);
                        Status("Reprise : cloture hors ligne reconstituee #" + tr.PositionId + " | net=" + Num(net));
                    }
                    catch (Exception ex) { LockTrading("Reprise budget OB impossible : " + ex.Message); }
                    continue;
                }
                var p = matches[0]; tr.PositionId = p.Id;
                if (!p.StopLoss.HasValue)
                { tr.ForceClose = true; LockTrading("Protection serveur manquante a la reprise."); Save(); EmergencyClose(p); continue; }
                if (!tr.EntryProtectionValidated && !ValidateInitialProtection(tr, p))
                { tr.ForceClose = true; Save(); LockTrading("Reprise : risque initial non valide"); EmergencyClose(p); continue; }
                if (!EnsureObBudget(tr)) continue;
                if (double.IsNaN(tr.BestStop) || (tr.Buy ? p.StopLoss.Value > tr.BestStop : p.StopLoss.Value < tr.BestStop)) tr.BestStop = p.StopLoss.Value;
                Status("Position restauree #" + p.Id);
            }
            foreach (var p in Owned())
                if (s.Trades.Count(tr => Matches(tr, p)) != 1)
                    LockTrading("Position sans etat durable unique #" + p.Id + ". Protections serveur conservees; verifier manuellement.");
            if (!Save()) LockTrading("Sauvegarde de reprise impossible");
        }

        private void RefreshDailyTarget(bool force = false)
        {
            if (s == null) return;
            DateTime now = Server.Time, day = now.Date;
            if (dailyDate != day)
            {
                dailyDate = day; dailyNet = 0; dailyHistoryReady = false;
                lastDailyRefresh = DateTime.MinValue;
                dailyHistoryError = ""; lastDailyErrorPrinted = "";
            }
            if (!EnableDailyTarget) return;
            if (!force && (now - lastDailyRefresh).TotalSeconds < 2) return;
            lastDailyRefresh = now;
            if (s.DailyCloses == null) s.DailyCloses = new List<DailyClose>();
            try
            {
                var trades = History.FindAll(BotLabel, SymbolName)
                    .Where(h => h.ClosingTime >= day && h.ClosingTime <= now)
                    .ToArray();
                var events = s.DailyCloses.Where(x => x.Closed >= day && x.Closed <= now).ToArray();
                var rows = new List<DailyClose>();
                foreach (var h in trades)
                    if (!events.Any(x => x.PositionId == h.PositionId))
                        rows.Add(new DailyClose { PositionId = h.PositionId, DealOrder = h.ClosingDealId, Closed = h.ClosingTime, Net = h.NetProfit });
                foreach (var e in events)
                {
                    var found = trades.Where(h => h.PositionId == e.PositionId).ToArray();
                    if (found.Length > 0 && Math.Abs(found.Sum(h => h.NetProfit) - e.Net) < 0.000001)
                    {
                        foreach (var h in found)
                            rows.Add(new DailyClose { PositionId = h.PositionId, DealOrder = h.ClosingDealId, Closed = h.ClosingTime, Net = h.NetProfit });
                    }
                    else rows.Add(e);
                }
                double sum = 0, peak = 0;
                foreach (var row in rows.OrderBy(x => x.Closed).ThenBy(x => x.DealOrder).ThenBy(x => x.PositionId))
                {
                    sum += row.Net;
                    peak = Math.Max(peak, sum);
                }
                dailyNet = sum; dailyHistoryReady = true;
                dailyHistoryError = ""; lastDailyErrorPrinted = "";
                if (peak + 1e-8 >= Cash(Account.Balance, DailyTargetPct) && s.DailyLockedDate != day)
                {
                    s.DailyLockedDate = day;
                    Save();
                    Status("Objectif journalier atteint : nouvelles entrees bloquees jusqu'a 00:00 UTC");
                }
            }
            catch (Exception ex)
            {
                dailyHistoryReady = false;
                dailyHistoryError = ex.GetType().Name + ": " + ex.Message;
                if (lastDailyErrorPrinted != dailyHistoryError)
                {
                    Print("[OrderBlockMax] Historique journalier inaccessible : " + dailyHistoryError +
                        " | Objectif ON : entrees suspendues; nouvel essai automatique.");
                    lastDailyErrorPrinted = dailyHistoryError;
                }
            }
        }

        private bool DailyEntriesBlocked
        {
            get { return EnableDailyTarget && (s == null || !dailyHistoryReady || dailyDate != Server.Time.Date || s.DailyLockedDate == Server.Time.Date); }
        }

        private string DailyStatus()
        {
            if (!EnableDailyTarget) return "OFF";
            if (s != null && s.DailyLockedDate == Server.Time.Date) return "ATTEINT - PAUSE jusqu'a 00:00 UTC";
            if (!dailyHistoryReady || dailyDate != Server.Time.Date) return "HISTORIQUE INDISPONIBLE : " + dailyHistoryError;
            return "ON - reste " + Num(Math.Max(0, Cash(Account.Balance, DailyTargetPct) - dailyNet));
        }

        private string EntryGate()
        {
            if (RawOnly) return "Scan OB uniquement";
            if (!EnableOrders) return "Autoriser les entrees = NON";
            if (paused) return "Pause manuelle";
            if (Account.IsLive && !AllowLive) return "Compte reel non autorise";
            if (tradingFault) return "Securite execution : " + tradeStatus;
            if (blocked) return "Moteur bloque : " + error;
            if (storageError || !Persist) return "Sauvegarde indisponible ou desactivee";
            return null;
        }

        private void TryEnter(Signal sig)
        {
            string gate = EntryGate();
            if (gate != null) { Print("[OrderBlockMax] Signal refuse : " + gate); return; }
            if (EnableDailyTarget)
            {
                RefreshDailyTarget(true);
                if (DailyEntriesBlocked) { Status("Signal ignore : objectif journalier / " + DailyStatus()); return; }
            }
            if (sig.Historical || sig.Closed <= liveFrom || (EffectiveLimit == 1 && sig.Open < s.LastExit) ||
                (Server.Time - sig.Closed).TotalSeconds > MaxDelay || sig.Closed > Server.Time) { Status("Signal perime"); return; }
            if (!StarsAllowed(sig.Stars)) { Status("Signal refuse : etoiles non autorisees (" + sig.Stars + ")"); return; }
            if (!H1CandlePass(sig.Buy, Server.Time)) { Status("Signal refuse : tendance derniere bougie H1 (" + H1StatusText(Server.Time) + ")"); return; }
            if (!InTradingSession(Server.Time)) { Status("Signal ignore : hors session de trading"); return; }
            var owned = Owned();
            int limit = EffectiveLimit;
            if (owned.Length >= limit || s.Trades.Count >= limit) { Status("Signal consomme : limite de positions atteinte (" + limit + ")"); return; }
            if (Positions.Count != owned.Length) { Status("Signal refuse : position externe au cBot"); return; }
            if (s.Trades.Any(tr => tr.PositionId == 0 || !owned.Any(p => Matches(tr, p))) ||
                owned.Any(p => s.Trades.Count(tr => Matches(tr, p)) != 1))
            { LockTrading("Positions et sauvegardes non concordantes"); return; }
            if (s.Trades.Any(tr => tr.Minutes == sig.Minutes && tr.Origin == sig.Origin))
            { Status("Signal consomme : OB deja en position"); return; }
            var z = s.Zones.Find(x => x.Minutes == sig.Minutes && x.Origin == sig.Origin);
            if (z == null || !Eligible(z) || z.Broken || !FiboPass(z) || openedBeforeExit(z, sig.Open)) { Status("OB non eligible ou retest anterieur a la sortie"); return; }

            string spreadReason;
            if (SpreadExceeded(out spreadReason)) { Status("Signal refuse : " + spreadReason); return; }
            if (Symbol.PipSize <= 0 || Symbol.TickSize <= 0 || Symbol.PipValue <= 0 || Account.Balance <= 0)
            { Status("Specifications symbole indisponibles"); return; }

            double cap = Account.Balance, risk = Cash(cap, RiskPct);
            double entryQuote = sig.Buy ? Symbol.Ask : Symbol.Bid;
            double structuralStop, initialRisk, obBudget, slPips;
            if (!PlanStructuralStopPrice(sig, entryQuote, out structuralStop, out slPips)) return;

            double units = UnitsForRisk(slPips, risk);
            if (units <= 0) { Status("Volume calcule nul : aucun ordre"); return; }
            double reserve = EstimatedTradeReserve(units);
            double perPip = units * Symbol.PipValue;
            if (slPips * perPip + reserve > risk + 1e-6)
            {
                units = UnitsForRisk(slPips, Math.Max(0, risk - reserve));
                if (units <= 0) { Status("Volume / reserve frais incompatible : aucun ordre"); return; }
                reserve = EstimatedTradeReserve(units);
                perPip = units * Symbol.PipValue;
            }
            double floorUnits = FloorLots > 0 ? Symbol.NormalizeVolumeInUnits(Symbol.QuantityToVolumeInUnits(FloorLots), RoundingMode.Down) : 0;
            if (floorUnits > units && slPips * floorUnits * Symbol.PipValue + EstimatedTradeReserve(floorUnits) <= risk + 1e-6)
            { units = floorUnits; reserve = EstimatedTradeReserve(units); perPip = units * Symbol.PipValue; }
            if (units < Symbol.VolumeInUnitsMin || units > Symbol.VolumeInUnitsMax)
            { Status("Volume hors limites courtier : aucun ordre"); return; }
            if (!RiskPlanOk(z, cap, units, reserve, slPips, out initialRisk, out obBudget)) return;

            double slDist = slPips * Symbol.PipSize;
            TradeType side = sig.Buy ? TradeType.Buy : TradeType.Sell;
            double exitQuote = sig.Buy ? Symbol.Bid : Symbol.Ask;
            if (slDist - SpreadPrice < MinPriceDistance(Symbol.MinStopLossDistance, exitQuote))
            { Status("SL incompatible avec le spread ou minimum courtier"); return; }

            double margin = Symbol.GetEstimatedMargin(side, units);
            if (double.IsNaN(margin) || double.IsInfinity(margin) || margin > Account.FreeMargin)
            {
                Status("Marge insuffisante : courtier " + Num(margin) + " / libre " + Num(Account.FreeMargin) +
                    " | ref 1:" + Num(ReferenceLeverage) + " = " + Num(ReferenceMargin(units, entryQuote)));
                return;
            }
            if (EnableDailyTarget)
            {
                RefreshDailyTarget(true);
                if (DailyEntriesBlocked || storageError) { Status("Entree bloquee : objectif journalier / sauvegarde"); return; }
            }

            var tr = new TradeState
            {
                Buy = sig.Buy, Stars = sig.Stars, Minutes = sig.Minutes, Origin = z.Origin,
                SignalTime = sig.Closed, Low = z.Low, High = z.High, Capital = cap, Risk = risk,
                Reserve = reserve, Units = units, Comment = "OBMAX-" + sig.Closed.Ticks,
                StructuralStop = structuralStop, InitialRisk = initialRisk, ObBudget = obBudget, ObPriorLoss = z.CumulativeLoss
            };
            s.Trades.Add(tr);
            if (!Save()) { s.Trades.Remove(tr); LockTrading("Intention non sauvegardee"); return; }

            double finalQuote = sig.Buy ? Symbol.Ask : Symbol.Bid;
            if (!FiboPass(z) || !H1CandlePass(sig.Buy, Server.Time))
            {
                s.Trades.Remove(tr);
                if (!Save()) LockTrading("Annulation intention non sauvegardee");
                Status("Signal consomme : filtre modifie juste avant ordre"); return;
            }
            if (SpreadExceeded(out spreadReason) || !PlanStructuralStopPrice(sig, finalQuote, out structuralStop, out slPips) ||
                !RiskPlanOk(z, cap, units, reserve, slPips, out initialRisk, out obBudget))
            {
                s.Trades.Remove(tr); if (!Save()) LockTrading("Annulation intention non sauvegardee");
                Status("Signal refuse : protection structurelle non conforme au dernier prix"); return;
            }
            tr.StructuralStop = structuralStop; tr.InitialRisk = initialRisk; tr.ObBudget = obBudget;
            string stopAudit = "PLAN SL " + Id(z) + " | swing=" + Price(sig.StopSwing.Price) + " | date swing=" + sig.StopSwing.Time.ToString("O") +
                " | prix entree=" + Price(finalQuote) + " | spread=" + Price(SpreadPrice) + " | coefficient=" + Num(SlSpreadMultiplier) +
                " | SL=" + Price(structuralStop) + " | R estime=" + Num(initialRisk) + " | plafond=" + Num(risk) + " | pertes OB=" + Num(z.CumulativeLoss) + " | budget=" + Num(obBudget) + " | sortie suiveuse " + (EnableTrailing ? TrailGapPips + "p" : "OFF");
            Trace(stopAudit); Audit(stopAudit);
            if (!Save()) { s.Trades.Remove(tr); LockTrading("Protection finale non sauvegardee"); return; }

            TradeResult result;
            try { result = ExecuteMarketOrder(side, SymbolName, units, BotLabel, slPips, null, tr.Comment); }
            catch (Exception ex) { LockTrading("Execution incertaine : " + ex.Message); return; }

            if (!result.IsSuccessful || result.Position == null)
            {
                LockTrading("Ordre non confirme : " + result.Error + ". Verifier puis redemarrer."); return;
            }
            var p = result.Position;
            if (!s.Trades.Contains(tr)) return;
            tr.PositionId = p.Id; s.Orders++;
            if (!ValidateInitialProtection(tr, p))
            { tr.ForceClose = true; Save(); LockTrading("Protection structurelle / risque au fill non conforme; fermeture de securite"); EmergencyClose(p); return; }
            Status("OUVERT " + side + " #" + p.Id + " | " + SymbolName + " | M" + tr.Minutes + " | " + tr.Stars + " etoiles | SL " + Num(slPips) + "p / sortie suiveuse " + (EnableTrailing ? Num(TrailGapPips) + "p" : "OFF"));
        }

        private void EmergencyClose(Position p)
        {
            DateTime last;
            if (closeAttempts.TryGetValue(p.Id, out last) && (Server.Time - last).TotalSeconds < 1) return;
            closeAttempts[p.Id] = Server.Time;
            var r = ClosePosition(p);
            if (!r.IsSuccessful) Status("Fermeture refusee #" + p.Id + " : " + r.Error + " (nouvel essai au prochain tick)");
        }

        private void ManageTrade()
        {
            if (s == null) return;
            var owned = Owned();
            foreach (var tr in s.Trades.ToArray())
            {
                var matches = owned.Where(p => Matches(tr, p)).ToArray();
                if (matches.Length != 1 || !s.Trades.Contains(tr)) continue;
                try { ManageOneTrade(tr, matches[0]); }
                catch (Exception ex) { LockTrading("Erreur gestion #" + matches[0].Id + " : " + ex.Message); }
            }
        }

        private void ManageOneTrade(TradeState tr, Position p)
        {
            if (tr.PositionId == 0) { tr.PositionId = p.Id; Save(); }
            if (tr.ForceClose) { EmergencyClose(p); return; }
            if (!tr.EntryProtectionValidated || tr.InitialRisk <= 0)
            { tr.ForceClose = true; Save(); LockTrading("R initial absent; fermeture de securite"); EmergencyClose(p); return; }
            if (!p.StopLoss.HasValue || p.VolumeInUnits != tr.Units)
            { tr.ForceClose = true; Save(); LockTrading("Protection absente ou volume modifie; fermeture de securite"); EmergencyClose(p); return; }
            double perPip = p.VolumeInUnits * Symbol.PipValue;
            if (perPip <= 0) { LockTrading("Valeur pip invalide"); return; }
            double costs = Math.Max(tr.Reserve, Math.Max(0, p.GrossProfit - p.NetProfit));
            double dir = tr.Buy ? 1 : -1;
            double currentStop = p.StopLoss.Value;
            ReconcileStopRequest(tr, p, dir);
            double stopNet = dir * (currentStop - p.EntryPrice) / Symbol.PipSize * perPip - costs;
            if (double.IsNaN(tr.BestStop) || dir * (currentStop - tr.BestStop) > 0) { tr.BestStop = currentStop; Save(); }
            if (dir * (currentStop - tr.BestStop) < -Symbol.TickSize * 0.1)
            { tr.ForceClose = true; Save(); LockTrading("SL recule de l'exterieur; fermeture de securite"); EmergencyClose(p); return; }
            if (stopNet < -tr.Risk - 1e-6 && p.NetProfit <= -tr.Risk)
            { tr.ForceClose = true; Save(); EmergencyClose(p); return; }
            double quote = tr.Buy ? Symbol.Bid : Symbol.Ask;
            if (p.NetProfit <= -tr.Risk)
            { tr.ForceClose = true; Save(); EmergencyClose(p); return; }
            ManageTrailing(tr, p, dir, quote, currentStop, costs);
        }

        private void ManageTrailing(TradeState tr, Position p, double dir, double quote,
            double currentStop, double costs)
        {
            if (!EnableTrailing) return;
            if (!tr.TrailArmed)
            {
                if (TrailArmAtBreakeven && p.NetProfit < 0) return;
                tr.TrailArmed = true;
                if (!Save()) LockTrading("Sauvegarde armement suivi impossible");
                Status("SUIVI ARME #" + p.Id + " | net=" + Num(p.NetProfit) + " | gap " + Num(TrailGapPips) + " pips");
            }
            if (double.IsNaN(tr.BestMove) || dir * (quote - tr.BestMove) > 0)
            { tr.BestMove = quote; if (!Save()) LockTrading("Sauvegarde sommet suivi impossible"); }
            double gap = Math.Max(TrailGapPips * Symbol.PipSize, Symbol.TickSize);
            double raw = tr.BestMove - dir * gap;
            double candidate = tr.Buy ? Math.Max(raw, p.EntryPrice) : Math.Min(raw, p.EntryPrice);
            candidate = tr.Buy ? CeilTick(candidate) : FloorTick(candidate);
            if (dir * (candidate - currentStop) <= Symbol.TickSize * 0.01) return;
            double minimum = Math.Max(Symbol.TickSize, MinPriceDistance(Symbol.MinStopLossDistance, quote));
            if (dir * (quote - candidate) >= minimum)
            {
                double confirmed;
                if (TryImproveStop(tr, p, dir, currentStop, candidate, out confirmed))
                    Trace("SUIVI SL #" + p.Id + " | SL " + Price(tr.BestStop) + " | meilleur " + Price(tr.BestMove));
                return;
            }
            if (dir * (candidate - p.EntryPrice) > Symbol.TickSize * 0.5)
            {
                tr.ForceClose = true; Save();
                Status("SUIVI SORTIE #" + p.Id + " | niveau " + Price(candidate) + " | prix " + Price(quote));
                EmergencyClose(p);
            }
        }

        private double StopTolerance() { return Symbol.TickSize * 0.500001; }
        private double ConfirmationTolerance() { return Symbol.TickSize * 1.000001; }
        private bool BrokerStopConfirmed(double actual, double desired, double previous, double dir)
        { return !double.IsNaN(actual) && !double.IsNaN(previous) && dir * (actual - previous) > Symbol.TickSize * 0.1 && dir * (actual - desired) >= -ConfirmationTolerance(); }
        private bool LevelProtected(TradeState tr, double actual, double desired, double dir)
        { return StopReached(actual, desired, dir) || (!double.IsNaN(tr.LastConfirmedRequest) &&
            dir * (tr.LastConfirmedRequest - desired) >= -StopTolerance() && dir * (actual - desired) >= -ConfirmationTolerance()); }
        private bool StopReached(double actual, double desired, double dir)
        { return !double.IsNaN(actual) && dir * (actual - desired) >= -StopTolerance(); }

        private void ReconcileStopRequest(TradeState tr, Position p, double dir)
        {
            if (!tr.StopRequestUnconfirmed || !p.StopLoss.HasValue || !BrokerStopConfirmed(p.StopLoss.Value, tr.LastStopRequest, tr.StopBeforeRequest, dir)) return;
            tr.StopRequestUnconfirmed = false;
            tr.StopRequestCount = 0; tr.LastConfirmedRequest = tr.LastStopRequest;
            if (double.IsNaN(tr.BestStop) || dir * (p.StopLoss.Value - tr.BestStop) > 0) tr.BestStop = p.StopLoss.Value;
            Save();
            Status("SL CONFIRME DIFFERE #" + p.Id + " | demande=" + Price(tr.LastStopRequest) + " | serveur=" + Price(p.StopLoss.Value));
        }

        private bool TryImproveStop(TradeState tr, Position p, double dir, double current, double desired, out double confirmed)
        {
            confirmed = current;
            if (LevelProtected(tr, current, desired, dir)) return false;
            bool same = !double.IsNaN(tr.LastStopRequest) && Math.Abs(desired - tr.LastStopRequest) <= StopTolerance();
            if (tr.StopRequestUnconfirmed && dir * (desired - tr.LastStopRequest) < -StopTolerance()) return false;
            if (same && tr.StopRequestCount >= 3) return false;
            double elapsed = (Server.Time - tr.LastStopRequestAt).TotalSeconds;
            if (elapsed < (tr.StopRequestUnconfirmed ? 30 : 1)) return false;
            tr.StopRequestCount = same ? tr.StopRequestCount + 1 : 1;
            tr.LastStopRequest = desired; tr.StopBeforeRequest = current;
            tr.LastStopRequestAt = Server.Time;
            tr.StopRequestUnconfirmed = true;
            if (!Save()) { LockTrading("Sauvegarde demande SL impossible"); return false; }
            var r = ModifyPosition(p, desired, p.TakeProfit, ProtectionType.Absolute);
            var updated = r.Position ?? p;
            var live = Owned().FirstOrDefault(x => x.Id == p.Id);
            if (r.IsSuccessful && live != null && live.StopLoss.HasValue && BrokerStopConfirmed(live.StopLoss.Value, desired, current, dir))
            {
                confirmed = live.StopLoss.Value;
                if (double.IsNaN(tr.BestStop) || dir * (confirmed - tr.BestStop) > 0) tr.BestStop = confirmed;
                tr.StopRequestUnconfirmed = false;
                tr.StopRequestCount = 0; tr.LastConfirmedRequest = desired;
                Save();
                Trace("SL CONFIRME #" + p.Id + " | demande=" + Price(desired) + " | serveur=" + Price(confirmed));
                return true;
            }
            Status("SL " + (r.IsSuccessful ? "NON CONFIRME" : "REFUSE " + r.Error) + " #" + p.Id +
                " | demande=" + desired.ToString("R") + " | retour=" + (updated.StopLoss.HasValue ? updated.StopLoss.Value.ToString("R") : "ABSENT") +
                " | serveur=" + (live != null && live.StopLoss.HasValue ? live.StopLoss.Value.ToString("R") : "ABSENT") +
                " | tick=" + Symbol.TickSize.ToString("R") + " | tentative " + tr.StopRequestCount + "/3" + (tr.StopRequestCount >= 3 ? " | niveau suspendu, attente nouvelle cible/confirmation" : " | attente 30s"));
            return false;
        }

        private void OnPositionClosed(PositionClosedEventArgs args)
        {
            var p = args.Position;
            if (s == null || p.Label != BotLabel || p.SymbolName != SymbolName) return;
            if (s.DailyCloses == null) s.DailyCloses = new List<DailyClose>();
            DateTime closed = Server.Time;
            s.DailyCloses.RemoveAll(x => x.Closed.Date < closed.Date);
            if (!s.DailyCloses.Any(x => x.PositionId == p.Id))
                s.DailyCloses.Add(new DailyClose { PositionId = p.Id, DealOrder = long.MaxValue, Closed = closed, Net = p.NetProfit });
            RefreshDailyTarget(true);
            var tr = s.Trades.Find(x => Matches(x, p));
            if (tr == null) { Save(); return; }
            if (!AccountObClose(tr, p.NetProfit)) { Save(); return; }
            s.Realized += p.NetProfit; if (p.NetProfit > 0) s.Wins++; else if (p.NetProfit < 0) s.Losses++;
            s.Trades.Remove(tr); s.LastExit = Server.Time;
            closeAttempts.Remove(p.Id);
            ResetTradeSetup(tr, Server.Time);
            if (EffectiveLimit == 1) { ResetAllSetups(); pendingSignal = null; }
            else if (pendingSignal != null && pendingSignal.Minutes == tr.Minutes && pendingSignal.Origin == tr.Origin) pendingSignal = null;
            if (!Save()) LockTrading("Cloture et budget OB non sauvegardes");
            Status("FERME #" + p.Id + " : " + p.NetProfit.ToString("F2") + " " + Account.Asset.Name);
        }

        private void BuildDashboard()
        {
            dashboard = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                BackgroundColor = Color.FromArgb(230, Color.Black),
                Margin = 6
            };
            var heading = new TextBlock { Text = " " + SymbolName + "  |  OrderBlockMax  |  " + ActiveBrokerProfile + " ", ForegroundColor = Color.White, FontSize = 14, Margin = 4 };
            dashMarket = new TextBlock { ForegroundColor = Color.White, FontSize = 11, Margin = 4 };
            dashEngine = new TextBlock { ForegroundColor = Color.LightSkyBlue, FontSize = 11, Margin = 4 };
            dashPosition = new TextBlock { ForegroundColor = Color.White, FontSize = 11, Margin = 4 };
            pauseButton = new Button { Text = "PAUSE ENTREES", Margin = 4 };
            pauseButton.Click += args => { paused = !paused; pauseButton.Text = paused ? "REPRENDRE ENTREES" : "PAUSE ENTREES"; UpdateDashboard(true); };
            nextPositionButton = new Button { Text = "POSITION SUIVANTE", Margin = 4 };
            nextPositionButton.Click += args => { selectedPosition++; UpdateDashboard(true); };
            dashboard.AddChild(heading); dashboard.AddChild(dashMarket); dashboard.AddChild(dashEngine); dashboard.AddChild(dashPosition); dashboard.AddChild(nextPositionButton); dashboard.AddChild(pauseButton);
            Chart.AddControl(dashboard);
        }

        private string Num(double x) { return double.IsNaN(x) || double.IsInfinity(x) ? "--" : x.ToString("F2"); }
        private string Price(double x) { return double.IsNaN(x) || double.IsInfinity(x) ? "--" : x.ToString("F" + Symbol.Digits); }

        private void UpdateDashboard(bool force = false)
        {
            if (dashboard == null || (!force && (Server.Time - lastDash).TotalMilliseconds < 500)) return;
            lastDash = Server.Time;
            double capital = Account.Balance, risk = Cash(capital, RiskPct);
            string mode = RawOnly ? "SCAN" : tradingFault || blocked ? "BLOQUE" : Account.IsLive && !AllowLive ? "REEL BLOQUE" : paused || !EnableOrders ? "PAUSE" : !InTradingSession(Server.Time) ? "HORS SESSION" : DailyEntriesBlocked ? "PAUSE JOUR" : Account.IsLive ? "REEL" : "DEMO / TEST";
            dashMarket.Text = "Mode : " + mode + " | " + SymbolName + " (" + Account.Asset.Name + ") | " + BotLabel + "\n" +
                "Solde " + Num(capital) + "  Equity " + Num(Account.Equity) + "\n" +
                "Bid " + Price(Symbol.Bid) + " / Ask " + Price(Symbol.Ask) + "\n" +
                SpreadFilterText() + "\n" +
                "Sessions " + SessionText() + "\n" +
                "Marge libre " + Num(Account.FreeMargin) + "\n" +
                "Net jour UTC " + (dailyHistoryReady ? Num(dailyNet) : "--") + " / " + Num(Cash(capital, DailyTargetPct)) + " " + Account.Asset.Name + "\n" +
                "SL swing M1 + spread x" + Num(SlSpreadMultiplier) + " | risque " + RiskPct + "% = " + Num(risk) + " | lot plancher " + Num(FloorLots) + " | budget OB " + ObLossPct + "%\n" +
                "Sortie suiveuse " + (EnableTrailing ? "ON (gap " + TrailGapPips + " pips, armement " + (TrailArmAtBreakeven ? "BE+frais" : "immediat") + ")" : "OFF");
            if (s == null) { dashEngine.Text = "Moteur : attente historique"; dashPosition.Text = tradeStatus; return; }
            int a5 = 0, a15 = 0, susp = 0, wait = 0; Zone focus = null;
            foreach (var z in s.Zones)
            {
                if (z.Broken || !Eligible(z)) continue;
                if (!FiboPass(z)) { susp++; continue; }
                if (z.Minutes == 5) a5++; else a15++;
                if (z.Waiting) { wait++; if (focus == null || z.Minutes < focus.Minutes || z.Minutes == focus.Minutes && (z.Stars > focus.Stars || z.Stars == focus.Stars && z.Origin < focus.Origin)) focus = z; }
            }
            dashEngine.Text = "Fibo 0.5 (" + FiboIntervalMinutes + "m) : " + Price(s.Fibo) + " | prochain " + s.NextFibo.ToString("HH:mm") + " UTC\n" +
                "EMA200 M5 : " + Price(s.Ema) + " | M5 actifs " + a5 + " / M15 " + a15 + "\n" +
                "Suspendus " + susp + " | casses " + s.Broken + " | CHoCH " + wait + "\n" +
                "Signaux " + s.Signals + " | Ordres " + s.Orders + " | G/P " + s.Wins + "/" + s.Losses + " | net " + Num(s.Realized) + "\n" +
                H1StatusText(Server.Time);
            var own = Owned().OrderBy(x => x.Id).ToArray();
            if (own.Length == 0) selectedPosition = 0; else selectedPosition %= own.Length;
            var p = own.Length > 0 ? own[selectedPosition] : null;
            var t = p == null ? null : s.Trades.Find(x => Matches(x, p));
            dashPosition.Text = "POSITIONS : " + own.Length + " / " + EffectiveLimit + "\n" +
                (t == null || p == null ? "Aucune position geree\n" : "#" + p.Id + " " + p.TradeType + " | Net " + Num(p.NetProfit) + "\n" +
                    "R initial " + Num(t.InitialRisk) + " | Suivi " + (t.TrailArmed ? "arme" : "attente BE+frais") + " | meilleur " + Price(t.BestMove) + "\n" +
                    "SL " + Price(p.StopLoss ?? double.NaN) + " | budget OB disponible avant entree " + Num(t.ObBudget - t.ObPriorLoss) + "\n") +
                tradeStatus;
        }
    }
}
