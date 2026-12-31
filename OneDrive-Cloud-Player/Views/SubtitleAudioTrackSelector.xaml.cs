using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OneDrive_Cloud_Player.Core.Models;

namespace OneDrive_Cloud_Player.Views
{
    public sealed partial class SubtitleAudioTrackSelector : UserControl, INotifyPropertyChanged
    {
        public event EventHandler? ItemClicked;
        public event PropertyChangedEventHandler? PropertyChanged;

        private bool _isSubtitlesAvailable;
        public bool IsSubtitlesAvailable
        {
            get => _isSubtitlesAvailable;
            set
            {
                if (_isSubtitlesAvailable != value)
                {
                    _isSubtitlesAvailable = value;
                    OnPropertyChanged(nameof(IsSubtitlesAvailable));
                }
            }
        }

        private bool _isAudioAvailable;
        public bool IsAudioAvailable
        {
            get => _isAudioAvailable;
            set
            {
                if (_isAudioAvailable != value)
                {
                    _isAudioAvailable = value;
                    OnPropertyChanged(nameof(IsAudioAvailable));
                }
            }
        }

        public ObservableCollection<MediaTrack>? AudioTracks
        {
            get => (ObservableCollection<MediaTrack>?)GetValue(AudioTracksProperty);
            set => SetValue(AudioTracksProperty, value);
        }

        public static readonly DependencyProperty AudioTracksProperty =
            DependencyProperty.Register(
                nameof(AudioTracks),
                typeof(ObservableCollection<MediaTrack>),
                typeof(SubtitleAudioTrackSelector),
                new PropertyMetadata(null, AudioTracksPropertyChangedCallback));

        public MediaTrack? SelectedAudioTrack
        {
            get => (MediaTrack?)GetValue(SelectedAudioTrackProperty);
            set => SetValue(SelectedAudioTrackProperty, value);
        }

        public static readonly DependencyProperty SelectedAudioTrackProperty =
            DependencyProperty.Register(
                nameof(SelectedAudioTrack),
                typeof(MediaTrack?),
                typeof(SubtitleAudioTrackSelector),
                new PropertyMetadata(null));

        public ObservableCollection<MediaTrack>? SubtitleTracks
        {
            get => (ObservableCollection<MediaTrack>?)GetValue(SubtitleTracksProperty);
            set => SetValue(SubtitleTracksProperty, value);
        }

        public static readonly DependencyProperty SubtitleTracksProperty =
            DependencyProperty.Register(
                nameof(SubtitleTracks),
                typeof(ObservableCollection<MediaTrack>),
                typeof(SubtitleAudioTrackSelector),
                new PropertyMetadata(null, SubtitleTracksPropertyChangedCallback));

        public MediaTrack? SelectedSubtitleTrack
        {
            get => (MediaTrack?)GetValue(SelectedSubtitleTrackProperty);
            set => SetValue(SelectedSubtitleTrackProperty, value);
        }

        public static readonly DependencyProperty SelectedSubtitleTrackProperty =
            DependencyProperty.Register(
                nameof(SelectedSubtitleTrack),
                typeof(MediaTrack?),
                typeof(SubtitleAudioTrackSelector),
                new PropertyMetadata(null));

        public SubtitleAudioTrackSelector()
        {
            InitializeComponent();
        }

        private static void AudioTracksPropertyChangedCallback(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs eventArgs)
        {
            SubtitleAudioTrackSelector selector = (SubtitleAudioTrackSelector)dependencyObject;

            if (eventArgs.OldValue is INotifyCollectionChanged oldCollection)
            {
                oldCollection.CollectionChanged -= selector.AudioTracks_CollectionChanged;
            }

            if (eventArgs.NewValue is ObservableCollection<MediaTrack> newTracks)
            {
                selector.IsAudioAvailable = newTracks.Count > 0;
                newTracks.CollectionChanged += selector.AudioTracks_CollectionChanged;
            }
            else
            {
                selector.IsAudioAvailable = false;
            }
        }

        private void AudioTracks_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            IsAudioAvailable = AudioTracks is { Count: > 0 };
        }

        private static void SubtitleTracksPropertyChangedCallback(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs eventArgs)
        {
            SubtitleAudioTrackSelector selector = (SubtitleAudioTrackSelector)dependencyObject;

            if (eventArgs.OldValue is INotifyCollectionChanged oldCollection)
            {
                oldCollection.CollectionChanged -= selector.SubtitleTracks_CollectionChanged;
            }

            if (eventArgs.NewValue is ObservableCollection<MediaTrack> newTracks)
            {
                selector.IsSubtitlesAvailable = newTracks.Count > 0;
                newTracks.CollectionChanged += selector.SubtitleTracks_CollectionChanged;
            }
            else
            {
                selector.IsSubtitlesAvailable = false;
            }
        }

        private void SubtitleTracks_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            IsSubtitlesAvailable = SubtitleTracks is { Count: > 0 };
        }

        private void SubtitleTrackListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            Debug.WriteLine("Subtitle item clicked from listview.");
            ItemClicked?.Invoke(this, EventArgs.Empty);
        }

        private void AudioTrackListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            Debug.WriteLine("Audio item clicked from listview.");
            ItemClicked?.Invoke(this, EventArgs.Empty);
        }

        private void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
