using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using OneDrive_Cloud_Player.Core.ViewModels;

namespace OneDrive_Cloud_Player.Views
{
    public sealed partial class MainPage : Page, IDisposable
    {
        private readonly IServiceScope _scope;
        private bool _disposed;

        public MainPageViewModel ViewModel { get; }

        public MainPage()
        {
            _scope = App.Current.Services.CreateScope();
            ViewModel = _scope.ServiceProvider.GetRequiredService<MainPageViewModel>();
            InitializeComponent();
            DataContext = ViewModel;
        }

        private void GoToParentBox_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (ViewModel.ToParentFolderCommand.CanExecute(null))
            {
                ViewModel.ToParentFolderCommand.Execute(null);
            }
        }

        private void ExplorerListBox_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (ViewModel.GetChildrenFomItemCommand.CanExecute(null))
            {
                ViewModel.GetChildrenFomItemCommand.Execute(null);
            }
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            ViewModel.SetPageActive(true);
            _ = ViewModel.EnsureLoadedAsync();
        }

        protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
        {
            base.OnNavigatingFrom(e);
            ViewModel.SetPageActive(false);

            if (e.SourcePageType == typeof(LoginPage))
            {
                Dispose();
                ResetPageCache();
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _scope.Dispose();
        }

        private void ResetPageCache()
        {
            if (Frame is not null)
            {
                int cacheSize = Frame.CacheSize;
                Frame.CacheSize = 0;
                Frame.CacheSize = cacheSize;
            }
        }
    }
}
