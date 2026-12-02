using System;
using System.Globalization;
using System.Windows.Data;

namespace FleetLedger.WPF.Converters;

public class CurrencyConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is decimal d)
            return $"KES {d:N2}";

        if (value is double dbl)
            return $"KES {dbl:N2}";

        if (value is int i)
            return $"KES {i:N2}";

        return "KES 0.00";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string s)
        {
            var cleaned = s.Replace("KES", "").Trim();
            if (decimal.TryParse(cleaned, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal result))
                return result;
        }
        return 0m;
    }
}
