using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Diktofon.Models;
using NAudio.Lame;
using NAudio.MediaFoundation;
using NAudio.Wave;

namespace Diktofon.Services
{
    public class AudioDeviceInfo
    {
        public int DeviceNumber { get; set; }
        public string Name { get; set; } = string.Empty;

        public override string ToString() => Name;
    }

    public class AudioRecorderService : IDisposable
    {
        private WaveInEvent? _waveIn;
        private Stream? _writer;
        private string? _targetFilePath;
        private string? _tempWavPath;
        private AudioFormat _currentFormat;
        private int _currentBitrateKbps;
        private volatile bool _isPaused;
        private readonly Stopwatch _stopwatch = new();
        private TaskCompletionSource<string?>? _stopTcs;

        public bool IsRecording { get; private set; }
        public bool IsPaused => _isPaused;
        public TimeSpan Elapsed => _stopwatch.Elapsed;

        public event Action<float>? LevelChanged;
        public event Action<string>? RecordingError;

        public static List<AudioDeviceInfo> GetInputDevices()
        {
            var devices = new List<AudioDeviceInfo>();
            int count = WaveInEvent.DeviceCount;
            for (int i = 0; i < count; i++)
            {
                var caps = WaveInEvent.GetCapabilities(i);
                devices.Add(new AudioDeviceInfo
                {
                    DeviceNumber = i,
                    Name = caps.ProductName
                });
            }
            return devices;
        }

        public void StartRecording(
            int deviceNumber,
            string outputFolder,
            AudioFormat format,
            int bitrateKbps,
            int sampleRate,
            int channels)
        {
            if (IsRecording)
                throw new InvalidOperationException("Запись уже выполняется.");

            if (!Directory.Exists(outputFolder))
                Directory.CreateDirectory(outputFolder);

            _currentFormat = format;
            _currentBitrateKbps = bitrateKbps;
            _isPaused = false;

            string ext = format switch
            {
                AudioFormat.MP3 => ".mp3",
                AudioFormat.WAV => ".wav",
                AudioFormat.M4A => ".m4a",
                AudioFormat.WMA => ".wma",
                _ => ".mp3"
            };

            string fileName = $"Запись_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}{ext}";
            _targetFilePath = Path.Combine(outputFolder, fileName);
            _tempWavPath = null;

            var waveFormat = new WaveFormat(sampleRate, 16, channels);

            _waveIn = new WaveInEvent
            {
                DeviceNumber = deviceNumber,
                WaveFormat = waveFormat,
                BufferMilliseconds = 50
            };

            if (format == AudioFormat.MP3)
            {
                _writer = new LameMP3FileWriter(_targetFilePath, waveFormat, bitrateKbps);
            }
            else if (format == AudioFormat.WAV)
            {
                _writer = new WaveFileWriter(_targetFilePath, waveFormat);
            }
            else
            {
                // Для M4A / WMA сначала пишем во временный WAV, затем кодируем через MediaFoundation
                _tempWavPath = Path.Combine(Path.GetTempPath(), $"diktofon_{Guid.NewGuid():N}.wav");
                _writer = new WaveFileWriter(_tempWavPath, waveFormat);
            }

            _waveIn.DataAvailable += OnDataAvailable;
            _waveIn.RecordingStopped += OnRecordingStopped;

            _stopwatch.Reset();
            _stopwatch.Start();
            IsRecording = true;
            _waveIn.StartRecording();
        }

        public void Pause()
        {
            if (!IsRecording || _isPaused) return;
            _isPaused = true;
            _stopwatch.Stop();
            LevelChanged?.Invoke(0f);
        }

        public void Resume()
        {
            if (!IsRecording || !_isPaused) return;
            _isPaused = false;
            _stopwatch.Start();
        }

        public async Task<string?> StopRecordingAsync()
        {
            if (!IsRecording || _waveIn == null)
                return null;

            _stopTcs = new TaskCompletionSource<string?>();
            _stopwatch.Stop();
            _waveIn.StopRecording();

            return await _stopTcs.Task;
        }

        private void OnDataAvailable(object? sender, WaveInEventArgs e)
        {
            if (_isPaused || _writer == null)
                return;

            try
            {
                _writer.Write(e.Buffer, 0, e.BytesRecorded);

                // Расчёт пикового уровня громкости (16-bit PCM)
                float maxSample = 0f;
                for (int i = 0; i + 1 < e.BytesRecorded; i += 2)
                {
                    short sample = (short)((e.Buffer[i + 1] << 8) | e.Buffer[i]);
                    float abs = Math.Abs(sample / 32768f);
                    if (abs > maxSample) maxSample = abs;
                }
                LevelChanged?.Invoke(maxSample);
            }
            catch (Exception ex)
            {
                RecordingError?.Invoke($"Ошибка записи аудио: {ex.Message}");
            }
        }

        private async void OnRecordingStopped(object? sender, StoppedEventArgs e)
        {
            try
            {
                _writer?.Dispose();
                _writer = null;

                _waveIn?.Dispose();
                _waveIn = null;

                IsRecording = false;
                _isPaused = false;
                LevelChanged?.Invoke(0f);

                if (e.Exception != null)
                {
                    RecordingError?.Invoke($"Запись прервана: {e.Exception.Message}");
                    CleanupTempFile();
                    _stopTcs?.TrySetResult(null);
                    return;
                }

                if ((_currentFormat == AudioFormat.M4A || _currentFormat == AudioFormat.WMA)
                    && !string.IsNullOrEmpty(_tempWavPath)
                    && File.Exists(_tempWavPath)
                    && !string.IsNullOrEmpty(_targetFilePath))
                {
                    string tempPath = _tempWavPath;
                    string targetPath = _targetFilePath;
                    int bitrateBps = _currentBitrateKbps * 1000;
                    var fmt = _currentFormat;

                    await Task.Run(() =>
                    {
                        MediaFoundationApi.Startup();
                        try
                        {
                            using var reader = new WaveFileReader(tempPath);
                            if (fmt == AudioFormat.M4A)
                                MediaFoundationEncoder.EncodeToAac(reader, targetPath, bitrateBps);
                            else
                                MediaFoundationEncoder.EncodeToWma(reader, targetPath, bitrateBps);
                        }
                        finally
                        {
                            MediaFoundationApi.Shutdown();
                            if (File.Exists(tempPath))
                                File.Delete(tempPath);
                        }
                    });
                }

                _stopTcs?.TrySetResult(_targetFilePath);
            }
            catch (Exception ex)
            {
                CleanupTempFile();
                RecordingError?.Invoke(
                    $"Ошибка сохранения в формат {_currentFormat}: {ex.Message}\n" +
                    "Совет: на Windows 7 без обновлений Media Foundation используйте форматы MP3 или WAV.");
                _stopTcs?.TrySetResult(null);
            }
        }

        private void CleanupTempFile()
        {
            try
            {
                if (!string.IsNullOrEmpty(_tempWavPath) && File.Exists(_tempWavPath))
                    File.Delete(_tempWavPath);
            }
            catch
            {
                // Игнорируем ошибку удаления временного файла
            }
        }

        public void Dispose()
        {
            _writer?.Dispose();
            _waveIn?.Dispose();
            CleanupTempFile();
        }
    }
}
