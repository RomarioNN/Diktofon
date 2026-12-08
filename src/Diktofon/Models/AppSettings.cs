using System;
using System.IO;
using System.Xml.Serialization;

namespace Diktofon.Models
{
    public enum AudioFormat
    {
        MP3,
        WAV,
        M4A,
        WMA
    }

    public class AppSettings
    {
        public string DeviceName { get; set; } = string.Empty;
        public string OutputFolder { get; set; } = GetDefaultFolder();
        public AudioFormat Format { get; set; } = AudioFormat.MP3;
        public int BitrateKbps { get; set; } = 192;
        public int SampleRate { get; set; } = 44100;
        public int Channels { get; set; } = 1;
        public float PlaybackVolume { get; set; } = 0.85f;

        private static string SettingsPath =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Diktofon",
                "settings.xml");

        public static string GetDefaultFolder()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "Диктофон");
        }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    var serializer = new XmlSerializer(typeof(AppSettings));
                    using var stream = File.OpenRead(SettingsPath);
                    if (serializer.Deserialize(stream) is AppSettings loaded)
                    {
                        if (string.IsNullOrWhiteSpace(loaded.OutputFolder))
                            loaded.OutputFolder = GetDefaultFolder();
                        return loaded;
                    }
                }
            }
            catch
            {
                // Возврат к настройкам по умолчанию при повреждении файла
            }

            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                var dir = Path.GetDirectoryName(SettingsPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                var serializer = new XmlSerializer(typeof(AppSettings));
                using var stream = File.Create(SettingsPath);
                serializer.Serialize(stream, this);
            }
            catch
            {
                // Игнорируем ошибки записи настроек при закрытии
            }
        }
    }
}
