using System.Globalization;
using System.Runtime.InteropServices;

namespace DataSend.UI {
    /// <summary>
    /// Skalierung der Oberfläche. Die Fenster sind in Pixeln für 100 % entworfen; auf einem
    /// Bildschirm mit 150 % oder 200 % werden sie beim Laden einmal im Ganzen vergrößert, statt
    /// dass Windows ein kleines Bild unscharf hochrechnet. Alles, was danach noch in Pixeln
    /// rechnet – vor allem die Zeichenroutinen –, nimmt seine Maße durch <see cref="S(int)"/>.
    /// </summary>
    internal static class Dpi {
        /// <summary>
        /// Zum Ausprobieren ohne passenden Bildschirm: erzwingt einen Faktor, z. B. 1.5. Die
        /// Schriften wachsen dann mit, wie sie es auf einem echten Bildschirm von selbst täten.
        /// </summary>
        public const string ScaleVariable = "DATASEND_UI_SCALE";

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        /// <summary>1.0 bei 100 %, 1.5 bei 150 % …</summary>
        public static float Factor { get; }

        /// <summary>Nur beim erzwungenen Faktor größer als 1: So viel müssen die Schriften von Hand wachsen.</summary>
        public static float FontBoost { get; } = 1f;

        static Dpi() {
            float system = 1f;
            try {
                // In einem Prozess, der sich nicht als DPI-fähig erklärt hat (Tests), sind das immer 96.
                system = Math.Max(96u, GetDpiForSystem()) / 96f;
            } catch (EntryPointNotFoundException) {
                // Vor Windows 10 1607: unskaliert.
            }
            Factor = system;

            string? forced = Environment.GetEnvironmentVariable(ScaleVariable);
            if (float.TryParse(forced, NumberStyles.Float, CultureInfo.InvariantCulture, out float wanted) && wanted >= 1f && wanted <= 4f) {
                Factor = wanted;
                FontBoost = wanted / system;
            }
        }

        public static bool IsScaled {
            get { return Factor != 1f; }
        }

        public static int S(int pixels) {
            return (int)Math.Round(pixels * Factor);
        }

        public static float S(float pixels) {
            return pixels * Factor;
        }

        public static Size S(Size size) {
            return new Size(S(size.Width), S(size.Height));
        }

        /// <summary>
        /// Zurück auf die Maße des Entwurfs – für Werte, die schon in Bildschirmpixeln vorliegen
        /// (gemessener Text, Größe der Arbeitsfläche) und in ein Fenster eingehen, das erst noch
        /// vergrößert wird.
        /// </summary>
        public static int Unscale(int pixels) {
            return (int)Math.Ceiling(pixels / Factor);
        }

        /// <summary>Schrift in Punkt; Windows rechnet sie selbst auf den Bildschirm um.</summary>
        public static Font Font(string family, float points, FontStyle style = FontStyle.Regular) {
            return new Font(family, points * FontBoost, style);
        }
    }
}
