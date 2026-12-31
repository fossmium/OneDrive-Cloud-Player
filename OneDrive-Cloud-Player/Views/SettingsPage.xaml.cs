using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using OneDrive_Cloud_Player.Core.ViewModels;

namespace OneDrive_Cloud_Player.Views
{
    public sealed partial class SettingsPage : Page
    {
        public SettingsPage()
        {
            InitializeComponent();
            DataContext = App.Current.Services.GetRequiredService<SettingsPageViewModel>();
        }
    }
}
