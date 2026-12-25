using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using InkFlow.App.Adapters;
using InkFlow.Core.Models;

namespace InkFlow.App.Converters;

public sealed class ColorRgbaToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is ColorRgba rgba)
        {
            return new SolidColorBrush(WpfStrokeMapper.ToWpfColor(rgba));
        }

        return Brushes.Red;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class BoolToVisConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var flag = value is bool b && b;
        if (Invert)
        {
            flag = !flag;
        }

        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}
