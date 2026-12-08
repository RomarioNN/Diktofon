using System;
using NAudio.Wave;

namespace Diktofon.Services
{
    public class AudioPlayerService : IDisposable
    {
        private WaveOutEvent? _waveOut;
        private AudioFileReader? _audioReader;
        private float _volume = 0.85f;

        public string? CurrentFilePath { get; private set; }
        public bool IsPlaying => _waveOut?.PlaybackState == PlaybackState.Playing;
        public bool IsPaused => _waveOut?.PlaybackState == PlaybackState.Paused;
        public bool HasFile => _audioReader != null;

        public TimeSpan CurrentTime => _audioReader?.CurrentTime ?? TimeSpan.Zero;
        public TimeSpan TotalTime => _audioReader?.TotalTime ?? TimeSpan.Zero;

        public event Action? PlaybackStopped;

        public void PlayFile(string filePath)
        {
            Stop();

            _audioReader = new AudioFileReader(filePath)
            {
                Volume = _volume
            };

            _waveOut = new WaveOutEvent();
            _waveOut.Init(_audioReader);
            _waveOut.PlaybackStopped += OnWaveOutPlaybackStopped;
            CurrentFilePath = filePath;
            _waveOut.Play();
        }

        public void Pause()
        {
            if (_waveOut?.PlaybackState == PlaybackState.Playing)
                _waveOut.Pause();
        }

        public void Resume()
        {
            if (_waveOut?.PlaybackState == PlaybackState.Paused)
                _waveOut.Play();
        }

        public void Seek(TimeSpan position)
        {
            if (_audioReader == null) return;
            if (position < TimeSpan.Zero) position = TimeSpan.Zero;
            if (position > _audioReader.TotalTime) position = _audioReader.TotalTime;
            _audioReader.CurrentTime = position;
        }

        public void SetVolume(float volume)
        {
            _volume = Math.Max(0f, Math.Min(1f, volume));
            if (_audioReader != null)
                _audioReader.Volume = _volume;
        }

        public void Stop()
        {
            if (_waveOut != null)
            {
                _waveOut.PlaybackStopped -= OnWaveOutPlaybackStopped;
                _waveOut.Stop();
                _waveOut.Dispose();
                _waveOut = null;
            }

            if (_audioReader != null)
            {
                _audioReader.Dispose();
                _audioReader = null;
            }

            CurrentFilePath = null;
        }

        private void OnWaveOutPlaybackStopped(object? sender, StoppedEventArgs e)
        {
            PlaybackStopped?.Invoke();
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
