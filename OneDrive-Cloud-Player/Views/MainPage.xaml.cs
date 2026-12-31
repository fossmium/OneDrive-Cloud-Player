using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using OneDrive_Cloud_Player.Core.ViewModels;

namespace OneDrive_Cloud_Player.Views
{
    public sealed partial class MainPage : Page
    {
        public MainPageViewModel ViewModel { get; }

        public MainPage()
        {
            InitializeComponent();
            ViewModel = App.Current.Services.GetRequiredService<MainPageViewModel>();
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
            _ = ViewModel.EnsureLoadedAsync();
        }

        protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
        {
            base.OnNavigatingFrom(e);

            if (e.SourcePageType == typeof(LoginPage))
            {
                ResetPageCache();
            }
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
