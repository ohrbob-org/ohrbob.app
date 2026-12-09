using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Data.Converters;

namespace Ohrbob.App.Views;

/// <summary>
/// Compares two bound values by reference. Used to mark the station tile whose
/// item is the view model's <c>SelectedStation</c>.
/// </summary>
public sealed class ReferenceEqualsConverter : IMultiValueConverter
{
    public static readonly ReferenceEqualsConverter Instance = new();

    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
        values.Count == 2 && ReferenceEquals(values[0], values[1]);
}
