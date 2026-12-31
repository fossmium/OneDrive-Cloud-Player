using System;
using LibVLCSharp.Platforms.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using OneDrive_Cloud_Player.Core.ViewModels;
using OneDrive_Cloud_Player.Services;
using Windows.System;
using Windows.UI.Core;

namespace OneDrive_Cloud_Player.Views
{
    public sealed partial class VideoPlayerPage : ParamNavigationPage, IDisposable
    {
        private readonly IServiceScope _scope;
        private readonly DispatcherTimer _pointerMovementDispatcherTimer;
        private readonly Win32CursorHelper _cursorHelper = new Win32CursorHelper();
        private bool _isPointerOverMediaControl;
        private bool _isPointerOverVideoPlayerPage = true;
        private bool _isTrackFlyoutOpen;
        private bool _disposed;

        public WinUiLibVlcPlaybackService VlcPlayback { get; }
        public VideoPlayerPageViewModel ViewModel { get; }

        public VideoPlayerPage()
        {
            _scope = App.Current.Services.CreateScope();
            VlcPlayback = _scope.ServiceProvider.GetRequiredService<WinUiLibVlcPlaybackService>();
            ViewModel = _scope.ServiceProvider.GetRequiredService<VideoPlayerPageViewModel>();

            InitializeComponent();
            DataContext = ViewModel;

            SeekBar.AddHandler(PointerPressedEvent, new PointerEventHandler(SeekBar_PointerPressed), true);

            _pointerMovementDispatcherTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(2)
            };
            _pointerMovementDispatcherTimer.Tick += PointerMovementDispatcherTimer_Tick;
            _pointerMovementDispatcherTimer.Start();
        }

        private void VideoView_Initialized(object sender, InitializedEventArgs e)
        {
            _ = ViewModel.InitializePlaybackAsync(e.SwapChainOptions);
        }

        private void SeekBar_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            ViewModel.IsSeeking = true;
        }

        private void SeekBar_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
        {
            ViewModel.IsSeeking = false;
            if (ViewModel.SeekedCommand.CanExecute(null))
            {
                ViewModel.SeekedCommand.Execute(null);
            }
        }

        private void SeekBar_ManipulationStarted(object sender, ManipulationStartedRoutedEventArgs e)
        {
            ViewModel.StartedDraggingThumb();
        }

        private void SeekBar_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            ViewModel.StoppedDraggingThumb();
        }

        private void MediaControlGrid_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            _isPointerOverMediaControl = true;
        }

        private void MediaControlGrid_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            _isPointerOverMediaControl = false;
        }

        private void Grid_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            _isPointerOverVideoPlayerPage = true;
        }

        private void Grid_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            _isPointerOverVideoPlayerPage = false;
            _cursorHelper.Show();
        }

        private void PreviousMediaButton_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            _isPointerOverMediaControl = true;
        }

        private void PreviousMediaButton_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            _isPointerOverMediaControl = false;
        }

        private void NextMediaButton_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            _isPointerOverMediaControl = true;
        }

        private void NextMediaButton_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            _isPointerOverMediaControl = false;
        }

        private void Grid_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            _cursorHelper.Show();
            if (OnScreenControls.Visibility == Visibility.Collapsed)
            {
                OnScreenControls.Visibility = Visibility.Visible;
            }

            _pointerMovementDispatcherTimer.Start();
        }

        private void PointerMovementDispatcherTimer_Tick(object? sender, object e)
        {
            if (!_isPointerOverMediaControl && !_isTrackFlyoutOpen)
            {
                OnScreenControls.Visibility = Visibility.Collapsed;

                if (_isPointerOverVideoPlayerPage)
                {
                    _cursorHelper.Hide();
                }
            }

            _pointerMovementDispatcherTimer.Stop();
        }

        private void SwitchFullscreenModeButton_Click(object sender, RoutedEventArgs e)
        {
            App.Current.MainWindow.ToggleFullScreen();
        }

        private void RootFrame_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            CoreVirtualKeyStates shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
            bool shiftDown = shift.HasFlag(CoreVirtualKeyStates.Down);
            object? focusedElement = XamlRoot is not null ? FocusManager.GetFocusedElement(XamlRoot) : null;
            bool isVolumeSliderFocused = IsElementOrDescendantOf(focusedElement as DependencyObject, VolumeSlider)
                || IsElementOrDescendantOf(e.OriginalSource as DependencyObject, VolumeSlider);

            if (!shiftDown)
            {
                switch (e.Key)
                {
                    case VirtualKey.F:
                        App.Current.MainWindow.ToggleFullScreen();
                        e.Handled = true;
                        break;
                    case VirtualKey.Escape:
                        App.Current.MainWindow.ExitFullScreen();
                        e.Handled = true;
                        break;
                    case VirtualKey.Space:
                        if (focusedElement is not Button)
                        {
                            ViewModel.ChangePlayingState();
                            e.Handled = true;
                        }
                        break;
                    case VirtualKey.Left:
                        if (!isVolumeSliderFocused)
                        {
                            ViewModel.SeekBackward(5000);
                            e.Handled = true;
                        }
                        break;
                    case VirtualKey.Right:
                        if (!isVolumeSliderFocused)
                        {
                            ViewModel.SeekForward(5000);
                            e.Handled = true;
                        }
                        break;
                    case VirtualKey.J:
                        ViewModel.SeekBackward(10000);
                        e.Handled = true;
                        break;
                    case VirtualKey.L:
                        ViewModel.SeekForward(10000);
                        e.Handled = true;
                        break;
                }
            }
            else
            {
                switch (e.Key)
                {
                    case VirtualKey.N:
                        _ = ViewModel.PlayNextVideoAsync();
                        e.Handled = true;
                        break;
                    case VirtualKey.P:
                        _ = ViewModel.PlayPreviousVideoAsync();
                        e.Handled = true;
                        break;
                }
            }
        }

        private static bool IsElementOrDescendantOf(DependencyObject? element, DependencyObject ancestor)
        {
            DependencyObject? current = element;
            while (current is not null)
            {
                if (ReferenceEquals(current, ancestor))
                {
                    return true;
                }

                current = VisualTreeHelper.GetParent(current);
            }

            return false;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            App.Current.MainWindow.NavigationFrame.PreviewKeyDown += RootFrame_PreviewKeyDown;
        }

        protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
        {
            CleanupPageResources();
            base.OnNavigatingFrom(e);
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            Dispose();
        }

        private void SubtitleAudioTrackSelector_ItemClicked(object? sender, EventArgs e)
        {
            AudioSubtitleSelectorFlyout.Hide();
        }

        private void AudioSubtitleSelectorFlyout_Opened(object? sender, object e)
        {
            _isTrackFlyoutOpen = true;
        }

        private void AudioSubtitleSelectorFlyout_Closed(object? sender, object e)
        {
            _isTrackFlyoutOpen = false;
            _pointerMovementDispatcherTimer.Start();
        }

        private void CleanupPageResources()
        {
            _cursorHelper.Show();
            App.Current.MainWindow.ExitFullScreen();
            _pointerMovementDispatcherTimer.Stop();
            _pointerMovementDispatcherTimer.Tick -= PointerMovementDispatcherTimer_Tick;
            App.Current.MainWindow.NavigationFrame.PreviewKeyDown -= RootFrame_PreviewKeyDown;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CleanupPageResources();
            _scope.Dispose();
        }
    }
}
