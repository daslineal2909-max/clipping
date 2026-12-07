// Stacked Imbalances für Quantower
// Sucht in jeder Kerze mehrere Preisstufen direkt übereinander, auf denen die Käufer (bzw. Verkäufer)
// deutlich überwiegen, und zeichnet daraus eine Zone, die nach rechts verlängert wird,
// bis der Preis sie berührt bzw. durchbricht.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using TradingPlatform.BusinessLayer;
using TradingPlatform.BusinessLayer.Chart;

namespace BubblesIndicator
{
    public class StackedImbalances : Indicator, IVolumeAnalysisIndicator
    {
        #region Einstellungen

        [InputParameter("Imbalance-Verhältnis (z.B. 3 = 300%)", 10, 1.1, 50, 0.1, 1)]
        public double Ratio = 3.0;

        [InputParameter("Min. Volumen auf der Stufe", 20, 0, 100000000, 1, 0)]
        public double MinLevelVolume = 10;

        [InputParameter("Anzahl Stufen übereinander (Stack)", 30, 2, 20, 1, 0)]
        public int StackCount = 3;

        [InputParameter("Diagonal vergleichen (Standard bei Footprint)", 40)]
        public bool Diagonal = true;

        [InputParameter("Zone endet schon bei Berührung", 50)]
        public bool EndOnTouch = false;

        [InputParameter("Beendete Zonen weiter anzeigen", 60)]
        public bool ShowEndedZones = true;

        [InputParameter("Zone max. verlängern (Bars)", 70, 1, 5000, 1, 0)]
        public int MaxExtendBars = 500;

        [InputParameter("Zonen suchen: Bars links vom sichtbaren Bereich", 80, 0, 5000, 1, 0)]
        public int LookbackBars = 500;

        [InputParameter("Kauf-Zonen Farbe", 90)]
        public Color BuyColor = Color.FromArgb(0, 200, 120);

        [InputParameter("Verkauf-Zonen Farbe", 100)]
        public Color SellColor = Color.FromArgb(230, 60, 60);

        [InputParameter("Deckkraft (%)", 110, 5, 100, 1, 0)]
        public int Opacity = 30;

        #endregion

        public StackedImbalances()
        {
            Name = "Stacked Imbalances";
            Description = "Zonen aus mehreren Imbalances übereinander (Unterstützung/Widerstand)";
            SeparateWindow = false;
            OnBackGround = true;
        }

        // Sorgt dafür, dass Quantower die Volumen pro Preisstufe berechnet.
        public bool IsRequirePriceLevelsCalculation => true;

        public void VolumeAnalysisData_Loaded() { }

        protected override void OnUpdate(UpdateArgs args) { }

        private sealed class Zone
        {
            public int BarIndex;
            public double Low;   // untere Kante der Zone (Preis)
            public double High;  // obere Kante der Zone (Preis)
            public bool IsBuy;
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

            int start = Math.Max(0, left - LookbackBars);
            int alpha = (int)Math.Round(255 * Math.Max(5, Math.Min(100, Opacity)) / 100.0);
            float barWidth = CurrentChart.BarsWidth;

            gr.SetClip(rect);
            using (var buyBrush = new SolidBrush(Color.FromArgb(alpha, BuyColor)))
            using (var sellBrush = new SolidBrush(Color.FromArgb(alpha, SellColor)))
            using (var buyPen = new Pen(BuyColor, 1f))
            using (var sellPen = new Pen(SellColor, 1f))
            {
                for (int i = start; i <= right; i++)
                {
                    foreach (var zone in FindZones(i))
                    {
                        int endIndex = FindEndIndex(zone, count);
                        bool ended = endIndex >= 0;

                        if (ended && !ShowEndedZones)
                            continue;
                        if (ended && endIndex < left)
                            continue;

                        var startBar = GetBar(zone.BarIndex);
                        float x1 = (float)conv.GetChartX(startBar.TimeLeft);
                        float x2;
                        if (ended)
                            x2 = (float)conv.GetChartX(GetBar(endIndex).TimeLeft) + barWidth;
                        else
                        {
                            int capIndex = zone.BarIndex + MaxExtendBars;
                            x2 = capIndex < count
                                ? (float)conv.GetChartX(GetBar(capIndex).TimeLeft) + barWidth
                                : rect.Right;
                        }

                        float yTop = (float)conv.GetChartY(zone.High);
                        float yBottom = (float)conv.GetChartY(zone.Low);
                        float h = Math.Max(1f, yBottom - yTop);
                        float w = Math.Max(1f, x2 - x1);

                        gr.FillRectangle(zone.IsBuy ? buyBrush : sellBrush, x1, yTop, w, h);
                        gr.DrawRectangle(zone.IsBuy ? buyPen : sellPen, x1, yTop, w, h);
                    }
                }
            }
            gr.ResetClip();
        }

        private HistoryItemBar GetBar(int index) =>
            HistoricalData[index, SeekOriginHistory.Begin] as HistoryItemBar;

        // Liefert den Index der Kerze, an der die Zone endet, oder -1 wenn sie noch aktiv ist.
        private int FindEndIndex(Zone zone, int count)
        {
            int last = Math.Min(count - 1, zone.BarIndex + MaxExtendBars);
            for (int j = zone.BarIndex + 1; j <= last; j++)
            {
                var bar = GetBar(j);
                if (bar == null)
                    continue;

                if (zone.IsBuy)
                {
                    // Kauf-Zone = Unterstützung unterhalb des Preises
                    if (EndOnTouch ? bar.Low <= zone.High : bar.Close < zone.Low)
                        return j;
                }
                else
                {
                    // Verkauf-Zone = Widerstand oberhalb des Preises
                    if (EndOnTouch ? bar.High >= zone.Low : bar.Close > zone.High)
                        return j;
                }
            }
            return -1;
        }

        private List<Zone> FindZones(int barIndex)
        {
            var result = new List<Zone>();
            var bar = GetBar(barIndex);
            var levels = bar?.VolumeAnalysisData?.PriceLevels;
            if (levels == null || levels.Count < StackCount)
                return result;

            var prices = levels.Keys.OrderBy(p => p).ToArray();
            int n = prices.Length;
            double step = GetStep(prices);
            double tol = step * 0.5;

            var buy = new double[n];
            var sell = new double[n];
            for (int k = 0; k < n; k++)
            {
                var item = levels[prices[k]];
                buy[k] = item.BuyVolume;
                sell[k] = item.SellVolume;
            }

            var buyImb = new bool[n];
            var sellImb = new bool[n];
            for (int k = 0; k < n; k++)
            {
                if (Diagonal)
                {
                    // Käufer auf Preis P gegen Verkäufer eine Stufe darunter
                    double sellBelow = (k > 0 && Math.Abs(prices[k] - step - prices[k - 1]) < tol) ? sell[k - 1] : 0;
                    // Verkäufer auf Preis P gegen Käufer eine Stufe darüber
                    double buyAbove = (k < n - 1 && Math.Abs(prices[k] + step - prices[k + 1]) < tol) ? buy[k + 1] : 0;
                    buyImb[k] = IsImbalance(buy[k], sellBelow);
                    sellImb[k] = IsImbalance(sell[k], buyAbove);
                }
                else
                {
                    buyImb[k] = IsImbalance(buy[k], sell[k]);
                    sellImb[k] = IsImbalance(sell[k], buy[k]);
                }
            }

            CollectStacks(result, barIndex, prices, buyImb, step, tol, true);
            CollectStacks(result, barIndex, prices, sellImb, step, tol, false);
            return result;
        }

        private bool IsImbalance(double own, double other)
        {
            if (own <= 0 || own < MinLevelVolume)
                return false;
            return other <= 0 || own >= Ratio * other;
        }

        private void CollectStacks(List<Zone> result, int barIndex, double[] prices, bool[] flags,
            double step, double tol, bool isBuy)
        {
            int runStart = -1;
            for (int k = 0; k <= prices.Length; k++)
            {
                bool continues = k < prices.Length && flags[k] &&
                                 (runStart < 0 || Math.Abs(prices[k] - prices[k - 1] - step) < tol);

                if (continues)
                {
                    if (runStart < 0)
                        runStart = k;
                    continue;
                }

                if (runStart >= 0 && k - runStart >= StackCount)
                {
                    result.Add(new Zone
                    {
                        BarIndex = barIndex,
                        Low = prices[runStart] - step / 2,
                        High = prices[k - 1] + step / 2,
                        IsBuy = isBuy
                    });
                }

                // Neue Reihe kann direkt bei k beginnen (falls k selbst eine Imbalance ist, aber eine Lücke davor war)
                runStart = (k < prices.Length && flags[k]) ? k : -1;
            }
        }

        private double GetStep(double[] prices)
        {
            double step = double.MaxValue;
            for (int k = 1; k < prices.Length; k++)
            {
                double d = prices[k] - prices[k - 1];
                if (d > 1e-12 && d < step)
                    step = d;
            }
            if (step == double.MaxValue)
                step = Symbol?.TickSize ?? 1;
            return step;
        }
    }
}
