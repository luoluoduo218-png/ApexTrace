using System.Windows;
using System.Windows.Controls;

namespace ApexTrace.App.Pages;

public partial class TelemetryDashboard : UserControl
{
    public static readonly DependencyProperty ShowBestLapComparisonProperty = DependencyProperty.Register(
        nameof(ShowBestLapComparison),
        typeof(bool),
        typeof(TelemetryDashboard),
        new PropertyMetadata(true));

    public TelemetryDashboard() => InitializeComponent();

    public bool ShowBestLapComparison
    {
        get => (bool)GetValue(ShowBestLapComparisonProperty);
        set => SetValue(ShowBestLapComparisonProperty, value);
    }
}
