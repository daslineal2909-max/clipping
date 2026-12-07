// Big-Trades-Bubbles für Quantower
// Zeichnet Blasen an Preis/Zeit großer Trades. Größe = Volumen, Farbe = Aggressor (Kauf/Verkauf).
// Echtzeit über Symbol.NewLast, Historie über Tick-Daten (HistoryType.Last).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using TradingPlatform.BusinessLayer;
using TradingPlatform.BusinessLayer.Chart;

namespace BubblesIndicator
{
    public class BubblesIndicator : Indicator
    {
        #region Einstellungen

        [InputParameter("Mindestgröße (Kontrakte)", 10, 0.0001, 100000000, 0.0001, 4)]
        public double MinSize = 50;

        [InputParameter("Trades zusammenfassen", 20)]
        public bool AggregateTrades = true;

        [InputParameter("Zusammenfassen innerhalb (ms)", 30, 0, 5000, 1, 0)]
        public int AggregationMs = 50;

        [InputParameter("Historie laden (Stunden, 0 = aus)", 40, 0, 168, 1, 0)]
        public int HistoryHours = 6;

        [InputParameter("Min. Radius (px)", 50, 2, 100, 1, 0)]
        public int MinRadius = 4;

        [InputParameter("Max. Radius (px)", 60, 5, 200, 1, 0)]
        public int MaxRadius = 30;

        [InputParameter("Größe relativ zum sichtbaren Maximum", 65)]
        public bool RelativeScaling = true;

        [InputParameter("Referenz für Max. Radius (wenn nicht relativ)", 66, 0.0001, 100000000, 0.0001, 4)]
        public double ReferenceSize = 500;

        [InputParameter("Deckkraft (%)", 70, 5, 100, 1, 0)]
        public int Opacity = 55;

        [InputParameter("Kauf-Farbe", 80)]
        public Color BuyColor = Color.FromArgb(0, 200, 120);

        [InputParameter("Verkauf-Farbe", 90)]
        public Color SellColor = Color.FromArgb(230, 60, 60);

        [InputParameter("Neutral-Farbe (kein Aggressor)", 100)]
        public Color NeutralColor = Color.Gray;

        [InputParameter("Größe als Text anzeigen", 110)]
        public bool ShowLabels = true;

        [InputParameter("Max. gespeicherte Blasen", 120, 100, 200000, 100, 0)]
        public int MaxBubbles = 20000;

        #endregion

        private readonly object sync = new object();
        private readonly List<Bubble> bubbles = new List<Bubble>();
        private readonly List<PendingTrade> realtimeBuffer = new List<PendingTrade>();
        private Aggregator realtime;
        private bool historyReady;
        private CancellationTokenSource cts;

        public BubblesIndicator()
        {
            Name = "Big Trades Bubbles";
            Description = "Blasen für große Trades: Größe = Volumen, Farbe = Aggressor";
            SeparateWindow = false;
            OnBackGround = false;
        }

        protected override void OnInit()
        {
            lock (sync)
            {
                bubbles.Clear();
                realtimeBuffer.Clear();
                realtime = new Aggregator(MinSize, AggregateTrades, AggregationMs, AddBubble);
                historyReady = HistoryHours <= 0;
            }

            if (Symbol == null)
                return;

            Symbol.NewLast += OnNewLast;

            if (HistoryHours > 0)
            {
                cts = new CancellationTokenSource();
                var token = cts.Token;
                Task.Run(() => LoadHistory(token), token);
            }
        }

        protected override void OnUpdate(UpdateArgs args)
        {
            // Nichts zu berechnen: alles passiert in OnNewLast und OnPaintChart.
        }

        protected override void OnClear()
        {
            if (Symbol != null)
                Symbol.NewLast -= OnNewLast;

            cts?.Cancel();
            cts = null;

            lock (sync)
            {
                bubbles.Clear();
                realtimeBuffer.Clear();
            }
        }

        #region Daten

        private void OnNewLast(Symbol symbol, Last last)
        {
            var trade = new PendingTrade(last.Time, last.Price, last.Size, SideOf(last.AggressorFlag));

            lock (sync)
            {
                if (!historyReady)
                {
                    realtimeBuffer.Add(trade);
                    return;
                }
                realtime.Add(trade);
            }
        }

        private void LoadHistory(CancellationToken token)
        {
            var historyBubbles = new List<Bubble>();
            DateTime lastHistoryTime = DateTime.MinValue;

            try
            {
                DateTime to = Core.Instance.TimeUtils.DateTimeUtcNow;
                DateTime from = to.AddHours(-HistoryHours);

                HistoricalData ticks = Symbol.GetTickHistory(HistoryType.Last, from, to);
                if (ticks != null && !token.IsCancellationRequested)
                {
                    var agg = new Aggregator(MinSize, AggregateTrades, AggregationMs, historyBubbles.Add);

                    for (int i = 0; i < ticks.Count; i++)
                    {
                        if (token.IsCancellationRequested)
                            return;

                        if (ticks[i, SeekOriginHistory.Begin] is HistoryItemLast item)
                        {
                            agg.Add(new PendingTrade(item.TimeLeft, item.Price, item.Volume, SideOf(item.AggressorFlag)));
                            lastHistoryTime = item.TimeLeft;
                        }
                    }
                    agg.Flush();
                }
            }
            catch (Exception ex)
            {
                Core.Instance.Loggers.Log($"{Name}: Historie konnte nicht geladen werden: {ex.Message}", LoggingLevel.Error);
            }

            if (token.IsCancellationRequested)
                return;

            lock (sync)
            {
                bubbles.InsertRange(0, historyBubbles);
                TrimIfNeeded();

                // Trades, die während des Ladens live reinkamen, nachholen (ohne Doppelte).
                foreach (var t in realtimeBuffer)
                    if (t.Time > lastHistoryTime)
                        realtime.Add(t);

                realtimeBuffer.Clear();
                historyReady = true;
            }
        }

        // Wird nur innerhalb von lock(sync) aufgerufen (über realtime.Add).
        private void AddBubble(Bubble b)
        {
            bubbles.Add(b);
            TrimIfNeeded();
        }

        private void TrimIfNeeded()
        {
            int overflow = bubbles.Count - MaxBubbles;
            if (overflow > 0)
                bubbles.RemoveRange(0, overflow);
        }

        private static int SideOf(AggressorFlag flag)
        {
            if (flag == AggressorFlag.Buy) return 1;
            if (flag == AggressorFlag.Sell) return -1;
            return 0;
        }

        #endregion

        #region Zeichnen

        public override void OnPaintChart(PaintChartEventArgs args)
        {
            base.OnPaintChart(args);

            if (CurrentChart == null)
                return;

            var gr = args.Graphics;
            var rect = args.Rectangle;
            var conv = CurrentChart.MainWindow.CoordinatesConverter;
            float barHalf = CurrentChart.BarsWidth / 2f;

            // Sichtbare Blasen einsammeln
            var visible = new List<(Bubble b, float x, float y)>();
            lock (sync)
            {
                AddIfVisible(visible, bubbles, conv, rect, barHalf);
                var pending = realtime?.PendingBubble;
                if (pending.HasValue)
                    AddIfVisible(visible, new[] { pending.Value }, conv, rect, barHalf);
            }

            if (visible.Count == 0)
                return;

            double maxSize = RelativeScaling ? 0 : ReferenceSize;
            if (RelativeScaling)
                foreach (var v in visible)
                    if (v.b.Size > maxSize) maxSize = v.b.Size;

            // Große zuerst, damit kleine Blasen obendrauf sichtbar bleiben
            visible.Sort((a, c) => c.b.Size.CompareTo(a.b.Size));

            int alpha = (int)Math.Round(255 * Math.Max(5, Math.Min(100, Opacity)) / 100.0);

            var oldSmoothing = gr.SmoothingMode;
            gr.SmoothingMode = SmoothingMode.AntiAlias;
            gr.SetClip(rect);

            using (var buyFill = new SolidBrush(Color.FromArgb(alpha, BuyColor)))
            using (var sellFill = new SolidBrush(Color.FromArgb(alpha, SellColor)))
            using (var neutralFill = new SolidBrush(Color.FromArgb(alpha, NeutralColor)))
            using (var buyPen = new Pen(BuyColor, 1.5f))
            using (var sellPen = new Pen(SellColor, 1.5f))
            using (var neutralPen = new Pen(NeutralColor, 1.5f))
            using (var font = new Font("Segoe UI", 8f, FontStyle.Bold))
            using (var textBrush = new SolidBrush(Color.White))
            using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                foreach (var (b, x, y) in visible)
                {
                    float r = RadiusFor(b.Size, maxSize);

                    Brush fill = b.Side > 0 ? buyFill : b.Side < 0 ? sellFill : neutralFill;
                    Pen pen = b.Side > 0 ? buyPen : b.Side < 0 ? sellPen : neutralPen;

                    gr.FillEllipse(fill, x - r, y - r, 2 * r, 2 * r);
                    gr.DrawEllipse(pen, x - r, y - r, 2 * r, 2 * r);

                    if (ShowLabels && r >= 9)
                        gr.DrawString(FormatSize(b.Size), font, textBrush, x, y, format);
                }
            }

            gr.ResetClip();
            gr.SmoothingMode = oldSmoothing;
        }

        private void AddIfVisible(List<(Bubble, float, float)> target, IEnumerable<Bubble> source,
            IChartWindowCoordinatesConverter conv, Rectangle rect, float barHalf)
        {
            int margin = MaxRadius;
            foreach (var b in source)
            {
                float x = (float)conv.GetChartX(b.Time) + barHalf;
                if (x < rect.Left - margin || x > rect.Right + margin)
                    continue;

                float y = (float)conv.GetChartY(b.Price);
                if (y < rect.Top - margin || y > rect.Bottom + margin)
                    continue;

                target.Add((b, x, y));
            }
        }

        private float RadiusFor(double size, double maxSize)
        {
            double t;
            if (maxSize <= MinSize)
                t = RelativeScaling ? 0.5 : 1.0;
            else
                t = (size - MinSize) / (maxSize - MinSize);

            t = Math.Max(0, Math.Min(1, t));
            t = Math.Sqrt(t); // Fläche ~ Volumen, nicht Radius
            return (float)(MinRadius + (MaxRadius - MinRadius) * t);
        }

        private static string FormatSize(double size)
        {
            if (size >= 1_000_000) return (size / 1_000_000).ToString("0.#", CultureInfo.InvariantCulture) + "M";
            if (size >= 10_000) return (size / 1_000).ToString("0", CultureInfo.InvariantCulture) + "K";
            if (size >= 1_000) return (size / 1_000).ToString("0.#", CultureInfo.InvariantCulture) + "K";
            if (size >= 10) return size.ToString("0", CultureInfo.InvariantCulture);
            return size.ToString("0.##", CultureInfo.InvariantCulture);
        }

        #endregion

        #region Hilfstypen

        private readonly struct Bubble
        {
            public readonly DateTime Time;
            public readonly double Price;
            public readonly double Size;
            public readonly int Side; // 1 = Kauf, -1 = Verkauf, 0 = unbekannt

            public Bubble(DateTime time, double price, double size, int side)
            {
                Time = time; Price = price; Size = size; Side = side;
            }
        }

        private readonly struct PendingTrade
        {
            public readonly DateTime Time;
            public readonly double Price;
            public readonly double Size;
            public readonly int Side;

            public PendingTrade(DateTime time, double price, double size, int side)
            {
                Time = time; Price = price; Size = size; Side = side;
            }
        }

        // Fasst Teil-Ausführungen einer großen Order zusammen (gleiche Seite, kurz hintereinander).
        private sealed class Aggregator
        {
            private readonly double minSize;
            private readonly bool aggregate;
            private readonly double windowMs;
            private readonly Action<Bubble> output;

            private bool hasCurrent;
            private DateTime firstTime, lastTime;
            private double volume, priceVolume;
            private int side;

            public Aggregator(double minSize, bool aggregate, double windowMs, Action<Bubble> output)
            {
                this.minSize = minSize;
                this.aggregate = aggregate;
                this.windowMs = windowMs;
                this.output = output;
            }

            public void Add(PendingTrade t)
            {
                if (t.Size <= 0)
                    return;

                if (!aggregate)
                {
                    if (t.Size >= minSize)
                        output(new Bubble(t.Time, t.Price, t.Size, t.Side));
                    return;
                }

                if (hasCurrent && t.Side == side && Math.Abs((t.Time - lastTime).TotalMilliseconds) <= windowMs)
                {
                    volume += t.Size;
                    priceVolume += t.Price * t.Size;
                    lastTime = t.Time;
                    return;
                }

                Flush();
                hasCurrent = true;
                firstTime = lastTime = t.Time;
                volume = t.Size;
                priceVolume = t.Price * t.Size;
                side = t.Side;
            }

            public void Flush()
            {
                if (hasCurrent && volume >= minSize)
                    output(new Bubble(firstTime, priceVolume / volume, volume, side));
                hasCurrent = false;
            }

            // Noch nicht abgeschlossene Gruppe, falls sie die Mindestgröße schon erreicht hat
            public Bubble? PendingBubble =>
                hasCurrent && volume >= minSize
                    ? new Bubble(firstTime, priceVolume / volume, volume, side)
                    : (Bubble?)null;
        }

        #endregion
    }
}
