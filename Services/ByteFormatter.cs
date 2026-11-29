using System.Globalization;

namespace DataSend.Services {
    /// <summary>Formatiert Byte-Anzahlen in lesbare Einheiten (B, KB, MB, GB, TB).</summary>
    public static class ByteFormatter {
        private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB" };

        public static string Format(long bytes) {
            if (bytes <= 0) {
                return "0 B";
            }

            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < Units.Length - 1) {
                value /= 1024;
                unit++;
            }
            return unit == 0
                ? $"{bytes} B"
                : string.Format(CultureInfo.CurrentCulture, "{0:0.##} {1}", value, Units[unit]);
        }
    }
}
