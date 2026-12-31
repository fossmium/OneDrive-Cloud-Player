using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using OneDrive_Cloud_Player.Core.Abstractions;

namespace OneDrive_Cloud_Player.Views
{
    public class ParamNavigationPage : Page
    {
        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);

            if (DataContext is INavigable navigableViewModel)
            {
                navigableViewModel.Activate(e.Parameter);
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);

            if (DataContext is INavigable navigableViewModel)
            {
                navigableViewModel.Deactivate(e.Parameter);
            }
        }
    }
}
