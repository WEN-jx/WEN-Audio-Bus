using System.Globalization;
using System.Windows;
using System.Windows.Data;
using WenAudioBus.Core.Settings;

namespace WenAudioBus.Views;

/// <summary>
/// Turns a pane width in pixels into a <see cref="GridLength"/>, and back again.
/// </summary>
/// <remarks>
/// <b>Why this is needed at all.</b> A <see cref="System.Windows.Controls.GridSplitter"/> resizes
/// grid columns, and a column's width is a <see cref="GridLength"/> — not a number. The setting
/// that remembers where the user left the splitter is a number, because a grid length written into
/// a settings file is a value only a WPF layout pass can read. The converter is the one line that
/// has to exist for those two to be the same fact.
/// </remarks>
internal sealed class PaneWidthConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => new GridLength(value is double width ? width : WenSettings.DefaultPaneWidth);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value switch
        {
            GridLength length => length.Value,
            double number => number,
            _ => WenSettings.DefaultPaneWidth,
        };
}
