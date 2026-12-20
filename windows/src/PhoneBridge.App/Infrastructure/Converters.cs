using System.Globalization;
using System.Windows;
using System.Windows.Data;
using PhoneBridge.App.Services;

namespace PhoneBridge.App.Infrastructure;

/// <summary>true → Visible. ConverterParameter="invert" flips it.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool flag = value is true;
        if (parameter as string == "invert") flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Non-null and non-empty → Visible. ConverterParameter="invert" flips it.</summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool present = value is not null && !(value is string s && string.IsNullOrWhiteSpace(s)) && !(value is int i && i == 0);
        if (parameter as string == "invert") present = !present;
        return present ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Base64 PNG/JPEG → ImageSource.</summary>
public sealed class Base64ImageConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => CallManager.DecodeImage(value as string);
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Unix epoch milliseconds → "14:05", "Yesterday", "Mon" or "12/03/2026".</summary>
public sealed class EpochTimeConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not long ms || ms <= 0) return "";
        var time = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
        var today = DateTime.Today;
        if (parameter as string == "full") return time.ToString("g", culture);
        if (time.Date == today) return time.ToString("t", culture);
        if (time.Date == today.AddDays(-1)) return "Yesterday";
        if (time > today.AddDays(-6)) return time.ToString("ddd", culture);
        return time.ToString("d", culture);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>"Alice Smith" → "AS"; numbers and empty → "#".</summary>
public sealed class InitialsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var name = value as string;
        if (string.IsNullOrWhiteSpace(name) || !char.IsLetter(name.Trim()[0])) return "#";
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Concat(parts.Take(2).Select(p => char.ToUpperInvariant(p[0])));
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
