using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;

namespace FFXIVPatchParser.Desktop;

public sealed class UldFileNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string path ? Path.GetFileNameWithoutExtension(path) : DependencyProperty.UnsetValue;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
