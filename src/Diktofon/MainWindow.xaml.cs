using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Diktofon.Models;
using Diktofon.Services;
using NAudio.Wave;

namespace Diktofon
{
    public partial class MainWindow : Window
    {
        private readonly AudioRecorderService _recorder = new();
        private readonly AudioPlayerService _player = new();
        private readonly ObservableCollection<RecordingItem> _recordings = new();
        private readonly DispatcherTimer _recTimer;
        private readonly DispatcherTimer _playTimer;

        private AppSettings _settings = new();
        private bool _isInitializing = true;
        private bool _isDraggingSeek;

        private static readonly string[] SupportedExtensions = { ".mp3", ".wav", ".m4a", ".wma" };

        private class FormatOption
        {
            public AudioFormat Format { get; set; }
            public string DisplayName { get; set; } = string.Empty;
            public override string ToString() => DisplayName;
        }

        private class IntOption
        {
            public int Value { get; set; }
            public string DisplayName { get; set; } = string.Empty;
            public override string ToString() => DisplayName;
        }

        public MainWindow()
        {
            InitializeComponent();

            LvRecordings.ItemsSource = _recordings;

            _recTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _recTimer.Tick += RecTimer_Tick;

            _playTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _playTimer.Tick += PlayTimer_Tick;

            _recorder.LevelChanged += level =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    PbLevel.Value = Math.Min(100, level * 100.0);
                }));
            };

            _recorder.RecordingError += message =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _recTimer.Stop();
                    UpdateRecordingButtons(false, false);
                    MessageBox.Show(this, message, "Ошибка записи", MessageBoxButton.OK, MessageBoxImage.Error);
                }));
            };

            _player.PlaybackStopped += () =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_player.IsPlaying && !_player.IsPaused)
                    {
                        _playTimer.Stop();
                        BtnPlayPause.Content = "▶ Играть";
                        SldSeek.Value = 0;
                        if (_player.HasFile)
                            TxtPlayTime.Text = $"00:00 / {FormatShortTime(_player.TotalTime)}";
                    }
                }));
            };

            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            _settings = AppSettings.Load();
            EnsureFolderExists(_settings.OutputFolder);

            PopulateQualityOptions();
            LoadDevices();

            TxtFolder.Text = _settings.OutputFolder;
            SldVolume.Value = _settings.PlaybackVolume * 100.0;
            _player.SetVolume(_settings.PlaybackVolume);

            _isInitializing = false;
            LoadRecordings();
        }

        private async void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            SaveCurrentSettings();

            if (_recorder.IsRecording)
            {
                e.Cancel = true;
                await StopRecordingAndRefreshAsync();
                Close();
                return;
            }

            _player.Dispose();
            _recorder.Dispose();
        }

        private void PopulateQualityOptions()
        {
            CmbFormat.ItemsSource = new List<FormatOption>
            {
                new() { Format = AudioFormat.MP3, DisplayName = "MP3" },
                new() { Format = AudioFormat.WAV, DisplayName = "WAV" },
                new() { Format = AudioFormat.M4A, DisplayName = "M4A (AAC)" },
                new() { Format = AudioFormat.WMA, DisplayName = "WMA" }
            };

            CmbBitrate.ItemsSource = new List<IntOption>
            {
                new() { Value = 64, DisplayName = "64 кбит/с" },
                new() { Value = 96, DisplayName = "96 кбит/с" },
                new() { Value = 128, DisplayName = "128 кбит/с" },
                new() { Value = 192, DisplayName = "192 кбит/с" },
                new() { Value = 256, DisplayName = "256 кбит/с" },
                new() { Value = 320, DisplayName = "320 кбит/с" }
            };

            CmbSampleRate.ItemsSource = new List<IntOption>
            {
                new() { Value = 16000, DisplayName = "16 000 Гц" },
                new() { Value = 22050, DisplayName = "22 050 Гц" },
                new() { Value = 44100, DisplayName = "44 100 Гц" },
                new() { Value = 48000, DisplayName = "48 000 Гц" }
            };

            CmbChannels.ItemsSource = new List<IntOption>
            {
                new() { Value = 1, DisplayName = "Моно" },
                new() { Value = 2, DisplayName = "Стерео" }
            };

            SelectFormat(_settings.Format);
            SelectIntOption(CmbBitrate, _settings.BitrateKbps, 192);
            SelectIntOption(CmbSampleRate, _settings.SampleRate, 44100);
            SelectIntOption(CmbChannels, _settings.Channels, 1);
            UpdateBitrateAvailability();
        }

        private void SelectFormat(AudioFormat fmt)
        {
            if (CmbFormat.ItemsSource is IEnumerable<FormatOption> items)
            {
                var match = items.FirstOrDefault(x => x.Format == fmt) ?? items.First();
                CmbFormat.SelectedItem = match;
            }
        }

        private static void SelectIntOption(ComboBox combo, int value, int fallback)
        {
            if (combo.ItemsSource is IEnumerable<IntOption> items)
            {
                var match = items.FirstOrDefault(x => x.Value == value)
                            ?? items.FirstOrDefault(x => x.Value == fallback)
                            ?? items.First();
                combo.SelectedItem = match;
            }
        }

        private void LoadDevices()
        {
            var devices = AudioRecorderService.GetInputDevices();
            CmbDevices.ItemsSource = devices;

            if (devices.Count == 0)
            {
                BtnRecord.IsEnabled = false;
                TxtRecStatus.Text = "Микрофон не найден";
                return;
            }

            BtnRecord.IsEnabled = !_recorder.IsRecording;

            var saved = devices.FirstOrDefault(d =>
                string.Equals(d.Name, _settings.DeviceName, StringComparison.OrdinalIgnoreCase));
            CmbDevices.SelectedItem = saved ?? devices[0];
        }

        private void UpdateBitrateAvailability()
        {
            if (CmbFormat.SelectedItem is FormatOption fmt)
            {
                CmbBitrate.IsEnabled = fmt.Format != AudioFormat.WAV && !_recorder.IsRecording;
            }
        }

        private void SaveCurrentSettings()
        {
            if (_isInitializing) return;

            if (CmbDevices.SelectedItem is AudioDeviceInfo dev)
                _settings.DeviceName = dev.Name;

            if (!string.IsNullOrWhiteSpace(TxtFolder.Text))
                _settings.OutputFolder = TxtFolder.Text;

            if (CmbFormat.SelectedItem is FormatOption fmt)
                _settings.Format = fmt.Format;

            if (CmbBitrate.SelectedItem is IntOption br)
                _settings.BitrateKbps = br.Value;

            if (CmbSampleRate.SelectedItem is IntOption sr)
                _settings.SampleRate = sr.Value;

            if (CmbChannels.SelectedItem is IntOption ch)
                _settings.Channels = ch.Value;

            _settings.PlaybackVolume = (float)(SldVolume.Value / 100.0);
            _settings.Save();
        }

        private void EnsureFolderExists(string folder)
        {
            try
            {
                if (!Directory.Exists(folder))
                    Directory.CreateDirectory(folder);
            }
            catch
            {
                _settings.OutputFolder = AppSettings.GetDefaultFolder();
                if (!Directory.Exists(_settings.OutputFolder))
                    Directory.CreateDirectory(_settings.OutputFolder);
            }
        }

        private void LoadRecordings()
        {
            _recordings.Clear();

            string folder = TxtFolder.Text;
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return;

            var files = Directory.GetFiles(folder)
                .Where(f => SupportedExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .Select(f => new FileInfo(f))
                .OrderByDescending(fi => fi.CreationTime);

            foreach (var fi in files)
            {
                string duration = "--:--";
                try
                {
                    using var reader = new AudioFileReader(fi.FullName);
                    duration = FormatShortTime(reader.TotalTime);
                }
                catch
                {
                    // Если файл занят или не распознан MediaFoundation
                }

                _recordings.Add(new RecordingItem
                {
                    FileName = fi.Name,
                    FullPath = fi.FullName,
                    Format = fi.Extension.TrimStart('.').ToUpperInvariant(),
                    DurationText = duration,
                    SizeText = FormatFileSize(fi.Length),
                    CreatedAtText = fi.CreationTime.ToString("dd.MM.yyyy HH:mm:ss"),
                    CreatedAt = fi.CreationTime
                });
            }
        }

        private static string FormatShortTime(TimeSpan ts)
        {
            return ts.TotalHours >= 1
                ? ts.ToString(@"hh\:mm\:ss")
                : ts.ToString(@"mm\:ss");
        }

        private static string FormatFileSize(long bytes)
        {
            if (bytes < 1024) return $"{bytes} Б";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} КБ";
            return $"{bytes / (1024.0 * 1024.0):F2} МБ";
        }

        private void UpdateRecordingButtons(bool isRecording, bool isPaused)
        {
            BtnRecord.IsEnabled = !isRecording && CmbDevices.Items.Count > 0;
            BtnPauseRec.IsEnabled = isRecording;
            BtnStopRec.IsEnabled = isRecording;

            CmbDevices.IsEnabled = !isRecording;
            BtnRefreshDevices.IsEnabled = !isRecording;
            BtnBrowseFolder.IsEnabled = !isRecording;
            CmbFormat.IsEnabled = !isRecording;
            CmbSampleRate.IsEnabled = !isRecording;
            CmbChannels.IsEnabled = !isRecording;
            UpdateBitrateAvailability();

            if (!isRecording)
            {
                BtnPauseRec.Content = "⏸ Пауза";
                TxtRecStatus.Text = "Готов к записи";
                TxtRecStatus.Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85));
                BadgeStatus.Background = new SolidColorBrush(Color.FromRgb(226, 232, 240));
                TxtRecTimer.Text = "00:00:00";
                PbLevel.Value = 0;
            }
            else if (isPaused)
            {
                BtnPauseRec.Content = "▶ Продолжить";
                TxtRecStatus.Text = "Пауза";
                TxtRecStatus.Foreground = new SolidColorBrush(Color.FromRgb(146, 64, 14));
                BadgeStatus.Background = new SolidColorBrush(Color.FromRgb(254, 243, 199));
            }
            else
            {
                BtnPauseRec.Content = "⏸ Пауза";
                TxtRecStatus.Text = "Идёт запись...";
                TxtRecStatus.Foreground = new SolidColorBrush(Color.FromRgb(153, 27, 27));
                BadgeStatus.Background = new SolidColorBrush(Color.FromRgb(254, 226, 226));
            }
        }

        private void BtnRefreshDevices_Click(object sender, RoutedEventArgs e)
        {
            LoadDevices();
        }

        private void BtnBrowseFolder_Click(object sender, RoutedEventArgs e)
        {
            using var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Выберите папку для сохранения записей",
                SelectedPath = TxtFolder.Text,
                ShowNewFolderButton = true
            };

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                TxtFolder.Text = dialog.SelectedPath;
                SaveCurrentSettings();
                LoadRecordings();
            }
        }

        private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            string folder = TxtFolder.Text;
            EnsureFolderExists(folder);
            Process.Start(new ProcessStartInfo
            {
                FileName = folder,
                UseShellExecute = true
            });
        }

        private void CmbDevices_SelectionChanged(object sender, SelectionChangedEventArgs e) => SaveCurrentSettings();

        private void CmbFormat_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateBitrateAvailability();
            SaveCurrentSettings();
        }

        private void SettingsControl_SelectionChanged(object sender, SelectionChangedEventArgs e) => SaveCurrentSettings();

        private void BtnRecord_Click(object sender, RoutedEventArgs e)
        {
            if (CmbDevices.SelectedItem is not AudioDeviceInfo device)
            {
                MessageBox.Show(this, "Выберите микрофон для записи.", "Диктофон", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (_player.IsPlaying)
                _player.Stop();

            var format = (CmbFormat.SelectedItem as FormatOption)?.Format ?? AudioFormat.MP3;
            int bitrate = (CmbBitrate.SelectedItem as IntOption)?.Value ?? 192;
            int sampleRate = (CmbSampleRate.SelectedItem as IntOption)?.Value ?? 44100;
            int channels = (CmbChannels.SelectedItem as IntOption)?.Value ?? 1;

            try
            {
                SaveCurrentSettings();
                _recorder.StartRecording(device.DeviceNumber, TxtFolder.Text, format, bitrate, sampleRate, channels);
                _recTimer.Start();
                UpdateRecordingButtons(true, false);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Не удалось начать запись:\n{ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                UpdateRecordingButtons(false, false);
            }
        }

        private void BtnPauseRec_Click(object sender, RoutedEventArgs e)
        {
            if (!_recorder.IsRecording) return;

            if (_recorder.IsPaused)
            {
                _recorder.Resume();
                UpdateRecordingButtons(true, false);
            }
            else
            {
                _recorder.Pause();
                UpdateRecordingButtons(true, true);
            }
        }

        private async void BtnStopRec_Click(object sender, RoutedEventArgs e)
        {
            await StopRecordingAndRefreshAsync();
        }

        private async System.Threading.Tasks.Task StopRecordingAndRefreshAsync()
        {
            _recTimer.Stop();
            BtnStopRec.IsEnabled = false;
            BtnPauseRec.IsEnabled = false;
            TxtRecStatus.Text = "Сохранение...";

            string? savedPath = await _recorder.StopRecordingAsync();
            UpdateRecordingButtons(false, false);
            LoadRecordings();

            if (!string.IsNullOrEmpty(savedPath))
            {
                var created = _recordings.FirstOrDefault(r =>
                    string.Equals(r.FullPath, savedPath, StringComparison.OrdinalIgnoreCase));
                if (created != null)
                    LvRecordings.SelectedItem = created;
            }
        }

        private void RecTimer_Tick(object? sender, EventArgs e)
        {
            TxtRecTimer.Text = _recorder.Elapsed.ToString(@"hh\:mm\:ss");
        }

        private void BtnRefreshList_Click(object sender, RoutedEventArgs e)
        {
            LoadRecordings();
        }

        private void BtnDeleteRecording_Click(object sender, RoutedEventArgs e)
        {
            if (LvRecordings.SelectedItem is not RecordingItem item)
                return;

            var result = MessageBox.Show(
                this,
                $"Удалить запись «{item.FileName}»?",
                "Подтверждение удаления",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result != MessageBoxResult.Yes)
                return;

            if (string.Equals(_player.CurrentFilePath, item.FullPath, StringComparison.OrdinalIgnoreCase))
            {
                _player.Stop();
                _playTimer.Stop();
                BtnPlayPause.Content = "▶ Играть";
                TxtNowPlaying.Text = "Выберите запись для прослушивания";
                TxtPlayTime.Text = "00:00 / 00:00";
                SldSeek.Value = 0;
            }

            try
            {
                if (File.Exists(item.FullPath))
                    File.Delete(item.FullPath);
                LoadRecordings();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Не удалось удалить файл:\n{ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void LvRecordings_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (LvRecordings.SelectedItem is RecordingItem item)
                StartPlayback(item);
        }

        private void LvRecordings_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_player.IsPlaying && !_player.IsPaused && LvRecordings.SelectedItem is RecordingItem item)
            {
                TxtNowPlaying.Text = item.FileName;
            }
        }

        private void BtnPlayPause_Click(object sender, RoutedEventArgs e)
        {
            if (_player.IsPlaying)
            {
                _player.Pause();
                BtnPlayPause.Content = "▶ Играть";
                return;
            }

            if (_player.IsPaused)
            {
                _player.Resume();
                BtnPlayPause.Content = "⏸ Пауза";
                return;
            }

            if (LvRecordings.SelectedItem is RecordingItem item)
            {
                StartPlayback(item);
            }
            else if (_recordings.Count > 0)
            {
                LvRecordings.SelectedIndex = 0;
                StartPlayback(_recordings[0]);
            }
        }

        private void StartPlayback(RecordingItem item)
        {
            try
            {
                _player.PlayFile(item.FullPath);
                TxtNowPlaying.Text = item.FileName;
                BtnPlayPause.Content = "⏸ Пауза";
                SldSeek.Maximum = Math.Max(1, _player.TotalTime.TotalSeconds);
                SldSeek.Value = 0;
                TxtPlayTime.Text = $"00:00 / {FormatShortTime(_player.TotalTime)}";
                _playTimer.Start();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Не удалось воспроизвести файл:\n{ex.Message}", "Ошибка воспроизведения", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnStopPlay_Click(object sender, RoutedEventArgs e)
        {
            _playTimer.Stop();
            _player.Stop();
            BtnPlayPause.Content = "▶ Играть";
            SldSeek.Value = 0;
            TxtPlayTime.Text = "00:00 / 00:00";
        }

        private void PlayTimer_Tick(object? sender, EventArgs e)
        {
            if (!_player.HasFile || _isDraggingSeek) return;

            SldSeek.Maximum = Math.Max(1, _player.TotalTime.TotalSeconds);
            SldSeek.Value = Math.Min(SldSeek.Maximum, _player.CurrentTime.TotalSeconds);
            TxtPlayTime.Text = $"{FormatShortTime(_player.CurrentTime)} / {FormatShortTime(_player.TotalTime)}";
        }

        private void SldSeek_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _isDraggingSeek = true;
        }

        private void SldSeek_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _isDraggingSeek = false;
            if (_player.HasFile)
            {
                _player.Seek(TimeSpan.FromSeconds(SldSeek.Value));
            }
        }

        private void SldSeek_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isDraggingSeek && _player.HasFile)
            {
                var pos = TimeSpan.FromSeconds(SldSeek.Value);
                TxtPlayTime.Text = $"{FormatShortTime(pos)} / {FormatShortTime(_player.TotalTime)}";
            }
        }

        private void SldVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            float vol = (float)(SldVolume.Value / 100.0);
            _player.SetVolume(vol);
            if (!_isInitializing)
            {
                _settings.PlaybackVolume = vol;
            }
        }
    }
}
