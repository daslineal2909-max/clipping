// Absorption-Detektor für Quantower
// Markiert Kerzen mit sehr viel Volumen, bei denen sich der Preis aber kaum bewegt.
// Richtung über das Delta:
//   - viele aggressive Verkäufer, Preis fällt trotzdem nicht  -> Kauf-Absorption (bullisch, grün)
//   - viele aggressive Käufer,   Preis steigt trotzdem nicht  -> Verkauf-Absorption (bärisch, rot)
// Markiert wird die Preisstufe der Kerze, auf der die aggressive Seite am meisten gehandelt hat.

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

        [InputParameter("Durchschnitt über X Bars", 10, 3, 500, 1, 0)]
        public int AverageBars = 20;

        [InputParameter("Volumen mind. x-fach Durchschnitt", 20, 1, 20, 0.1, 1)]
        public double VolumeFactor = 2.0;

        [InputParameter("Kerzengröße max. x-fach Durchschnitt", 30, 0.05, 5, 0.05, 2)]
        public double RangeFactor = 0.7;

        [InputParameter("Delta mind. % vom Volumen (für Richtung)", 40, 0, 100, 1, 0)]
        public int MinDeltaPercent = 10;

        [InputParameter("Auch neutrale Absorption zeigen (gelb)", 50)]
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
                for (int i = start; i <= end; i++)
                {
                    if (!TryGetSignal(i, out var s))
                        continue;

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
            }

            gr.ResetClip();
            gr.SmoothingMode = oldSmoothing;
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
                sumVol += b.Volume;
                sumRange += b.High - b.Low;
                n++;
            }
            if (n == 0) return false;

            double avgVol = sumVol / n;
            double avgRange = sumRange / n;
            if (avgVol <= 0) return false;

            double vol = bar.Volume;
            double range = bar.High - bar.Low;

            // Viel Aufwand (Volumen) ...
            if (vol < VolumeFactor * avgVol) return false;
            // ... aber wenig Ergebnis (Bewegung)
            if (avgRange > 0 && range > RangeFactor * avgRange) return false;

            var va = bar.VolumeAnalysisData;
            double delta = va?.Total != null ? va.Total.Delta : 0;
            double deltaPct = vol > 0 ? 100.0 * delta / vol : 0;

            int side;
            if (deltaPct <= -MinDeltaPercent) side = 1;       // Verkäufer aggressiv, Preis hält -> bullisch
            else if (deltaPct >= MinDeltaPercent) side = -1;  // Käufer aggressiv, Preis hält -> bärisch
            else side = 0;

            if (side == 0 && !ShowNeutral)
                return false;

            signal = new Signal
            {
                BarIndex = i,
                Side = side,
                VolumeRatio = vol / avgVol,
                Price = FindAbsorptionPrice(bar, side)
            };
            return true;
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
