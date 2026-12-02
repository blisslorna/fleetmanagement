using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace FleetLedger.WPF.Converters;

public class StatusToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Green = new(Color.FromRgb(0x10, 0xB9, 0x81));
    private static readonly SolidColorBrush Emerald = new(Color.FromRgb(0x00, 0xB0, 0x74));
    private static readonly SolidColorBrush Amber = new(Color.FromRgb(0xF5, 0x9E, 0x0B));
    private static readonly SolidColorBrush Red = new(Color.FromRgb(0xEF, 0x44, 0x44));
    private static readonly SolidColorBrush Gray = new(Color.FromRgb(0x94, 0xA3, 0xB8));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string status = value?.ToString() ?? string.Empty;

        return status.ToLowerInvariant() switch
        {
            "active" or "matched" or "fullypaid" or "completed" or "success" or "positive" => Emerald,
            "pending" or "pendingreview" or "warning" or "undermaintenance" => Amber,
            "unmatched" or "underpaid" or "failed" or "danger" or "expired" or "action required" or "deficit" or "voided" => Red,
            "overpaid" => Green,
            "exempted" => new SolidColorBrush(Color.FromRgb(0x8B, 0x5C, 0xF6)),
            _ => Gray
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotImplementedException();
}
