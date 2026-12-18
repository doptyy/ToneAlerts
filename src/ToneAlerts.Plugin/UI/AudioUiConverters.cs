using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace ToneAlerts.Plugin.UI
{
    public sealed class IntEqualsConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is int intVal && parameter != null)
            {
                if (parameter is int paramInt)
                {
                    return intVal == paramInt;
                }

                if (int.TryParse(parameter.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                {
                    return intVal == parsed;
                }
            }

            return false;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    public sealed class ColorToBrushConverter : IValueConverter
    {
        private readonly Dictionary<Color, SolidColorBrush> _cache = new Dictionary<Color, SolidColorBrush>();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is Color color)
            {
                if (!_cache.TryGetValue(color, out SolidColorBrush brush))
                {
                    brush = new SolidColorBrush(color);
                    brush.Freeze();
                    _cache[color] = brush;
                }

                return brush;
            }

            return Brushes.Transparent;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }
}
