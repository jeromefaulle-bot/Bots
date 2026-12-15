using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using cAlgo.API;
using cAlgo.API.Internals;

namespace cAlgo
{
    [Indicator(IsOverlay = true, AccessRights = AccessRights.None, AutoRescale = false)]
    public class ProfessionalDom : Indicator
    {
        public enum VolumeDisplay
        {
            Units,
            Lots,
            Millions
        }

        [Parameter("Levels Per Side", DefaultValue = 10, MinValue = 1, MaxValue = 21, Group = "Depth")]
        public int Levels { get; set; }

        [Parameter("Volume Display", DefaultValue = VolumeDisplay.Lots, Group = "Depth")]
        public VolumeDisplay VolumeUnit { get; set; }

        [Parameter("Max Bar Width (bars)", DefaultValue = 10, MinValue = 1, MaxValue = 40, Group = "Layout")]
        public int MaxWidthBars { get; set; }

        [Parameter("Right Offset (bars)", DefaultValue = 1, MinValue = 0, MaxValue = 10, Group = "Layout")]
        public int RightOffsetBars { get; set; }

        [Parameter("Font Size", DefaultValue = 14, MinValue = 8, MaxValue = 28, Group = "Layout")]
        public int FontSize { get; set; }

        [Parameter("Bid Color", DefaultValue = "ForestGreen", Group = "Colors")]
        public Color BidColor { get; set; }

        [Parameter("Ask Color", DefaultValue = "FireBrick", Group = "Colors")]
        public Color AskColor { get; set; }

        [Parameter("Text Color", DefaultValue = "Gainsboro", Group = "Colors")]
        public Color TextColor { get; set; }

        [Parameter("Imbalance Color", DefaultValue = "Gold", Group = "Colors")]
        public Color ImbalanceColor { get; set; }

        [Parameter("Show Spread", DefaultValue = true, Group = "Display")]
        public bool ShowSpread { get; set; }

        [Parameter("Show Cumulative", DefaultValue = true, Group = "Display")]
        public bool ShowCumulative { get; set; }

        [Parameter("Imbalance Ratio Alert", DefaultValue = 2.0, MinValue = 1.0, Group = "Display")]
        public double ImbalanceRatio { get; set; }

        private sealed class Level
        {
            public double Price;
            public double Volume;
        }

        private MarketDepth _depth;
        private List<Level> _bids;
        private List<Level> _asks;
        private readonly HashSet<string> _objects = new HashSet<string>();
        private long _nextRenderTicks;
        private const string Pfx = "ProDom_";

        protected override void OnStart()
        {
            _depth = MarketData.GetMarketDepth(SymbolName);
            _depth.Updated += OnDepthUpdated;
            RefreshSnapshot();
            Render();
        }

        protected override void OnDestroy()
        {
            if (_depth != null)
                _depth.Updated -= OnDepthUpdated;
            ClearAll();
        }

        private void OnDepthUpdated()
        {
            RefreshSnapshot();
            var now = DateTime.UtcNow.Ticks;
            if (now < _nextRenderTicks)
                return;
            _nextRenderTicks = now + 80 * TimeSpan.TicksPerMillisecond;
            Render();
        }

        private void RefreshSnapshot()
        {
            _bids = Aggregate(_depth.BidEntries, true);
            _asks = Aggregate(_depth.AskEntries, false);
        }

        private static List<Level> Aggregate(IEnumerable<MarketDepthEntry> entries, bool descending)
        {
            var map = new Dictionary<long, double>();
            foreach (var e in entries)
            {
                var key = (long)Math.Round(e.Price / Symbol.TickSize);
                double vol;
                map.TryGetValue(key, out vol);
                map[key] = vol + e.VolumeInUnits;
            }

            var list = map
                .Select(kv => new Level { Price = kv.Key * Symbol.TickSize, Volume = kv.Value })
                .OrderBy(l => l.Price)
                .ToList();

            if (descending)
                list.Reverse();

            if (list.Count > Levels)
                list.RemoveRange(Levels, list.Count - Levels);

            return list;
        }

        private void Render()
        {
            ClearAll();
            if (_bids == null || _asks == null || (_bids.Count == 0 && _asks.Count == 0) || Bars.Count < 2)
                return;

            var span = BarSpan();
            var anchor = Bars.OpenTimes.LastValue + TimeSpan.FromTicks(span.Ticks * (RightOffsetBars + 1));

            var maxVol = 0.0;
            foreach (var l in _bids.Concat(_asks))
                if (l.Volume > maxVol)
                    maxVol = l.Volume;

            DrawSide(_bids, anchor, span, maxVol, true);
            DrawSide(_asks, anchor, span, maxVol, false);
            DrawHeader();
        }

        private void DrawSide(List<Level> levels, DateTime anchor, TimeSpan span, double maxVol, bool isBid)
        {
            var step = SideStep(levels);
            var baseColor = isBid ? BidColor : AskColor;
            var tag = isBid ? "B" : "A";
            var cumulative = 0.0;

            for (var i = 0; i < levels.Count; i++)
            {
                var lvl = levels[i];
                cumulative += lvl.Volume;

                var frac = maxVol > 0 ? lvl.Volume / maxVol : 0.0;
                var widthFrac = 0.06 + 0.94 * frac;
                var barEnd = anchor + TimeSpan.FromTicks((long)(span.Ticks * widthFrac * MaxWidthBars));
                var alpha = (int)(80 + 150 * frac);
                var fill = Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B);

                var rect = Chart.DrawRectangle(Pfx + "r" + tag + i, anchor, lvl.Price - step * 0.4, barEnd, lvl.Price + step * 0.4, fill);
                rect.IsFilled = true;
                rect.Thickness = 0;
                Track(rect.Name);

                var lbl = Chart.DrawText(Pfx + "t" + tag + i, FormatVolume(lvl.Volume), barEnd + TimeSpan.FromTicks(span.Ticks / 8), lvl.Price, TextColor);
                lbl.FontSize = FontSize;
                lbl.VerticalAlignment = VerticalAlignment.Center;
                lbl.HorizontalAlignment = HorizontalAlignment.Left;
                Track(lbl.Name);

                if (ShowCumulative)
                {
                    var cum = Chart.DrawText(Pfx + "c" + tag + i, FormatVolume(cumulative), anchor - TimeSpan.FromTicks(span.Ticks / 8), lvl.Price, Color.FromArgb(170, TextColor.R, TextColor.G, TextColor.B));
                    cum.FontSize = FontSize;
                    cum.VerticalAlignment = VerticalAlignment.Center;
                    cum.HorizontalAlignment = HorizontalAlignment.Right;
                    Track(cum.Name);
                }
            }
        }

        private void DrawHeader()
        {
            if (_bids.Count == 0 || _asks.Count == 0)
                return;

            var bidTotal = _bids.Sum(l => l.Volume);
            var askTotal = _asks.Sum(l => l.Volume);
            var spreadPips = (_asks[0].Price - _bids[0].Price) / Symbol.PipSize;

            var header = "DOM  " + FormatVolume(bidTotal) + "  x  " + FormatVolume(askTotal);
            if (ShowSpread)
                header += "   |   Spread " + spreadPips.ToString("0.#", CultureInfo.InvariantCulture) + " pips";

            var ratio = askTotal > 0 ? bidTotal / askTotal : 0.0;
            var headerColor = TextColor;
            if (ratio >= ImbalanceRatio || (ratio > 0 && ratio <= 1.0 / ImbalanceRatio))
                headerColor = ImbalanceColor;

            var txt = Chart.DrawStaticText(Pfx + "hdr", header, VerticalAlignment.Bottom, HorizontalAlignment.Right, headerColor);
            Track(txt.Name);
        }

        private double SideStep(List<Level> levels)
        {
            var step = Symbol.TickSize;
            for (var i = 1; i < levels.Count; i++)
            {
                var gap = Math.Abs(levels[i].Price - levels[i - 1].Price);
                if (gap > Symbol.TickSize * 0.5 && gap < step)
                    step = gap;
            }
            return step;
        }

        private TimeSpan BarSpan()
        {
            var d = Bars.OpenTimes.LastValue - Bars.OpenTimes.Last(1);
            return d > TimeSpan.Zero ? d : TimeSpan.FromMinutes(1);
        }

        private string FormatVolume(double units)
        {
            switch (VolumeUnit)
            {
                case VolumeDisplay.Lots:
                    return Symbol.VolumeInUnitsToQuantity(units).ToString("0.0##", CultureInfo.InvariantCulture);
                case VolumeDisplay.Millions:
                    return (units / 1000000.0).ToString("0.00M", CultureInfo.InvariantCulture);
                default:
                    return units.ToString("N0", CultureInfo.InvariantCulture);
            }
        }

        private void Track(string name)
        {
            _objects.Add(name);
        }

        private void ClearAll()
        {
            foreach (var name in _objects)
                Chart.RemoveObject(name);
            _objects.Clear();
        }
    }
}
