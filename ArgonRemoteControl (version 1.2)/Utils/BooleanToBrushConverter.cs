using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace ArgonRemoteControl.Utils;

/// <summary>Показывает состояние подключения через цветовой индикатор.</summary>
public sealed class BooleanToBrushConverter : IValueConverter
{
    private static readonly IBrush OnlineBrush = new SolidColorBrush(Color.Parse("#16804A"));
    private static readonly IBrush OfflineBrush = new SolidColorBrush(Color.Parse("#7B8980"));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? OnlineBrush : OfflineBrush;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException("Преобразование цвета обратно в состояние не поддерживается.");
}
