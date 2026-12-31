using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OneDrive_Cloud_Player.Core.Abstractions;
using Windows.UI;

namespace OneDrive_Cloud_Player.Services
{
    public sealed class WinUiDialogService : IDialogService
    {
        private readonly Frame _rootFrame;

        public WinUiDialogService(Frame rootFrame)
        {
            _rootFrame = rootFrame;
        }

        public async Task ShowInfoAsync(string title, string content, string closeButtonText = "Ok")
        {
            if (_rootFrame.XamlRoot is null)
            {
                return;
            }

            ContentDialog dialog = new ContentDialog
            {
                Title = title,
                Content = content,
                PrimaryButtonText = closeButtonText,
                DefaultButton = ContentDialogButton.Primary,
                Background = new SolidColorBrush(Color.FromArgb(255, 30, 41, 49)),
                XamlRoot = _rootFrame.XamlRoot
            };

            await dialog.ShowAsync();
        }
    }
}
