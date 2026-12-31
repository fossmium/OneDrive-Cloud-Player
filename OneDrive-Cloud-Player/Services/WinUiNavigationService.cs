using System;
using Microsoft.UI.Xaml.Controls;
using OneDrive_Cloud_Player.Core.Abstractions;
using OneDrive_Cloud_Player.Views;

namespace OneDrive_Cloud_Player.Services
{
    public sealed class WinUiNavigationService : INavigationService
    {
        private readonly Frame _frame;
        private object? _lastParamUsed;

        public WinUiNavigationService(Frame frame)
        {
            _frame = frame;
        }

        public bool CanGoBack => _frame.CanGoBack;

        public bool GoBack()
        {
            if (CanGoBack)
            {
                _frame.GoBack();
                return true;
            }

            return false;
        }

        public bool Navigate(AppPage page, object? parameter = null)
        {
            Type pageType = page switch
            {
                AppPage.Login => typeof(LoginPage),
                AppPage.Main => typeof(MainPage),
                AppPage.Settings => typeof(SettingsPage),
                AppPage.VideoPlayer => typeof(VideoPlayerPage),
                _ => throw new ArgumentOutOfRangeException(nameof(page), page, "Unknown navigation target.")
            };

            if (_frame.Content?.GetType() != pageType || (parameter is not null && !parameter.Equals(_lastParamUsed)))
            {
                bool navigationResult = _frame.Navigate(pageType, parameter);
                if (navigationResult)
                {
                    _lastParamUsed = parameter;
                }

                return navigationResult;
            }

            return false;
        }
    }
}
