using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using cAlgo.API;
using cAlgo.API.Internals;

namespace cAlgo
{
    [Indicator(IsOverlay = true, AccessRights = AccessRights.None, AutoRescale = false)]
    public class OrderFlowFootprint : Indicator
    {
        public enum VolumeFormat
        {
            Raw,
            Thousands,
            Auto
        }

        public enum CellLayout
        {
            Compact,
            TwoColumns
        }

        [Parameter("Lookback Bars", DefaultValue = 60, MinValue = 5, MaxValue = 300, Group = "Data")]
        public int Lookback { get; set; }

        [Parameter("Cluster Size (ticks)", DefaultValue = 1, MinValue = 1, MaxValue = 100, Group = "Data")]
        public int ClusterTicks { get; set; }

        [Parameter("Max Rows Per Bar", DefaultValue = 10, MinValue = 3, MaxValue = 60, Group = "Data")]
        public int MaxRows { get; set; }

        [Parameter("Min Row Volume %, 0 = off", DefaultValue = 4.0, MinValue = 0.0, MaxValue = 50.0, Group = "Data")]
        public double MinRowVolumePercent { get; set; }

        [Parameter("Imbalance Ratio", DefaultValue = 3.0, MinValue = 1.5, Group = "Imbalance")]
        public double ImbalanceRatio { get; set; }

        [Parameter("Stacked Rows", DefaultValue = 3, MinValue = 2, MaxValue = 10, Group = "Imbalance")]
        public int StackedRows { get; set; }

        [Parameter("Show Delta", DefaultValue = true, Group = "Display")]
        public bool ShowDelta { get; set; }

        [Parameter("Show POC", DefaultValue = true, Group = "Display")]
        public bool ShowPoc { get; set; }

        [Parameter("Show Stacked Imbalance", DefaultValue = true, Group = "Display")]
        public bool ShowStacked { get; set; }

        [Parameter("Volume Format", DefaultValue = VolumeFormat.Auto, Group = "Display")]
        public VolumeFormat VolFormat { get; set; }

        [Parameter("Cell Layout", DefaultValue = CellLayout.Compact, Group = "Display")]
        public CellLayout Layout { get; set; }

        [Parameter("Font Size", DefaultValue = 12, MinValue = 8, MaxValue = 22, Group = "Display")]
        public int FontSize { get; set; }

        [Parameter("Bid Color", DefaultValue = "Tomato", Group = "Colors")]
        public Color BidColor { get; set; }

        [Parameter("Ask Color", DefaultValue = "LimeGreen", Group = "Colors")]
        public Color AskColor { get; set; }

        [Parameter("Buy Imbalance Color", DefaultValue = "Aqua", Group = "Colors")]
        public Color BuyImbalanceColor { get; set; }

        [Parameter("Sell Imbalance Color", DefaultValue = "Magenta", Group = "Colors")]
        public Color SellImbalanceColor { get; set; }

        [Parameter("Neutral Color", DefaultValue = "Silver", Group = "Colors")]
        public Color NeutralColor { get; set; }

        [Parameter("POC Color", DefaultValue = "Gold", Group = "Colors")]
        public Color PocColor { get; set; }

        [Parameter("Positive Delta Color", DefaultValue = "LimeGreen", Group = "Colors")]
        public Color PosDeltaColor { get; set; }

        [Parameter("Negative Delta Color", DefaultValue = "Tomato", Group = "Colors")]
        public Color NegDeltaColor { get; set; }

        private sealed class Cluster
        {
            public long Bid;
            public long Ask;
        }

        private sealed class BarFootprint
        {
            public readonly Dictionary<long, Cluster> Cells = new Dictionary<long, Cluster>();
            public long TotalBuy;
            public long TotalSell;
        }

        private Ticks _ticks;
        private readonly Dictionary<int, BarFootprint> _fps = new Dictionary<int, BarFootprint>();
        private readonly Dictionary<int, List<string>> _objects = new Dictionary<int, List<string>>();
        private double _step;
        private double _lastMid = double.NaN;
        private int _lastDir;
        private int _lastTickIndex = -1;
        private int _lastTickCount;
        private bool _built;
        private const string Pfx = "OF_";

        protected override void Initialize()
        {
            _step = Symbol.TickSize * ClusterTicks;
            _ticks = MarketData.GetTicks(SymbolName);
        }

        public override void Calculate(int index)
        {
            if (_step <= 0 || _ticks == null)
                return;

            if (!_built)
            {
                BuildWindow();
                _built = true;
                return;
            }

            if (_ticks.Count < _lastTickCount)
            {
                _built = false;
                return;
            }

            ProcessLiveTicks(index);
            DrawBar(index);
        }

        private void BuildWindow()
        {
            foreach (var names in _objects.Values)
                foreach (var name in names)
                    Chart.RemoveObject(name);
            _objects.Clear();
            _fps.Clear();

            var startBar = Math.Max(0, Bars.Count - Lookback);
            if (Bars.Count == 0 || _ticks.Count == 0)
            {
                _lastTickIndex = _ticks.Count - 1;
                _lastTickCount = _ticks.Count;
                return;
            }

            EnsureTickHistory(Bars.OpenTimes[startBar]);

            var bi = Bars.OpenTimes.GetIndexByTime(_ticks[0].Time);
            if (bi < 0)
                bi = 0;

            for (var t = 0; t < _ticks.Count; t++)
            {
                var tick = _ticks[t];
                while (bi + 1 < Bars.Count && tick.Time >= Bars.OpenTimes[bi + 1])
                    bi++;
                ApplyTick(bi, tick, bi >= startBar);
            }

            _lastTickIndex = _ticks.Count - 1;
            _lastTickCount = _ticks.Count;

            for (var b = startBar; b < Bars.Count; b++)
                DrawBar(b);
        }

        private void EnsureTickHistory(DateTime neededFrom)
        {
            var attempts = 0;
            while (_ticks.Count > 0 && _ticks[0].Time > neededFrom && attempts < 30)
            {
                var before = _ticks.Count;
                try
                {
                    _ticks.LoadMoreHistory();
                }
                catch (Exception)
                {
                    break;
                }
                if (_ticks.Count <= before)
                    break;
                attempts++;
            }
        }

        private void ProcessLiveTicks(int index)
        {
            for (var t = _lastTickIndex + 1; t < _ticks.Count; t++)
            {
                var tick = _ticks[t];
                var bi = index;
                while (bi + 1 < Bars.Count && tick.Time >= Bars.OpenTimes[bi + 1])
                    bi++;
                ApplyTick(bi, tick, true);
                if (bi != index)
                    DrawBar(bi);
            }
            _lastTickIndex = _ticks.Count - 1;
            _lastTickCount = _ticks.Count;
        }

        private void ApplyTick(int barIndex, Tick tick, bool record)
        {
            var mid = (tick.Bid + tick.Ask) / 2.0;

            if (!double.IsNaN(_lastMid))
            {
                if (mid > _lastMid)
                    _lastDir = 1;
                else if (mid < _lastMid)
                    _lastDir = -1;
            }
            _lastMid = mid;

            if (!record || _lastDir == 0 || barIndex < 0 || barIndex >= Bars.Count)
                return;

            var cell = (long)Math.Round(mid / _step);

            BarFootprint fp;
            if (!_fps.TryGetValue(barIndex, out fp))
            {
                fp = new BarFootprint();
                _fps[barIndex] = fp;
            }

            Cluster c;
            if (!fp.Cells.TryGetValue(cell, out c))
            {
                c = new Cluster();
                fp.Cells[cell] = c;
            }

            if (_lastDir > 0)
            {
                c.Ask++;
                fp.TotalBuy++;
            }
            else
            {
                c.Bid++;
                fp.TotalSell++;
            }
        }

        private void DrawBar(int index)
        {
            if (index < 0 || index >= Bars.Count)
                return;

            BarFootprint fp;
            if (!_fps.TryGetValue(index, out fp) || fp.Cells.Count == 0)
                return;

            EraseBar(index);

            var t0 = Bars.OpenTimes[index];
            var span = BarSpan(index);
            var rows = fp.Cells.Keys.OrderBy(k => k).ToList();

            if (MinRowVolumePercent > 0)
            {
                var barTotal = fp.TotalBuy + fp.TotalSell;
                var threshold = barTotal * MinRowVolumePercent / 100.0;
                var significant = rows.Where(r => fp.Cells[r].Bid + fp.Cells[r].Ask >= threshold).ToList();
                if (significant.Count > 0)
                    rows = significant;
            }

            if (rows.Count > MaxRows)
            {
                var poc = PocCell(fp);
                var center = rows.IndexOf(poc);
                var start = Math.Max(0, Math.Min(center - MaxRows / 2, rows.Count - MaxRows));
                rows = rows.GetRange(start, MaxRows);
            }

            var buyImb = new bool[rows.Count];
            var sellImb = new bool[rows.Count];
            for (var i = 0; i < rows.Count; i++)
            {
                var c = fp.Cells[rows[i]];
                if (i > 0 && c.Ask > 0 && c.Ask >= ImbalanceRatio * fp.Cells[rows[i - 1]].Bid)
                    buyImb[i] = true;
                if (i < rows.Count - 1 && c.Bid > 0 && c.Bid >= ImbalanceRatio * fp.Cells[rows[i + 1]].Ask)
                    sellImb[i] = true;
            }

            if (ShowPoc)
            {
                var poc = PocCell(fp) * _step;
                var rect = Chart.DrawRectangle(Pfx + index + "_poc", t0, poc - _step / 2, t0 + span, poc + _step / 2, Color.FromArgb(60, PocColor.R, PocColor.G, PocColor.B));
                rect.IsFilled = true;
                rect.Thickness = 0;
                Track(index, rect.Name);
            }

            for (var i = 0; i < rows.Count; i++)
            {
                var price = rows[i] * _step;
                var c = fp.Cells[rows[i]];

                if (Layout == CellLayout.Compact)
                {
                    var color = buyImb[i] ? BuyImbalanceColor : sellImb[i] ? SellImbalanceColor : NeutralColor;
                    var txt = Chart.DrawText(Pfx + index + "_c" + i, FormatVolume(c.Bid) + "x" + FormatVolume(c.Ask), t0 + TimeSpan.FromTicks(span.Ticks / 2), price, color);
                    txt.FontSize = FontSize;
                    txt.VerticalAlignment = VerticalAlignment.Center;
                    txt.HorizontalAlignment = HorizontalAlignment.Center;
                    Track(index, txt.Name);
                    continue;
                }

                var bidTxt = Chart.DrawText(Pfx + index + "_b" + i, FormatVolume(c.Bid), t0 + TimeSpan.FromTicks((long)(span.Ticks * 0.28)), price, sellImb[i] ? SellImbalanceColor : BidColor);
                bidTxt.FontSize = FontSize;
                bidTxt.VerticalAlignment = VerticalAlignment.Center;
                bidTxt.HorizontalAlignment = HorizontalAlignment.Right;
                Track(index, bidTxt.Name);

                var askTxt = Chart.DrawText(Pfx + index + "_a" + i, FormatVolume(c.Ask), t0 + TimeSpan.FromTicks((long)(span.Ticks * 0.72)), price, buyImb[i] ? BuyImbalanceColor : AskColor);
                askTxt.FontSize = FontSize;
                askTxt.VerticalAlignment = VerticalAlignment.Center;
                askTxt.HorizontalAlignment = HorizontalAlignment.Left;
                Track(index, askTxt.Name);
            }

            if (ShowStacked)
            {
                DrawStack(index, t0, span, rows, buyImb, true);
                DrawStack(index, t0, span, rows, sellImb, false);
            }

            if (ShowDelta)
            {
                var delta = fp.TotalBuy - fp.TotalSell;
                var sign = delta > 0 ? "+" : delta < 0 ? "-" : "";
                var color = delta >= 0 ? PosDeltaColor : NegDeltaColor;
                var txt = Chart.DrawText(Pfx + index + "_d", sign + FormatVolume(Math.Abs(delta)), t0 + TimeSpan.FromTicks(span.Ticks / 2), Bars.LowPrices[index] - _step * 1.5, color);
                txt.FontSize = FontSize;
                txt.VerticalAlignment = VerticalAlignment.Top;
                txt.HorizontalAlignment = HorizontalAlignment.Center;
                Track(index, txt.Name);
            }
        }

        private void DrawStack(int index, DateTime t0, TimeSpan span, List<long> rows, bool[] flags, bool isBuy)
        {
            var color = isBuy ? BuyImbalanceColor : SellImbalanceColor;
            var i = 0;
            while (i < rows.Count)
            {
                if (!flags[i])
                {
                    i++;
                    continue;
                }
                var j = i;
                while (j + 1 < rows.Count && flags[j + 1])
                    j++;
                if (j - i + 1 >= StackedRows)
                {
                    var top = rows[j] * _step + _step / 2;
                    var bottom = rows[i] * _step - _step / 2;
                    var rect = Chart.DrawRectangle(Pfx + index + "_s" + (isBuy ? "u" : "d") + i, t0, bottom, t0 + span, top, Color.FromArgb(200, color.R, color.G, color.B));
                    rect.IsFilled = false;
                    rect.Thickness = 2;
                    Track(index, rect.Name);
                }
                i = j + 1;
            }
        }

        private long PocCell(BarFootprint fp)
        {
            long best = 0;
            long bestVol = -1;
            foreach (var kv in fp.Cells)
            {
                var vol = kv.Value.Bid + kv.Value.Ask;
                if (vol > bestVol || (vol == bestVol && kv.Key > best))
                {
                    bestVol = vol;
                    best = kv.Key;
                }
            }
            return best;
        }

        private TimeSpan BarSpan(int index)
        {
            if (index + 1 < Bars.Count)
            {
                var d = Bars.OpenTimes[index + 1] - Bars.OpenTimes[index];
                if (d > TimeSpan.Zero)
                    return d;
            }
            if (Bars.Count >= 2)
            {
                var d = Bars.OpenTimes.LastValue - Bars.OpenTimes.Last(1);
                if (d > TimeSpan.Zero)
                    return d;
            }
            return TimeSpan.FromMinutes(5);
        }

        private string FormatVolume(double v)
        {
            switch (VolFormat)
            {
                case VolumeFormat.Raw:
                    return ((long)v).ToString("0", CultureInfo.InvariantCulture);
                case VolumeFormat.Thousands:
                    return (v / 1000.0).ToString("0.#", CultureInfo.InvariantCulture);
                default:
                    if (v >= 1000000)
                        return (v / 1000000.0).ToString("0.0M", CultureInfo.InvariantCulture);
                    if (v >= 10000)
                        return (v / 1000.0).ToString("0.#k", CultureInfo.InvariantCulture);
                    return ((long)v).ToString("0", CultureInfo.InvariantCulture);
            }
        }

        private void Track(int index, string name)
        {
            List<string> list;
            if (!_objects.TryGetValue(index, out list))
            {
                list = new List<string>();
                _objects[index] = list;
            }
            list.Add(name);
        }

        private void EraseBar(int index)
        {
            List<string> list;
            if (!_objects.TryGetValue(index, out list))
                return;
            foreach (var name in list)
                Chart.RemoveObject(name);
            _objects.Remove(index);
        }
    }
}
