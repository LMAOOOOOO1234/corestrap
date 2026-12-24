using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Bloxstrap.UI.Elements.Settings.Pages
{
    public partial class VideoPreviewPage
    {
        private readonly DispatcherTimer _timelineTimer;
        private bool _isPlaying;
        private bool _isSeeking;

        public VideoPreviewPage()
        {
            InitializeComponent();

            _timelineTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(200)
            };
            _timelineTimer.Tick += (_, _) => UpdateTimeline();

            Unloaded += (_, _) =>
            {
                _timelineTimer.Stop();
                VideoPlayer.Stop();
            };
        }

        private void OpenVideo_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Open a local video",
                Filter = "Video files (*.mp4;*.m4v;*.wmv;*.avi;*.mov)|*.mp4;*.m4v;*.wmv;*.avi;*.mov|All files (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false
            };

            if (dialog.ShowDialog() != true)
                return;

            try
            {
                _timelineTimer.Stop();
                VideoPlayer.Stop();
                VideoPlayer.Source = new Uri(dialog.FileName, UriKind.Absolute);
                VideoPlayer.Play();
                _isPlaying = true;
                PlayPauseButton.Content = "Pause";
                VideoInfoText.Text = Path.GetFileName(dialog.FileName);
                TimeText.Text = "00:00 / --:--";
                TimelineSlider.Value = 0;
                _timelineTimer.Start();
            }
            catch (Exception ex)
            {
                _isPlaying = false;
                PlayPauseButton.Content = "Play";
                VideoInfoText.Text = $"Could not open this file: {ex.Message}";
            }
        }

        private void PlayPauseButton_Click(object sender, RoutedEventArgs e)
        {
            if (VideoPlayer.Source == null)
            {
                VideoInfoText.Text = "Choose a local video first.";
                return;
            }

            if (_isPlaying)
            {
                VideoPlayer.Pause();
                _isPlaying = false;
                PlayPauseButton.Content = "Play";
            }
            else
            {
                if (VideoPlayer.NaturalDuration.HasTimeSpan &&
                    VideoPlayer.Position >= VideoPlayer.NaturalDuration.TimeSpan)
                {
                    VideoPlayer.Position = TimeSpan.Zero;
                }

                VideoPlayer.Play();
                _isPlaying = true;
                PlayPauseButton.Content = "Pause";
            }
        }

        private void StopButton_Click(object sender, RoutedEventArgs e)
        {
            VideoPlayer.Stop();
            _isPlaying = false;
            PlayPauseButton.Content = "Play";
            TimelineSlider.Value = 0;
            UpdateTimeline();
        }

        private void VideoPlayer_MediaOpened(object sender, RoutedEventArgs e)
        {
            UpdateTimeline();
        }

        private void VideoPlayer_MediaEnded(object sender, RoutedEventArgs e)
        {
            _isPlaying = false;
            PlayPauseButton.Content = "Replay";
            UpdateTimeline();
        }

        private void VideoPlayer_MediaFailed(object sender, ExceptionRoutedEventArgs e)
        {
            _isPlaying = false;
            PlayPauseButton.Content = "Play";
            VideoInfoText.Text = "This video could not be decoded. Try an MP4 using H.264 video and AAC audio.";
            _timelineTimer.Stop();
        }

        private void TimelineSlider_MouseDown(object sender, MouseButtonEventArgs e)
        {
            _isSeeking = true;
        }

        private void TimelineSlider_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isSeeking)
                return;

            _isSeeking = false;

            if (VideoPlayer.Source != null && VideoPlayer.NaturalDuration.HasTimeSpan)
            {
                double seconds = Math.Max(0, Math.Min(TimelineSlider.Value, VideoPlayer.NaturalDuration.TimeSpan.TotalSeconds));
                VideoPlayer.Position = TimeSpan.FromSeconds(seconds);
                UpdateTimeline();
            }
        }

        private void UpdateTimeline()
        {
            if (VideoPlayer.Source == null || !VideoPlayer.NaturalDuration.HasTimeSpan)
                return;

            TimeSpan duration = VideoPlayer.NaturalDuration.TimeSpan;
            TimeSpan position = VideoPlayer.Position;

            if (!_isSeeking)
            {
                TimelineSlider.Maximum = Math.Max(1, duration.TotalSeconds);
                TimelineSlider.Value = Math.Min(position.TotalSeconds, TimelineSlider.Maximum);
            }

            TimeText.Text = $"{FormatTime(position)} / {FormatTime(duration)}";
        }

        private static string FormatTime(TimeSpan value)
        {
            return value.TotalHours >= 1
                ? value.ToString(@"h\:mm\:ss")
                : value.ToString(@"m\:ss");
        }
    }
}
