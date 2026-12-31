using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OneDrive_Cloud_Player
{
    public sealed partial class MainWindow : Window
    {
        public Frame NavigationFrame => RootFrame;

        public bool IsFullScreen => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;

        public MainWindow()
        {
            InitializeComponent();
        }

        public void ToggleFullScreen()
        {
            if (IsFullScreen)
            {
                ExitFullScreen();
            }
            else
            {
                EnterFullScreen();
            }
        }

        public void EnterFullScreen()
        {
            if (!IsFullScreen)
            {
                AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
            }
        }

        public void ExitFullScreen()
        {
            if (IsFullScreen)
            {
                AppWindow.SetPresenter(AppWindowPresenterKind.Default);
            }
        }
    }
}
