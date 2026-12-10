using System;
using System.Globalization;
using System.Windows.Data;

namespace WatermarkTool.App.Views
{
    /// <summary>
    /// 布尔取反。用于「批处理期间整体冻结参数面板」：
    /// <c>IsEnabled="{Binding IsBusy, Converter={StaticResource Not}}"</c>。
    /// </summary>
    public sealed class InverseBooleanConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return !(value is bool b && b);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return !(value is bool b && b);
        }
    }
}
