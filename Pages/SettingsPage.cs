using System.Diagnostics;
using System.Text.Json;
using DataSend.Services;
using DataSend.UI;

namespace DataSend.Pages {
    /// <summary>Einstellungen für alle Aufträge: Postausgangsserver, Absender, Verhalten.</summary>
    internal sealed class SettingsPage : PagePanel {
        private static readonly string[] ThemeValues = { "System", "Light", "Dark" };

        private readonly ThemedTextBox hostBox;
        private readonly ThemedNumericUpDown portNumber;
        private readonly ThemedComboBox securityCombo;
        private readonly ThemedTextBox userBox;
        private readonly ThemedTextBox passwordBox;
        private readonly ThemedCheckBox invalidCertificatesCheck;
        private readonly ThemedNumericUpDown timeoutNumber;
        private readonly ThemedTextBox fromAddressBox;
        private readonly ThemedTextBox fromNameBox;
        private readonly ThemedTextBox errorAddressBox;
        private readonly ThemedComboBox themeCombo;
        private readonly ThemedCheckBox verboseCheck;
        private readonly ThemedCheckBox notifyCheck;
        private readonly Label statusLabel;
        private readonly ThemedButton saveButton;
        private readonly ThemedButton testConnectionButton;
        private readonly ThemedButton testMailButton;
        private string loadedSnapshot = string.Empty;
        private bool loaded;
        private bool busy;

        /// <summary>Die Einstellungen wurden gespeichert.</summary>
        public event EventHandler? Saved;

        public SettingsPage() {
            Size = new Size(802, 633);
            Dock = DockStyle.Fill;
            Font = Ui.BaseFont;

            Ui.PageHeader(this, "Einstellungen", "Postausgangsserver, Absender und Verhalten – gelten für alle Aufträge.");

            var smtpCard = new CardPanel {
                Title = "Postausgangsserver (SMTP)",
                Location = new Point(4, 76),
                Size = new Size(799, 150),
                Anchor = Ui.AnchorTop
            };
            Ui.Label(smtpCard, "Server", 20, 50);
            hostBox = Ui.TextBox(smtpCard, 130, 46, 290);
            hostBox.PlaceholderText = "z. B. smtp.example.org";
            Ui.Label(smtpCard, "Port", 440, 50);
            portNumber = Ui.Number(smtpCard, 480, 46, 70, 1, 65535, 587);
            Ui.Label(smtpCard, "Sicherheit", 570, 50);
            securityCombo = Ui.Combo(smtpCard, 640, 44, 142, "Automatisch", "STARTTLS", "SSL/TLS", "Keine");
            securityCombo.SelectedIndexChanged += (s, e) => SuggestPort();

            Ui.Label(smtpCard, "Benutzer", 20, 82);
            userBox = Ui.TextBox(smtpCard, 130, 78, 290);
            Ui.Label(smtpCard, "Passwort", 440, 82);
            passwordBox = Ui.TextBox(smtpCard, 510, 78, 272);
            passwordBox.UseSystemPasswordChar = true;

            invalidCertificatesCheck = Ui.Check(smtpCard, "Auch ungültige Zertifikate annehmen (interne Server)", 130, 111);
            Ui.Label(smtpCard, "Zeitlimit", 510, 115);
            timeoutNumber = Ui.Number(smtpCard, 580, 111, 70, 5, 600, 60);
            Ui.Label(smtpCard, "Sekunden", 658, 115, subtle: true);
            Controls.Add(smtpCard);

            var senderCard = new CardPanel {
                Title = "Absender und Fehlermeldungen",
                Location = new Point(4, 234),
                Size = new Size(799, 116),
                Anchor = Ui.AnchorTop
            };
            Ui.Label(senderCard, "Adresse", 20, 50);
            fromAddressBox = Ui.TextBox(senderCard, 130, 46, 290);
            Ui.Label(senderCard, "Name", 440, 50);
            fromNameBox = Ui.TextBox(senderCard, 510, 46, 272);
            Ui.Label(senderCard, "Fehlermail an", 20, 82);
            errorAddressBox = Ui.TextBox(senderCard, 130, 78, 290);
            Ui.Label(senderCard, "bekommt eine E-Mail, wenn ein Auftrag scheitert", 440, 82, subtle: true);
            Controls.Add(senderCard);

            var generalCard = new CardPanel {
                Title = "Allgemein",
                Location = new Point(4, 358),
                Size = new Size(799, 116),
                Anchor = Ui.AnchorTop
            };
            Ui.Label(generalCard, "Design", 20, 50);
            themeCombo = Ui.Combo(generalCard, 130, 44, 160, "Wie Windows", "Hell", "Dunkel");
            verboseCheck = Ui.Check(generalCard, "Ausführliches Protokoll schreiben", 330, 47);
            notifyCheck = Ui.Check(generalCard, "Meldung anzeigen, wenn ein automatischer Lauf scheitert", 130, 79);
            Controls.Add(generalCard);

            statusLabel = Ui.Label(this, string.Empty, 24, 566, 763, subtle: true);
            statusLabel.Anchor = Ui.AnchorBottom;

            var actions = new FlowLayoutPanel {
                Location = new Point(24, 594),
                Size = new Size(763, 34),
                Anchor = Ui.AnchorBottom,
                WrapContents = false,
                Margin = Padding.Empty
            };
            saveButton = Ui.Button(actions, "Speichern", 120, ButtonKind.Primary);
            testConnectionButton = Ui.Button(actions, "Verbindung testen", 150);
            testMailButton = Ui.Button(actions, "Testmail senden", 140, ButtonKind.Secondary, IconKind.Send);
            var dataButton = Ui.Button(actions, "Datenordner öffnen", 160, ButtonKind.Secondary, IconKind.Folder);
            saveButton.Click += (s, e) => Save();
            testConnectionButton.Click += (s, e) => TestConnection();
            testMailButton.Click += (s, e) => SendTestMail();
            dataButton.Click += (s, e) => OpenDataFolder();
            Controls.Add(actions);
        }

        /// <summary>Lädt die gespeicherten Werte, sofern die Seite keine ungespeicherten Änderungen hält.</summary>
        public void EnsureLoaded() {
            if (loaded && IsDirty) {
                return;
            }

            AppSettings settings = AppSettingsStore.Load();
            hostBox.Text = settings.SmtpHost;
            securityCombo.SelectedIndex = (int)settings.SmtpSecurity;
            Ui.SetValue(portNumber, settings.SmtpPort);
            userBox.Text = settings.SmtpUser;
            passwordBox.Text = SecureSettings.Decrypt(settings.SmtpPasswordEncrypted);
            invalidCertificatesCheck.Checked = settings.AcceptInvalidCertificates;
            Ui.SetValue(timeoutNumber, settings.SmtpTimeoutSeconds);
            fromAddressBox.Text = settings.FromAddress;
            fromNameBox.Text = settings.FromName;
            errorAddressBox.Text = settings.ErrorNotifyAddress;
            themeCombo.SelectedIndex = Math.Max(0, Array.FindIndex(ThemeValues, v => v.Equals(settings.ThemeOverride, StringComparison.OrdinalIgnoreCase)));
            verboseCheck.Checked = settings.VerboseLogging;
            notifyCheck.Checked = settings.NotifyOnError;

            loaded = true;
            loadedSnapshot = Snapshot();
            statusLabel.Text = string.Empty;
        }

        /// <summary>Fragt bei ungespeicherten Änderungen nach; false = auf der Seite bleiben.</summary>
        public bool ConfirmLeave() {
            if (!loaded || !IsDirty) {
                return true;
            }
            DialogResult answer = AppDialog.Show(FindForm(), "Die Einstellungen wurden geändert. Speichern?", "Einstellungen",
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Cancel) {
                return false;
            }
            if (answer == DialogResult.Yes) {
                return Save();
            }
            loaded = false;
            return true;
        }

        private bool IsDirty {
            get { return Snapshot() != loadedSnapshot; }
        }

        // Das Passwort steht im Vergleichswert im Klartext, aber nur im Speicher.
        private string Snapshot() {
            return JsonSerializer.Serialize(ReadSettings()) + "\n" + passwordBox.Text;
        }

        private AppSettings ReadSettings() {
            return new AppSettings {
                SmtpHost = hostBox.Text.Trim(),
                SmtpPort = (int)portNumber.Value,
                SmtpSecurity = (SmtpSecurity)Math.Max(0, securityCombo.SelectedIndex),
                SmtpUser = userBox.Text.Trim(),
                SmtpTimeoutSeconds = (int)timeoutNumber.Value,
                AcceptInvalidCertificates = invalidCertificatesCheck.Checked,
                FromAddress = fromAddressBox.Text.Trim(),
                FromName = fromNameBox.Text.Trim(),
                ErrorNotifyAddress = errorAddressBox.Text.Trim(),
                ThemeOverride = ThemeValues[Math.Max(0, themeCombo.SelectedIndex)],
                VerboseLogging = verboseCheck.Checked,
                NotifyOnError = notifyCheck.Checked
            };
        }

        // Mit verschlüsseltem Passwort – so, wie die Einstellungen gespeichert und zum Senden gebraucht werden.
        private AppSettings ReadSettingsWithPassword() {
            AppSettings settings = ReadSettings();
            settings.SmtpPasswordEncrypted = SecureSettings.Encrypt(passwordBox.Text);
            return settings;
        }

        // Wer die Verschlüsselung umstellt, will fast immer auch den dazu üblichen Port.
        private void SuggestPort() {
            if (!loaded) {
                return;
            }
            int port = (int)portNumber.Value;
            if (port != 25 && port != 465 && port != 587) {
                return;
            }
            switch ((SmtpSecurity)securityCombo.SelectedIndex) {
                case SmtpSecurity.Ssl: portNumber.Value = 465; break;
                case SmtpSecurity.StartTls: portNumber.Value = 587; break;
                case SmtpSecurity.None: portNumber.Value = 25; break;
            }
        }

        private bool Validate(bool forSending) {
            if (fromAddressBox.Text.Trim().Length > 0 && !MailAddresses.IsValid(fromAddressBox.Text.Trim())) {
                return Reject(fromAddressBox, "Die Absenderadresse ist keine gültige E-Mail-Adresse.");
            }
            if (errorAddressBox.Text.Trim().Length > 0 && !MailAddresses.IsValid(errorAddressBox.Text.Trim())) {
                return Reject(errorAddressBox, "Die Adresse für Fehlermails ist keine gültige E-Mail-Adresse.");
            }
            if (forSending && hostBox.Text.Trim().Length == 0) {
                return Reject(hostBox, "Bitte zuerst den Server eintragen.");
            }
            return true;
        }

        private bool Reject(Control field, string message) {
            AppDialog.Show(FindForm(), message, "Einstellungen", MessageBoxButtons.OK, MessageBoxIcon.Information);
            field.Focus();
            return false;
        }

        private bool Save() {
            if (!Validate(forSending: false)) {
                return false;
            }
            AppSettings settings = ReadSettingsWithPassword();
            if (!AppSettingsStore.Save(settings)) {
                AppDialog.Show(FindForm(), "Die Einstellungen konnten nicht gespeichert werden. Näheres steht im Protokoll.", "Einstellungen",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }

            Logger.MinimumLevel = settings.VerboseLogging ? LogLevel.Info : LogLevel.Warn;
            loadedSnapshot = Snapshot();
            statusLabel.Text = $"Gespeichert um {DateTime.Now:HH:mm:ss}.";
            Saved?.Invoke(this, EventArgs.Empty);
            return true;
        }

        private async void TestConnection() {
            if (busy || !Validate(forSending: true)) {
                return;
            }
            AppSettings settings = ReadSettingsWithPassword();
            await RunTestAsync("Verbindung wird geprüft …",
                token => SmtpMailTransport.TestConnectionAsync(settings, token),
                $"Verbindung zu {settings.SmtpHost}:{settings.SmtpPort} steht" + (settings.SmtpUser.Length > 0 ? ", Anmeldung erfolgreich." : "."));
        }

        private async void SendTestMail() {
            if (busy || !Validate(forSending: true)) {
                return;
            }
            AppSettings settings = ReadSettingsWithPassword();
            if (!MailAddresses.IsValid(settings.FromAddress)) {
                Reject(fromAddressBox, "Für die Testmail wird eine Absenderadresse gebraucht; sie geht an diese Adresse.");
                return;
            }

            var mail = new OutgoingMail {
                FromAddress = settings.FromAddress,
                FromName = settings.FromName,
                To = new List<string> { settings.FromAddress },
                Subject = "DataSend – Testmail",
                Body = $"Diese Testmail wurde am {DateTime.Now:dd.MM.yyyy} um {DateTime.Now:HH:mm} von {Environment.MachineName} gesendet.\r\n\r\n" +
                       "Der Postausgangsserver ist richtig eingerichtet."
            };
            await RunTestAsync("Testmail wird gesendet …",
                token => new SmtpMailTransport().SendAsync(mail, settings, token),
                $"Testmail an {settings.FromAddress} gesendet.");
        }

        private async Task RunTestAsync(string progressText, Func<CancellationToken, Task> action, string successText) {
            busy = true;
            testConnectionButton.Enabled = false;
            testMailButton.Enabled = false;
            statusLabel.Text = progressText;
            try {
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds((int)timeoutNumber.Value + 5))) {
                    CancellationToken token = timeout.Token;
                    await Task.Run(() => action(token));
                }
                statusLabel.Text = successText;
                AppDialog.Show(FindForm(), successText, "Einstellungen", MessageBoxButtons.OK, MessageBoxIcon.Information);
            } catch (Exception ex) {
                Logger.Warn($"SMTP-Test fehlgeschlagen: {ex.Message}", "SettingsPage");
                statusLabel.Text = "Fehlgeschlagen.";
                string reason = ex is OperationCanceledException ? "Zeitlimit überschritten – der Server antwortet nicht." : JobRunner.Describe(ex);
                AppDialog.Show(FindForm(), $"Das hat nicht geklappt:\r\n\r\n{reason}", "Einstellungen", MessageBoxButtons.OK, MessageBoxIcon.Error);
            } finally {
                busy = false;
                if (!IsDisposed) {
                    testConnectionButton.Enabled = true;
                    testMailButton.Enabled = true;
                }
            }
        }

        private void OpenDataFolder() {
            try {
                Directory.CreateDirectory(AppPaths.DataDirectory);
                Process.Start(new ProcessStartInfo(AppPaths.DataDirectory) { UseShellExecute = true })?.Dispose();
            } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.ComponentModel.Win32Exception) {
                AppDialog.Show(FindForm(), $"Der Datenordner lässt sich nicht öffnen: {ex.Message}", "Einstellungen",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
