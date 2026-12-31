using System;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Broker;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Navigation;
using OneDrive_Cloud_Player.Core.Abstractions;
using OneDrive_Cloud_Player.Core.Services;
using OneDrive_Cloud_Player.Core.ViewModels;
using OneDrive_Cloud_Player.Services;
using WinRT.Interop;

namespace OneDrive_Cloud_Player
{
    public sealed partial class App : Application
    {
        public static new App Current => (App)Application.Current;

        public MainWindow MainWindow { get; private set; } = null!;
        public IServiceProvider Services { get; private set; } = null!;

        public App()
        {
            InitializeComponent();
            LibVLCSharp.Shared.Core.Initialize();
        }

        private static ServiceProvider ConfigureServices(MainWindow mainWindow)
        {
            ServiceCollection services = new ServiceCollection();

            // WinUI platform services
            services.AddSingleton<IUiDispatcher>(_ => new WinUiDispatcher(mainWindow.DispatcherQueue));
            services.AddSingleton<INavigationService>(_ => new WinUiNavigationService(mainWindow.NavigationFrame));
            services.AddSingleton<IDialogService>(_ => new WinUiDialogService(mainWindow.NavigationFrame));
            services.AddSingleton<IAppInfoService, WinUiAppInfoService>();

            // Core cross-platform services
            services.AddSingleton<ISettingsService>(_ => new JsonSettingsService(legacySettingsProvider: LegacyUwpSettingsImporter.TryRead));
            services.AddSingleton<IMediaSessionState, MediaSessionState>();
            services.AddSingleton<IGraphAuthService>(sp => new GraphAuthHelper(
                uiDispatcher: sp.GetRequiredService<IUiDispatcher>(),
                configureBuilder: builder =>
                {
                    BrokerOptions brokerOptions = new BrokerOptions(BrokerOptions.OperatingSystems.Windows)
                    {
                        Title = "Cloud Player for OneDrive"
                    };

                    builder
                        .WithParentActivityOrWindow(() => WindowNative.GetWindowHandle(mainWindow))
                        .WithBroker(brokerOptions);
                }));
            services.AddSingleton<IGraphService, GraphHelper>();
            services.AddSingleton<IUserCacheStore>(_ => new JsonUserCacheStore());
            services.AddSingleton<OneDriveCacheOptions>();
            services.AddSingleton<IOneDriveCacheService, OneDriveCacheService>();

            // Scoped per VideoPlayerPage instance so the page and ViewModel share the exact playback backend
            services.AddScoped<WinUiLibVlcPlaybackService>();
            services.AddScoped<IMediaPlaybackService>(sp => sp.GetRequiredService<WinUiLibVlcPlaybackService>());
            services.AddScoped<VideoPlayerPageViewModel>();

            // ViewModels
            services.AddTransient<LoginPageViewModel>();
            services.AddTransient<MainPageViewModel>();
            services.AddTransient<SettingsPageViewModel>();

            return services.BuildServiceProvider();
        }

        protected override async void OnLaunched(LaunchActivatedEventArgs args)
        {
            MainWindow = new MainWindow();
            Services = ConfigureServices(MainWindow);

            MainWindow.NavigationFrame.NavigationFailed += OnNavigationFailed;
            MainWindow.Closed += MainWindow_Closed;
            MainWindow.Activate();

            IGraphAuthService authService = Services.GetRequiredService<IGraphAuthService>();
            IOneDriveCacheService cacheService = Services.GetRequiredService<IOneDriveCacheService>();
            INavigationService navigationService = Services.GetRequiredService<INavigationService>();

            try
            {
                if (await authService.IsLoggedInAsync())
                {
                    await cacheService.InitializeAsync();
                    navigationService.Navigate(AppPage.Main);
                }
                else
                {
                    navigationService.Navigate(AppPage.Login);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Startup authentication check failed: {ex}");
                navigationService.Navigate(AppPage.Login);
            }
        }

        private void MainWindow_Closed(object sender, WindowEventArgs args)
        {
            try
            {
                if (MainWindow.NavigationFrame.Content is IDisposable disposablePage)
                {
                    disposablePage.Dispose();
                }

                ISettingsService settingsService = Services.GetRequiredService<ISettingsService>();
                settingsService.Flush();

                IOneDriveCacheService cacheService = Services.GetRequiredService<IOneDriveCacheService>();
                cacheService.FlushAsync().GetAwaiter().GetResult();

                if (Services is IDisposable disposableServices)
                {
                    disposableServices.Dispose();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to flush state on window close: {ex.Message}");
            }
        }

        private static void OnNavigationFailed(object sender, NavigationFailedEventArgs e)
        {
            throw new Exception("Failed to load Page " + e.SourcePageType.FullName);
        }
    }
}
