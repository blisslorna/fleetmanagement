using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using FleetLedger.Domain.Enums;

namespace FleetLedger.WPF.Converters;

public class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is bool b && !b;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is bool b && !b;
}

public class InverseBoolToVisConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is bool b && b ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility v && v != Visibility.Visible;
}

public class YesNoConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is bool b && b ? "Yes" : "No";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotImplementedException();
}

public class BoolToColorConverter : IValueConverter
{
    private static readonly SolidColorBrush Green = new(Color.FromRgb(16, 185, 129));
    private static readonly SolidColorBrush Gray = new(Color.FromRgb(148, 163, 184));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is bool b && b ? Green : Gray;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotImplementedException();
}

public class CredentialStatusConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is bool b && b ? "CONFIGURED (PROTECTED)" : "NOT SET (OPTIONAL)";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotImplementedException();
}

public class ActionToBgBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Green = new(Color.FromRgb(16, 185, 129)); // Create / Allocate
    private static readonly SolidColorBrush Blue = new(Color.FromRgb(56, 189, 248)); // Update
    private static readonly SolidColorBrush Red = new(Color.FromRgb(239, 68, 68)); // Delete / Void
    private static readonly SolidColorBrush Orange = new(Color.FromRgb(245, 158, 11)); // Reversal
    private static readonly SolidColorBrush Purple = new(Color.FromRgb(168, 85, 247)); // Restore
    private static readonly SolidColorBrush Slate = new(Color.FromRgb(71, 85, 105)); // Default

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string action = value?.ToString() ?? string.Empty;
        if (action.Contains("Create", StringComparison.OrdinalIgnoreCase) || action.Contains("Allocat", StringComparison.OrdinalIgnoreCase)) return Green;
        if (action.Contains("Update", StringComparison.OrdinalIgnoreCase) || action.Contains("Edit", StringComparison.OrdinalIgnoreCase)) return Blue;
        if (action.Contains("Delete", StringComparison.OrdinalIgnoreCase) || action.Contains("Void", StringComparison.OrdinalIgnoreCase)) return Red;
        if (action.Contains("Revers", StringComparison.OrdinalIgnoreCase)) return Orange;
        if (action.Contains("Restore", StringComparison.OrdinalIgnoreCase)) return Purple;
        return Slate;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotImplementedException();
}

public class StatusToBgBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Green = new(Color.FromRgb(16, 185, 129));
    private static readonly SolidColorBrush Amber = new(Color.FromRgb(245, 158, 11));
    private static readonly SolidColorBrush Red = new(Color.FromRgb(239, 68, 68));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is DiagnosticStatus ds)
        {
            return ds switch
            {
                DiagnosticStatus.Healthy => Green,
                DiagnosticStatus.Warning => Amber,
                DiagnosticStatus.Critical => Red,
                _ => Amber
            };
        }
        return Amber;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotImplementedException();
}

public class StatusToIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is DiagnosticStatus ds)
        {
            return ds switch
            {
                DiagnosticStatus.Healthy => "✓",
                DiagnosticStatus.Warning => "⚠️",
                DiagnosticStatus.Critical => "❌",
                _ => "ℹ️"
            };
        }
        return "✓";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotImplementedException();
}

public class SeverityToBgBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Red = new(Color.FromRgb(239, 68, 68));
    private static readonly SolidColorBrush Amber = new(Color.FromRgb(245, 158, 11));
    private static readonly SolidColorBrush Blue = new(Color.FromRgb(56, 189, 248));
    private static readonly SolidColorBrush Green = new(Color.FromRgb(16, 185, 129));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is NotificationSeverity ns)
        {
            return ns switch
            {
                NotificationSeverity.Danger => Red,
                NotificationSeverity.Warning => Amber,
                NotificationSeverity.Info => Blue,
                NotificationSeverity.Success => Green,
                _ => Blue
            };
        }
        return Blue;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotImplementedException();
}

public class SeverityToIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is NotificationSeverity ns)
        {
            return ns switch
            {
                NotificationSeverity.Danger => "🚨",
                NotificationSeverity.Warning => "⚠️",
                NotificationSeverity.Info => "ℹ️",
                NotificationSeverity.Success => "✅",
                _ => "🔔"
            };
        }
        return "🔔";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotImplementedException();
}

public class StringMatchConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string val = value?.ToString() ?? string.Empty;
        string param = parameter?.ToString() ?? string.Empty;
        return string.Equals(val, param, StringComparison.OrdinalIgnoreCase);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool b && b && parameter != null)
        {
            return parameter.ToString()!;
        }
        return Binding.DoNothing;
    }
}

public class IntToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is int count && count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotImplementedException();
}

