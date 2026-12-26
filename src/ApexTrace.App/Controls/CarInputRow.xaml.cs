using System.Windows.Controls;
using System.Windows.Media;
using ApexTrace.Core;

namespace ApexTrace.App.Controls;

public partial class CarInputRow : UserControl
{
    public CarInputRow() => InitializeComponent();

    public void Display(TelemetrySample? sample)
    {
        Speed.Text = sample?.SpeedMetersPerSecond is >= 0 and < 200 and var speed ? $"{speed * 3.6:F0}" : "—";
        Gear.Text = sample?.Gear switch { -1 => "R", 0 => "N", >= 1 and < 20 and var n => $"{n}", _ => "—" };
        Pedal(sample?.Throttle, Gas, GasFill);
        Pedal(sample?.Brake, Brake, BrakeFill);
    }

    private static void Pedal(double? input, TextBlock label, ScaleTransform scale)
    {
        if (input is >= 0 and <= 1 and var value)
        {
            label.Text = $"{100 * value:F0}%";
            scale.ScaleX = value;
        }
        else
        {
            label.Text = "—";
            scale.ScaleX = 0;
        }
    }
}
