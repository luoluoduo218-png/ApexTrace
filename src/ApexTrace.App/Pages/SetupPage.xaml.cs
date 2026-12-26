using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;

namespace ApexTrace.App.Pages;

public partial class SetupPage : UserControl
{
    public SetupPage() => InitializeComponent();
}

public sealed class SectionConverter : IValueConverter
{
    public object Convert(object value, Type type, object parameter, CultureInfo culture) => Equals(value, parameter);
    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) =>
        value is true ? parameter : Binding.DoNothing;
}
