using System;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media.Imaging;
using OneDrive_Cloud_Player.Core.Models.GraphData;

namespace OneDrive_Cloud_Player.Converters
{
    public sealed class MainPageExplorerConverter : IValueConverter
    {
        public object? Convert(object value, Type targetType, object parameter, string language)
        {
            if (parameter is null)
            {
                return null;
            }

            if (parameter.Equals("ContentTypeExplorerItem") && value is bool isFolder)
            {
                string uri = isFolder
                    ? "ms-appx:///Assets/Icons/folder.png"
                    : "ms-appx:///Assets/Icons/MultiMediaIcon.png";
                return new BitmapImage(new Uri(uri));
            }

            if (parameter.Equals("ContentChildCountExplorer") && value is CachedDriveItem item)
            {
                return item.IsFolder ? (object?)item.ChildCount : "-";
            }

            if (parameter.Equals("ContentItemSizeExplorer") && value is long size)
            {
                if (size > 1000 && size < 1000000000)
                {
                    return Math.Round(size / Math.Pow(1024, 2)) + " MB";
                }

                if (size >= 1000000000)
                {
                    return decimal.Round((decimal)(size / Math.Pow(1024, 3)), 2) + " GB";
                }

                return size + " Bytes";
            }

            return null;
        }

        public object? ConvertBack(object value, Type targetType, object parameter, string language)
            => null;
    }
}
