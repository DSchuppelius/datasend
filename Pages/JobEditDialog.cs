using System.Text;
using DataSend.Models;
using DataSend.Services;
using DataSend.Services.Transfers;
using DataSend.UI;

namespace DataSend.Pages {
    /// <summary>
    /// Dialog zum Anlegen und Bearbeiten eines Auftrags. Die Eingaben landen erst beim Speichern
    /// im übergebenen Auftrag.
    /// </summary>
    internal sealed class JobEditDialog : FuturisticForm {
        private const int LabelLeft = 0;
        private const int FieldLeft = 150;
        private const int TabWidth = 712;

        private readonly SendJob job;
        private readonly List<ThemedButton> tabButtons = new List<ThemedButton>();
        private readonly List<Panel> tabPanels = new List<Panel>();

        private ThemedTextBox nameBox = null!;
        private ThemedCheckBox enabledCheck = null!;

        // Dateien
        private ThemedTextBox sourcesBox = null!;
        private ThemedCheckBox subfoldersCheck = null!;
        private ThemedCheckBox skipLockedCheck = null!;
        private ThemedTextBox excludeBox = null!;
        private ThemedTextBox nameRegexBox = null!;
        private ThemedTextBox excludeRegexBox = null!;
        private ThemedComboBox selectionCombo = null!;
        private ThemedNumericUpDown newestNumber = null!;
        private ThemedNumericUpDown minAgeNumber = null!;
        private ThemedNumericUpDown maxAgeNumber = null!;
        private ThemedNumericUpDown maxFileSizeNumber = null!;
        private ThemedComboBox emptyCombo = null!;

        // Ziel
        private ThemedComboBox targetCombo = null!;
        private Label targetMailHint = null!;
        private Label hostLabel = null!;
        private ThemedTextBox hostBox = null!;
        private Label portLabel = null!;
        private ThemedNumericUpDown portNumber = null!;
        private ThemedComboBox ftpSecurityCombo = null!;
        private Label userLabel = null!;
        private ThemedTextBox userBox = null!;
        private Label passwordLabel = null!;
        private ThemedTextBox passwordBox = null!;
        private Label pathLabel = null!;
        private ThemedTextBox pathBox = null!;
        private ThemedButton pathBrowseButton = null!;
        private Label keyLabel = null!;
        private ThemedTextBox keyBox = null!;
        private ThemedButton keyBrowseButton = null!;
        private Label methodLabel = null!;
        private ThemedComboBox methodCombo = null!;
        private Label fieldLabel = null!;
        private ThemedTextBox fieldBox = null!;
        private ThemedCheckBox passiveCheck = null!;
        private Label fingerprintLabel = null!;
        private ThemedTextBox fingerprintBox = null!;
        private Label headersLabel = null!;
        private ThemedTextBox headersBox = null!;
        private Panel targetSeparator = null!;
        private Label existsLabel = null!;
        private ThemedComboBox existsCombo = null!;
        private ThemedCheckBox keepStructureCheck = null!;
        private ThemedCheckBox tempNameCheck = null!;
        private ThemedCheckBox targetCertificatesCheck = null!;
        private ThemedCheckBox notifyByMailCheck = null!;
        private ThemedButton testTargetButton = null!;
        private Label testTargetLabel = null!;
        private bool testingTarget;
        private Label containerLabel = null!;
        private ThemedTextBox containerBox = null!;
        private Label regionLabel = null!;
        private ThemedTextBox regionBox = null!;
        private Label endpointLabel = null!;
        private ThemedTextBox endpointBox = null!;
        private ThemedButton signInButton = null!;
        private Label signInLabel = null!;
        private Label cloudHintLabel = null!;
        private string tokenId = string.Empty;
        // Mehrere Ziele: Die Felder im Reiter zeigen immer eines; die übrigen warten hier.
        private readonly List<TransferTarget> targets = new List<TransferTarget>();
        private int currentTarget;
        private bool switchingTarget;
        private ThemedComboBox targetIndexCombo = null!;
        private ThemedButton removeTargetButton = null!;
        private ThemedComboBox verifyCombo = null!;
        private ThemedNumericUpDown rateNumber = null!;
        private ThemedNumericUpDown retentionNumber = null!;
        private ThemedCheckBox detectByContentCheck = null!;

        // Erweitert
        private ThemedTextBox namePatternBox = null!;
        private ThemedTextBox zipPasswordBox = null!;
        private ThemedTextBox pgpKeyBox = null!;
        private ThemedTextBox preCommandBox = null!;
        private ThemedTextBox postCommandBox = null!;
        private ThemedNumericUpDown commandTimeoutNumber = null!;

        private bool signingIn;
        private bool signInAbortedByUser;
        private CancellationTokenSource? signInCancel;

        // E-Mail
        private ThemedTextBox toBox = null!;
        private ThemedTextBox ccBox = null!;
        private ThemedTextBox bccBox = null!;
        private ThemedTextBox replyToBox = null!;
        private ThemedComboBox priorityCombo = null!;
        private ThemedTextBox subjectBox = null!;
        private ThemedTextBox bodyBox = null!;
        private ThemedCheckBox htmlCheck = null!;
        private ThemedCheckBox receiptCheck = null!;
        private ThemedTextBox fromAddressBox = null!;
        private ThemedTextBox fromNameBox = null!;
        private ThemedCheckBox zipCheck = null!;
        private ThemedTextBox zipNameBox = null!;
        private ThemedNumericUpDown maxTotalNumber = null!;
        private ThemedCheckBox splitCheck = null!;

        // Zeitplan
        private ThemedComboBox scheduleCombo = null!;
        private Label timeLabel = null!;
        private ThemedTimePicker timePicker = null!;
        private readonly Dictionary<ScheduleKind, Panel> schedulePanels = new Dictionary<ScheduleKind, Panel>();
        private ThemedNumericUpDown onceDay = null!;
        private ThemedNumericUpDown onceMonth = null!;
        private ThemedNumericUpDown onceYear = null!;
        private ThemedNumericUpDown intervalNumber = null!;
        private readonly Dictionary<DayOfWeek, ThemedCheckBox> weekdayChecks = new Dictionary<DayOfWeek, ThemedCheckBox>();
        private ThemedTextBox monthDaysBox = null!;
        private ThemedCheckBox lastDayCheck = null!;
        private ThemedComboBox weekOfMonthCombo = null!;
        private ThemedComboBox weekdayCombo = null!;
        private ThemedNumericUpDown watchDelayNumber = null!;
        private ThemedCheckBox watchSkipExistingCheck = null!;
        private Label nextRunLabel = null!;
        private Label scheduleHintLabel = null!;

        // Nachbereitung
        private ThemedComboBox afterSendCombo = null!;
        private ThemedTextBox archiveBox = null!;
        private ThemedButton archiveBrowseButton = null!;
        private ThemedCheckBox archiveDatedCheck = null!;
        private ThemedNumericUpDown retryNumber = null!;
        private ThemedNumericUpDown retryDelayNumber = null!;

        public JobEditDialog(SendJob job, bool isNew) {
            this.job = job;
            Text = isNew ? "Neuer Auftrag" : "Auftrag bearbeiten";
            CaptionSubtitle = Text;
            EnableMinimizeButton = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Font = Ui.BaseFont;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(760, 600);

            var heading = Ui.Label(this, Text, 24, 16, 712);
            heading.Font = Ui.PageTitleFont;
            heading.Height = 28;

            Ui.Label(this, "Name", 24, 60);
            nameBox = Ui.TextBox(this, 24 + FieldLeft, 56, 440);
            enabledCheck = Ui.Check(this, "Aktiv", 640, 57);

            AddTab("Dateien", BuildFilesTab());
            AddTab("Ziel", BuildTargetTab());
            AddTab("E-Mail", BuildMailTab());
            AddTab("Zeitplan", BuildScheduleTab());
            AddTab("Nachbereitung", BuildAfterTab());
            AddTab("Erweitert", BuildAdvancedTab());
            Controls.Add(new Panel { Location = new Point(24, 131), Size = new Size(TabWidth, 1), Tag = "separator" });

            var saveButton = Ui.Button(this, "Speichern", 110, ButtonKind.Primary);
            saveButton.Location = new Point(506, 552);
            saveButton.Click += (s, e) => Save();

            var cancelButton = Ui.Button(this, "Abbrechen", 110);
            cancelButton.Location = new Point(626, 552);
            cancelButton.DialogResult = DialogResult.Cancel;
            CancelButton = cancelButton;

            LoadJob();
            ShowTab(0);
        }

        private void AddTab(string title, Panel panel) {
            int index = tabButtons.Count;
            var button = Ui.Button(this, title, 113);
            button.Size = new Size(113, 30);
            button.Location = new Point(24 + index * 119, 96);
            button.Click += (s, e) => ShowTab(index);
            tabButtons.Add(button);

            panel.Location = new Point(24, 144);
            panel.Size = new Size(TabWidth, 396);
            panel.Visible = false;
            Controls.Add(panel);
            tabPanels.Add(panel);
        }

        private void ShowTab(int index) {
            for (int i = 0; i < tabPanels.Count; i++) {
                tabPanels[i].Visible = i == index;
                tabButtons[i].Kind = i == index ? ButtonKind.Primary : ButtonKind.Secondary;
            }
        }

        private Panel BuildFilesTab() {
            var tab = new Panel();
            Ui.Label(tab, @"Quellen – je Zeile eine Datei, ein Ordner oder ein Muster wie C:\Berichte\*.pdf", LabelLeft, 0, TabWidth, subtle: true);
            sourcesBox = Ui.MultiLine(tab, 0, 22, 590, 66);
            sourcesBox.Font = AppTheme.MonoFont;

            var fileButton = Ui.Button(tab, "Datei …", 110);
            fileButton.Location = new Point(602, 22);
            fileButton.Click += (s, e) => AddFiles();
            var folderButton = Ui.Button(tab, "Ordner …", 110, ButtonKind.Secondary, IconKind.Folder);
            folderButton.Location = new Point(602, 58);
            folderButton.Click += (s, e) => AddFolder();

            subfoldersCheck = Ui.Check(tab, "Unterordner einbeziehen", 0, 96);
            skipLockedCheck = Ui.Check(tab, "Dateien auslassen, die gerade in Benutzung sind", 250, 96);

            Ui.Label(tab, "Ausschließen", LabelLeft, 130);
            excludeBox = Ui.TextBox(tab, FieldLeft, 126, 440);
            excludeBox.PlaceholderText = "z. B. *.tmp; ~$*";

            // Reguläre Ausdrücke gelten für den Dateinamen ohne Pfad, zusätzlich zu den Mustern oben.
            Ui.Label(tab, "Name passt auf", LabelLeft, 162);
            nameRegexBox = Ui.TextBox(tab, FieldLeft, 158, 250);
            nameRegexBox.Font = AppTheme.MonoFont;
            nameRegexBox.PlaceholderText = @"Regex, z. B. ^Rechnung_\d{6}\.pdf$";
            Ui.Label(tab, "nicht auf", 420, 162);
            excludeRegexBox = Ui.TextBox(tab, 490, 158, 222);
            excludeRegexBox.Font = AppTheme.MonoFont;
            excludeRegexBox.PlaceholderText = "Regex, z. B. _Entwurf|_alt";

            Ui.Label(tab, "Auswahl", LabelLeft, 194);
            selectionCombo = Ui.Combo(tab, FieldLeft, 190, 340,
                "Alle gefundenen Dateien",
                "Seit dem letzten Versand geänderte Dateien",
                "Noch nicht gesendete Dateien");
            // Wirkt bei "noch nicht gesendete" und bei der Ordnerüberwachung: Umbenannte Dateien gehen nicht doppelt raus.
            detectByContentCheck = Ui.Check(tab, "auch am Inhalt erkennen", 504, 191);

            Ui.Label(tab, "Nur die neuesten", LabelLeft, 228);
            newestNumber = Ui.Number(tab, FieldLeft, 224, 70, 0, 9999, 0);
            Ui.Label(tab, "Dateien (0 = alle)", FieldLeft + 80, 228, subtle: true);

            Ui.Label(tab, "Mindestalter", LabelLeft, 260);
            minAgeNumber = Ui.Number(tab, FieldLeft, 256, 70, 0, 100000, 0);
            Ui.Label(tab, "Minuten – jüngere Dateien werden vielleicht noch geschrieben", FieldLeft + 80, 260, subtle: true);

            Ui.Label(tab, "Höchstalter", LabelLeft, 292);
            maxAgeNumber = Ui.Number(tab, FieldLeft, 288, 70, 0, 100000, 0);
            Ui.Label(tab, "Tage (0 = egal)", FieldLeft + 80, 292, subtle: true);

            Ui.Label(tab, "Größte Datei", LabelLeft, 324);
            maxFileSizeNumber = Ui.Number(tab, FieldLeft, 320, 70, 0, 100000, 0);
            Ui.Label(tab, "MB (0 = egal); größere werden ausgelassen", FieldLeft + 80, 324, subtle: true);

            Ui.Label(tab, "Wenn nichts da ist", LabelLeft, 358);
            emptyCombo = Ui.Combo(tab, FieldLeft, 354, 340,
                "Nichts senden",
                "E-Mail ohne Anhang senden",
                "Als Fehler melden");
            return tab;
        }

        private Panel BuildTargetTab() {
            var tab = new Panel();
            Ui.Label(tab, "Übertragen per", LabelLeft, 4);
            targetCombo = Ui.Combo(tab, FieldLeft, 0, 340,
                "E-Mail",
                "Ordner oder Netzwerkfreigabe",
                "FTP / FTPS",
                "SFTP",
                "WebDAV (Nextcloud, ownCloud, SharePoint)",
                "HTTP-Upload",
                "Amazon S3 und kompatible Speicher",
                "Dropbox",
                "OneDrive / SharePoint",
                "Google Drive",
                "Azure Blob Storage");

            // Ein Auftrag kann mehrere Ziele beliefern; hier wird gewählt, welches die Felder zeigen.
            targetIndexCombo = Ui.Combo(tab, 504, 0, 104, "Ziel 1");
            var addTargetButton = Ui.Button(tab, "+", 46);
            addTargetButton.Size = new Size(46, 28);
            addTargetButton.Location = new Point(614, 0);
            addTargetButton.Click += (s, e) => AddTarget();
            removeTargetButton = Ui.Button(tab, "–", 46);
            removeTargetButton.Size = new Size(46, 28);
            removeTargetButton.Location = new Point(666, 0);
            removeTargetButton.Click += (s, e) => RemoveTarget();
            targetIndexCombo.SelectedIndexChanged += (s, e) => {
                if (!switchingTarget && targetIndexCombo.SelectedIndex >= 0 && targetIndexCombo.SelectedIndex != currentTarget) {
                    targets[currentTarget] = ReadTarget();
                    ShowTarget(targetIndexCombo.SelectedIndex);
                }
            };

            targetMailHint = Ui.Label(tab,
                "Die Dateien gehen als Anhang raus. Empfänger, Betreff und Text stehen im Reiter „E-Mail“, der Server in den Einstellungen.",
                LabelLeft, 42, TabWidth, subtle: true);
            targetMailHint.AutoEllipsis = false;
            targetMailHint.Height = 36;

            hostLabel = Ui.Label(tab, "Server", LabelLeft, 40);
            hostBox = Ui.TextBox(tab, FieldLeft, 36, 250);
            portLabel = Ui.Label(tab, "Port", 420, 40);
            portNumber = Ui.Number(tab, 460, 36, 70, 1, 65535, 21);
            ftpSecurityCombo = Ui.Combo(tab, 548, 34, 164, "Unverschlüsselt", "TLS (explizit)", "TLS (implizit)");

            userLabel = Ui.Label(tab, "Benutzer", LabelLeft, 72);
            userBox = Ui.TextBox(tab, FieldLeft, 68, 250);
            passwordLabel = Ui.Label(tab, "Passwort", 420, 72);
            passwordBox = Ui.TextBox(tab, 490, 68, 222);
            passwordBox.UseSystemPasswordChar = true;

            pathLabel = Ui.Label(tab, "Zielordner", LabelLeft, 104);
            pathBox = Ui.TextBox(tab, FieldLeft, 100, 440);
            pathBrowseButton = Ui.Button(tab, "Ordner …", 110, ButtonKind.Secondary, IconKind.Folder);
            pathBrowseButton.Size = new Size(110, 28);
            pathBrowseButton.Location = new Point(602, 97);
            pathBrowseButton.Click += (s, e) => BrowseTargetFolder();

            keyLabel = Ui.Label(tab, "Schlüsseldatei", LabelLeft, 136);
            keyBox = Ui.TextBox(tab, FieldLeft, 132, 440);
            keyBox.PlaceholderText = "leer = Anmeldung mit Passwort";
            keyBrowseButton = Ui.Button(tab, "Datei …", 110);
            keyBrowseButton.Size = new Size(110, 28);
            keyBrowseButton.Location = new Point(602, 129);
            keyBrowseButton.Click += (s, e) => BrowseKeyFile();

            methodLabel = Ui.Label(tab, "Methode", LabelLeft, 136);
            methodCombo = Ui.Combo(tab, FieldLeft, 130, 250, "POST (Formular-Upload)", "PUT an Adresse/Dateiname");
            fieldLabel = Ui.Label(tab, "Feldname", 420, 136);
            fieldBox = Ui.TextBox(tab, 490, 132, 222);
            passiveCheck = Ui.Check(tab, "Passiver Modus (üblich hinter Routern und Firewalls)", FieldLeft, 133);

            fingerprintLabel = Ui.Label(tab, "Fingerabdruck", LabelLeft, 168);
            fingerprintBox = Ui.TextBox(tab, FieldLeft, 164, 440);
            fingerprintBox.Font = AppTheme.MonoFont;
            fingerprintBox.PlaceholderText = "SHA256:… (leer = jeden Server annehmen)";

            headersLabel = Ui.Label(tab, "Kopfzeilen", LabelLeft, 168);
            headersBox = Ui.MultiLine(tab, FieldLeft, 164, 562, 44);
            headersBox.Font = AppTheme.MonoFont;
            headersBox.PlaceholderText = "Name: Wert";

            targetSeparator = new Panel { Location = new Point(0, 218), Size = new Size(TabWidth, 1), Tag = "separator" };
            tab.Controls.Add(targetSeparator);

            existsLabel = Ui.Label(tab, "Schon vorhanden", LabelLeft, 234);
            existsCombo = Ui.Combo(tab, FieldLeft, 230, 340, "Überschreiben", "Unter neuem Namen ablegen", "Auslassen");
            verifyCombo = Ui.Combo(tab, 504, 230, 208, "Nicht prüfen", "Größe prüfen", "Größe und Prüfsumme prüfen");
            keepStructureCheck = Ui.Check(tab, "Unterordner der Quelle am Ziel nachbilden", FieldLeft, 262);
            tempNameCheck = Ui.Check(tab, "Erst als „.part“ hochladen, dann umbenennen (keine halben Dateien am Ziel)", FieldLeft, 288);
            targetCertificatesCheck = Ui.Check(tab, "Auch ungültige Zertifikate annehmen (interne Server)", FieldLeft, 314);
            notifyByMailCheck = Ui.Check(tab, "Danach eine E-Mail senden – Empfänger und Text im Reiter „E-Mail“", FieldLeft, 340);

            testTargetButton = Ui.Button(tab, "Verbindung testen", 150);
            testTargetButton.Size = new Size(150, 28);
            testTargetButton.Location = new Point(0, 366);
            testTargetButton.Click += (s, e) => TestTarget();
            testTargetLabel = Ui.Label(tab, string.Empty, 162, 372, 550, subtle: true);

            containerLabel = Ui.Label(tab, "Bucket", LabelLeft, 40);
            containerBox = Ui.TextBox(tab, FieldLeft, 36, 250);
            regionLabel = Ui.Label(tab, "Region", 420, 40);
            regionBox = Ui.TextBox(tab, 490, 36, 222);

            endpointLabel = Ui.Label(tab, "Endpunkt", LabelLeft, 136);
            endpointBox = Ui.TextBox(tab, FieldLeft, 132, 440);
            endpointBox.PlaceholderText = "leer = Amazon S3; sonst z. B. https://s3.eu-central-1.wasabisys.com";

            signInButton = Ui.Button(tab, "Anmelden …", 150);
            signInButton.Size = new Size(150, 28);
            signInButton.Location = new Point(FieldLeft, 129);
            signInButton.Click += (s, e) => SignIn();
            signInLabel = Ui.Label(tab, string.Empty, FieldLeft + 162, 136, 400, subtle: true);
            cloudHintLabel = Ui.Label(tab, string.Empty, LabelLeft, 168, TabWidth, subtle: true);
            cloudHintLabel.AutoEllipsis = false;
            cloudHintLabel.Height = 44;

            targetCombo.SelectedIndexChanged += (s, e) => UpdateTargetFields(suggestPort: true);
            ftpSecurityCombo.SelectedIndexChanged += (s, e) => SuggestTargetPort();
            keyBox.TextChanged += (s, e) => passwordLabel.Text = PasswordCaption();
            return tab;
        }

        private TransferKind SelectedTargetKind {
            get { return (TransferKind)Math.Max(0, targetCombo.SelectedIndex); }
        }

        private string PasswordCaption() {
            if (SelectedTargetKind == TransferKind.S3 || SelectedTargetKind == TransferKind.GoogleDrive) {
                return "Geheimnis";
            }
            if (SelectedTargetKind == TransferKind.AzureBlob) {
                return "SAS-Token";
            }
            return SelectedTargetKind == TransferKind.Sftp && keyBox.Text.Trim().Length > 0 ? "Passphrase" : "Passwort";
        }

        // Zeigt je Zielart nur die Felder, die dort etwas bedeuten.
        private void UpdateTargetFields(bool suggestPort) {
            TransferKind kind = SelectedTargetKind;
            bool mail = kind == TransferKind.Mail;
            bool server = kind == TransferKind.Ftp || kind == TransferKind.Sftp;
            bool web = kind == TransferKind.WebDav || kind == TransferKind.Http;
            bool google = kind == TransferKind.GoogleDrive;
            bool signIn = IsSignInKind(kind);
            bool s3 = kind == TransferKind.S3;
            bool azure = kind == TransferKind.AzureBlob;
            bool folder = kind == TransferKind.Folder;

            // Azure braucht zwei lange Felder; sie rücken dafür an den Platz von Server und Benutzer.
            // Die Plätze stammen von Nachbarfeldern statt aus festen Zahlen: Das Fenster ist auf
            // Bildschirmen mit 150 % oder 200 % vergrößert, und die Felder liegen dann woanders.
            endpointLabel.Location = azure ? hostLabel.Location : keyLabel.Location;
            endpointBox.Location = azure ? hostBox.Location : keyBox.Location;
            endpointBox.Width = azure ? headersBox.Width : keyBox.Width;
            passwordLabel.Location = new Point(azure ? userLabel.Left : portLabel.Left, userLabel.Top);
            passwordBox.Location = new Point(azure ? userBox.Left : regionBox.Left, userBox.Top);
            passwordBox.Width = azure ? headersBox.Width : regionBox.Width;

            targetMailHint.Visible = mail;
            SetVisible(server, hostLabel, hostBox, portLabel, portNumber);
            ftpSecurityCombo.Visible = kind == TransferKind.Ftp;
            SetVisible(s3 || kind == TransferKind.OneDrive || google, containerLabel, containerBox);
            SetVisible(s3 || kind == TransferKind.OneDrive, regionLabel, regionBox);
            // Ohne das Feld daneben ist Platz für eine ganze Ordner-Adresse.
            containerBox.Width = google ? keyBox.Width : hostBox.Width;
            SetVisible(server || web || s3 || signIn || folder, userLabel, userBox);
            SetVisible(server || web || s3 || google || folder || azure, passwordLabel, passwordBox);
            userBox.PlaceholderText = folder ? "nur für Freigaben mit eigener Anmeldung" : string.Empty;
            SetVisible(!mail, pathLabel, pathBox);
            pathBrowseButton.Visible = kind == TransferKind.Folder;
            SetVisible(kind == TransferKind.Sftp, keyLabel, keyBox, keyBrowseButton, fingerprintLabel, fingerprintBox);
            SetVisible(kind == TransferKind.Http, methodLabel, methodCombo, fieldLabel, fieldBox);
            passiveCheck.Visible = kind == TransferKind.Ftp;
            SetVisible(web, headersLabel, headersBox);
            SetVisible(s3 || azure, endpointLabel, endpointBox);
            endpointLabel.Text = azure ? "Container" : "Endpunkt";
            endpointBox.PlaceholderText = azure
                ? "https://konto.blob.core.windows.net/container – oder die ganze SAS-URL"
                : "leer = Amazon S3; sonst z. B. https://s3.eu-central-1.wasabisys.com";
            SetVisible(signIn, signInButton, signInLabel);
            cloudHintLabel.Visible = signIn || azure;
            targetSeparator.Visible = !mail;
            SetVisible(!mail && kind != TransferKind.Http, existsLabel, existsCombo, verifyCombo);
            // Cloud-Speicher zeigen eine Datei ohnehin erst, wenn sie vollständig da ist.
            tempNameCheck.Visible = kind == TransferKind.Folder || server || kind == TransferKind.WebDav;
            keepStructureCheck.Visible = !mail;
            targetCertificatesCheck.Visible = kind == TransferKind.Ftp || web;
            SetVisible(!mail, notifyByMailCheck, testTargetButton, testTargetLabel);

            passwordLabel.Text = PasswordCaption();
            userLabel.Text = "Benutzer";
            switch (kind) {
                case TransferKind.Folder:
                    pathLabel.Text = "Zielordner";
                    pathBox.PlaceholderText = @"z. B. \\server\freigabe\Eingang oder D:\Ablage\{date:yyyy-MM}";
                    break;
                case TransferKind.WebDav:
                    pathLabel.Text = "Adresse (URL)";
                    pathBox.PlaceholderText = "z. B. https://cloud.example.org/remote.php/dav/files/name/Ordner";
                    break;
                case TransferKind.Http:
                    pathLabel.Text = "Adresse (URL)";
                    pathBox.PlaceholderText = "z. B. https://example.org/upload";
                    break;
                case TransferKind.S3:
                    containerLabel.Text = "Bucket";
                    containerBox.PlaceholderText = string.Empty;
                    regionLabel.Text = "Region";
                    regionBox.PlaceholderText = "z. B. eu-central-1";
                    userLabel.Text = "Zugriffsschlüssel";
                    pathLabel.Text = "Ordner im Bucket";
                    pathBox.PlaceholderText = "leer = oberste Ebene; z. B. berichte/{date:yyyy}";
                    break;
                case TransferKind.Dropbox:
                    userLabel.Text = "App-Schlüssel";
                    pathLabel.Text = "Ordner in Dropbox";
                    pathBox.PlaceholderText = "leer = oberste Ebene; z. B. /Berichte/{date:yyyy}";
                    cloudHintLabel.Text = "App-Schlüssel: unter dropbox.com/developers/apps eine App anlegen (Scoped access) und ihr die Berechtigungen " +
                        "files.content.write und files.metadata.read geben. Danach hier anmelden.";
                    break;
                case TransferKind.OneDrive:
                    containerLabel.Text = "Laufwerk-ID";
                    containerBox.PlaceholderText = "leer = eigenes OneDrive";
                    regionLabel.Text = "Mandant";
                    regionBox.PlaceholderText = "common";
                    userLabel.Text = "Anwendungs-ID";
                    pathLabel.Text = "Ordner in OneDrive";
                    pathBox.PlaceholderText = "leer = oberste Ebene; z. B. Berichte/{date:yyyy}";
                    cloudHintLabel.Text = "Anwendungs-ID: im Microsoft Entra Admin Center eine App registrieren und unter „Authentifizierung“ die " +
                        "öffentlichen Clientflows zulassen. Mandant: common, consumers, organizations oder die Mandanten-ID.";
                    break;
                case TransferKind.AzureBlob:
                    pathLabel.Text = "Ordner im Container";
                    pathBox.PlaceholderText = "leer = oberste Ebene; z. B. berichte/{date:yyyy}";
                    cloudHintLabel.Text = "SAS-Token: im Azure-Portal am Container unter „Freigegebene Zugriffstoken“ erzeugen, mit den Rechten " +
                        "Erstellen und Schreiben (zum Prüfen und Umbenennen auch Lesen und Auflisten). Das Token hat ein Ablaufdatum.";
                    break;
                case TransferKind.GoogleDrive:
                    containerLabel.Text = "Ordner-ID";
                    containerBox.PlaceholderText = "leer = Meine Ablage";
                    userLabel.Text = "Client-ID";
                    pathLabel.Text = "Ordner in Drive";
                    pathBox.PlaceholderText = "leer = direkt in den Ordner oben; z. B. Berichte/{date:yyyy}";
                    cloudHintLabel.Text = "Client-ID und Geheimnis: in der Google Cloud Console die Drive-API einschalten und einen OAuth-Client vom Typ " +
                        "„Desktop-App“ anlegen. Ordner-ID: aus der Adresse des Ordners (…/folders/ID) oder die ID einer geteilten Ablage.";
                    break;
                default:
                    pathLabel.Text = "Ordner am Server";
                    pathBox.PlaceholderText = kind == TransferKind.Sftp ? "z. B. /upload – ohne / ab dem Startordner" : "z. B. /upload";
                    break;
            }

            if (suggestPort) {
                SuggestTargetPort();
            }
            testTargetLabel.Text = string.Empty;
            UpdateSignInState();
        }

        private void UpdateSignInState() {
            bool signedIn = TokenStore.Has(tokenId);
            signInLabel.Text = signedIn ? "Angemeldet." : "Noch nicht angemeldet.";
            signInButton.Text = signedIn ? "Neu anmelden …" : "Anmelden …";
        }

        // Ziele, bei denen sich der Benutzer einmal im Browser anmeldet.
        private static bool IsSignInKind(TransferKind kind) {
            return kind == TransferKind.Dropbox || kind == TransferKind.OneDrive || kind == TransferKind.GoogleDrive;
        }

        private static string AppIdCaption(TransferKind kind) {
            return kind == TransferKind.Dropbox ? "den App-Schlüssel" : kind == TransferKind.OneDrive ? "die Anwendungs-ID" : "die Client-ID";
        }

        private static void SetVisible(bool visible, params Control[] controls) {
            foreach (Control control in controls) {
                control.Visible = visible;
            }
        }

        // Wer das Protokoll wechselt, will fast immer auch dessen üblichen Port.
        private void SuggestTargetPort() {
            int port = (int)portNumber.Value;
            if (port != 21 && port != 22 && port != 990) {
                return;
            }
            if (SelectedTargetKind == TransferKind.Sftp) {
                portNumber.Value = 22;
            } else if (SelectedTargetKind == TransferKind.Ftp) {
                portNumber.Value = ftpSecurityCombo.SelectedIndex == (int)FtpSecurity.Implicit ? 990 : 21;
            }
        }

        // --- Mehrere Ziele ---

        private void RefreshTargetList() {
            switchingTarget = true;
            targetIndexCombo.Items.Clear();
            for (int i = 0; i < targets.Count; i++) {
                targetIndexCombo.Items.Add($"Ziel {i + 1} von {targets.Count}");
            }
            targetIndexCombo.SelectedIndex = currentTarget;
            switchingTarget = false;
            removeTargetButton.Enabled = targets.Count > 1;
        }

        /// <summary>Zeigt das Ziel mit dieser Nummer in den Feldern; das bisherige muss vorher gesichert sein.</summary>
        private void ShowTarget(int index) {
            currentTarget = index;
            LoadTarget(targets[index]);
            RefreshTargetList();
        }

        private void AddTarget() {
            targets[currentTarget] = ReadTarget();
            targets.Add(new TransferTarget { Kind = TransferKind.Folder });
            ShowTarget(targets.Count - 1);
        }

        private void RemoveTarget() {
            if (targets.Count < 2) {
                return;
            }
            DialogResult answer = AppDialog.Show(this, $"Ziel {currentTarget + 1} aus dem Auftrag entfernen?", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) {
                return;
            }
            targets.RemoveAt(currentTarget);
            ShowTarget(Math.Min(currentTarget, targets.Count - 1));
        }

        private void LoadTarget(TransferTarget target) {
            tokenId = target.TokenId.Length > 0 ? target.TokenId : Guid.NewGuid().ToString("N");
            bool serverTarget = target.Kind == TransferKind.Ftp || target.Kind == TransferKind.Sftp;
            hostBox.Text = serverTarget ? target.Host : string.Empty;
            endpointBox.Text = target.Kind == TransferKind.S3 || target.Kind == TransferKind.AzureBlob ? target.Host : string.Empty;
            regionBox.Text = target.Kind == TransferKind.OneDrive ? target.Host : target.Region;
            containerBox.Text = target.Container;
            ftpSecurityCombo.SelectedIndex = (int)target.FtpSecurity;
            passiveCheck.Checked = target.FtpPassive;
            userBox.Text = target.User;
            passwordBox.Text = SecureSettings.Decrypt(target.PasswordEncrypted);
            pathBox.Text = target.Path;
            keyBox.Text = target.PrivateKeyFile;
            fingerprintBox.Text = target.HostKeyFingerprint;
            methodCombo.SelectedIndex = (int)target.HttpMethod;
            fieldBox.Text = target.HttpFieldName;
            headersBox.Text = NormalizeLineBreaks(target.HttpHeaders);
            existsCombo.SelectedIndex = (int)target.WhenExists;
            keepStructureCheck.Checked = target.KeepFolderStructure;
            tempNameCheck.Checked = target.UseTempName;
            verifyCombo.SelectedIndex = !target.VerifyUpload ? 0 : target.VerifyChecksum ? 2 : 1;
            targetCertificatesCheck.Checked = target.AcceptInvalidCertificates;
            targetCombo.SelectedIndex = (int)target.Kind;
            Ui.SetValue(portNumber, target.Port > 0 ? target.Port : target.Kind == TransferKind.Sftp ? 22 : 21);
            UpdateTargetFields(suggestPort: target.Port <= 0);
        }

        private TransferTarget ReadTarget() {
            TransferTarget target = targets[currentTarget].Clone();
            target.Kind = SelectedTargetKind;
            target.VerifyUpload = verifyCombo.SelectedIndex != 0;
            target.VerifyChecksum = verifyCombo.SelectedIndex == 2;
            // Vier Zielarten nutzen das Feld "Host" je auf ihre Weise: Server, S3-Endpunkt, Azure-Container, Mandant.
            target.Host = target.Kind == TransferKind.S3 || target.Kind == TransferKind.AzureBlob ? endpointBox.Text.Trim()
                : target.Kind == TransferKind.OneDrive ? regionBox.Text.Trim()
                : hostBox.Text.Trim();
            target.Region = target.Kind == TransferKind.S3 ? regionBox.Text.Trim() : string.Empty;
            target.Container = containerBox.Text.Trim();
            if (IsSignInKind(target.Kind)) {
                target.TokenId = tokenId;
            }
            target.Port = (int)portNumber.Value;
            target.FtpSecurity = (FtpSecurity)Math.Max(0, ftpSecurityCombo.SelectedIndex);
            target.FtpPassive = passiveCheck.Checked;
            target.User = userBox.Text.Trim();
            target.PasswordEncrypted = SecureSettings.Encrypt(passwordBox.Text);
            target.Path = pathBox.Text.Trim();
            target.PrivateKeyFile = keyBox.Text.Trim();
            target.HostKeyFingerprint = fingerprintBox.Text.Trim();
            target.HttpMethod = (HttpUploadMethod)Math.Max(0, methodCombo.SelectedIndex);
            target.HttpFieldName = fieldBox.Text.Trim();
            target.HttpHeaders = headersBox.Text.Trim();
            target.WhenExists = (ExistingFileAction)Math.Max(0, existsCombo.SelectedIndex);
            target.KeepFolderStructure = keepStructureCheck.Checked;
            target.UseTempName = tempNameCheck.Checked;
            target.AcceptInvalidCertificates = targetCertificatesCheck.Checked;
            return target;
        }

        /// <returns>Was am Ziel fehlt, oder <c>null</c>, wenn es vollständig ist.</returns>
        private Control? FindIncompleteTargetField(TransferTarget target, out string message) {
            message = string.Empty;
            switch (target.Kind) {
                case TransferKind.Folder:
                    if (target.Path.Length == 0) {
                        message = "Bitte den Zielordner angeben.";
                        return pathBox;
                    }
                    break;
                case TransferKind.Ftp:
                case TransferKind.Sftp:
                    if (target.Host.Length == 0) {
                        message = "Bitte den Server angeben.";
                        return hostBox;
                    }
                    if (target.Kind == TransferKind.Sftp && target.User.Length == 0) {
                        message = "Für SFTP wird ein Benutzername gebraucht.";
                        return userBox;
                    }
                    break;
                case TransferKind.WebDav:
                case TransferKind.Http:
                    if (!IsWebAddress(target.Path)) {
                        message = "Bitte eine Adresse angeben, die mit https:// oder http:// beginnt.";
                        return pathBox;
                    }
                    break;
                case TransferKind.S3:
                    if (target.Container.Length == 0) {
                        message = "Bitte den Bucket angeben.";
                        return containerBox;
                    }
                    if (target.User.Length == 0) {
                        message = "Bitte den Zugriffsschlüssel angeben.";
                        return userBox;
                    }
                    if (target.Host.Length > 0 && !IsWebAddress(target.Host)) {
                        message = "Der Endpunkt muss mit https:// oder http:// beginnen – oder leer bleiben für Amazon S3.";
                        return endpointBox;
                    }
                    break;
                case TransferKind.AzureBlob:
                    try {
                        AzureBlobTransport.Parse(target);
                    } catch (InvalidOperationException ex) {
                        message = ex.Message;
                        return target.Host.Length == 0 || !target.Host.Contains("://") ? endpointBox : passwordBox;
                    }
                    break;
                case TransferKind.Dropbox:
                case TransferKind.OneDrive:
                case TransferKind.GoogleDrive:
                    if (target.User.Length == 0) {
                        message = $"Bitte {AppIdCaption(target.Kind)} angeben.";
                        return userBox;
                    }
                    if (!TokenStore.Has(tokenId)) {
                        message = "Bitte zuerst über „Anmelden …“ den Zugriff erlauben.";
                        return signInButton;
                    }
                    break;
            }
            return null;
        }

        private static bool IsWebAddress(string text) {
            return Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }

        // Dropbox: Code aus dem Browser hier einfügen. Microsoft: Code von hier im Browser eingeben.
        // Google: Der Browser liefert den Code selbst ab; bis dahin bricht derselbe Knopf das Warten ab.
        private async void SignIn() {
            if (signingIn) {
                signInAbortedByUser = true;
                signInCancel?.Cancel();
                return;
            }
            TransferTarget target = ReadTarget();
            if (target.User.Length == 0) {
                AppDialog.Show(this, $"Bitte zuerst {AppIdCaption(target.Kind)} eintragen.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                userBox.Focus();
                return;
            }

            signingIn = true;
            signInAbortedByUser = false;
            signInButton.Enabled = false;
            try {
                string refreshToken;
                using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3))) {
                    CancellationToken token = timeout.Token;
                    if (target.Kind == TransferKind.GoogleDrive) {
                        signInCancel = timeout;
                        signInButton.Text = "Abbrechen";
                        signInButton.Enabled = true;
                        signInLabel.Text = "Warte auf die Anmeldung im Browser …";
                        try {
                            // Kein Task.Run: Der Browser wird noch im Aufruf geöffnet, also im Oberflächen-Thread.
                            refreshToken = await GoogleAuth.SignInAsync(target.User, SecureSettings.Decrypt(target.PasswordEncrypted), OpenInBrowser, token);
                        } finally {
                            signInCancel = null;
                        }
                    } else if (target.Kind == TransferKind.Dropbox) {
                        (string url, string verifier) = DropboxAuth.BeginAuthorization(target.User);
                        OpenInBrowser(url);
                        string? code = InputDialog.Ask(this, "Dropbox-Anmeldung",
                            "Im Browser hat sich Dropbox geöffnet. Dort den Zugriff erlauben und den angezeigten Code hier einfügen:");
                        if (code == null) {
                            return;
                        }
                        signInLabel.Text = "Anmeldung wird abgeschlossen …";
                        refreshToken = await Task.Run(() => DropboxAuth.ExchangeCodeAsync(target.User, code, verifier, token));
                    } else {
                        signInLabel.Text = "Anmeldung wird vorbereitet …";
                        DeviceCodeInfo info = await Task.Run(
                            () => MicrosoftAuth.StartDeviceCodeAsync(target.Host, target.User, target.Container.Length > 0, token));
                        try {
                            Clipboard.SetText(info.UserCode);
                        } catch (System.Runtime.InteropServices.ExternalException) {
                            // Die Zwischenablage ist gerade belegt; der Code steht auch im Dialog.
                        }
                        OpenInBrowser(info.VerificationUri);
                        DialogResult answer = AppDialog.Show(this,
                            "Im Browser hat sich die Microsoft-Anmeldung geöffnet. Dort diesen Code eingeben – er liegt schon in der Zwischenablage:\r\n\r\n" +
                            $"{info.UserCode}\r\n\r\nNach der Anmeldung im Browser hier auf OK klicken.",
                            "OneDrive-Anmeldung", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
                        if (answer != DialogResult.OK) {
                            return;
                        }
                        signInLabel.Text = "Warte auf die Anmeldung im Browser …";
                        refreshToken = await Task.Run(() => MicrosoftAuth.WaitForSignInAsync(target.Host, target.User, info, token));
                    }
                }
                TokenStore.Set(tokenId, refreshToken);
            } catch (Exception ex) {
                Logger.Warn($"Anmeldung fehlgeschlagen: {ex.Message}", "JobEditDialog");
                if (IsDisposed || (signInAbortedByUser && ex is OperationCanceledException)) {
                    return;
                }
                string reason = ex is OperationCanceledException ? "Die Anmeldung im Browser wurde nicht rechtzeitig abgeschlossen." : JobRunner.Describe(ex);
                AppDialog.Show(this, $"Die Anmeldung hat nicht geklappt:\r\n\r\n{reason}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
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
            if (!IsWebAddress(url)) {
                return;
            }
            try {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            } catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException) {
                AppDialog.Show(this, $"Der Browser ließ sich nicht öffnen. Bitte diese Adresse von Hand aufrufen:\r\n\r\n{url}", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private async void TestTarget() {
            if (testingTarget) {
                return;
            }
            TransferTarget target = ReadTarget();
            Control? incomplete = FindIncompleteTargetField(target, out string message);
            if (incomplete != null) {
                AppDialog.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                incomplete.Focus();
                return;
            }

            testingTarget = true;
            testTargetButton.Enabled = false;
            testTargetLabel.Text = "Verbindung wird geprüft …";
            try {
                string info;
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(10, target.TimeoutSeconds) + 5))) {
                    CancellationToken token = timeout.Token;
                    info = await Task.Run(() => FileTransports.TestAsync(target, token));
                }
                if (IsDisposed) {
                    return;
                }
                testTargetLabel.Text = "Verbindung steht.";

                // Beim ersten Kontakt den Schlüssel des Servers merken – wie die Rückfrage eines SSH-Programms.
                if (target.Kind == TransferKind.Sftp && info.Length > 0 && fingerprintBox.Text.Trim().Length == 0) {
                    DialogResult answer = AppDialog.Show(this,
                        $"Verbindung steht. Der Server weist sich mit diesem Schlüssel aus:\r\n\r\n{info}\r\n\r\n" +
                        "Diesen Fingerabdruck hinterlegen? Künftige Läufe brechen dann ab, wenn sich ein anderer Server meldet.",
                        "SFTP", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (answer == DialogResult.Yes) {
                        fingerprintBox.Text = info;
                    }
                } else {
                    AppDialog.Show(this, "Verbindung steht, die Anmeldung war erfolgreich.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            } catch (Exception ex) {
                Logger.Warn($"Verbindungstest fehlgeschlagen: {ex.Message}", "JobEditDialog");
                if (IsDisposed) {
                    return;
                }
                testTargetLabel.Text = "Fehlgeschlagen.";
                string reason = ex is OperationCanceledException ? "Zeitlimit überschritten – der Server antwortet nicht." : JobRunner.Describe(ex);
                AppDialog.Show(this, $"Das hat nicht geklappt:\r\n\r\n{reason}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            } finally {
                testingTarget = false;
                if (!IsDisposed) {
                    testTargetButton.Enabled = true;
                }
            }
        }

        private void BrowseTargetFolder() {
            using (var dialog = new FolderPickerDialog("Zielordner", pathBox.Text.Trim())) {
                if (dialog.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath)) {
                    pathBox.Text = dialog.SelectedPath;
                }
            }
        }

        private void BrowseKeyFile() {
            using (var dialog = new OpenFileDialog { Title = L.T("Private Schlüsseldatei"), CheckFileExists = true }) {
                if (dialog.ShowDialog(this) == DialogResult.OK) {
                    keyBox.Text = dialog.FileName;
                }
            }
        }

        private Panel BuildMailTab() {
            var tab = new Panel();
            Ui.Label(tab, "An", LabelLeft, 4);
            toBox = Ui.TextBox(tab, FieldLeft, 0, 562);
            toBox.PlaceholderText = "Mehrere Adressen mit Semikolon trennen";

            Ui.Label(tab, "Cc", LabelLeft, 34);
            ccBox = Ui.TextBox(tab, FieldLeft, 30, 240);
            Ui.Label(tab, "Bcc", 410, 34);
            bccBox = Ui.TextBox(tab, 472, 30, 240);

            Ui.Label(tab, "Antwort an", LabelLeft, 64);
            replyToBox = Ui.TextBox(tab, FieldLeft, 60, 240);
            Ui.Label(tab, "Priorität", 410, 64);
            priorityCombo = Ui.Combo(tab, 472, 58, 130, "Normal", "Hoch", "Niedrig");

            Ui.Label(tab, "Betreff", LabelLeft, 96);
            subjectBox = Ui.TextBox(tab, FieldLeft, 92, 562);

            Ui.Label(tab, "Text", LabelLeft, 126);
            bodyBox = Ui.MultiLine(tab, FieldLeft, 122, 562, 112);
            bodyBox.WordWrap = true;

            var placeholderButton = Ui.Button(tab, "Platzhalter …", 124);
            placeholderButton.Size = new Size(124, 28);
            placeholderButton.Location = new Point(0, 150);
            placeholderButton.Click += (s, e) => ShowPlaceholderHelp();

            htmlCheck = Ui.Check(tab, "Text ist HTML", FieldLeft, 240);
            receiptCheck = Ui.Check(tab, "Lesebestätigung anfordern", FieldLeft + 150, 240);

            Ui.Label(tab, "Absender", LabelLeft, 276);
            fromAddressBox = Ui.TextBox(tab, FieldLeft, 272, 240);
            fromAddressBox.PlaceholderText = "wie in den Einstellungen";
            Ui.Label(tab, "Name", 410, 276);
            fromNameBox = Ui.TextBox(tab, 472, 272, 240);

            tab.Controls.Add(new Panel { Location = new Point(0, 308), Size = new Size(TabWidth, 1), Tag = "separator" });

            Ui.Label(tab, "Anhänge", LabelLeft, 324);
            zipCheck = Ui.Check(tab, "Als ZIP-Archiv senden:", FieldLeft, 321);
            zipNameBox = Ui.TextBox(tab, 330, 320, 382);
            zipCheck.CheckedChanged += (s, e) => zipNameBox.Enabled = zipCheck.Checked;

            Ui.Label(tab, "Größe je E-Mail", LabelLeft, 358);
            maxTotalNumber = Ui.Number(tab, FieldLeft, 354, 70, 0, 100000, 20);
            Ui.Label(tab, "MB (0 = egal)", FieldLeft + 80, 358, subtle: true);
            splitCheck = Ui.Check(tab, "Größere Sendungen auf mehrere E-Mails verteilen", 330, 355);
            return tab;
        }

        private Panel BuildScheduleTab() {
            var tab = new Panel();
            Ui.Label(tab, "Ausführen", LabelLeft, 4);
            scheduleCombo = Ui.Combo(tab, FieldLeft, 0, 340,
                "Nur von Hand",
                "Einmalig",
                "Im Intervall",
                "Täglich",
                "Wöchentlich",
                "Monatlich an festen Tagen",
                "Monatlich an einem Wochentag",
                "Bei der Anmeldung",
                "Sobald Dateien im Ordner erscheinen (Überwachung)");

            timeLabel = Ui.Label(tab, "Uhrzeit", LabelLeft, 42);
            timePicker = new ThemedTimePicker { Location = new Point(FieldLeft, 38) };
            tab.Controls.Add(timePicker);

            Panel once = AddSchedulePanel(tab, ScheduleKind.Once);
            Ui.Label(once, "Datum", LabelLeft, 4);
            onceDay = Ui.Number(once, FieldLeft, 0, 54, 1, 31, DateTime.Today.Day);
            onceMonth = Ui.Number(once, FieldLeft + 62, 0, 54, 1, 12, DateTime.Today.Month);
            onceYear = Ui.Number(once, FieldLeft + 124, 0, 70, 2000, 2100, DateTime.Today.Year);
            Ui.Label(once, "Tag, Monat, Jahr", FieldLeft + 204, 4, subtle: true);

            Panel interval = AddSchedulePanel(tab, ScheduleKind.Interval);
            Ui.Label(interval, "Alle", LabelLeft, 4);
            intervalNumber = Ui.Number(interval, FieldLeft, 0, 70, 1, 1439, 60);
            Ui.Label(interval, "Minuten, jeden Tag neu ab der Uhrzeit oben", FieldLeft + 80, 4, subtle: true);

            Panel weekly = AddSchedulePanel(tab, ScheduleKind.Weekly);
            Ui.Label(weekly, "Wochentage", LabelLeft, 4);
            int x = FieldLeft;
            foreach (DayOfWeek day in ScheduleCalculator.WeekOrder) {
                weekdayChecks[day] = Ui.Check(weekly, ScheduleCalculator.ShortName(day), x, 1);
                x += 62;
            }

            Panel monthly = AddSchedulePanel(tab, ScheduleKind.Monthly);
            Ui.Label(monthly, "Tage im Monat", LabelLeft, 4);
            monthDaysBox = Ui.TextBox(monthly, FieldLeft, 0, 200);
            Ui.Label(monthly, "z. B. 1 oder 1, 15", FieldLeft + 210, 4, subtle: true);
            lastDayCheck = Ui.Check(monthly, "Am letzten Tag des Monats", FieldLeft, 32);

            Panel monthlyWeekday = AddSchedulePanel(tab, ScheduleKind.MonthlyWeekday);
            Ui.Label(monthlyWeekday, "Am", LabelLeft, 4);
            weekOfMonthCombo = Ui.Combo(monthlyWeekday, FieldLeft, 0, 110, "ersten", "zweiten", "dritten", "vierten", "letzten");
            weekdayCombo = Ui.Combo(monthlyWeekday, FieldLeft + 120, 0, 160,
                "Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag", "Sonntag");
            Ui.Label(monthlyWeekday, "des Monats", FieldLeft + 290, 4, subtle: true);

            Panel watch = AddSchedulePanel(tab, ScheduleKind.Watch);
            Ui.Label(watch, "Wartezeit", LabelLeft, 4);
            watchDelayNumber = Ui.Number(watch, FieldLeft, 0, 70, 1, 3600, 30);
            Ui.Label(watch, "Sekunden Ruhe im Ordner, bevor gesendet wird", FieldLeft + 80, 4, subtle: true);
            watchSkipExistingCheck = Ui.Check(watch, "Dateien, die jetzt schon im Ordner liegen, nicht senden", FieldLeft, 32);

            tab.Controls.Add(new Panel { Location = new Point(0, 150), Size = new Size(TabWidth, 1), Tag = "separator" });

            nextRunLabel = Ui.Label(tab, string.Empty, LabelLeft, 164, TabWidth);
            nextRunLabel.Font = Ui.HeaderFont;
            nextRunLabel.Height = 20;
            scheduleHintLabel = Ui.Label(tab, string.Empty, LabelLeft, 190, TabWidth, subtle: true);
            scheduleHintLabel.AutoEllipsis = false;
            scheduleHintLabel.Height = 80;

            scheduleCombo.SelectedIndexChanged += (s, e) => UpdateSchedulePreview();
            timePicker.ValueChanged += (s, e) => UpdateSchedulePreview();
            foreach (NumericUpDown number in new[] { onceDay, onceMonth, onceYear, intervalNumber }) {
                number.ValueChanged += (s, e) => UpdateSchedulePreview();
            }
            foreach (ThemedCheckBox check in weekdayChecks.Values) {
                check.CheckedChanged += (s, e) => UpdateSchedulePreview();
            }
            monthDaysBox.TextChanged += (s, e) => UpdateSchedulePreview();
            lastDayCheck.CheckedChanged += (s, e) => UpdateSchedulePreview();
            weekOfMonthCombo.SelectedIndexChanged += (s, e) => UpdateSchedulePreview();
            weekdayCombo.SelectedIndexChanged += (s, e) => UpdateSchedulePreview();
            return tab;
        }

        private Panel AddSchedulePanel(Panel tab, ScheduleKind kind) {
            var panel = new Panel { Location = new Point(0, 76), Size = new Size(TabWidth, 64), Visible = false };
            tab.Controls.Add(panel);
            schedulePanels[kind] = panel;
            return panel;
        }

        private Panel BuildAfterTab() {
            var tab = new Panel();
            Ui.Label(tab, "Nach dem Versand", LabelLeft, 4);
            afterSendCombo = Ui.Combo(tab, FieldLeft, 0, 340,
                "Dateien liegen lassen",
                "Dateien in einen Archivordner verschieben",
                "Dateien löschen");

            Ui.Label(tab, "Archivordner", LabelLeft, 40);
            archiveBox = Ui.TextBox(tab, FieldLeft, 36, 440);
            archiveBrowseButton = Ui.Button(tab, "Ordner …", 110, ButtonKind.Secondary, IconKind.Folder);
            archiveBrowseButton.Size = new Size(110, 28);
            archiveBrowseButton.Location = new Point(602, 33);
            archiveBrowseButton.Click += (s, e) => BrowseArchive();
            archiveDatedCheck = Ui.Check(tab, "Im Archiv einen Unterordner je Tag anlegen (JJJJ-MM-TT)", FieldLeft, 68);
            afterSendCombo.SelectedIndexChanged += (s, e) => UpdateArchiveState();

            tab.Controls.Add(new Panel { Location = new Point(0, 106), Size = new Size(TabWidth, 1), Tag = "separator" });

            Ui.Label(tab, "Wiederholungen", LabelLeft, 124);
            retryNumber = Ui.Number(tab, FieldLeft, 120, 70, 0, 10, 2);
            Ui.Label(tab, "weitere Versuche, wenn der Versand scheitert", FieldLeft + 80, 124, subtle: true);

            Ui.Label(tab, "Pause", LabelLeft, 156);
            retryDelayNumber = Ui.Number(tab, FieldLeft, 152, 70, 0, 3600, 30);
            Ui.Label(tab, "Sekunden zwischen den Versuchen", FieldLeft + 80, 156, subtle: true);

            var hint = Ui.Label(tab,
                "Scheitert der Versand endgültig, steht das im Protokoll. Ist in den Einstellungen eine Adresse für Fehlermails " +
                "hinterlegt, geht zusätzlich eine E-Mail dorthin.",
                LabelLeft, 196, TabWidth, subtle: true);
            hint.AutoEllipsis = false;
            hint.Height = 40;
            return tab;
        }

        private Panel BuildAdvancedTab() {
            var tab = new Panel();
            Ui.Label(tab, "Name am Ziel", LabelLeft, 4);
            namePatternBox = Ui.TextBox(tab, FieldLeft, 0, 562);
            namePatternBox.PlaceholderText = "leer = unverändert; z. B. {date:yyyy-MM-dd}_{name}{ext}";
            Ui.Label(tab, "{name} = Dateiname ohne Endung, {ext} = Endung mit Punkt, {filedate} = Änderungsdatum",
                FieldLeft, 28, 562, subtle: true);

            tab.Controls.Add(new Panel { Location = new Point(0, 60), Size = new Size(TabWidth, 1), Tag = "separator" });

            Ui.Label(tab, "ZIP-Passwort", LabelLeft, 78);
            zipPasswordBox = Ui.TextBox(tab, FieldLeft, 74, 240);
            zipPasswordBox.UseSystemPasswordChar = true;
            Ui.Label(tab, "verschlüsselt das ZIP-Archiv (AES-256)", FieldLeft + 252, 78, subtle: true);

            Ui.Label(tab, "PGP-Schlüssel", LabelLeft, 110);
            pgpKeyBox = Ui.TextBox(tab, FieldLeft, 106, 440);
            pgpKeyBox.PlaceholderText = "öffentlicher Schlüssel des Empfängers (.asc)";
            var pgpBrowseButton = Ui.Button(tab, "Datei …", 110);
            pgpBrowseButton.Size = new Size(110, 28);
            pgpBrowseButton.Location = new Point(602, 103);
            pgpBrowseButton.Click += (s, e) => {
                using (var dialog = new OpenFileDialog {
                    Title = L.T("Öffentlicher PGP-Schlüssel"), CheckFileExists = true,
                    Filter = L.T("PGP-Schlüssel (*.asc;*.gpg;*.pgp;*.key)|*.asc;*.gpg;*.pgp;*.key|Alle Dateien (*.*)|*.*")
                }) {
                    if (dialog.ShowDialog(this) == DialogResult.OK) {
                        pgpKeyBox.Text = dialog.FileName;
                    }
                }
            };
            var pgpHint = Ui.Label(tab,
                "Mit Schlüssel wird jede Datei (bzw. das ZIP) vor dem Versand für den Empfänger verschlüsselt und bekommt die Endung .pgp. " +
                "Öffnen kann sie nur, wer den zugehörigen privaten Schlüssel hat.",
                FieldLeft, 136, 562, subtle: true);
            pgpHint.AutoEllipsis = false;
            pgpHint.Height = 36;

            tab.Controls.Add(new Panel { Location = new Point(0, 184), Size = new Size(TabWidth, 1), Tag = "separator" });

            Ui.Label(tab, "Befehl vorher", LabelLeft, 202);
            preCommandBox = Ui.TextBox(tab, FieldLeft, 198, 562);
            preCommandBox.Font = AppTheme.MonoFont;
            preCommandBox.PlaceholderText = @"z. B. C:\Skripte\export.cmd – scheitert er, wird nichts gesendet";
            Ui.Label(tab, "Befehl nachher", LabelLeft, 234);
            postCommandBox = Ui.TextBox(tab, FieldLeft, 230, 562);
            postCommandBox.Font = AppTheme.MonoFont;
            postCommandBox.PlaceholderText = "läuft nach einem erfolgreichen Lauf";
            Ui.Label(tab, "Zeitlimit", LabelLeft, 266);
            commandTimeoutNumber = Ui.Number(tab, FieldLeft, 262, 70, 5, 86400, 300);
            Ui.Label(tab, "Sekunden je Befehl", FieldLeft + 80, 266, subtle: true);
            var commandHint = Ui.Label(tab,
                "Die Befehle laufen ohne Fenster über cmd.exe. Sie erfahren den Auftrag über %DATASEND_JOB%, der Befehl nachher außerdem " +
                "%DATASEND_STATUS% und %DATASEND_FILE_COUNT%.",
                FieldLeft, 294, 562, subtle: true);
            commandHint.AutoEllipsis = false;
            commandHint.Height = 36;

            tab.Controls.Add(new Panel { Location = new Point(0, 340), Size = new Size(TabWidth, 1), Tag = "separator" });

            Ui.Label(tab, "Bandbreite", LabelLeft, 358);
            rateNumber = Ui.Number(tab, FieldLeft, 354, 70, 0, 1000000, 0);
            Ui.Label(tab, "KB/s (0 = ungebremst)", FieldLeft + 80, 358, subtle: true);
            // Gelöscht wird nur, was dieser Auftrag selbst hochgeladen hat – nie fremde Dateien im Zielordner.
            Ui.Label(tab, "Am Ziel löschen nach", 400, 358);
            retentionNumber = Ui.Number(tab, 530, 354, 70, 0, 36500, 0);
            Ui.Label(tab, "Tagen (0 = nie)", 610, 358, subtle: true);
            return tab;
        }

        private void UpdateArchiveState() {
            bool move = afterSendCombo.SelectedIndex == (int)AfterSendAction.Move;
            archiveBox.Enabled = move;
            archiveBrowseButton.Enabled = move;
            archiveDatedCheck.Enabled = move;
        }

        private void LoadJob() {
            nameBox.Text = job.Name;
            enabledCheck.Checked = job.Enabled;

            sourcesBox.Text = string.Join(Environment.NewLine, job.Sources);
            subfoldersCheck.Checked = job.IncludeSubfolders;
            skipLockedCheck.Checked = job.SkipLockedFiles;
            excludeBox.Text = job.ExcludePatterns;
            nameRegexBox.Text = job.NameRegex;
            excludeRegexBox.Text = job.ExcludeRegex;
            selectionCombo.SelectedIndex = (int)job.Selection;
            Ui.SetValue(newestNumber, job.NewestCount);
            Ui.SetValue(minAgeNumber, job.MinAgeMinutes);
            Ui.SetValue(maxAgeNumber, job.MaxAgeDays);
            Ui.SetValue(maxFileSizeNumber, job.MaxFileSizeMb);
            emptyCombo.SelectedIndex = (int)job.WhenEmpty;

            detectByContentCheck.Checked = job.DetectByContent;

            targets.Clear();
            targets.Add(job.Target.Clone());
            targets.AddRange(job.ExtraTargets.Select(t => t.Clone()));
            notifyByMailCheck.Checked = job.NotifyByMail;
            ShowTarget(0);

            namePatternBox.Text = job.NamePattern;
            zipPasswordBox.Text = SecureSettings.Decrypt(job.ZipPasswordEncrypted);
            pgpKeyBox.Text = job.PgpPublicKeyFile;
            preCommandBox.Text = job.PreCommand;
            postCommandBox.Text = job.PostCommand;
            Ui.SetValue(commandTimeoutNumber, job.CommandTimeoutSeconds);
            Ui.SetValue(rateNumber, job.MaxKilobytesPerSecond);
            Ui.SetValue(retentionNumber, job.TargetRetentionDays);

            toBox.Text = job.To;
            ccBox.Text = job.Cc;
            bccBox.Text = job.Bcc;
            replyToBox.Text = job.ReplyTo;
            priorityCombo.SelectedIndex = (int)job.Priority;
            subjectBox.Text = job.Subject;
            bodyBox.Text = NormalizeLineBreaks(job.Body);
            htmlCheck.Checked = job.BodyIsHtml;
            receiptCheck.Checked = job.RequestReadReceipt;
            fromAddressBox.Text = job.FromAddress;
            fromNameBox.Text = job.FromName;
            zipCheck.Checked = job.ZipAttachments;
            zipNameBox.Text = job.ZipName;
            zipNameBox.Enabled = job.ZipAttachments;
            Ui.SetValue(maxTotalNumber, job.MaxTotalSizeMb);
            splitCheck.Checked = job.SplitWhenTooLarge;

            SendSchedule schedule = job.Schedule;
            timePicker.Value = DateTime.Today.AddHours(Math.Clamp(schedule.Hour, 0, 23)).AddMinutes(Math.Clamp(schedule.Minute, 0, 59));
            DateTime once = schedule.OnceDate.Year < 2000 ? DateTime.Today : schedule.OnceDate;
            Ui.SetValue(onceDay, once.Day);
            Ui.SetValue(onceMonth, once.Month);
            Ui.SetValue(onceYear, once.Year);
            Ui.SetValue(intervalNumber, schedule.IntervalMinutes);
            foreach (var pair in weekdayChecks) {
                pair.Value.Checked = schedule.DaysOfWeek.Contains(pair.Key);
            }
            monthDaysBox.Text = string.Join(", ", ScheduleCalculator.NormalizeDays(schedule.DaysOfMonth));
            lastDayCheck.Checked = schedule.LastDayOfMonth;
            weekOfMonthCombo.SelectedIndex = Math.Clamp(schedule.WeekOfMonth, 1, 5) - 1;
            weekdayCombo.SelectedIndex = Array.IndexOf(ScheduleCalculator.WeekOrder, schedule.Weekday);
            Ui.SetValue(watchDelayNumber, schedule.WatchDelaySeconds);
            watchSkipExistingCheck.Checked = schedule.WatchSkipExisting;
            scheduleCombo.SelectedIndex = (int)schedule.Kind;

            afterSendCombo.SelectedIndex = (int)job.AfterSend;
            archiveBox.Text = job.ArchiveFolder;
            archiveDatedCheck.Checked = job.ArchiveDatedSubfolder;
            Ui.SetValue(retryNumber, job.RetryCount);
            Ui.SetValue(retryDelayNumber, job.RetryDelaySeconds);

            UpdateArchiveState();
            UpdateSchedulePreview();
        }

        // Liest den Zeitplan aus den Feldern; ein unmögliches Datum (31.02.) fällt auf den Monatsletzten.
        private SendSchedule ReadSchedule() {
            int year = (int)onceYear.Value;
            int month = (int)onceMonth.Value;
            int day = Math.Min((int)onceDay.Value, DateTime.DaysInMonth(year, month));
            DateTime time = timePicker.Value;

            return new SendSchedule {
                Kind = (ScheduleKind)Math.Max(0, scheduleCombo.SelectedIndex),
                Hour = time.Hour,
                Minute = time.Minute,
                OnceDate = new DateTime(year, month, day),
                IntervalMinutes = (int)intervalNumber.Value,
                DaysOfWeek = weekdayChecks.Where(p => p.Value.Checked).Select(p => p.Key).ToList(),
                DaysOfMonth = ScheduleCalculator.ParseDays(monthDaysBox.Text),
                LastDayOfMonth = lastDayCheck.Checked,
                WeekOfMonth = weekOfMonthCombo.SelectedIndex + 1,
                Weekday = ScheduleCalculator.WeekOrder[Math.Max(0, weekdayCombo.SelectedIndex)],
                WatchDelaySeconds = (int)watchDelayNumber.Value,
                WatchSkipExisting = watchSkipExistingCheck.Checked
            };
        }

        private void UpdateSchedulePreview() {
            // Während des Aufbaus feuern die Felder schon, bevor alle angelegt sind.
            if (scheduleHintLabel == null || weekdayCombo.SelectedIndex < 0) {
                return;
            }

            SendSchedule schedule = ReadSchedule();
            foreach (var pair in schedulePanels) {
                pair.Value.Visible = pair.Key == schedule.Kind;
            }

            bool timed = schedule.Kind != ScheduleKind.Manual && !AgentService.HandlesSchedule(schedule.Kind);
            timeLabel.Visible = timed;
            timePicker.Visible = timed;
            timeLabel.Text = schedule.Kind == ScheduleKind.Interval ? "Beginn" : "Uhrzeit";

            DateTime now = DateTime.Now;
            DateTime? next = ScheduleCalculator.NextRun(schedule, now);
            switch (schedule.Kind) {
                case ScheduleKind.Manual:
                    nextRunLabel.Text = "Kein automatischer Lauf";
                    scheduleHintLabel.Text = "Der Auftrag läuft nur über „Jetzt senden“ oder über die Kommandozeile (DataSend.exe /run=Name).";
                    break;
                case ScheduleKind.AtLogon:
                    nextRunLabel.Text = "Läuft kurz nach jeder Anmeldung";
                    scheduleHintLabel.Text = AppSettingsStore.Current.RunWithoutLogon
                        ? "Ein kleiner Hintergrund-Agent startet mit dem Rechner (Einstellung „auch ohne Anmeldung ausführen“) und führt den Auftrag kurz danach aus."
                        : "Ein kleiner Hintergrund-Agent startet mit Ihrer Anmeldung an Windows und führt den Auftrag etwa 20 Sekunden später aus.";
                    break;
                case ScheduleKind.Watch:
                    nextRunLabel.Text = "Läuft, sobald sich in den Quellordnern etwas tut";
                    scheduleHintLabel.Text = "Ein kleiner Hintergrund-Agent beobachtet die Ordner aus dem Reiter „Dateien“. Er startet "
                        + (AppSettingsStore.Current.RunWithoutLogon ? "mit dem Rechner, auch ohne Anmeldung" : "mit Ihrer Anmeldung an Windows und sitzt im Infobereich")
                        + ". Gesendet werden nur Dateien, die noch nicht gesendet wurden; Netzlaufwerke prüft er zusätzlich alle 5 Minuten.";
                    break;
                default:
                    nextRunLabel.Text = next.HasValue
                        ? $"{ScheduleCalculator.Describe(schedule)} – nächster Lauf {ScheduleCalculator.FormatWhen(next, now)}"
                        : $"{ScheduleCalculator.Describe(schedule)} – kein Lauf mehr in der Zukunft";
                    scheduleHintLabel.Text = "Die Windows-Aufgabenplanung startet den Auftrag, auch wenn DataSend nicht geöffnet ist. "
                        + (AppSettingsStore.Current.RunWithoutLogon
                            ? "Angemeldet sein müssen Sie dazu nicht (Einstellung „auch ohne Anmeldung ausführen“). "
                            : "Sie müssen dazu an Windows angemeldet sein; ändern lässt sich das in den Einstellungen. ")
                        + "War der Rechner zur geplanten Zeit aus, wird der Lauf beim nächsten Start nachgeholt.";
                    break;
            }
        }

        private void AddFiles() {
            using (var dialog = new OpenFileDialog { Title = L.T("Dateien hinzufügen"), Multiselect = true, CheckFileExists = true }) {
                if (dialog.ShowDialog(this) == DialogResult.OK) {
                    AppendSources(dialog.FileNames);
                }
            }
        }

        private void AddFolder() {
            using (var dialog = new FolderPickerDialog("Ordner hinzufügen", string.Empty) { TopMost = TopMost }) {
                if (dialog.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath)) {
                    AppendSources(new[] { dialog.SelectedPath });
                }
            }
        }

        private void AppendSources(IEnumerable<string> paths) {
            List<string> lines = ReadSources();
            foreach (string path in paths) {
                if (!lines.Contains(path, StringComparer.OrdinalIgnoreCase)) {
                    lines.Add(path);
                }
            }
            sourcesBox.Text = string.Join(Environment.NewLine, lines);
        }

        private List<string> ReadSources() {
            return sourcesBox.Lines.Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        }

        private void BrowseArchive() {
            using (var dialog = new FolderPickerDialog("Archivordner", archiveBox.Text.Trim())) {
                if (dialog.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath)) {
                    archiveBox.Text = dialog.SelectedPath;
                }
            }
        }

        private void ShowPlaceholderHelp() {
            var text = new StringBuilder(L.T("Diese Platzhalter werden in Betreff, Text, ZIP-Name, Quellpfaden und Archivordner ersetzt:") + "\r\n\r\n");
            foreach (var pair in PlaceholderFormatter.Help) {
                text.AppendLine($"{pair.Key,-12}  {L.T(pair.Value)}");
            }
            AppDialog.Show(this, text.ToString().TrimEnd(), "Platzhalter", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void Save() {
            SendSchedule schedule = ReadSchedule();
            List<string> sources = ReadSources();
            var emptyBehavior = (EmptyBehavior)emptyCombo.SelectedIndex;
            var afterSend = (AfterSendAction)afterSendCombo.SelectedIndex;

            if (nameBox.Text.Trim().Length == 0) {
                Reject(-1, nameBox, "Bitte einen Namen für den Auftrag eingeben.");
                return;
            }
            if (sources.Count == 0 && emptyBehavior != EmptyBehavior.SendWithoutFiles) {
                Reject(0, sourcesBox, "Bitte mindestens eine Datei, einen Ordner oder ein Muster angeben.");
                return;
            }
            // Jedes Ziel prüfen; das erste unvollständige bleibt in den Feldern stehen.
            targets[currentTarget] = ReadTarget();
            int shown = currentTarget;
            for (int i = 0; i < targets.Count; i++) {
                if (i != currentTarget) {
                    ShowTarget(i);
                }
                Control? incomplete = FindIncompleteTargetField(ReadTarget(), out string targetMessage);
                if (incomplete != null) {
                    Reject(1, incomplete, targets.Count > 1 ? $"Ziel {i + 1}: {targetMessage}" : targetMessage);
                    return;
                }
            }
            if (currentTarget != shown) {
                ShowTarget(shown);
            }
            if (targets.Count(t => t.Kind == TransferKind.Mail) > 1) {
                Reject(1, targetCombo, "Ein Auftrag kann nur ein E-Mail-Ziel haben; Empfänger und Text gibt es je Auftrag einmal.");
                return;
            }
            bool mailTarget = targets.Any(t => t.Kind == TransferKind.Mail);
            bool sendsMail = mailTarget || notifyByMailCheck.Checked;
            if (pgpKeyBox.Text.Trim().Length > 0) {
                try {
                    PgpEncryption.ReadEncryptionKey(Environment.ExpandEnvironmentVariables(pgpKeyBox.Text.Trim().Trim('"')));
                } catch (InvalidOperationException ex) {
                    Reject(5, pgpKeyBox, ex.Message);
                    return;
                }
            }
            if (zipPasswordBox.Text.Length > 0 && !zipCheck.Checked) {
                Reject(5, zipPasswordBox, "Das ZIP-Passwort wirkt nur, wenn im Reiter „E-Mail“ die Option „Als ZIP-Archiv senden“ eingeschaltet ist.");
                return;
            }
            if (sendsMail && MailAddresses.Split(toBox.Text).Count == 0) {
                Reject(2, toBox, "Bitte mindestens einen Empfänger angeben.");
                return;
            }
            foreach (ThemedTextBox box in new[] { toBox, ccBox, bccBox, replyToBox, fromAddressBox }) {
                List<string> invalid = MailAddresses.Invalid(box.Text);
                if (invalid.Count > 0) {
                    Reject(2, box, $"Keine gültige E-Mail-Adresse: {string.Join(", ", invalid)}");
                    return;
                }
            }
            if (schedule.Kind == ScheduleKind.Weekly && schedule.DaysOfWeek.Count == 0) {
                Reject(3, scheduleCombo, "Bitte mindestens einen Wochentag wählen.");
                return;
            }
            if (schedule.Kind == ScheduleKind.Monthly && schedule.DaysOfMonth.Count == 0 && !schedule.LastDayOfMonth) {
                Reject(3, monthDaysBox, "Bitte mindestens einen Tag im Monat angeben (1 bis 31) oder den letzten Tag wählen.");
                return;
            }
            foreach (ThemedTextBox regexBox in new[] { nameRegexBox, excludeRegexBox }) {
                string? regexError = FileCollector.RegexError(regexBox.Text);
                if (regexError != null) {
                    Reject(0, regexBox, regexError);
                    return;
                }
            }
            if (schedule.Kind == ScheduleKind.Watch && sources.Count == 0) {
                Reject(0, sourcesBox, "Die Überwachung braucht mindestens einen Ordner oder ein Muster.");
                return;
            }
            if (afterSend == AfterSendAction.Move && archiveBox.Text.Trim().Length == 0) {
                Reject(4, archiveBox, "Bitte den Archivordner angeben.");
                return;
            }
            if (afterSend == AfterSendAction.Delete && job.AfterSend != AfterSendAction.Delete) {
                DialogResult answer = AppDialog.Show(this,
                    "Nach dem Versand werden die gesendeten Dateien endgültig gelöscht, nicht in den Papierkorb verschoben.\r\n\r\nSo speichern?",
                    "Dateien löschen", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes) {
                    ShowTab(4);
                    return;
                }
            }

            job.Target = targets[0];
            job.ExtraTargets = targets.Skip(1).ToList();
            job.NotifyByMail = !mailTarget && notifyByMailCheck.Checked;
            job.DetectByContent = detectByContentCheck.Checked;
            job.NamePattern = namePatternBox.Text.Trim();
            job.ZipPasswordEncrypted = SecureSettings.Encrypt(zipPasswordBox.Text);
            job.PgpPublicKeyFile = pgpKeyBox.Text.Trim();
            job.PreCommand = preCommandBox.Text.Trim();
            job.PostCommand = postCommandBox.Text.Trim();
            job.CommandTimeoutSeconds = (int)commandTimeoutNumber.Value;
            job.MaxKilobytesPerSecond = (int)rateNumber.Value;
            job.TargetRetentionDays = (int)retentionNumber.Value;
            job.Name = nameBox.Text.Trim();
            job.Enabled = enabledCheck.Checked;
            job.Sources = sources;
            job.IncludeSubfolders = subfoldersCheck.Checked;
            job.SkipLockedFiles = skipLockedCheck.Checked;
            job.ExcludePatterns = excludeBox.Text.Trim();
            job.NameRegex = nameRegexBox.Text.Trim();
            job.ExcludeRegex = excludeRegexBox.Text.Trim();
            job.Selection = (FileSelection)selectionCombo.SelectedIndex;
            job.NewestCount = (int)newestNumber.Value;
            job.MinAgeMinutes = (int)minAgeNumber.Value;
            job.MaxAgeDays = (int)maxAgeNumber.Value;
            job.MaxFileSizeMb = (int)maxFileSizeNumber.Value;
            job.WhenEmpty = emptyBehavior;

            job.To = toBox.Text.Trim();
            job.Cc = ccBox.Text.Trim();
            job.Bcc = bccBox.Text.Trim();
            job.ReplyTo = replyToBox.Text.Trim();
            job.Priority = (MailPriority)priorityCombo.SelectedIndex;
            job.Subject = subjectBox.Text.Trim();
            job.Body = bodyBox.Text;
            job.BodyIsHtml = htmlCheck.Checked;
            job.RequestReadReceipt = receiptCheck.Checked;
            job.FromAddress = fromAddressBox.Text.Trim();
            job.FromName = fromNameBox.Text.Trim();
            job.ZipAttachments = zipCheck.Checked;
            job.ZipName = zipNameBox.Text.Trim();
            job.MaxTotalSizeMb = (int)maxTotalNumber.Value;
            job.SplitWhenTooLarge = splitCheck.Checked;

            job.Schedule = schedule;
            job.AfterSend = afterSend;
            job.ArchiveFolder = archiveBox.Text.Trim();
            job.ArchiveDatedSubfolder = archiveDatedCheck.Checked;
            job.RetryCount = (int)retryNumber.Value;
            job.RetryDelaySeconds = (int)retryDelayNumber.Value;

            DialogResult = DialogResult.OK;
            Close();
        }

        private void Reject(int tab, Control field, string message) {
            if (tab >= 0) {
                ShowTab(tab);
            }
            AppDialog.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            field.Focus();
        }

        // Ein mehrzeiliges Textfeld zeigt nur \r\n als Zeilenumbruch.
        private static string NormalizeLineBreaks(string text) {
            return (text ?? string.Empty).Replace("\r\n", "\n").Replace("\n", "\r\n");
        }
    }
}
