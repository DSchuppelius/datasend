namespace DataSend.UI {
    /// <summary>Fragt eine einzelne Zeile Text ab, im App-Design.</summary>
    internal sealed class InputDialog : FuturisticForm {
        private readonly ThemedTextBox inputBox;

        private InputDialog(string title, string prompt, bool password) {
            // Vor dem Aufbau übersetzen: Die Höhe des Fensters richtet sich nach dem Text.
            title = Services.L.T(title);
            prompt = Services.L.T(prompt);
            Text = title;
            CaptionSubtitle = title;
            EnableMinimizeButton = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Font = Dpi.Font("Segoe UI", 9.75f);
            AutoScaleMode = AutoScaleMode.None;

            const int width = 500;
            const int gutter = 24;
            int textWidth = width - 2 * gutter;
            // Gemessen wird in Bildschirmpixeln; das Fenster wird aber im Entwurfsmaß aufgebaut und erst beim Laden vergrößert.
            int promptHeight = Dpi.Unscale(TextRenderer.MeasureText(prompt, Font, new Size(Dpi.S(textWidth), 0),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl).Height) + 4;

            Controls.Add(new Label {
                AutoSize = false,
                UseMnemonic = false,
                Text = prompt,
                Tag = "subtle",
                Location = new Point(gutter, gutter - 4),
                Size = new Size(textWidth, promptHeight)
            });

            inputBox = new ThemedTextBox { Location = new Point(gutter, gutter + promptHeight + 6), Size = new Size(textWidth, 25) };
            inputBox.UseSystemPasswordChar = password;
            Controls.Add(inputBox);

            var okButton = new ThemedButton {
                Text = "OK",
                Kind = ButtonKind.Primary,
                DialogResult = DialogResult.OK,
                Location = new Point(width - gutter - 230, inputBox.Bottom + 22),
                Size = new Size(110, 32)
            };
            var cancelButton = new ThemedButton {
                Text = Services.L.T("Abbrechen"),
                DialogResult = DialogResult.Cancel,
                Location = new Point(width - gutter - 110, inputBox.Bottom + 22),
                Size = new Size(110, 32)
            };
            Controls.Add(okButton);
            Controls.Add(cancelButton);
            AcceptButton = okButton;
            CancelButton = cancelButton;
            ClientSize = new Size(width, okButton.Bottom + gutter - 4);
            Shown += (s, e) => inputBox.Focus();
        }

        /// <returns>Die Eingabe ohne Leerraum am Rand; <c>null</c> bei Abbruch oder leerer Eingabe.</returns>
        /// <param name="password">Eingabe verdeckt anzeigen; sie wird dann auch nicht um Leerzeichen gekürzt.</param>
        public static string? Ask(IWin32Window? owner, string title, string prompt, bool password = false) {
            using (var dialog = new InputDialog(title, prompt, password)) {
                if (owner is Form form) {
                    dialog.TopMost = form.TopMost;
                }
                if (dialog.ShowDialog(owner) != DialogResult.OK) {
                    return null;
                }
                string value = password ? dialog.inputBox.Text : dialog.inputBox.Text.Trim();
                return value.Length > 0 ? value : null;
            }
        }
    }
}
