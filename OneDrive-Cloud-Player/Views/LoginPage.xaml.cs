using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using OneDrive_Cloud_Player.Core.ViewModels;

namespace OneDrive_Cloud_Player.Views
{
    public sealed partial class LoginPage : Page
    {
        public LoginPage()
        {
            InitializeComponent();
            DataContext = App.Current.Services.GetRequiredService<LoginPageViewModel>();
        }
    }
}
