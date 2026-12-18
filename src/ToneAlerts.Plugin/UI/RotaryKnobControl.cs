using System;
using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace ToneAlerts.Plugin.UI
{
    /// <summary>
    /// Synthesizer-style rotary knob control (drag vertically, mouse wheel to nudge,
    /// Shift-drag for fine precision, double-click to reset to DefaultValue).
    /// Caches frozen WPF Brushes, Pens, and Typefaces for zero-Freezable-allocation rendering.
    /// </summary>
    public sealed class RotaryKnobControl : FrameworkElement
    {
        private const double StartAngleDeg = 135.0;
        private const double SweepAngleDeg = 270.0;
        private const double DragPixelsFullRange = 140.0;

        private static readonly Typeface NormalTypeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private static readonly Typeface SemiBoldTypeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        private static readonly Pen TrackPen = CreateFrozenRoundPen(Color.FromRgb(0x42, 0x42, 0x42), 2.2);
        private static readonly Pen IdleBodyBorderPen = CreateFrozenPen(Color.FromRgb(0x4E, 0x4E, 0x4E), 1.0);
        private static readonly Pen DragNotchPen = CreateFrozenRoundPen(Colors.White, 1.8);
        private static readonly Brush BodyBrush = CreateFrozenBrush(Color.FromRgb(0x2B, 0x2B, 0x2B));
        private static readonly Brush LabelBrush = CreateFrozenBrush(Color.FromRgb(0xA6, 0xA6, 0xA6));
        private static readonly Brush DefaultValueBrush = CreateFrozenBrush(Color.FromRgb(0xEC, 0xEC, 0xEC));

        private bool _isDragging;
        private bool _isHovered;
        private double _dragStartY;
        private double _dragStartNorm;

        private Color _cachedAccent;
        private bool _accentResourcesValid;
        private Pen _valueArcPen;
        private Pen _activeBodyBorderPen;
        private Pen _idleNotchPen;

        private Geometry _cachedTrackGeometry;
        private Point _cachedTrackCenter;
        private double _cachedTrackRadius = -1.0;

        private Geometry _cachedValueArcGeometry;
        private Point _cachedValueArcCenter;
        private double _cachedValueArcRadius = -1.0;
        private double _cachedValueArcAngle = -1000.0;

        private FormattedText _cachedLabelText;
        private string _cachedLabelValue;
        private Brush _cachedLabelBrush;
        private double _cachedLabelDpi = -1.0;

        private FormattedText _cachedValueText;
        private string _cachedValueString;
        private Brush _cachedValueBrush;
        private double _cachedValueDpi = -1.0;

        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            nameof(Value),
            typeof(double),
            typeof(RotaryKnobControl),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
            nameof(Minimum),
            typeof(double),
            typeof(RotaryKnobControl),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
            nameof(Maximum),
            typeof(double),
            typeof(RotaryKnobControl),
            new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty DefaultValueProperty = DependencyProperty.Register(
            nameof(DefaultValue),
            typeof(double),
            typeof(RotaryKnobControl),
            new FrameworkPropertyMetadata(0.0));

        public static readonly DependencyProperty StepProperty = DependencyProperty.Register(
            nameof(Step),
            typeof(double),
            typeof(RotaryKnobControl),
            new FrameworkPropertyMetadata(1.0));

        public static readonly DependencyProperty IsLogarithmicProperty = DependencyProperty.Register(
            nameof(IsLogarithmic),
            typeof(bool),
            typeof(RotaryKnobControl),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
            nameof(Label),
            typeof(string),
            typeof(RotaryKnobControl),
            new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(
            nameof(Unit),
            typeof(string),
            typeof(RotaryKnobControl),
            new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty AccentColorProperty = DependencyProperty.Register(
            nameof(AccentColor),
            typeof(Color),
            typeof(RotaryKnobControl),
            new FrameworkPropertyMetadata(Color.FromRgb(0x29, 0xA8, 0xDF), FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty DialSizeProperty = DependencyProperty.Register(
            nameof(DialSize),
            typeof(double),
            typeof(RotaryKnobControl),
            new FrameworkPropertyMetadata(34.0, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

        public double Value
        {
            get => (double)GetValue(ValueProperty);
            set => SetValue(ValueProperty, value);
        }

        public double Minimum
        {
            get => (double)GetValue(MinimumProperty);
            set => SetValue(MinimumProperty, value);
        }

        public double Maximum
        {
            get => (double)GetValue(MaximumProperty);
            set => SetValue(MaximumProperty, value);
        }

        public double DefaultValue
        {
            get => (double)GetValue(DefaultValueProperty);
            set => SetValue(DefaultValueProperty, value);
        }

        public double Step
        {
            get => (double)GetValue(StepProperty);
            set => SetValue(StepProperty, value);
        }

        public bool IsLogarithmic
        {
            get => (bool)GetValue(IsLogarithmicProperty);
            set => SetValue(IsLogarithmicProperty, value);
        }

        public string Label
        {
            get => (string)GetValue(LabelProperty);
            set => SetValue(LabelProperty, value);
        }

        public string Unit
        {
            get => (string)GetValue(UnitProperty);
            set => SetValue(UnitProperty, value);
        }

        public Color AccentColor
        {
            get => (Color)GetValue(AccentColorProperty);
            set => SetValue(AccentColorProperty, value);
        }

        public double DialSize
        {
            get => (double)GetValue(DialSizeProperty);
            set => SetValue(DialSizeProperty, value);
        }

        public RotaryKnobControl()
        {
            Cursor = Cursors.SizeNS;
            ToolTip = "Drag up/down or scroll to adjust (Shift for fine control, double-click to reset).";
        }

        private static Pen CreateFrozenPen(Color c, double thickness)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            var p = new Pen(b, thickness);
            p.Freeze();
            return p;
        }

        private static Pen CreateFrozenRoundPen(Color c, double thickness)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            var p = new Pen(b, thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            p.Freeze();
            return p;
        }

        private static Brush CreateFrozenBrush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private void EnsureAccentResources(Color accent)
        {
            if (_accentResourcesValid && _cachedAccent == accent)
            {
                return;
            }

            _cachedAccent = accent;
            _valueArcPen = CreateFrozenRoundPen(accent, 2.4);
            _activeBodyBorderPen = CreateFrozenPen(accent, 1.2);
            _idleNotchPen = CreateFrozenRoundPen(accent, 1.8);
            _accentResourcesValid = true;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double labelH = string.IsNullOrEmpty(Label) ? 0.0 : 16.0;
            double valueH = 16.0;
            double totalH = labelH + DialSize + 10.0 + valueH;
            double totalW = Math.Max(DialSize + 18.0, 56.0);
            return new Size(
                double.IsInfinity(availableSize.Width) ? totalW : Math.Min(availableSize.Width, totalW),
                double.IsInfinity(availableSize.Height) ? totalH : Math.Min(availableSize.Height, totalH));
        }

        private static double SanitizeFinite(double value, double fallback)
            => double.IsNaN(value) || double.IsInfinity(value) ? fallback : value;

        private double ValueToNorm(double val)
        {
            double min = SanitizeFinite(Minimum, 0.0);
            double max = SanitizeFinite(Maximum, 100.0);
            if (max <= min)
            {
                return 0.0;
            }

            double safeVal = SanitizeFinite(val, SanitizeFinite(DefaultValue, min));
            double clamped = Math.Max(min, Math.Min(max, safeVal));
            if (IsLogarithmic && min > 0.0 && max > min)
            {
                return Math.Log(clamped / min) / Math.Log(max / min);
            }

            return (clamped - min) / (max - min);
        }

        private double NormToValue(double norm)
        {
            double min = SanitizeFinite(Minimum, 0.0);
            double max = SanitizeFinite(Maximum, 100.0);
            if (max <= min)
            {
                return min;
            }

            double safeNorm = SanitizeFinite(norm, 0.0);
            double n = Math.Max(0.0, Math.Min(1.0, safeNorm));
            double raw = (IsLogarithmic && min > 0.0 && max > min)
                ? min * Math.Pow(max / min, n)
                : min + n * (max - min);

            double step = SanitizeFinite(Step, 0.0);
            if (step > 0.0)
            {
                raw = Math.Round(raw / step) * step;
                raw = Math.Round(raw, 4);
            }

            return Math.Max(min, Math.Min(max, raw));
        }

        private string FormatValueText()
        {
            double min = SanitizeFinite(Minimum, 0.0);
            double max = Math.Max(min, SanitizeFinite(Maximum, 100.0));
            double safeVal = SanitizeFinite(Value, SanitizeFinite(DefaultValue, min));
            double v = Math.Max(min, Math.Min(max, safeVal));
            string unit = Unit ?? string.Empty;

            if (unit == "%" && max <= 1.01)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0:F0}%", v * 100.0);
            }

            if (string.Equals(unit, "Hz", StringComparison.OrdinalIgnoreCase))
            {
                return v >= 1000.0
                    ? string.Format(CultureInfo.InvariantCulture, "{0:0.#} kHz", v / 1000.0)
                    : string.Format(CultureInfo.InvariantCulture, "{0:F0} Hz", v);
            }

            return !string.IsNullOrEmpty(unit)
                ? string.Format(CultureInfo.InvariantCulture, "{0:F0} {1}", v, unit)
                : string.Format(CultureInfo.InvariantCulture, "{0:F0}", v);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);

            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 4 || h <= 4)
            {
                return;
            }

            EnsureAccentResources(AccentColor);
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            Brush fgBrush = TextElement.GetForeground(this) ?? DefaultValueBrush;

            double topY = 0.0;
            if (!string.IsNullOrEmpty(Label))
            {
                if (_cachedLabelText == null ||
                    !string.Equals(_cachedLabelValue, Label, StringComparison.Ordinal) ||
                    !ReferenceEquals(_cachedLabelBrush, LabelBrush) ||
                    Math.Abs(_cachedLabelDpi - dpi) > 1e-4)
                {
                    _cachedLabelValue = Label;
                    _cachedLabelBrush = LabelBrush;
                    _cachedLabelDpi = dpi;
                    _cachedLabelText = new FormattedText(Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, NormalTypeface, 10.5, LabelBrush, dpi);
                }

                dc.DrawText(_cachedLabelText, new Point((w - _cachedLabelText.Width) * 0.5, 0.0));
                topY = 16.0;
            }

            double dialRadius = DialSize * 0.5;
            double arcRadius = dialRadius + 2.5;
            var center = new Point(w * 0.5, topY + arcRadius + 2.0);

            double norm = ValueToNorm(Value);
            double currentAngleDeg = StartAngleDeg + norm * SweepAngleDeg;
            bool highlighted = _isDragging || _isHovered;

            if (_cachedTrackGeometry == null || _cachedTrackCenter != center || Math.Abs(_cachedTrackRadius - arcRadius) > 1e-4)
            {
                _cachedTrackCenter = center;
                _cachedTrackRadius = arcRadius;
                _cachedTrackGeometry = BuildArcGeometry(center, arcRadius, StartAngleDeg, StartAngleDeg + SweepAngleDeg);
            }
            dc.DrawGeometry(null, TrackPen, _cachedTrackGeometry);

            if (norm > 0.002)
            {
                if (_cachedValueArcGeometry == null ||
                    _cachedValueArcCenter != center ||
                    Math.Abs(_cachedValueArcRadius - arcRadius) > 1e-4 ||
                    Math.Abs(_cachedValueArcAngle - currentAngleDeg) > 1e-4)
                {
                    _cachedValueArcCenter = center;
                    _cachedValueArcRadius = arcRadius;
                    _cachedValueArcAngle = currentAngleDeg;
                    _cachedValueArcGeometry = BuildArcGeometry(center, arcRadius, StartAngleDeg, currentAngleDeg);
                }
                dc.DrawGeometry(null, _valueArcPen, _cachedValueArcGeometry);
            }

            dc.DrawEllipse(BodyBrush, highlighted ? _activeBodyBorderPen : IdleBodyBorderPen, center, dialRadius - 1.5, dialRadius - 1.5);

            double rad = currentAngleDeg * Math.PI / 180.0;
            double innerR = dialRadius * 0.28;
            double outerR = dialRadius - 3.8;
            var pStart = new Point(center.X + Math.Cos(rad) * innerR, center.Y + Math.Sin(rad) * innerR);
            var pEnd = new Point(center.X + Math.Cos(rad) * outerR, center.Y + Math.Sin(rad) * outerR);
            dc.DrawLine(_isDragging ? DragNotchPen : _idleNotchPen, pStart, pEnd);

            string formattedVal = FormatValueText();
            if (_cachedValueText == null ||
                !string.Equals(_cachedValueString, formattedVal, StringComparison.Ordinal) ||
                !ReferenceEquals(_cachedValueBrush, fgBrush) ||
                Math.Abs(_cachedValueDpi - dpi) > 1e-4)
            {
                _cachedValueString = formattedVal;
                _cachedValueBrush = fgBrush;
                _cachedValueDpi = dpi;
                _cachedValueText = new FormattedText(formattedVal, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, SemiBoldTypeface, 10.5, fgBrush, dpi);
            }

            double valY = center.Y + arcRadius * 0.82 + 2.0;
            dc.DrawText(_cachedValueText, new Point((w - _cachedValueText.Width) * 0.5, valY));
        }

        private static Geometry BuildArcGeometry(Point center, double radius, double startDeg, double endDeg)
        {
            double sweep = endDeg - startDeg;
            double startRad = startDeg * Math.PI / 180.0;
            double endRad = endDeg * Math.PI / 180.0;

            var startPt = new Point(center.X + Math.Cos(startRad) * radius, center.Y + Math.Sin(startRad) * radius);
            var endPt = new Point(center.X + Math.Cos(endRad) * radius, center.Y + Math.Sin(endRad) * radius);

            var geo = new StreamGeometry();
            using (StreamGeometryContext ctx = geo.Open())
            {
                ctx.BeginFigure(startPt, isFilled: false, isClosed: false);
                ctx.ArcTo(endPt, new Size(radius, radius), 0.0, sweep > 180.0, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
            }
            geo.Freeze();
            return geo;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);

            if (e.ClickCount >= 2)
            {
                Value = NormToValue(ValueToNorm(DefaultValue));
                e.Handled = true;
                return;
            }

            _isDragging = true;
            _dragStartY = e.GetPosition(this).Y;
            _dragStartNorm = ValueToNorm(Value);
            CaptureMouse();
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_isDragging || e.LeftButton != MouseButtonState.Pressed)
            {
                return;
            }

            double dy = _dragStartY - e.GetPosition(this).Y;
            double sensitivity = (Keyboard.Modifiers & ModifierKeys.Shift) != 0
                ? DragPixelsFullRange * 4.0
                : DragPixelsFullRange;

            double nextNorm = Math.Max(0.0, Math.Min(1.0, _dragStartNorm + dy / sensitivity));
            double nextVal = NormToValue(nextNorm);
            if (Math.Abs(nextVal - Value) > 1e-6)
            {
                Value = nextVal;
            }

            e.Handled = true;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (_isDragging)
            {
                _isDragging = false;
                ReleaseMouseCapture();
                InvalidateVisual();
                e.Handled = true;
            }
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (_isDragging)
            {
                _isDragging = false;
                InvalidateVisual();
            }
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            double deltaNorm = ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 0.01 : 0.03) * Math.Sign(e.Delta);
            double nextNorm = Math.Max(0.0, Math.Min(1.0, ValueToNorm(Value) + deltaNorm));
            double nextVal = NormToValue(nextNorm);
            if (Math.Abs(nextVal - Value) <= 1e-6 && Step > 0.0)
            {
                nextVal = Math.Max(Minimum, Math.Min(Maximum, Value + Step * Math.Sign(e.Delta)));
            }

            Value = nextVal;
            e.Handled = true;
        }

        protected override void OnMouseEnter(MouseEventArgs e)
        {
            base.OnMouseEnter(e);
            _isHovered = true;
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            _isHovered = false;
            InvalidateVisual();
        }
    }
}
