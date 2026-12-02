using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace FleetLedger.WPF.Converters;

public class DaysRemainingToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Red = new(Color.FromRgb(0xEF, 0x44, 0x44));
    private static readonly SolidColorBrush Orange = new(Color.FromRgb(0xF9, 0x73, 0x16));
    private static readonly SolidColorBrush Amber = new(Color.FromRgb(0xF5, 0x9E, 0x0B));
    private static readonly SolidColorBrush Green = new(Color.FromRgb(0x10, 0xB9, 0x81));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is int days)
        {
            return days switch
            {
                < 0 => Red,
                <= 7 => Orange,
                <= 30 => Amber,
                _ => Green
            };
        }
        return Amber;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotImplementedException();
}

public class DaysRemainingToTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is int days)
        {
            return days switch
            {
                < 0 => $"Expired ({Math.Abs(days)}d ago)",
                0 => "Expires Today!",
                1 => "Expires Tomorrow!",
                <= 7 => $"{days} days left (Critical)",
                <= 30 => $"{days} days left",
                _ => $"{days} days remaining"
            };
        }
        return "N/A";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotImplementedException();
}
