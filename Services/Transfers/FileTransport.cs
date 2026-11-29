using DataSend.Models;

namespace DataSend.Services.Transfers {
    /// <summary>Eine offene Verbindung zum Ziel, über die nacheinander Dateien abgeliefert werden.</summary>
    public interface ITransferSession : IAsyncDisposable {
        /// <summary>Auskunft über die Verbindung, z. B. der Fingerabdruck des SFTP-Servers; sonst leer.</summary>
        string Info { get; }

        /// <summary>
        /// Liefert eine Datei ab. <paramref name="relativePath"/> ist der Platz unterhalb des
        /// Zielordners, mit "/" getrennt.
        /// </summary>
        /// <returns>Wo die Datei jetzt liegt; <c>null</c>, wenn sie ausgelassen wurde, weil es sie schon gibt.</returns>
        Task<string?> UploadAsync(string localPath, string relativePath, CancellationToken cancellationToken);
    }

    /// <summary>Verbindungen, die am Ziel auch wieder löschen können.</summary>
    public interface IRemoteCleanup {
        /// <param name="location">Was <see cref="ITransferSession.UploadAsync"/> für die Datei geliefert hat.</param>
        Task DeleteAsync(string location, CancellationToken cancellationToken);
    }

    /// <summary>Ein Übertragungsweg. Die Schnittstelle erlaubt Tests ohne Server.</summary>
    public interface IFileTransport {
        /// <param name="path">Zielordner bzw. Adresse mit aufgelösten Platzhaltern.</param>
        Task<ITransferSession> OpenAsync(TransferTarget target, string path, CancellationToken cancellationToken);
    }

    /// <summary>Anlaufstelle für alle Übertragungswege außer E-Mail.</summary>
    public static class FileTransports {
        public static IFileTransport Create(TransferKind kind) {
            switch (kind) {
                case TransferKind.Folder: return new FolderTransport();
                case TransferKind.Ftp: return new FtpTransport();
                case TransferKind.Sftp: return new SftpTransport();
                case TransferKind.WebDav: return new WebDavTransport();
                case TransferKind.Http: return new HttpUploadTransport();
                case TransferKind.S3: return new S3Transport();
                case TransferKind.Dropbox: return new DropboxTransport();
                case TransferKind.OneDrive: return new OneDriveTransport();
                case TransferKind.GoogleDrive: return new GoogleDriveTransport();
                case TransferKind.AzureBlob: return new AzureBlobTransport();
                default: throw new NotSupportedException($"Für {kind} gibt es keine Dateiübertragung.");
            }
        }

        public static string KindName(TransferKind kind) {
            switch (kind) {
                case TransferKind.Folder: return "Ordner";
                case TransferKind.Ftp: return "FTP";
                case TransferKind.Sftp: return "SFTP";
                case TransferKind.WebDav: return "WebDAV";
                case TransferKind.Http: return "HTTP";
                case TransferKind.S3: return "S3";
                case TransferKind.Dropbox: return "Dropbox";
                case TransferKind.OneDrive: return "OneDrive";
                case TransferKind.GoogleDrive: return "Google Drive";
                case TransferKind.AzureBlob: return "Azure";
                default: return "E-Mail";
            }
        }

        /// <summary>Das Ziel eines Auftrags in einer Zeile, ohne Zugangsdaten.</summary>
        public static string Describe(SendJob job) {
            if (job.ExtraTargets.Count == 0) {
                return Describe(job, job.Target);
            }
            return string.Join(" + ", job.AllTargets().Select(t => Describe(job, t)));
        }

        public static string Describe(SendJob job, TransferTarget target) {
            switch (target.Kind) {
                case TransferKind.AzureBlob: {
                    string address = target.Host.Trim();
                    int question = address.IndexOf('?');
                    // Hinter dem Fragezeichen stünde das SAS-Token; das gehört nicht in den Verlauf.
                    address = question >= 0 ? address.Substring(0, question) : address;
                    return $"{address.TrimEnd('/')}/{target.Path.Trim().Replace('\\', '/').Trim('/')}".TrimEnd('/');
                }
                case TransferKind.Mail:
                    return string.Join("; ", MailAddresses.Split(job.To));
                case TransferKind.Ftp:
                case TransferKind.Sftp: {
                    string scheme = target.Kind == TransferKind.Sftp ? "sftp" : target.FtpSecurity == FtpSecurity.None ? "ftp" : "ftps";
                    string path = target.Path.Trim().Replace('\\', '/');
                    return $"{scheme}://{target.Host.Trim()}{(path.StartsWith('/') || path.Length == 0 ? string.Empty : "/")}{path}";
                }
                case TransferKind.S3:
                    return $"s3://{target.Container.Trim()}/{target.Path.Trim().Replace('\\', '/').Trim('/')}".TrimEnd('/');
                case TransferKind.Dropbox:
                case TransferKind.OneDrive:
                case TransferKind.GoogleDrive:
                    return $"{KindName(target.Kind)}: /{target.Path.Trim().Replace('\\', '/').Trim('/')}";
                default:
                    return WithoutUserInfo(target.Path.Trim());
            }
        }

        /// <summary>Verbindet, meldet sich an und trennt wieder; liefert die Auskunft der Verbindung.</summary>
        public static async Task<string> TestAsync(TransferTarget target, CancellationToken cancellationToken) {
            string path = PlaceholderFormatter.ExpandPath(target.Path.Trim().Trim('"'), DateTime.Now);
            await using (ITransferSession session = await Create(target.Kind).OpenAsync(target, path, cancellationToken).ConfigureAwait(false)) {
                return session.Info;
            }
        }

        /// <summary>Zerlegt "Name: Wert"-Zeilen in Kopfzeilen; Zeilen ohne Doppelpunkt werden übergangen.</summary>
        internal static List<KeyValuePair<string, string>> ParseHeaders(string? text) {
            var headers = new List<KeyValuePair<string, string>>();
            foreach (string line in (text ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
                int colon = line.IndexOf(':');
                if (colon > 0) {
                    headers.Add(new KeyValuePair<string, string>(line.Substring(0, colon).Trim(), line.Substring(colon + 1).Trim()));
                }
            }
            return headers;
        }

        // Eine Adresse der Form https://benutzer:passwort@host/… soll nicht im Verlauf landen.
        private static string WithoutUserInfo(string path) {
            if (Uri.TryCreate(path, UriKind.Absolute, out Uri? uri) && !string.IsNullOrEmpty(uri.UserInfo)) {
                return path.Replace(uri.UserInfo + "@", string.Empty);
            }
            return path;
        }
    }

    /// <summary>
    /// Gemeinsamer Ablauf für Ziele mit Ordnern (Freigabe, FTP, SFTP, WebDAV): Ordner anlegen,
    /// vorhandene Dateien behandeln, auf Wunsch unter temporärem Namen hochladen. Die Unterklassen
    /// liefern nur die vier Grundoperationen; alle Pfade sind relativ zum Zielordner ("/" getrennt).
    /// </summary>
    public abstract class FolderSessionBase : ITransferSession, IRemoteCleanup {
        private const string TempSuffix = ".part";
        private readonly TransferTarget target;
        private readonly HashSet<string> knownDirectories = new HashSet<string>(StringComparer.Ordinal);

        protected FolderSessionBase(TransferTarget target) {
            this.target = target;
        }

        public string Info { get; protected set; } = string.Empty;

        protected abstract Task<bool> ExistsAsync(string path, CancellationToken cancellationToken);

        /// <summary>Legt den Ordner samt fehlender Elternordner an; "" ist der Zielordner selbst.</summary>
        protected abstract Task EnsureDirectoryAsync(string directory, CancellationToken cancellationToken);

        /// <summary>Lädt hoch und überschreibt, was am Ziel liegt.</summary>
        protected abstract Task PutAsync(string localPath, string path, CancellationToken cancellationToken);

        /// <summary>Benennt um und überschreibt, was am Ziel liegt.</summary>
        protected abstract Task MoveAsync(string from, string to, CancellationToken cancellationToken);

        /// <summary>
        /// False bei Speichern, die eine Datei ohnehin erst nach vollständigem Upload sichtbar machen;
        /// dort wird <see cref="MoveAsync"/> nie gerufen.
        /// </summary>
        protected virtual bool SupportsTempName {
            get { return true; }
        }

        /// <summary>
        /// Größe der Datei am Ziel in Bytes; <c>null</c>, wenn das Ziel sie nicht verrät. Dient der
        /// Prüfung nach dem Upload.
        /// </summary>
        protected virtual Task<long?> GetSizeAsync(string path, CancellationToken cancellationToken) {
            return Task.FromResult<long?>(null);
        }

        /// <summary>
        /// Kennzeichnet das Ziel (Server und Ordner) für das Fortsetzen abgebrochener Uploads; leer
        /// bei Zielen, die nicht fortsetzen können.
        /// </summary>
        protected virtual string ResumeScope {
            get { return string.Empty; }
        }

        /// <summary>
        /// Während <see cref="PutAsync"/>: True, wenn ein früherer Versuch dieselbe, unveränderte Datei
        /// an dieselbe Stelle begonnen hat – dann darf an den Rest am Ziel angeknüpft werden. Sonst
        /// ist ein Rest von irgendwann und wird überschrieben.
        /// </summary>
        protected bool MayResume { get; private set; }

        /// <summary>
        /// Während <see cref="PutAsync"/>, wenn <see cref="MayResume"/> gilt: was sich der frühere
        /// Versuch mit <see cref="SaveResumeToken"/> gemerkt hat; sonst leer.
        /// </summary>
        protected string ResumeToken { get; private set; } = string.Empty;

        /// <summary>
        /// Während <see cref="PutAsync"/>: der Vermerk eines Versuchs mit einem älteren Stand der Datei.
        /// Fortsetzen lässt er sich nicht, aber das Ziel kann den Rest dazu wegräumen.
        /// </summary>
        protected string StaleResumeToken { get; private set; } = string.Empty;

        private string currentKey = string.Empty;
        private string currentState = string.Empty;
        private bool currentPersisted;

        /// <summary>
        /// Merkt sich während <see cref="PutAsync"/>, woran ein neuer Versuch anknüpfen kann: die
        /// Upload-Adresse, die Sitzung oder die Upload-ID des Ziels.
        /// </summary>
        protected void SaveResumeToken(string token) {
            if (currentKey.Length > 0) {
                UploadMarks.Set(currentKey, currentState, token, currentPersisted);
            }
        }

        /// <summary>Tests merken damit einen begonnenen Upload vor, als wäre ein Versuch abgebrochen.</summary>
        internal static void RememberStartedUpload(string resumeScope, string path, string localPath, string token = "") {
            UploadMarks.Set(resumeScope + "|" + path, UploadMarks.LocalState(localPath), token, persist: false);
        }

        protected TransferTarget Target {
            get { return target; }
        }

        // --- Drosselung ---

        private Pacer? pacer;

        private Pacer? Pacer {
            get {
                if (pacer == null && target.RateLimitKb > 0) {
                    pacer = new Pacer(target.RateLimitKb * 1024L);
                }
                return pacer;
            }
        }

        /// <summary>Bremst den Strom auf die Rate des Auftrags; ohne Grenze kommt er unverändert zurück.</summary>
        protected Stream Throttle(Stream source) {
            Pacer? current = Pacer;
            return current == null ? source : new ThrottledStream(source, current);
        }

        /// <summary>Ein Stück aus dem Puffer als Inhalt einer Anfrage, gebremst auf die Rate des Auftrags.</summary>
        protected HttpContent Chunk(byte[] buffer, int count) {
            Pacer? current = Pacer;
            if (current == null) {
                return new ByteArrayContent(buffer, 0, count);
            }
            return new StreamContent(new ThrottledStream(new MemoryStream(buffer, 0, count, writable: false), current));
        }

        // --- Prüfen ---

        /// <summary>
        /// Vergleicht die Prüfsumme der Datei am Ziel mit der lokalen. <c>null</c>, wenn das Ziel keine
        /// verrät – dann bleibt es beim Vergleich der Größe.
        /// </summary>
        protected virtual Task<bool?> ChecksumMatchesAsync(string localPath, string path, CancellationToken cancellationToken) {
            return Task.FromResult<bool?>(null);
        }

        // --- Aufräumen ---

        /// <summary>Löscht eine Datei am Ziel; eine, die es nicht mehr gibt, ist kein Fehler.</summary>
        protected abstract Task RemoveAsync(string path, CancellationToken cancellationToken);

        public Task DeleteAsync(string location, CancellationToken cancellationToken) {
            return RemoveAsync(Normalize(location), cancellationToken);
        }

        private async Task PutAndVerifyAsync(string localPath, string path, CancellationToken cancellationToken) {
            string scope = ResumeScope;
            currentKey = scope.Length > 0 ? scope + "|" + path : string.Empty;
            currentState = UploadMarks.LocalState(localPath);
            currentPersisted = currentKey.Length > 0 && new FileInfo(localPath).Length >= UploadMarks.PersistFrom;

            UploadMark? mark = currentKey.Length > 0 ? UploadMarks.Get(currentKey) : null;
            MayResume = mark != null && mark.State == currentState;
            ResumeToken = MayResume ? UploadMarks.Token(mark) : string.Empty;
            StaleResumeToken = MayResume ? string.Empty : UploadMarks.Token(mark);
            if (currentKey.Length > 0 && !MayResume) {
                UploadMarks.Set(currentKey, currentState, string.Empty, currentPersisted);
            }

            await PutAsync(localPath, path, cancellationToken).ConfigureAwait(false);

            try {
                if (target.VerifyUpload) {
                    long expected = new FileInfo(localPath).Length;
                    long? actual = await GetSizeAsync(path, cancellationToken).ConfigureAwait(false);
                    if (actual.HasValue && actual.Value != expected) {
                        // Als Verbindungsfehler gemeldet, damit der Lauf es noch einmal versucht.
                        throw new IOException(
                            $"{Path.GetFileName(localPath)} ist unvollständig angekommen: {actual.Value} von {expected} Bytes.");
                    }
                    if (target.VerifyChecksum
                        && await ChecksumMatchesAsync(localPath, path, cancellationToken).ConfigureAwait(false) == false) {
                        throw new IOException($"{Path.GetFileName(localPath)} ist verändert angekommen: Die Prüfsumme am Ziel stimmt nicht.");
                    }
                }
            } catch (IOException) {
                // Was jetzt am Ziel liegt, ist kein brauchbarer Anfang; der nächste Versuch beginnt von vorn.
                if (currentKey.Length > 0) {
                    UploadMarks.Remove(currentKey, currentPersisted);
                }
                throw;
            }
            if (currentKey.Length > 0) {
                UploadMarks.Remove(currentKey, currentPersisted);
            }
            currentKey = string.Empty;
        }

        public abstract ValueTask DisposeAsync();

        public async Task<string?> UploadAsync(string localPath, string relativePath, CancellationToken cancellationToken) {
            string path = Normalize(relativePath);
            int slash = path.LastIndexOf('/');
            string directory = slash < 0 ? string.Empty : path.Substring(0, slash);

            if (knownDirectories.Add(directory)) {
                await EnsureDirectoryAsync(directory, cancellationToken).ConfigureAwait(false);
            }

            if (target.WhenExists != ExistingFileAction.Overwrite && await ExistsAsync(path, cancellationToken).ConfigureAwait(false)) {
                if (target.WhenExists == ExistingFileAction.Skip) {
                    return null;
                }
                path = await FreeNameAsync(path, cancellationToken).ConfigureAwait(false);
            }

            if (target.UseTempName && SupportsTempName) {
                string temp = path + TempSuffix;
                await PutAndVerifyAsync(localPath, temp, cancellationToken).ConfigureAwait(false);
                await MoveAsync(temp, path, cancellationToken).ConfigureAwait(false);
            } else {
                await PutAndVerifyAsync(localPath, path, cancellationToken).ConfigureAwait(false);
            }
            return path;
        }

        private async Task<string> FreeNameAsync(string path, CancellationToken cancellationToken) {
            int slash = path.LastIndexOf('/');
            string directory = slash < 0 ? string.Empty : path.Substring(0, slash + 1);
            string name = path.Substring(slash + 1);
            for (int i = 2; ; i++) {
                string candidate = $"{directory}{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
                if (!await ExistsAsync(candidate, cancellationToken).ConfigureAwait(false)) {
                    return candidate;
                }
            }
        }

        // Aus dem lokalen Pfad wird ein Pfad am Ziel; ".." darf dabei nie aus dem Zielordner führen.
        private static string Normalize(string relativePath) {
            var parts = relativePath.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => p != "." && p != "..");
            return string.Join("/", parts);
        }
    }

    /// <summary>Kopiert in einen lokalen Ordner oder auf eine Netzwerkfreigabe.</summary>
    public sealed class FolderTransport : IFileTransport {
        public Task<ITransferSession> OpenAsync(TransferTarget target, string path, CancellationToken cancellationToken) {
            if (string.IsNullOrWhiteSpace(path)) {
                throw new InvalidOperationException("Es ist kein Zielordner angegeben.");
            }
            string root = Path.GetFullPath(path);
            string? volume = Path.GetPathRoot(root);

            // Freigabe mit eigenem Benutzer: für die Dauer des Laufs verbinden.
            string? connectedShare = null;
            if (!string.IsNullOrWhiteSpace(target.User) && !string.IsNullOrEmpty(volume) && volume.StartsWith(@"\\", StringComparison.Ordinal)) {
                string share = volume.TrimEnd('\\');
                NetworkShare.Connect(share, target.User.Trim(), SecureSettings.Decrypt(target.PasswordEncrypted));
                connectedShare = share;
            }

            if (!string.IsNullOrEmpty(volume) && !Directory.Exists(volume)) {
                if (connectedShare != null) {
                    NetworkShare.Disconnect(connectedShare);
                }
                throw new DirectoryNotFoundException($"Das Laufwerk oder die Freigabe ist nicht erreichbar: {volume}");
            }
            return Task.FromResult<ITransferSession>(new Session(target, root, connectedShare));
        }

        /// <summary>Verbindet eine Netzwerkfreigabe mit Benutzer und Passwort, ohne Laufwerksbuchstaben.</summary>
        internal static class NetworkShare {
            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
            private struct NetResource {
                public int Scope;
                public int Type;
                public int DisplayType;
                public int Usage;
                public string? LocalName;
                public string? RemoteName;
                public string? Comment;
                public string? Provider;
            }

            [System.Runtime.InteropServices.DllImport("mpr.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
            private static extern int WNetAddConnection2W(ref NetResource resource, string? password, string? user, int flags);

            [System.Runtime.InteropServices.DllImport("mpr.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
            private static extern int WNetCancelConnection2W(string name, int flags, bool force);

            public static void Connect(string share, string user, string password) {
                var resource = new NetResource { Type = 1 /* RESOURCETYPE_DISK */, RemoteName = share };
                int error = WNetAddConnection2W(ref resource, password, user, 0);
                switch (error) {
                    case 0:
                        return;
                    case 1219:
                        // Windows erlaubt je Server nur eine Anmeldung zur selben Zeit.
                        throw new InvalidOperationException(
                            $"Zu {share} besteht schon eine Verbindung mit einem anderen Benutzer. Bitte diese trennen oder Benutzer und Passwort im Auftrag leer lassen.");
                    case 86:
                    case 1326:
                        throw new UnauthorizedAccessException($"Die Freigabe {share} lehnt Benutzer oder Passwort ab.");
                    default:
                        throw new IOException($"Die Freigabe {share} ließ sich nicht verbinden: {new System.ComponentModel.Win32Exception(error).Message}");
                }
            }

            public static void Disconnect(string share) {
                WNetCancelConnection2W(share, 0, false);
            }
        }

        private sealed class Session : FolderSessionBase {
            private readonly string root;
            private readonly string? connectedShare;

            public Session(TransferTarget target, string root, string? connectedShare) : base(target) {
                this.root = root;
                this.connectedShare = connectedShare;
            }

            private string Local(string path) {
                return Path.Combine(root, path.Replace('/', '\\'));
            }

            protected override Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) {
                return Task.FromResult(File.Exists(Local(path)));
            }

            protected override Task<long?> GetSizeAsync(string path, CancellationToken cancellationToken) {
                var info = new FileInfo(Local(path));
                return Task.FromResult<long?>(info.Exists ? info.Length : null);
            }

            protected override Task EnsureDirectoryAsync(string directory, CancellationToken cancellationToken) {
                Directory.CreateDirectory(Local(directory));
                return Task.CompletedTask;
            }

            protected override async Task PutAsync(string localPath, string path, CancellationToken cancellationToken) {
                using (Stream source = Throttle(new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true)))
                using (var destination = new FileStream(Local(path), FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true)) {
                    await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
                }
                // Wie beim Kopieren im Explorer behält die Datei ihr Änderungsdatum.
                File.SetLastWriteTimeUtc(Local(path), File.GetLastWriteTimeUtc(localPath));
            }

            // Liest die Kopie zurück – auf einer Freigabe also noch einmal über das Netz.
            protected override async Task<bool?> ChecksumMatchesAsync(string localPath, string path, CancellationToken cancellationToken) {
                byte[] local = await Checksums.Sha256Async(localPath, cancellationToken).ConfigureAwait(false);
                byte[] remote = await Checksums.Sha256Async(Local(path), cancellationToken).ConfigureAwait(false);
                return local.AsSpan().SequenceEqual(remote);
            }

            protected override Task RemoveAsync(string path, CancellationToken cancellationToken) {
                try {
                    File.Delete(Local(path));
                } catch (DirectoryNotFoundException) {
                    // Der Ordner ist schon weg und die Datei mit ihm.
                }
                return Task.CompletedTask;
            }

            protected override Task MoveAsync(string from, string to, CancellationToken cancellationToken) {
                File.Move(Local(from), Local(to), overwrite: true);
                return Task.CompletedTask;
            }

            public override ValueTask DisposeAsync() {
                if (connectedShare != null) {
                    NetworkShare.Disconnect(connectedShare);
                }
                return ValueTask.CompletedTask;
            }
        }
    }
}
