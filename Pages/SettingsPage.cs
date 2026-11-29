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
        private static readonly string[] LanguageValues = { "System", "de", "en" };
        private readonly ThemedComboBox languageCombo;
        private string loadedLanguage = "System";
        private readonly ThemedCheckBox updateCheck;
        private readonly ThemedCheckBox withoutLogonCheck;
        private readonly ThemedComboBox authCombo;
        private readonly ThemedButton signInButton;
        private readonly Label signInLabel;
        private readonly Label secretLabel;
        private readonly Label clientIdLabel;
        private readonly ThemedTextBox clientIdBox;
        private readonly Label tenantLabel;
        private readonly ThemedTextBox tenantBox;
        private bool signingIn;
        private bool signInAborted;
        private CancellationTokenSource? signInCancel;
        private bool loadedWithoutLogon;
        private readonly Label statusLabel;
        private readonly ThemedButton saveButton;
        private readonly ThemedButton testConnectionButton;
        private readonly ThemedButton testMailButton;
        private string loadedSnapshot = string.Empty;
        private bool loaded;
        private bool busy;

        /// <summary>Die Einstellungen wurden gespeichert.</summary>
        public event EventHandler? Saved;

        /// <summary>Der Benutzer will DataSend neu starten, damit die gewählte Sprache gilt.</summary>
        public event EventHandler? RestartRequested;

        /// <summary>Der Benutzer will jetzt nach einer neueren Version sehen.</summary>
        public event EventHandler? UpdateCheckRequested;

        public SettingsPage() {
            Size = new Size(802, 633);
            Dock = DockStyle.Fill;
            Font = Ui.BaseFont;

            Ui.PageHeader(this, "Einstellungen", "Postausgangsserver, Absender und Verhalten – gelten für alle Aufträge.");

            var smtpCard = new CardPanel {
                Title = "Postausgangsserver (SMTP)",
                Location = new Point(4, 76),
                Size = new Size(799, 210),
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

            Ui.Label(smtpCard, "Anmeldung", 20, 82);
            authCombo = Ui.Combo(smtpCard, 130, 76, 290, "Benutzer und Passwort", "Microsoft 365 / Outlook.com (OAuth)", "Gmail / Google Workspace (OAuth)");
            signInButton = Ui.Button(smtpCard, "Anmelden …", 130);
            signInButton.Size = new Size(130, 28);
            signInButton.Location = new Point(440, 75);
            signInButton.Click += (s, e) => SignIn();
            signInLabel = Ui.Label(smtpCard, string.Empty, 580, 82, 202, subtle: true);

            Ui.Label(smtpCard, "Benutzer", 20, 114);
            userBox = Ui.TextBox(smtpCard, 130, 110, 290);
            secretLabel = Ui.Label(smtpCard, "Passwort", 440, 114);
            passwordBox = Ui.TextBox(smtpCard, 510, 110, 272);
            passwordBox.UseSystemPasswordChar = true;

            clientIdLabel = Ui.Label(smtpCard, "Client-ID", 20, 146);
            clientIdBox = Ui.TextBox(smtpCard, 130, 142, 290);
            tenantLabel = Ui.Label(smtpCard, "Mandant", 440, 146);
            tenantBox = Ui.TextBox(smtpCard, 510, 142, 272);
            tenantBox.PlaceholderText = "common";

            invalidCertificatesCheck = Ui.Check(smtpCard, "Auch ungültige Zertifikate annehmen (interne Server)", 130, 175);
            Ui.Label(smtpCard, "Zeitlimit", 510, 179);
            timeoutNumber = Ui.Number(smtpCard, 580, 175, 70, 5, 600, 60);
            Ui.Label(smtpCard, "Sekunden", 658, 179, subtle: true);
            authCombo.SelectedIndexChanged += (s, e) => UpdateAuthFields(suggestServer: true);
            Controls.Add(smtpCard);

            var senderCard = new CardPanel {
                Title = "Absender und Fehlermeldungen",
                Location = new Point(4, 292),
                Size = new Size(799, 112),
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
                Location = new Point(4, 410),
                Size = new Size(799, 146),
                Anchor = Ui.AnchorTop
            };
            Ui.Label(generalCard, "Design", 20, 50);
            themeCombo = Ui.Combo(generalCard, 130, 44, 160, "Wie Windows", "Hell", "Dunkel");
            verboseCheck = Ui.Check(generalCard, "Ausführliches Protokoll schreiben", 330, 47);
            updateCheck = Ui.Check(generalCard, "Nach Updates suchen", 600, 47);
            notifyCheck = Ui.Check(generalCard, "Meldung anzeigen, wenn ein automatischer Lauf scheitert", 130, 79);
            Ui.Label(generalCard, "Sprache", 560, 82);
            // Die Sprachen stehen in ihrer eigenen Sprache da, damit man sie in jeder Einstellung wiederfindet.
            languageCombo = Ui.Combo(generalCard, 630, 76, 152, "Wie Windows", "Deutsch", "English");
            withoutLogonCheck = Ui.Check(generalCard, "Aufträge auch ausführen, wenn niemand angemeldet ist (braucht das Windows-Kennwort)", 130, 111);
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
            var dataButton = Ui.Button(actions, "Datenordner", 124, ButtonKind.Secondary, IconKind.Folder);
            var backupButton = Ui.Button(actions, "Mehr …", 116);
            var backupMenu = new ContextMenuStrip();
            backupMenu.Items.Add(L.T("Sicherung erstellen …"), null, (s, e) => CreateBackup());
            backupMenu.Items.Add(L.T("Sicherung einspielen …"), null, (s, e) => RestoreBackup());
            backupMenu.Items.Add(new ToolStripSeparator());
            // Für den Fall, dass Aufgaben in der Aufgabenplanung fehlen oder noch auf einen alten Ort der Exe zeigen.
            backupMenu.Items.Add(L.T("Aufgaben neu eintragen"), null, (s, e) => ReapplyTasks());
            backupMenu.Items.Add(L.T("Nach Updates suchen"), null, (s, e) => UpdateCheckRequested?.Invoke(this, EventArgs.Empty));
            backupButton.Click += (s, e) => backupMenu.Show(backupButton, new Point(0, -backupMenu.Height));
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
            authCombo.SelectedIndex = (int)settings.SmtpAuth;
            // Das Feld rechts ist je nach Anmeldung das Passwort oder der Clientschlüssel.
            passwordBox.Text = SecureSettings.Decrypt(settings.SmtpAuth == SmtpAuthMode.Google ? settings.SmtpOAuthSecretEncrypted : settings.SmtpPasswordEncrypted);
            clientIdBox.Text = settings.SmtpOAuthClientId;
            tenantBox.Text = settings.SmtpOAuthTenant;
            updateCheck.Checked = settings.CheckForUpdates;
            withoutLogonCheck.Checked = settings.RunWithoutLogon;
            loadedWithoutLogon = settings.RunWithoutLogon;
            UpdateAuthFields(suggestServer: false);
            invalidCertificatesCheck.Checked = settings.AcceptInvalidCertificates;
            Ui.SetValue(timeoutNumber, settings.SmtpTimeoutSeconds);
            fromAddressBox.Text = settings.FromAddress;
            fromNameBox.Text = settings.FromName;
            errorAddressBox.Text = settings.ErrorNotifyAddress;
            themeCombo.SelectedIndex = Math.Max(0, Array.FindIndex(ThemeValues, v => v.Equals(settings.ThemeOverride, StringComparison.OrdinalIgnoreCase)));
            languageCombo.SelectedIndex = Math.Max(0, Array.FindIndex(LanguageValues, v => v.Equals(settings.Language, StringComparison.OrdinalIgnoreCase)));
            loadedLanguage = LanguageValues[languageCombo.SelectedIndex];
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
                SmtpAuth = (SmtpAuthMode)Math.Max(0, authCombo.SelectedIndex),
                SmtpOAuthClientId = clientIdBox.Text.Trim(),
                SmtpOAuthTenant = tenantBox.Text.Trim(),
                CheckForUpdates = updateCheck.Checked,
                RunWithoutLogon = withoutLogonCheck.Checked,
                SmtpTimeoutSeconds = (int)timeoutNumber.Value,
                AcceptInvalidCertificates = invalidCertificatesCheck.Checked,
                FromAddress = fromAddressBox.Text.Trim(),
                FromName = fromNameBox.Text.Trim(),
                ErrorNotifyAddress = errorAddressBox.Text.Trim(),
                ThemeOverride = ThemeValues[Math.Max(0, themeCombo.SelectedIndex)],
                Language = LanguageValues[Math.Max(0, languageCombo.SelectedIndex)],
                VerboseLogging = verboseCheck.Checked,
                NotifyOnError = notifyCheck.Checked
            };
        }

        // Mit verschlüsseltem Passwort – so, wie die Einstellungen gespeichert und zum Senden gebraucht werden.
        private AppSettings ReadSettingsWithPassword() {
            AppSettings settings = ReadSettings();
            AppSettings stored = AppSettingsStore.Load();
            // Das Feld rechts gehört je nach Anmeldung zu einem von zwei Werten; der andere bleibt, wie er gespeichert ist.
            if (settings.SmtpAuth == SmtpAuthMode.Google) {
                settings.SmtpOAuthSecretEncrypted = SecureSettings.Encrypt(passwordBox.Text);
                settings.SmtpPasswordEncrypted = stored.SmtpPasswordEncrypted;
            } else if (settings.SmtpAuth == SmtpAuthMode.Password) {
                settings.SmtpPasswordEncrypted = SecureSettings.Encrypt(passwordBox.Text);
                settings.SmtpOAuthSecretEncrypted = stored.SmtpOAuthSecretEncrypted;
            } else {
                settings.SmtpPasswordEncrypted = stored.SmtpPasswordEncrypted;
                settings.SmtpOAuthSecretEncrypted = stored.SmtpOAuthSecretEncrypted;
            }
            return settings;
        }

        // Zeigt je Anmeldeart nur die Felder, die dort etwas bedeuten.
        private void UpdateAuthFields(bool suggestServer) {
            var mode = (SmtpAuthMode)Math.Max(0, authCombo.SelectedIndex);
            bool oauth = mode != SmtpAuthMode.Password;
            signInButton.Visible = oauth;
            signInLabel.Visible = oauth;
            clientIdLabel.Visible = oauth;
            clientIdBox.Visible = oauth;
            tenantLabel.Visible = mode == SmtpAuthMode.Microsoft;
            tenantBox.Visible = mode == SmtpAuthMode.Microsoft;
            secretLabel.Visible = mode != SmtpAuthMode.Microsoft;
            passwordBox.Visible = mode != SmtpAuthMode.Microsoft;
            secretLabel.Text = mode == SmtpAuthMode.Google ? "Geheimnis" : "Passwort";
            clientIdLabel.Text = mode == SmtpAuthMode.Google ? "Client-ID" : "Anwendungs-ID";
            userBox.PlaceholderText = oauth ? "E-Mail-Adresse des Postfachs" : string.Empty;

            if (suggestServer && loaded) {
                // Das Passwortfeld wechselt seine Bedeutung; der alte Inhalt gehört nicht zur neuen.
                AppSettings stored = AppSettingsStore.Load();
                passwordBox.Text = mode == SmtpAuthMode.Google ? SecureSettings.Decrypt(stored.SmtpOAuthSecretEncrypted)
                    : mode == SmtpAuthMode.Password ? SecureSettings.Decrypt(stored.SmtpPasswordEncrypted) : string.Empty;
                if (oauth && (hostBox.Text.Trim().Length == 0 || hostBox.Text.Contains("office365", StringComparison.OrdinalIgnoreCase)
                              || hostBox.Text.Contains("gmail", StringComparison.OrdinalIgnoreCase))) {
                    hostBox.Text = mode == SmtpAuthMode.Microsoft ? "smtp.office365.com" : "smtp.gmail.com";
                    securityCombo.SelectedIndex = (int)SmtpSecurity.StartTls;
                    Ui.SetValue(portNumber, 587);
                }
            }
            UpdateSignInState();
        }

        private void UpdateSignInState() {
            bool signedIn = Services.Transfers.TokenStore.Has(AppSettings.SmtpTokenId);
            signInLabel.Text = signedIn ? "Angemeldet." : "Noch nicht angemeldet.";
            signInButton.Text = signedIn ? "Neu anmelden …" : "Anmelden …";
        }

        // Microsoft: Code von hier im Browser eingeben. Google: Der Browser kehrt von selbst zurück.
        private async void SignIn() {
            if (signingIn) {
                signInAborted = true;
                signInCancel?.Cancel();
                return;
            }
            AppSettings settings = ReadSettingsWithPassword();
            if (settings.SmtpOAuthClientId.Length == 0) {
                Reject(clientIdBox, settings.SmtpAuth == SmtpAuthMode.Google ? "Bitte zuerst die Client-ID eintragen." : "Bitte zuerst die Anwendungs-ID eintragen.");
                return;
            }

            signingIn = true;
            signInAborted = false;
            signInButton.Enabled = false;
            try {
                string refreshToken;
                using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3))) {
                    CancellationToken token = timeout.Token;
                    if (settings.SmtpAuth == SmtpAuthMode.Google) {
                        signInCancel = timeout;
                        signInButton.Text = "Abbrechen";
                        signInButton.Enabled = true;
                        signInLabel.Text = "Warte auf den Browser …";
                        try {
                            refreshToken = await Services.Transfers.GoogleAuth.SignInAsync(settings.SmtpOAuthClientId,
                                SecureSettings.Decrypt(settings.SmtpOAuthSecretEncrypted), OpenInBrowser, token, Services.Transfers.GoogleAuth.MailScope);
                        } finally {
                            signInCancel = null;
                        }
                    } else {
                        signInLabel.Text = "Wird vorbereitet …";
                        Services.Transfers.DeviceCodeInfo info = await Task.Run(() => Services.Transfers.MicrosoftAuth.StartDeviceCodeAsync(
                            settings.SmtpOAuthTenant, settings.SmtpOAuthClientId, Services.Transfers.MicrosoftAuth.MailScope, token));
                        try {
                            Clipboard.SetText(info.UserCode);
                        } catch (System.Runtime.InteropServices.ExternalException) {
                            // Die Zwischenablage ist gerade belegt; der Code steht auch im Dialog.
                        }
                        OpenInBrowser(info.VerificationUri);
                        DialogResult answer = AppDialog.Show(FindForm(),
                            "Im Browser hat sich die Microsoft-Anmeldung geöffnet. Dort diesen Code eingeben – er liegt schon in der Zwischenablage:\r\n\r\n" +
                            $"{info.UserCode}\r\n\r\nMit dem Postfach anmelden, über das gesendet wird, und danach hier auf OK klicken.",
                            "Anmeldung am Postausgang", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
                        if (answer != DialogResult.OK) {
                            return;
                        }
                        signInLabel.Text = "Warte auf den Browser …";
                        refreshToken = await Task.Run(() => Services.Transfers.MicrosoftAuth.WaitForSignInAsync(
                            settings.SmtpOAuthTenant, settings.SmtpOAuthClientId, info, token));
                    }
                }
                Services.Transfers.TokenStore.Set(AppSettings.SmtpTokenId, refreshToken);
            } catch (Exception ex) {
                Logger.Warn($"Anmeldung am Postausgang fehlgeschlagen: {ex.Message}", "SettingsPage");
                if (IsDisposed || (signInAborted && ex is OperationCanceledException)) {
                    return;
                }
                string reason = ex is OperationCanceledException ? "Die Anmeldung im Browser wurde nicht rechtzeitig abgeschlossen." : JobRunner.Describe(ex);
                AppDialog.Show(FindForm(), $"Die Anmeldung hat nicht geklappt:\r\n\r\n{reason}", "Einstellungen", MessageBoxButtons.OK, MessageBoxIcon.Error);
            } finally {
                signingIn = false;
                if (!IsDisposed) {
                    signInButton.Enabled = true;
                    UpdateSignInState();
                }
            }
        }

        // Die Adresse kommt teils vom Anmeldeserver; geöffnet wird nur, was wirklich eine Web-Adresse ist.
        private void OpenInBrowser(string url) {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) {
                return;
            }
            try {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            } catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException) {
                AppDialog.Show(FindForm(), $"Der Browser ließ sich nicht öffnen. Bitte diese Adresse von Hand aufrufen:\r\n\r\n{url}", "Einstellungen",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // --- Sicherung ---

        private void CreateBackup() {
            if (IsDirty && !Save()) {
                return;
            }
            string? passphrase = InputDialog.Ask(FindForm(), "Sicherung erstellen",
                "Die Sicherung enthält alle Aufträge, Einstellungen, Passwörter und Anmeldungen. Bitte ein Kennwort wählen, das sie schützt – " +
                "ohne dieses Kennwort lässt sie sich nicht wieder einspielen.", password: true);
            if (passphrase == null) {
                return;
            }
            string? repeated = InputDialog.Ask(FindForm(), "Sicherung erstellen", "Bitte das Kennwort wiederholen:", password: true);
            if (repeated == null) {
                return;
            }
            if (repeated != passphrase) {
                AppDialog.Show(FindForm(), "Die beiden Kennwörter stimmen nicht überein.", "Sicherung", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (var dialog = new SaveFileDialog {
                Title = L.T("Sicherung erstellen"),
                Filter = L.T("DataSend-Sicherung (*.dsbackup)|*.dsbackup"),
                FileName = $"DataSend-Sicherung-{DateTime.Now:yyyy-MM-dd}.dsbackup"
            }) {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK) {
                    return;
                }
                try {
                    BackupService.Create(dialog.FileName, passphrase);
                    statusLabel.Text = $"Sicherung erstellt: {dialog.FileName}";
                } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException) {
                    AppDialog.Show(FindForm(), $"Die Sicherung ist fehlgeschlagen: {ex.Message}", "Sicherung", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private async void RestoreBackup() {
            string file;
            using (var dialog = new OpenFileDialog {
                Title = L.T("Sicherung einspielen"),
                Filter = L.T("DataSend-Sicherung (*.dsbackup)|*.dsbackup|Alle Dateien (*.*)|*.*")
            }) {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK) {
                    return;
                }
                file = dialog.FileName;
            }
            DialogResult answer = AppDialog.Show(FindForm(),
                "Die Sicherung ersetzt die Einstellungen und die Anmeldungen dieses Kontos. Aufträge aus der Sicherung überschreiben " +
                "gleiche Aufträge; alle anderen bleiben.\r\n\r\nEinspielen?",
                "Sicherung einspielen", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) {
                return;
            }
            string? passphrase = InputDialog.Ask(FindForm(), "Sicherung einspielen", "Kennwort der Sicherung:", password: true);
            if (passphrase == null) {
                return;
            }

            try {
                statusLabel.Text = "Sicherung wird eingespielt …";
                int count = await Task.Run(() => BackupService.Restore(file, passphrase).Count);
                List<string> problems = await Task.Run(JobActivation.ReapplyAll);
                if (IsDisposed) {
                    return;
                }
                loaded = false;
                EnsureLoaded();
                Saved?.Invoke(this, EventArgs.Empty);
                statusLabel.Text = $"Sicherung eingespielt: {count} Aufträge.";
                string text = $"{count} Aufträge, die Einstellungen und die Anmeldungen sind eingespielt.";
                if (problems.Count > 0) {
                    text += "\r\n\r\nBeim Einrichten der Zeitpläne gab es Probleme:\r\n" + string.Join("\r\n", problems);
                }
                AppDialog.Show(FindForm(), text, "Sicherung", MessageBoxButtons.OK, problems.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException) {
                statusLabel.Text = "Fehlgeschlagen.";
                AppDialog.Show(FindForm(), ex.Message, "Sicherung", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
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
            // Die Oberfläche ist beim Start in einer Sprache aufgebaut worden; gewechselt wird beim nächsten.
            statusLabel.Text = settings.Language == loadedLanguage
                ? $"Gespeichert um {DateTime.Now:HH:mm:ss}."
                : $"Gespeichert um {DateTime.Now:HH:mm:ss}. Die Sprache wechselt beim nächsten Start.";
            bool languageChanged = settings.Language != loadedLanguage;
            loadedLanguage = settings.Language;
            Saved?.Invoke(this, EventArgs.Empty);
            if (languageChanged && AppDialog.Show(FindForm(), "Die Sprache wechselt beim nächsten Start. DataSend jetzt neu starten?", "Einstellungen",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) {
                RestartRequested?.Invoke(this, EventArgs.Empty);
            }

            if (settings.RunWithoutLogon != loadedWithoutLogon) {
                loadedWithoutLogon = settings.RunWithoutLogon;
                ApplyRunWithoutLogon(settings.RunWithoutLogon);
            }
            return true;
        }

        private async void ReapplyTasks() {
            if (busy) {
                return;
            }
            JobsPage.EnsureWindowsPassword(FindForm());
            statusLabel.Text = "Aufgaben werden neu eingetragen …";
            List<string> problems = await Task.Run(JobActivation.ReapplyAll);
            if (IsDisposed) {
                return;
            }
            if (problems.Count > 0) {
                statusLabel.Text = "Nicht alle Aufgaben ließen sich eintragen.";
                AppDialog.Show(FindForm(), "Beim Eintragen der Aufgaben gab es Probleme:\r\n\r\n" + string.Join("\r\n", problems), "Einstellungen",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            } else {
                statusLabel.Text = "Alle Aufgaben sind neu eingetragen und starten dieses Programm.";
            }
        }

        // Trägt alle Aufgaben neu ein: mit hinterlegtem Kennwort oder wieder für die Sitzung des Benutzers.
        private async void ApplyRunWithoutLogon(bool enabled) {
            if (enabled) {
                SchedulerService.WindowsPassword = null;
                JobsPage.EnsureWindowsPassword(FindForm());
                if (string.IsNullOrEmpty(SchedulerService.WindowsPassword)) {
                    statusLabel.Text = "Ohne Windows-Kennwort bleiben die Aufgaben, wie sie sind.";
                    return;
                }
            }
            statusLabel.Text = "Aufgaben werden neu eingetragen …";
            List<string> problems = await Task.Run(JobActivation.ReapplyAll);
            if (IsDisposed) {
                return;
            }
            if (problems.Count > 0) {
                statusLabel.Text = "Nicht alle Aufgaben ließen sich eintragen.";
                AppDialog.Show(FindForm(), "Beim Eintragen der Aufgaben gab es Probleme:\r\n\r\n" + string.Join("\r\n", problems), "Einstellungen",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            } else {
                statusLabel.Text = enabled ? "Die Aufträge laufen jetzt auch ohne Anmeldung." : "Die Aufträge laufen wieder nur, wenn Sie angemeldet sind.";
            }
        }

        private async void TestConnection() {
            if (busy || !Validate(forSending: true)) {
                return;
            }
            AppSettings settings = ReadSettingsWithPassword();
            await RunTestAsync("Verbindung wird geprüft …",
                token => SmtpMailTransport.TestConnectionAsync(settings, token),
                $"Verbindung zu {settings.SmtpHost}:{settings.SmtpPort} steht"
                + (settings.SmtpUser.Length > 0 || settings.SmtpAuth != SmtpAuthMode.Password ? ", Anmeldung erfolgreich." : "."));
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
                Subject = L.T("DataSend – Testmail"),
                Body = L.T($"Diese Testmail wurde am {DateTime.Now:dd.MM.yyyy} um {DateTime.Now:HH:mm} von {Environment.MachineName} gesendet.\r\n\r\n" +
                           "Der Postausgangsserver ist richtig eingerichtet.")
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
