// Absorption-Detektor für Quantower
//
// Methode "Am Hoch/Tief" (Standard):
//   - Am Tief der Kerze wird viel aggressiv verkauft, die Kerze schließt aber deutlich höher
//     -> die Verkäufer wurden absorbiert -> Kauf-Absorption (bullisch, grün)
//   - Am Hoch der Kerze wird viel aggressiv gekauft, die Kerze schließt aber deutlich tiefer
//     -> die Käufer wurden absorbiert -> Verkauf-Absorption (bärisch, rot)
//
// Methode "Ganze Kerze":
//   - Kerze mit viel Volumen, aber kleiner Bewegung. Richtung über das Delta.
//
// Markiert wird die Preisstufe, auf der die aggressive Seite am meisten gehandelt hat.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using TradingPlatform.BusinessLayer;
using TradingPlatform.BusinessLayer.Chart;

namespace BubblesIndicator
{
    public class AbsorptionDetector : Indicator, IVolumeAnalysisIndicator
    {
        #region Einstellungen

        [InputParameter("Methode", 5, variants: new object[] { "Am Hoch/Tief (empfohlen)", 0, "Ganze Kerze", 1 })]
        public int Mode = 0;

        [InputParameter("Durchschnitt über X Bars", 10, 3, 500, 1, 0)]
        public int AverageBars = 20;

        [InputParameter("Volumen mind. x-fach Durchschnitt", 20, 0, 20, 0.1, 1)]
        public double VolumeFactor = 1.2;

        [InputParameter("[Hoch/Tief] Anzahl Preisstufen am Rand", 22, 1, 20, 1, 0)]
        public int EdgeLevels = 3;

        [InputParameter("[Hoch/Tief] Aggressives Volumen am Rand mind. % der Kerze", 24, 1, 100, 1, 0)]
        public int EdgeSharePercent = 20;

        [InputParameter("[Hoch/Tief] Schluss mind. % der Kerze vom Rand weg", 26, 0, 100, 1, 0)]
        public int RejectPercent = 50;

        [InputParameter("[Ganze Kerze] Kerzengröße max. x-fach Durchschnitt", 30, 0.05, 5, 0.05, 2)]
        public double RangeFactor = 0.8;

        [InputParameter("[Ganze Kerze] Delta mind. % vom Volumen", 40, 0, 100, 1, 0)]
        public int MinDeltaPercent = 10;

        [InputParameter("[Ganze Kerze] Auch neutrale zeigen (gelb)", 50)]
        public bool ShowNeutral = false;

        [InputParameter("Nur abgeschlossene Kerzen", 60)]
        public bool OnlyClosedBars = true;

        [InputParameter("Linie nach rechts verlängern (Bars, 0 = aus)", 70, 0, 2000, 1, 0)]
        public int ExtendBars = 30;

        [InputParameter("Linie endet, wenn Preis jenseits schließt", 80)]
        public bool EndLineOnBreak = true;

        [InputParameter("Markergröße (px)", 90, 3, 40, 1, 0)]
        public int MarkerSize = 7;

        [InputParameter("Volumen-Faktor als Text anzeigen", 100)]
        public bool ShowLabel = true;

        [InputParameter("Status-Zeile oben links anzeigen", 105)]
        public bool ShowStatus = true;

        [InputParameter("Kauf-Absorption Farbe", 110)]
        public Color BullColor = Color.FromArgb(0, 200, 120);

        [InputParameter("Verkauf-Absorption Farbe", 120)]
        public Color BearColor = Color.FromArgb(230, 60, 60);

        [InputParameter("Neutral Farbe", 130)]
        public Color NeutralColor = Color.Gold;

        #endregion

        public AbsorptionDetector()
        {
            Name = "Absorption Detector";
            Description = "Viel Volumen, wenig Bewegung: dort hält jemand dagegen";
            SeparateWindow = false;
            OnBackGround = false;
        }

        public bool IsRequirePriceLevelsCalculation => true;

        public void VolumeAnalysisData_Loaded() { }

        protected override void OnUpdate(UpdateArgs args) { }

        private struct Signal
        {
            public int BarIndex;
            public double Price;
            public int Side;         // 1 = bullisch, -1 = bärisch, 0 = neutral
            public double VolumeRatio;
        }

        public override void OnPaintChart(PaintChartEventArgs args)
        {
            base.OnPaintChart(args);

            if (CurrentChart == null || HistoricalData == null || HistoricalData.Count == 0)
                return;

            var mainWindow = CurrentChart.MainWindow;
            var conv = mainWindow.CoordinatesConverter;
            var rect = mainWindow.ClientRectangle;
            var gr = args.Graphics;
            int count = HistoricalData.Count;

            int left = (int)Math.Floor(conv.GetBarIndex(conv.GetTime(rect.Left)));
            int right = (int)Math.Ceiling(conv.GetBarIndex(conv.GetTime(rect.Right)));
            left = Math.Max(0, left);
            right = Math.Min(count - 1, right);
            if (right < 0)
                return;

            int lastAllowed = OnlyClosedBars ? count - 2 : count - 1;
            int start = Math.Max(AverageBars, left - ExtendBars);
            int end = Math.Min(right, lastAllowed);

            float barWidth = CurrentChart.BarsWidth;
            float half = barWidth / 2f;

            var oldSmoothing = gr.SmoothingMode;
            gr.SmoothingMode = SmoothingMode.AntiAlias;
            gr.SetClip(rect);

            using (var bullBrush = new SolidBrush(BullColor))
            using (var bearBrush = new SolidBrush(BearColor))
            using (var neutralBrush = new SolidBrush(NeutralColor))
            using (var bullPen = new Pen(BullColor, 1.5f) { DashStyle = DashStyle.Dash })
            using (var bearPen = new Pen(BearColor, 1.5f) { DashStyle = DashStyle.Dash })
            using (var neutralPen = new Pen(NeutralColor, 1.5f) { DashStyle = DashStyle.Dash })
            using (var font = new Font("Segoe UI", 8f, FontStyle.Bold))
            {
                int signals = 0, barsWithLevels = 0, barsWithVolume = 0, visibleBars = 0;
                for (int i = left; i <= right; i++)
                {
                    var vb = GetBar(i);
                    if (vb == null) continue;
                    visibleBars++;
                    if (vb.VolumeAnalysisData?.PriceLevels != null && vb.VolumeAnalysisData.PriceLevels.Count > 0) barsWithLevels++;
                    if (GetVolume(vb) > 0) barsWithVolume++;
                }

                for (int i = start; i <= end; i++)
                {
                    if (!TryGetSignal(i, out var s))
                        continue;
                    if (i >= left) signals++;

                    Brush brush = s.Side > 0 ? bullBrush : s.Side < 0 ? bearBrush : neutralBrush;
                    Pen pen = s.Side > 0 ? bullPen : s.Side < 0 ? bearPen : neutralPen;

                    var bar = GetBar(i);
                    float x = (float)conv.GetChartX(bar.TimeLeft) + half;
                    float y = (float)conv.GetChartY(s.Price);

                    // Linie nach rechts
                    if (ExtendBars > 0)
                    {
                        int lineEnd = FindLineEnd(s, count);
                        float x2 = (float)conv.GetChartX(GetBar(lineEnd).TimeLeft) + barWidth;
                        if (x2 > x)
                            gr.DrawLine(pen, x, y, x2, y);
                    }

                    // Raute als Marker
                    float m = MarkerSize;
                    var diamond = new[]
                    {
                        new PointF(x, y - m), new PointF(x + m, y),
                        new PointF(x, y + m), new PointF(x - m, y)
                    };
                    gr.FillPolygon(brush, diamond);
                    gr.DrawPolygon(Pens.Black, diamond);

                    if (ShowLabel)
                    {
                        string text = s.VolumeRatio.ToString("0.0", CultureInfo.InvariantCulture) + "x";
                        float ty = s.Side >= 0 ? y + m + 2 : y - m - 2 - font.Height;
                        var size = gr.MeasureString(text, font);
                        gr.DrawString(text, font, brush, x - size.Width / 2, ty);
                    }
                }

                if (ShowStatus)
                {
                    string status = $"Absorption: {signals} Signale im Bild | Bars sichtbar: {visibleBars} | " +
                                    $"mit Volumen: {barsWithVolume} | mit Preisstufen-Daten: {barsWithLevels}";
                    gr.DrawString(status, font, Brushes.Gray, rect.Left + 8, rect.Top + 22);
                }
            }

            gr.ResetClip();
            gr.SmoothingMode = oldSmoothing;
        }

        // Volumen aus der Volume-Analyse (passt zu den Preisstufen), sonst Kerzen-Volumen
        private static double GetVolume(HistoryItemBar bar)
        {
            double v = bar.VolumeAnalysisData?.Total?.Volume ?? 0;
            return v > 0 ? v : bar.Volume;
        }

        private HistoryItemBar GetBar(int index) =>
            HistoricalData[index, SeekOriginHistory.Begin] as HistoryItemBar;

        private bool TryGetSignal(int i, out Signal signal)
        {
            signal = default;
            var bar = GetBar(i);
            if (bar == null || i < AverageBars)
                return false;

            // Durchschnittliches Volumen und durchschnittliche Kerzengröße der vorherigen Bars
            double sumVol = 0, sumRange = 0;
            int n = 0;
            for (int j = i - AverageBars; j < i; j++)
            {
                var b = GetBar(j);
                if (b == null) continue;
                sumVol += GetVolume(b);
                sumRange += b.High - b.Low;
                n++;
            }
            if (n == 0) return false;

            double avgVol = sumVol / n;
            double avgRange = sumRange / n;
            if (avgVol <= 0) return false;

            double vol = GetVolume(bar);
            double range = bar.High - bar.Low;

            // Genug Aufwand (Volumen)?
            if (vol < VolumeFactor * avgVol) return false;

            int side;
            double price;
            if (Mode == 0)
            {
                if (!TryEdgeAbsorption(bar, vol, range, out side, out price))
                    return false;
            }
            else
            {
                // Wenig Ergebnis (Bewegung)?
                if (avgRange > 0 && range > RangeFactor * avgRange) return false;

                var va = bar.VolumeAnalysisData;
                double delta = va?.Total != null ? va.Total.Delta : 0;
                double deltaPct = vol > 0 ? 100.0 * delta / vol : 0;

                if (deltaPct <= -MinDeltaPercent) side = 1;       // Verkäufer aggressiv, Preis hält -> bullisch
                else if (deltaPct >= MinDeltaPercent) side = -1;  // Käufer aggressiv, Preis hält -> bärisch
                else side = 0;

                if (side == 0 && !ShowNeutral)
                    return false;

                price = FindAbsorptionPrice(bar, side);
            }

            signal = new Signal
            {
                BarIndex = i,
                Side = side,
                VolumeRatio = vol / avgVol,
                Price = price
            };
            return true;
        }

        // Absorption am Rand der Kerze:
        // unten viel aggressives Verkaufen + Schluss weit oben  -> bullisch
        // oben  viel aggressives Kaufen    + Schluss weit unten -> bärisch
        private bool TryEdgeAbsorption(HistoryItemBar bar, double vol, double range, out int side, out double price)
        {
            side = 0;
            price = 0;

            var levels = bar.VolumeAnalysisData?.PriceLevels;
            if (levels == null || levels.Count == 0 || vol <= 0 || range <= 0)
                return false;

            var prices = new List<double>(levels.Keys);
            prices.Sort();
            int k = Math.Min(EdgeLevels, prices.Count);

            // Unterer Rand
            double sellLow = 0, buyLow = 0, bestLowVal = -1, bestLowPrice = bar.Low;
            for (int a = 0; a < k; a++)
            {
                var item = levels[prices[a]];
                sellLow += item.SellVolume;
                buyLow += item.BuyVolume;
                if (item.SellVolume > bestLowVal) { bestLowVal = item.SellVolume; bestLowPrice = prices[a]; }
            }

            // Oberer Rand
            double buyHigh = 0, sellHigh = 0, bestHighVal = -1, bestHighPrice = bar.High;
            for (int a = prices.Count - k; a < prices.Count; a++)
            {
                var item = levels[prices[a]];
                buyHigh += item.BuyVolume;
                sellHigh += item.SellVolume;
                if (item.BuyVolume > bestHighVal) { bestHighVal = item.BuyVolume; bestHighPrice = prices[a]; }
            }

            double minEdge = EdgeSharePercent / 100.0 * vol;
            double reject = RejectPercent / 100.0 * range;

            bool bull = sellLow >= minEdge && sellLow > buyLow && (bar.Close - bar.Low) >= reject;
            bool bear = buyHigh >= minEdge && buyHigh > sellHigh && (bar.High - bar.Close) >= reject;

            if (bull && bear)
            {
                // Beides gleichzeitig (selten): die stärkere Seite nehmen
                if (sellLow >= buyHigh) bear = false; else bull = false;
            }

            if (bull) { side = 1; price = bestLowPrice; return true; }
            if (bear) { side = -1; price = bestHighPrice; return true; }
            return false;
        }

        // Preisstufe, auf der die aggressive Seite am meisten gehandelt hat.
        private double FindAbsorptionPrice(HistoryItemBar bar, int side)
        {
            var levels = bar.VolumeAnalysisData?.PriceLevels;
            if (levels == null || levels.Count == 0)
                return side > 0 ? bar.Low : side < 0 ? bar.High : (bar.High + bar.Low) / 2;

            double bestPrice = (bar.High + bar.Low) / 2;
            double bestValue = double.MinValue;
            foreach (KeyValuePair<double, VolumeAnalysisItem> kv in levels)
            {
                double value = side > 0 ? kv.Value.SellVolume
                             : side < 0 ? kv.Value.BuyVolume
                             : kv.Value.Volume;
                if (value > bestValue)
                {
                    bestValue = value;
                    bestPrice = kv.Key;
                }
            }
            return bestPrice;
        }

        private int FindLineEnd(Signal s, int count)
        {
            int last = Math.Min(count - 1, s.BarIndex + ExtendBars);
            if (!EndLineOnBreak)
                return last;

            for (int j = s.BarIndex + 1; j <= last; j++)
            {
                var b = GetBar(j);
                if (b == null) continue;
                if (s.Side > 0 && b.Close < s.Price) return j;
                if (s.Side < 0 && b.Close > s.Price) return j;
            }
            return last;
        }
    }
}
