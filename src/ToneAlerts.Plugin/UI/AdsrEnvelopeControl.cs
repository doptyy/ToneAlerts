using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ToneAlerts.Plugin.UI
{
    /// <summary>
    /// Interactive synthesizer-style ADSR envelope editor (inspired by Serum).
    /// Caches frozen WPF Brushes and Pens so dragging runs with zero Freezable allocations.
    /// </summary>
    public sealed class AdsrEnvelopeControl : FrameworkElement
    {
        private const double PadLeft = 10.0;
        private const double PadRight = 10.0;
        private const double PadTop = 10.0;
        private const double PadBottom = 10.0;
        private const double HitRadius = 11.0;

        private static readonly Brush BgBrush = CreateFrozenBrush(Color.FromRgb(0x20, 0x20, 0x20));
        private static readonly Pen BorderPen = CreateFrozenPen(Color.FromRgb(0x3C, 0x3C, 0x3C), 1.0);
        private static readonly Pen GridPen = CreateFrozenPen(Color.FromRgb(0x2D, 0x2D, 0x2D), 0.75);
        private static readonly Pen BasePen = CreateFrozenPen(Color.FromRgb(0x4A, 0x4A, 0x4A), 1.0);
        private static readonly Pen ActiveNodeRingPen = CreateFrozenPen(Colors.White, 1.5);

        private enum HandleKind
        {
            None = 0,
            Attack = 1,
            DecaySustain = 2,
            ReleaseSustain = 3,
            SustainLine = 4
        }

        private HandleKind _hoveredHandle = HandleKind.None;
        private HandleKind _draggingHandle = HandleKind.None;

        private Color _cachedAccent;
        private bool _accentResourcesValid;
        private Brush _accentFillBrush;
        private Brush _accentSolidBrush;
        private Pen _guidePen;
        private Pen _corePen;
        private Pen _idleNodeRingPen;

        public static readonly DependencyProperty DurationMsProperty = DependencyProperty.Register(
            nameof(DurationMs),
            typeof(int),
            typeof(AdsrEnvelopeControl),
            new FrameworkPropertyMetadata(90, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty AttackMsProperty = DependencyProperty.Register(
            nameof(AttackMs),
            typeof(int),
            typeof(AdsrEnvelopeControl),
            new FrameworkPropertyMetadata(5, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty DecayMsProperty = DependencyProperty.Register(
            nameof(DecayMs),
            typeof(int),
            typeof(AdsrEnvelopeControl),
            new FrameworkPropertyMetadata(15, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty SustainLevelProperty = DependencyProperty.Register(
            nameof(SustainLevel),
            typeof(float),
            typeof(AdsrEnvelopeControl),
            new FrameworkPropertyMetadata(0.85f, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ReleaseMsProperty = DependencyProperty.Register(
            nameof(ReleaseMs),
            typeof(int),
            typeof(AdsrEnvelopeControl),
            new FrameworkPropertyMetadata(15, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty AccentColorProperty = DependencyProperty.Register(
            nameof(AccentColor),
            typeof(Color),
            typeof(AdsrEnvelopeControl),
            new FrameworkPropertyMetadata(Color.FromRgb(0x29, 0xA8, 0xDF), FrameworkPropertyMetadataOptions.AffectsRender));

        public int DurationMs
        {
            get => (int)GetValue(DurationMsProperty);
            set => SetValue(DurationMsProperty, value);
        }

        public int AttackMs
        {
            get => (int)GetValue(AttackMsProperty);
            set => SetValue(AttackMsProperty, value);
        }

        public int DecayMs
        {
            get => (int)GetValue(DecayMsProperty);
            set => SetValue(DecayMsProperty, value);
        }

        public float SustainLevel
        {
            get => (float)GetValue(SustainLevelProperty);
            set => SetValue(SustainLevelProperty, value);
        }

        public int ReleaseMs
        {
            get => (int)GetValue(ReleaseMsProperty);
            set => SetValue(ReleaseMsProperty, value);
        }

        public Color AccentColor
        {
            get => (Color)GetValue(AccentColorProperty);
            set => SetValue(AccentColorProperty, value);
        }

        public AdsrEnvelopeControl()
        {
            ClipToBounds = true;
            MinHeight = 112;
            ToolTip = "Drag nodes to shape Attack, Decay, Sustain, and Release. Double-click to reset.";
        }

        private static Brush CreateFrozenBrush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private static Pen CreateFrozenPen(Color c, double thickness, bool round = false, DashStyle dash = null)
        {
            var pen = new Pen(CreateFrozenBrush(c), thickness);
            if (round)
            {
                pen.LineJoin = PenLineJoin.Round;
                pen.StartLineCap = PenLineCap.Round;
                pen.EndLineCap = PenLineCap.Round;
            }
            if (dash != null)
            {
                pen.DashStyle = dash;
            }
            pen.Freeze();
            return pen;
        }

        private void EnsureAccentResources(Color accent)
        {
            if (_accentResourcesValid && _cachedAccent == accent)
            {
                return;
            }

            _cachedAccent = accent;
            _accentSolidBrush = CreateFrozenBrush(accent);
            _accentFillBrush = CreateFrozenBrush(Color.FromArgb(0x1E, accent.R, accent.G, accent.B));
            _guidePen = CreateFrozenPen(Color.FromArgb(0x34, accent.R, accent.G, accent.B), 1.0, dash: DashStyles.Dot);
            _corePen = CreateFrozenPen(accent, 1.8, round: true);
            _idleNodeRingPen = CreateFrozenPen(accent, 1.6);
            _accentResourcesValid = true;
        }

        private void ComputeGeometry(
            out double plotW,
            out double plotH,
            out Point p0,
            out Point pA,
            out Point pD,
            out Point pR,
            out Point pEnd)
        {
            plotW = Math.Max(1.0, ActualWidth - PadLeft - PadRight);
            plotH = Math.Max(1.0, ActualHeight - PadTop - PadBottom);
            double totalMs = Math.Max(15.0, Math.Min(2000.0, DurationMs));

            double aMs = Math.Max(0.0, AttackMs);
            double dMs = Math.Max(0.0, DecayMs);
            double rMs = Math.Max(0.0, ReleaseMs);
            double rawSustain = float.IsNaN(SustainLevel) || float.IsInfinity(SustainLevel) ? 0.85 : SustainLevel;
            double sustain = Math.Max(0.0, Math.Min(1.0, rawSustain));

            double adrSum = aMs + dMs + rMs;
            if (adrSum > totalMs && adrSum > 0.0)
            {
                double scale = totalMs / adrSum;
                aMs *= scale;
                dMs *= scale;
                rMs = Math.Max(0.0, totalMs - aMs - dMs);
            }

            double yBottom = PadTop + plotH;
            double ySustain = PadTop + (1.0 - sustain) * plotH;

            p0 = new Point(PadLeft, yBottom);
            pA = new Point(PadLeft + (aMs / totalMs) * plotW, PadTop);
            pD = new Point(PadLeft + ((aMs + dMs) / totalMs) * plotW, ySustain);
            pR = new Point(PadLeft + ((totalMs - rMs) / totalMs) * plotW, ySustain);
            pEnd = new Point(PadLeft + plotW, yBottom);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);

            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 2 || h <= 2)
            {
                return;
            }

            EnsureAccentResources(AccentColor);
            ComputeGeometry(out double plotW, out double plotH, out Point p0, out Point pA, out Point pD, out Point pR, out Point pEnd);

            dc.DrawRoundedRectangle(BgBrush, BorderPen, new Rect(0.5, 0.5, w - 1.0, h - 1.0), 3, 3);

            for (int i = 1; i < 4; i++)
            {
                double gx = PadLeft + (plotW * i * 0.25);
                dc.DrawLine(GridPen, new Point(gx, PadTop), new Point(gx, PadTop + plotH));

                double gy = PadTop + (plotH * i * 0.25);
                dc.DrawLine(GridPen, new Point(PadLeft, gy), new Point(PadLeft + plotW, gy));
            }

            double yBottom = PadTop + plotH;
            dc.DrawLine(BasePen, new Point(PadLeft, yBottom), new Point(PadLeft + plotW, yBottom));

            dc.DrawLine(_guidePen, pA, new Point(pA.X, yBottom));
            dc.DrawLine(_guidePen, pD, new Point(pD.X, yBottom));
            dc.DrawLine(_guidePen, pR, new Point(pR.X, yBottom));

            var fillGeo = new StreamGeometry();
            using (StreamGeometryContext ctx = fillGeo.Open())
            {
                ctx.BeginFigure(p0, isFilled: true, isClosed: true);
                ctx.LineTo(pA, isStroked: false, isSmoothJoin: false);
                ctx.LineTo(pD, isStroked: false, isSmoothJoin: false);
                ctx.LineTo(pR, isStroked: false, isSmoothJoin: false);
                ctx.LineTo(pEnd, isStroked: false, isSmoothJoin: false);
            }
            fillGeo.Freeze();
            dc.DrawGeometry(_accentFillBrush, null, fillGeo);

            var strokeGeo = new StreamGeometry();
            using (StreamGeometryContext ctx = strokeGeo.Open())
            {
                ctx.BeginFigure(p0, isFilled: false, isClosed: false);
                ctx.LineTo(pA, isStroked: true, isSmoothJoin: true);
                ctx.LineTo(pD, isStroked: true, isSmoothJoin: true);
                ctx.LineTo(pR, isStroked: true, isSmoothJoin: true);
                ctx.LineTo(pEnd, isStroked: true, isSmoothJoin: true);
            }
            strokeGeo.Freeze();

            dc.DrawGeometry(null, _corePen, strokeGeo);

            DrawNode(dc, pA, _hoveredHandle == HandleKind.Attack || _draggingHandle == HandleKind.Attack);
            DrawNode(dc, pD, _hoveredHandle == HandleKind.DecaySustain || _draggingHandle == HandleKind.DecaySustain);
            DrawNode(dc, pR, _hoveredHandle == HandleKind.ReleaseSustain || _draggingHandle == HandleKind.ReleaseSustain);
        }

        private void DrawNode(DrawingContext dc, Point center, bool active)
        {
            double radius = active ? 4.8 : 3.8;
            dc.DrawEllipse(active ? _accentSolidBrush : BgBrush, active ? ActiveNodeRingPen : _idleNodeRingPen, center, radius, radius);
        }

        private HandleKind HitTestHandle(Point pos)
        {
            ComputeGeometry(out _, out _, out _, out Point pA, out Point pD, out Point pR, out _);

            double distA = (pos - pA).Length;
            double distD = (pos - pD).Length;
            double distR = (pos - pR).Length;

            HandleKind best = HandleKind.None;
            double bestDist = HitRadius;

            if (distA <= bestDist) { best = HandleKind.Attack; bestDist = distA; }
            if (distD <= bestDist) { best = HandleKind.DecaySustain; bestDist = distD; }
            if (distR <= bestDist) { best = HandleKind.ReleaseSustain; }

            if (best != HandleKind.None)
            {
                return best;
            }

            if (pos.X >= pD.X && pos.X <= pR.X && Math.Abs(pos.Y - pD.Y) <= 8.0)
            {
                return HandleKind.SustainLine;
            }

            return HandleKind.None;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);

            if (e.ClickCount >= 2)
            {
                AttackMs = 5;
                DecayMs = 15;
                SustainLevel = 0.85f;
                ReleaseMs = 15;
                e.Handled = true;
                return;
            }

            Point pos = e.GetPosition(this);
            HandleKind hit = HitTestHandle(pos);
            if (hit != HandleKind.None)
            {
                _draggingHandle = hit;
                CaptureMouse();
                UpdateFromDrag(pos);
                InvalidateVisual();
                e.Handled = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Point pos = e.GetPosition(this);

            if (_draggingHandle != HandleKind.None && e.LeftButton == MouseButtonState.Pressed)
            {
                UpdateFromDrag(pos);
                InvalidateVisual();
                e.Handled = true;
                return;
            }

            HandleKind hover = HitTestHandle(pos);
            if (hover != _hoveredHandle)
            {
                _hoveredHandle = hover;
                Cursor = hover == HandleKind.None
                    ? Cursors.Arrow
                    : (hover == HandleKind.Attack ? Cursors.SizeWE : (hover == HandleKind.SustainLine ? Cursors.SizeNS : Cursors.SizeAll));
                InvalidateVisual();
            }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (_draggingHandle != HandleKind.None)
            {
                _draggingHandle = HandleKind.None;
                ReleaseMouseCapture();
                InvalidateVisual();
                e.Handled = true;
            }
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (_draggingHandle != HandleKind.None)
            {
                _draggingHandle = HandleKind.None;
                InvalidateVisual();
            }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_draggingHandle == HandleKind.None && _hoveredHandle != HandleKind.None)
            {
                _hoveredHandle = HandleKind.None;
                Cursor = Cursors.Arrow;
                InvalidateVisual();
            }
        }

        private void UpdateFromDrag(Point pos)
        {
            double plotW = Math.Max(1.0, ActualWidth - PadLeft - PadRight);
            double plotH = Math.Max(1.0, ActualHeight - PadTop - PadBottom);
            int totalMs = Math.Max(15, Math.Min(2000, DurationMs));

            double xRatio = Math.Max(0.0, Math.Min(1.0, (pos.X - PadLeft) / plotW));
            double yRatio = Math.Max(0.0, Math.Min(1.0, 1.0 - (pos.Y - PadTop) / plotH));
            int msAtMouse = (int)Math.Round(xRatio * totalMs);
            float newSustain = (float)Math.Round(yRatio, 2);

            int curA = Math.Max(0, AttackMs);
            int curD = Math.Max(0, DecayMs);
            int curR = Math.Max(0, ReleaseMs);

            switch (_draggingHandle)
            {
                case HandleKind.Attack:
                {
                    int newA = Math.Max(0, Math.Min(totalMs, msAtMouse));
                    if (newA + curD + curR > totalMs)
                    {
                        curD = Math.Max(0, totalMs - newA - curR);
                        if (newA + curD + curR > totalMs)
                        {
                            curR = Math.Max(0, totalMs - newA);
                        }
                        DecayMs = curD;
                        ReleaseMs = curR;
                    }
                    AttackMs = newA;
                    break;
                }

                case HandleKind.DecaySustain:
                {
                    int maxEnd = Math.Max(curA, totalMs - curR);
                    int targetEnd = Math.Max(curA, Math.Min(maxEnd, msAtMouse));
                    DecayMs = Math.Max(0, targetEnd - curA);
                    SustainLevel = newSustain;
                    break;
                }

                case HandleKind.ReleaseSustain:
                {
                    int minStart = Math.Min(totalMs, curA + curD);
                    int targetStart = Math.Max(minStart, Math.Min(totalMs, msAtMouse));
                    ReleaseMs = Math.Max(0, totalMs - targetStart);
                    SustainLevel = newSustain;
                    break;
                }

                case HandleKind.SustainLine:
                {
                    SustainLevel = newSustain;
                    break;
                }
            }
        }
    }
}
