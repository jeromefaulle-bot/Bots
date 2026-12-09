// ============================================================================
//  GridAssist (XAUUSD / BTCUSD) - cTrader Indicator (pas un cBot)
//
//  Assistant de grille manuelle : cet indicateur ne passe AUCUN ordre.
//  Il dessine une grille de paliers autour d'un prix d'ancrage (ouverte du
//  jour en UTC, ou prix fixe), compte les paliers touches, calcule le cumul
//  de lots si vous suivez la progression, le prix moyen du panier, le risque
//  total en devise du compte si le panier est coupe au niveau ABANDON, et
//  donne les deux signaux decisifs :
//
//   - TAKE PROFIT PANIER : le prix est revenu au prix moyen -> le cycle gagne
//   - ABANDON : le prix depasse le dernier palier + 1 espacement -> couper
//     tout a la main, perte prise, attendre le prochain cycle
//
//  Regles de survie (a respecter a la main, l'indicateur ne peut pas forcer) :
//   1. Nombre de paliers max FIXE (defaut 5) - au-dela, on coupe
//   2. Multiplicateur de lot <= 1.3 (defaut 1.2) - jamais x2
//   3. Le chiffre "risque panier" doit rester sous 3% du compte avant de
//      prendre le premier palier - sinon reduire le lot de base
//   4. Pas de grille pendant les news ou contre une tendance EMA installee
//      (le biais EMA est affiche en permanence)
//
//  Timeframe conseille : M15. A Attacher au graphique du symbole tradé.
// ============================================================================

using System;
using cAlgo.API;
using cAlgo.API.Indicators;
using cAlgo.API.Internals;

namespace cAlgo.Indicators
{
    [Indicator(IsOverlay = true, TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class GridAssist : Indicator
    {
        [Parameter("Prix d'ancrage (0 = ouverture du jour)", DefaultValue = 0.0, MinValue = 0.0, Group = "Grille")]
        public double BasePriceOverride { get; set; }

        [Parameter("Espacement (x ATR)", DefaultValue = 0.5, MinValue = 0.1, Group = "Grille")]
        public double SpacingAtrMult { get; set; }

        [Parameter("Nombre max de paliers", DefaultValue = 5, MinValue = 1, MaxValue = 10, Group = "Grille")]
        public int MaxSteps { get; set; }

        [Parameter("Afficher grille BUY", DefaultValue = true, Group = "Grille")]
        public bool ShowBuyGrid { get; set; }

        [Parameter("Afficher grille SELL", DefaultValue = true, Group = "Grille")]
        public bool ShowSellGrid { get; set; }

        [Parameter("Lot de base", DefaultValue = 0.01, MinValue = 0.001, Group = "Lots")]
        public double BaseLots { get; set; }

        [Parameter("Multiplicateur par palier", DefaultValue = 1.2, MinValue = 1.0, MaxValue = 2.0, Group = "Lots")]
        public double LotMultiplier { get; set; }

        [Parameter("Paliers ABANDON supplementaires", DefaultValue = 1, MinValue = 0, MaxValue = 3, Group = "Risque")]
        public int AbandonExtraSteps { get; set; }

        [Parameter("Periode ATR", DefaultValue = 14, MinValue = 2, Group = "Calculs")]
        public int AtrPeriod { get; set; }

        [Parameter("Periode EMA (biais)", DefaultValue = 200, MinValue = 10, Group = "Calculs")]
        public int EmaPeriod { get; set; }

        [Parameter("Alerte volatilite (x ATR moyen)", DefaultValue = 2.0, MinValue = 1.1, Group = "Calculs")]
        public double HighVolAtrMult { get; set; }

        [Output("Hidden", PlotType.DiscontinuousLine, LineColor = "Transparent")]
        public IndicatorDataSeries Hidden { get; set; }

        private AverageTrueRange _atr;
        private ExponentialMovingAverage _ema;

        private double _basePrice;
        private DateTime _baseDate = DateTime.MinValue;
        private int _lastBuySteps = -1;
        private int _lastSellSteps = -1;
        private bool _abandonBuyAlerted;
        private bool _abandonSellAlerted;
        private bool _highVolAlerted;

        private StackPanel _panel;
        private TextBlock _gridText;
        private TextBlock _riskText;

        private const string Prefix = "GRIDASSIST_";

        protected override void Initialize()
        {
            _atr = Indicators.AverageTrueRange(AtrPeriod, MovingAverageType.Exponential);
            _ema = Indicators.ExponentialMovingAverage(Bars.ClosePrices, EmaPeriod);
            try
            {
                _panel = new StackPanel
                {
                    Orientation = Orientation.Vertical,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    BackgroundColor = Color.FromArgb(220, Color.Black),
                    Margin = 6
                };
                var title = new TextBlock { Text = "  Grid Assist (aucun ordre automatique)  ", ForegroundColor = Color.Orange, FontSize = 12, Margin = 4 };
                _gridText = new TextBlock { ForegroundColor = Color.White, FontSize = 11, Margin = 4 };
                _riskText = new TextBlock { ForegroundColor = Color.White, FontSize = 11, Margin = 4 };
                _panel.AddChild(title);
                _panel.AddChild(_gridText);
                _panel.AddChild(_riskText);
                Chart.AddControl(_panel);
            }
            catch (Exception ex)
            {
                Print("Dashboard indisponible : {0}", ex.Message);
                _panel = null;
            }
        }

        public override void Calculate(int index)
        {
            Hidden[index] = double.NaN;
            if (!IsLastBar) return;

            double atr = _atr.Result.Last(1);
            if (double.IsNaN(atr) || atr <= 0) return;

            EnsureBase(index);
            if (_basePrice <= 0) return;

            double spacing = SpacingAtrMult * atr;
            if (spacing <= 0) return;

            bool buyBias = Symbol.Bid > _ema.Result.Last(1);

            double volAvg = 0;
            int volCount = 0;
            for (int i = 0; i < 100 && i <= index; i++)
            {
                double v = _atr.Result.Last(i + 1);
                if (!double.IsNaN(v)) { volAvg += v; volCount++; }
            }
            volAvg = volCount > 0 ? volAvg / volCount : atr;
            bool highVol = atr > HighVolAtrMult * volAvg;
            if (highVol && !_highVolAlerted)
            {
                _highVolAlerted = true;
                Print("[GridAssist] ALERTE VOLATILITE : ATR {0:F1} pips > {1:F1} x moyenne - eviter de demarrer une grille (news ?)",
                    atr / Symbol.PipSize, HighVolAtrMult);
            }
            if (!highVol) _highVolAlerted = false;

            double spread = Symbol.Ask - Symbol.Bid;
            bool spreadTooWide = spread > 0.2 * spacing;

            GridSide buy = ComputeSide(true, spacing);
            GridSide sell = ComputeSide(false, spacing);

            DrawSide(buy, buyBias, spreadTooWide);
            DrawSide(sell, !buyBias, spreadTooWide);

            if (buy.Steps > _lastBuySteps && buy.Steps > 0)
            {
                Print("[GridAssist] BUY palier {0}/{1} touche @ {2} | cumul lots {3:F2} | risque panier si abandon {4:F2} {5}",
                    buy.Steps, MaxSteps, Price(buy.DeepestLevel), buy.CumLots, buy.BasketRisk, Account.Asset.Name);
            }
            _lastBuySteps = buy.Steps;
            if (sell.Steps > _lastSellSteps && sell.Steps > 0)
            {
                Print("[GridAssist] SELL palier {0}/{1} touche @ {2} | cumul lots {3:F2} | risque panier si abandon {4:F2} {5}",
                    sell.Steps, MaxSteps, Price(sell.DeepestLevel), sell.CumLots, sell.BasketRisk, Account.Asset.Name);
            }
            _lastSellSteps = sell.Steps;

            if (buy.AbandonHit && !_abandonBuyAlerted)
            {
                _abandonBuyAlerted = true;
                Print("[GridAssist] ABANDON BUY : prix {0} sous le niveau d'abandon {1} - COUPER LE PANIER A LA MAIN",
                    Price(Symbol.Bid), Price(buy.AbandonLevel));
            }
            if (!buy.AbandonHit) _abandonBuyAlerted = false;
            if (sell.AbandonHit && !_abandonSellAlerted)
            {
                _abandonSellAlerted = true;
                Print("[GridAssist] ABANDON SELL : prix {0} au-dessus du niveau d'abandon {1} - COUPER LE PANIER A LA MAIN",
                    Price(Symbol.Bid), Price(sell.AbandonLevel));
            }
            if (!sell.AbandonHit) _abandonSellAlerted = false;

            UpdateDashboard(buy, sell, buyBias, highVol, spreadTooWide, atr, spacing);
        }

        private void EnsureBase(int index)
        {
            if (BasePriceOverride > 0)
            {
                _basePrice = BasePriceOverride;
                return;
            }
            var today = Server.Time.Date;
            if (today == _baseDate && _basePrice > 0) return;

            int first = index;
            while (first > 0 && Bars.OpenTimes[first - 1].Date == today) first--;
            _basePrice = Bars.OpenPrices[first];
            _baseDate = today;
            _lastBuySteps = -1;
            _lastSellSteps = -1;
            _abandonBuyAlerted = false;
            _abandonSellAlerted = false;
            Print("[GridAssist] Nouvelle ancre journaliere {0} ({1})", Price(_basePrice), today.ToString("yyyy-MM-dd"));
        }

        private GridSide ComputeSide(bool isBuy, double spacing)
        {
            var side = new GridSide { IsBuy = isBuy, Spacing = spacing };
            double dir = isBuy ? -1 : 1;
            double quote = isBuy ? Symbol.Bid : Symbol.Ask;

            side.AbandonLevel = _basePrice + dir * (MaxSteps + AbandonExtraSteps) * spacing;

            double cumUnits = 0, cumRisk = 0, cumNotional = 0;
            for (int k = 1; k <= MaxSteps; k++)
            {
                double level = _basePrice + dir * k * spacing;
                double lots = BaseLots * Math.Pow(LotMultiplier, k - 1);
                double units = Symbol.QuantityToVolumeInUnits(lots);
                side.Levels.Add(level);
                side.Lots.Add(lots);
                cumUnits += units;
                cumNotional += units * level;
                cumRisk += units * Math.Abs(level - side.AbandonLevel) / Symbol.PipSize * Symbol.PipValue;
                if (isBuy ? quote <= level + double.Epsilon : quote >= level - double.Epsilon)
                {
                    side.Steps = k;
                    side.DeepestLevel = level;
                }
            }
            side.CumUnits = cumUnits;
            side.CumLots = Symbol.VolumeInUnitsToQuantity(cumUnits);
            side.BasketRisk = cumRisk;
            side.AvgEntry = cumUnits > 0 ? cumNotional / cumUnits : double.NaN;
            side.AbandonHit = isBuy ? quote <= side.AbandonLevel : quote >= side.AbandonLevel;
            side.TakeProfitNow = side.Steps > 0 &&
                (isBuy ? quote >= side.AvgEntry : quote <= side.AvgEntry);
            return side;
        }

        private void DrawSide(GridSide side, bool isBiasSide, bool spreadTooWide)
        {
            if (side.IsBuy ? !ShowBuyGrid : !ShowSellGrid) return;

            Color baseColor = isBiasSide ? (side.IsBuy ? Color.LimeGreen : Color.OrangeRed) : Color.Gray;
            string tag = side.IsBuy ? "BUY" : "SELL";
            DateTime t0 = Bars.OpenTimes[Math.Max(0, Bars.Count - 60)];
            DateTime t1 = Server.Time.AddMinutes(15);

            for (int k = 1; k <= MaxSteps; k++)
            {
                double level = side.Levels[k - 1];
                bool touched = k <= side.Steps;
                Color c = touched ? baseColor : Color.FromArgb(120, baseColor);
                Chart.DrawTrendLine(Prefix + tag + k, t0, level, t1, level, c, touched ? 2 : 1, LineStyle.Solid);
                Chart.DrawText(Prefix + tag + "lbl" + k, tag[0] + k + " " + side.Lots[k - 1].ToString("F2"), t1, level, c);
            }

            Chart.DrawTrendLine(Prefix + tag + "AB", t0, side.AbandonLevel, t1, side.AbandonLevel,
                side.AbandonHit ? Color.Red : Color.FromArgb(160, Color.Red), 3, LineStyle.Solid_Dot);
            Chart.DrawText(Prefix + tag + "ABlbl", "ABANDON", t1, side.AbandonLevel, Color.Red);

            if (side.Steps > 0 && !double.IsNaN(side.AvgEntry))
            {
                Chart.DrawTrendLine(Prefix + tag + "AVG", t0, side.AvgEntry, t1, side.AvgEntry,
                    side.TakeProfitNow ? Color.Gold : Color.DodgerBlue, 2, LineStyle.Dots);
                Chart.DrawText(Prefix + tag + "AVGlbl", side.TakeProfitNow ? "TP PANIER" : "PRIX MOYEN", t1, side.AvgEntry,
                    side.TakeProfitNow ? Color.Gold : Color.DodgerBlue);
            }
            else
            {
                Chart.RemoveObject(Prefix + tag + "AVG");
                Chart.RemoveObject(Prefix + tag + "AVGlbl");
            }

            if (spreadTooWide)
                Chart.DrawText(Prefix + tag + "SPR", "SPREAD TROP LARGE vs espacement", t0, side.Levels[0], Color.Orange);
            else
                Chart.RemoveObject(Prefix + tag + "SPR");
        }

        private void UpdateDashboard(GridSide buy, GridSide sell, bool buyBias, bool highVol, bool spreadTooWide, double atr, double spacing)
        {
            if (_panel == null) return;
            try
            {
                string bias = buyBias ? "HAUSSIER (grille BUY privilegiee)" : "BAISSIER (grille SELL privilegiee)";
                _gridText.Text =
                    "Biais EMA : " + bias + "\n" +
                    "Ancre " + Price(_basePrice) + " | espacement " + Price(spacing) + " (" + SpacingAtrMult + " x ATR " + Num(atr / Symbol.PipSize) + " pips)\n" +
                    "BUY  : " + buy.Steps + "/" + MaxSteps + " paliers | lots cumules " + buy.CumLots.ToString("F2") +
                    " | moyen " + (double.IsNaN(buy.AvgEntry) ? "--" : Price(buy.AvgEntry)) + (buy.TakeProfitNow ? "  >>> TP PANIER" : "") + "\n" +
                    "SELL : " + sell.Steps + "/" + MaxSteps + " paliers | lots cumules " + sell.CumLots.ToString("F2") +
                    " | moyen " + (double.IsNaN(sell.AvgEntry) ? "--" : Price(sell.AvgEntry)) + (sell.TakeProfitNow ? "  >>> TP PANIER" : "");

                string warn = highVol ? " | VOLATILITE ELEVEE (news ?)" : "";
                warn += spreadTooWide ? " | SPREAD > 20% espacement" : "";
                _riskText.Text =
                    "Risque panier si ABANDON  BUY : " + Num(buy.BasketRisk) + " " + Account.Asset.Name + "\n" +
                    "Risque panier si ABANDON SELL : " + Num(sell.BasketRisk) + " " + Account.Asset.Name +
                    "   (max conseille : 3% du solde = " + Num(0.03 * Account.Balance) + ")" + warn;
                _riskText.ForegroundColor = highVol || spreadTooWide ? Color.Orange : Color.White;
            }
            catch (Exception ex)
            {
                Print("Dashboard : {0}", ex.Message);
            }
        }

        private class GridSide
        {
            public bool IsBuy;
            public double Spacing;
            public readonly List<double> Levels = new List<double>();
            public readonly List<double> Lots = new List<double>();
            public int Steps;
            public double DeepestLevel = double.NaN;
            public double CumUnits;
            public double CumLots;
            public double BasketRisk;
            public double AvgEntry = double.NaN;
            public double AbandonLevel;
            public bool AbandonHit;
            public bool TakeProfitNow;
        }

        private string Price(double x) { return double.IsNaN(x) ? "--" : x.ToString("F" + Symbol.Digits); }
        private string Num(double x) { return double.IsNaN(x) || double.IsInfinity(x) ? "--" : x.ToString("F2"); }

        protected override void OnUnloaded()
        {
            try
            {
                if (_panel != null) Chart.RemoveControl(_panel);
                for (int k = 1; k <= MaxSteps; k++)
                {
                    Chart.RemoveObject(Prefix + "BUY" + k);
                    Chart.RemoveObject(Prefix + "BUYlbl" + k);
                    Chart.RemoveObject(Prefix + "SELL" + k);
                    Chart.RemoveObject(Prefix + "SELLlbl" + k);
                }
                Chart.RemoveObject(Prefix + "BUYAB");
                Chart.RemoveObject(Prefix + "BUYABlbl");
                Chart.RemoveObject(Prefix + "SELLAB");
                Chart.RemoveObject(Prefix + "SELLABlbl");
                Chart.RemoveObject(Prefix + "BUYAVG");
                Chart.RemoveObject(Prefix + "BUYAVGlbl");
                Chart.RemoveObject(Prefix + "SELLAVG");
                Chart.RemoveObject(Prefix + "SELLAVGlbl");
            }
            catch { }
        }
    }
}
