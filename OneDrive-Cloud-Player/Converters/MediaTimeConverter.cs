using System;
using Microsoft.UI.Xaml.Data;

namespace OneDrive_Cloud_Player.Converters
{
    public sealed class MediaTimeConverter : IValueConverter
    {
        public object Convert(object timeMs, Type targetType, object parameter, string language)
        {
            TimeSpan timeSpan = TimeSpan.FromMilliseconds(System.Convert.ToDouble(timeMs));
            return timeSpan.ToString(@"hh\:mm\:ss");
        }

        public object? ConvertBack(object value, Type targetType, object parameter, string language)
            => null;
    }
}
