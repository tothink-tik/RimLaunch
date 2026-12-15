using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace RimworldLauncher;

public sealed class SeverityColorConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(value?.ToString() switch { "错误" => "#F29B9B", "警告" => "#E3BE82", _ => "#9BBBCB" }));
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
