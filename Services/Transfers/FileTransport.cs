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
                default: return "E-Mail";
            }
        }

        /// <summary>Das Ziel eines Auftrags in einer Zeile, ohne Zugangsdaten.</summary>
        public static string Describe(SendJob job) {
            TransferTarget target = job.Target;
            switch (target.Kind) {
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
    public abstract class FolderSessionBase : ITransferSession {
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
                await PutAsync(localPath, temp, cancellationToken).ConfigureAwait(false);
                await MoveAsync(temp, path, cancellationToken).ConfigureAwait(false);
            } else {
                await PutAsync(localPath, path, cancellationToken).ConfigureAwait(false);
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
            if (!string.IsNullOrEmpty(volume) && !Directory.Exists(volume)) {
                throw new DirectoryNotFoundException($"Das Laufwerk oder die Freigabe ist nicht erreichbar: {volume}");
            }
            return Task.FromResult<ITransferSession>(new Session(target, root));
        }

        private sealed class Session : FolderSessionBase {
            private readonly string root;

            public Session(TransferTarget target, string root) : base(target) {
                this.root = root;
            }

            private string Local(string path) {
                return Path.Combine(root, path.Replace('/', '\\'));
            }

            protected override Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) {
                return Task.FromResult(File.Exists(Local(path)));
            }

            protected override Task EnsureDirectoryAsync(string directory, CancellationToken cancellationToken) {
                Directory.CreateDirectory(Local(directory));
                return Task.CompletedTask;
            }

            protected override async Task PutAsync(string localPath, string path, CancellationToken cancellationToken) {
                using (var source = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true))
                using (var destination = new FileStream(Local(path), FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true)) {
                    await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
                }
                // Wie beim Kopieren im Explorer behält die Datei ihr Änderungsdatum.
                File.SetLastWriteTimeUtc(Local(path), File.GetLastWriteTimeUtc(localPath));
            }

            protected override Task MoveAsync(string from, string to, CancellationToken cancellationToken) {
                File.Move(Local(from), Local(to), overwrite: true);
                return Task.CompletedTask;
            }

            public override ValueTask DisposeAsync() {
                return ValueTask.CompletedTask;
            }
        }
    }
}
