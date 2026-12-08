using System;

namespace Diktofon.Models
{
    public class RecordingItem
    {
        public string FileName { get; set; } = string.Empty;
        public string FullPath { get; set; } = string.Empty;
        public string Format { get; set; } = string.Empty;
        public string DurationText { get; set; } = "--:--";
        public string SizeText { get; set; } = string.Empty;
        public string CreatedAtText { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
    }
}
