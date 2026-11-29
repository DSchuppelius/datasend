using DataSend.Models;
using FluentFTP;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace DataSend.Services.Transfers {
    /// <summary>Upload per FTP oder FTPS (FluentFTP).</summary>
    public sealed class FtpTransport : IFileTransport {
        public async Task<ITransferSession> OpenAsync(TransferTarget target, string path, CancellationToken cancellationToken) {
            if (string.IsNullOrWhiteSpace(target.Host)) {
                throw new InvalidOperationException("Es ist kein FTP-Server angegeben.");
            }

            int timeout = Math.Max(5, target.TimeoutSeconds) * 1000;
            var config = new FtpConfig {
                EncryptionMode = target.FtpSecurity == FtpSecurity.Explicit ? FtpEncryptionMode.Explicit
                    : target.FtpSecurity == FtpSecurity.Implicit ? FtpEncryptionMode.Implicit
                    : FtpEncryptionMode.None,
                DataConnectionType = target.FtpPassive ? FtpDataConnectionType.AutoPassive : FtpDataConnectionType.AutoActive,
                ValidateAnyCertificate = target.AcceptInvalidCertificates,
                ConnectTimeout = timeout,
                ReadTimeout = timeout,
                DataConnectionConnectTimeout = timeout,
                DataConnectionReadTimeout = timeout,
                // In KB/s; 0 = ungebremst.
                UploadRateLimit = (uint)Math.Max(0, target.RateLimitKb)
            };

            int port = target.Port > 0 ? target.Port : target.FtpSecurity == FtpSecurity.Implicit ? 990 : 21;
            string user = string.IsNullOrWhiteSpace(target.User) ? "anonymous" : target.User.Trim();
            string password = SecureSettings.Decrypt(target.PasswordEncrypted);

            var client = new AsyncFtpClient(target.Host.Trim(), user, password, port, config);
            try {
                await client.Connect(cancellationToken).ConfigureAwait(false);
                return new Session(target, client, path);
            } catch {
                client.Dispose();
                throw;
            }
        }

        private sealed class Session : FolderSessionBase {
            private readonly AsyncFtpClient client;
            private readonly string root;

            private readonly string resumeScope;

            public Session(TransferTarget target, AsyncFtpClient client, string path) : base(target) {
                this.client = client;
                root = "/" + path.Replace('\\', '/').Trim('/');
                resumeScope = $"ftp|{target.Host.Trim()}|{target.Port}|{target.User.Trim()}|{root}";
            }

            protected override string ResumeScope {
                get { return resumeScope; }
            }

            protected override async Task<long?> GetSizeAsync(string path, CancellationToken cancellationToken) {
                long size = await client.GetFileSize(Remote(path), -1, cancellationToken).ConfigureAwait(false);
                return size >= 0 ? size : null;
            }

            private string Remote(string path) {
                return path.Length == 0 ? root : root.TrimEnd('/') + "/" + path;
            }

            protected override Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) {
                return client.FileExists(Remote(path), cancellationToken);
            }

            protected override async Task EnsureDirectoryAsync(string directory, CancellationToken cancellationToken) {
                string remote = Remote(directory);
                if (remote != "/" && !await client.DirectoryExists(remote, cancellationToken).ConfigureAwait(false)) {
                    await client.CreateDirectory(remote, true, cancellationToken).ConfigureAwait(false);
                }
            }

            protected override async Task PutAsync(string localPath, string path, CancellationToken cancellationToken) {
                // Fortsetzen hängt an, was nach einem abgebrochenen Versuch noch fehlt.
                FtpRemoteExists existing = MayResume ? FtpRemoteExists.Resume : FtpRemoteExists.Overwrite;
                FtpStatus status = await client.UploadFile(localPath, Remote(path), existing, false, FtpVerify.None, null, cancellationToken)
                    .ConfigureAwait(false);
                if (status != FtpStatus.Success) {
                    throw new IOException($"Der FTP-Server hat die Datei nicht angenommen: {Path.GetFileName(localPath)}");
                }
            }

            protected override async Task MoveAsync(string from, string to, CancellationToken cancellationToken) {
                if (!await client.MoveFile(Remote(from), Remote(to), FtpRemoteExists.Overwrite, cancellationToken).ConfigureAwait(false)) {
                    throw new IOException($"Umbenennen auf dem FTP-Server fehlgeschlagen: {to}");
                }
            }

            // Nur Server mit einem der Prüfsummen-Befehle (HASH, XMD5, XSHA1 …) geben Auskunft.
            protected override async Task<bool?> ChecksumMatchesAsync(string localPath, string path, CancellationToken cancellationToken) {
                try {
                    FtpHash hash = await client.GetChecksum(Remote(path), FtpHashAlgorithm.NONE, cancellationToken).ConfigureAwait(false);
                    if (hash == null || !hash.IsValid) {
                        return null;
                    }
                    return hash.Verify(localPath);
                } catch (Exception ex) when (ex is FluentFTP.Exceptions.FtpHashUnsupportedException
                                             || ex is FluentFTP.Exceptions.FtpCommandException || ex is NotSupportedException) {
                    // Der Server kennt keinen Prüfsummen-Befehl; es bleibt beim Vergleich der Größe.
                    return null;
                }
            }

            protected override async Task RemoveAsync(string path, CancellationToken cancellationToken) {
                if (await client.FileExists(Remote(path), cancellationToken).ConfigureAwait(false)) {
                    await client.DeleteFile(Remote(path), cancellationToken).ConfigureAwait(false);
                }
            }

            public override async ValueTask DisposeAsync() {
                try {
                    await client.Disconnect(CancellationToken.None).ConfigureAwait(false);
                } catch (Exception ex) when (ex is IOException || ex is FluentFTP.Exceptions.FtpException || ex is ObjectDisposedException) {
                    // Die Dateien sind übertragen; ein Fehler beim Abmelden ändert daran nichts.
                }
                client.Dispose();
            }
        }
    }

    /// <summary>Upload per SFTP (SSH.NET), mit Passwort oder Schlüsseldatei.</summary>
    public sealed class SftpTransport : IFileTransport {
        public async Task<ITransferSession> OpenAsync(TransferTarget target, string path, CancellationToken cancellationToken) {
            if (string.IsNullOrWhiteSpace(target.Host)) {
                throw new InvalidOperationException("Es ist kein SFTP-Server angegeben.");
            }
            if (string.IsNullOrWhiteSpace(target.User)) {
                throw new InvalidOperationException("Für SFTP wird ein Benutzername gebraucht.");
            }

            string user = target.User.Trim();
            string password = SecureSettings.Decrypt(target.PasswordEncrypted);
            var methods = new List<AuthenticationMethod>();
            PrivateKeyFile? keyFile = null;

            try {
                if (!string.IsNullOrWhiteSpace(target.PrivateKeyFile)) {
                    string keyPath = Environment.ExpandEnvironmentVariables(target.PrivateKeyFile.Trim().Trim('"'));
                    // Bei einer Schlüsseldatei ist das Passwortfeld deren Passphrase.
                    keyFile = password.Length > 0 ? new PrivateKeyFile(keyPath, password) : new PrivateKeyFile(keyPath);
                    methods.Add(new PrivateKeyAuthenticationMethod(user, keyFile));
                } else {
                    methods.Add(new PasswordAuthenticationMethod(user, password));
                    // Manche Server erlauben das Passwort nur über die Tastatur-Abfrage.
                    var interactive = new KeyboardInteractiveAuthenticationMethod(user);
                    interactive.AuthenticationPrompt += (sender, e) => {
                        foreach (AuthenticationPrompt prompt in e.Prompts) {
                            prompt.Response = password;
                        }
                    };
                    methods.Add(interactive);
                }
            } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SshException) {
                keyFile?.Dispose();
                throw new InvalidOperationException($"Die Schlüsseldatei lässt sich nicht lesen: {ex.Message}", ex);
            }

            TimeSpan timeout = TimeSpan.FromSeconds(Math.Max(5, target.TimeoutSeconds));
            var connection = new ConnectionInfo(target.Host.Trim(), target.Port > 0 ? target.Port : 22, user, methods.ToArray()) { Timeout = timeout };
            var client = new SftpClient(connection) { OperationTimeout = timeout };

            string expected = NormalizeFingerprint(target.HostKeyFingerprint);
            string actual = string.Empty;
            client.HostKeyReceived += (sender, e) => {
                actual = e.FingerPrintSHA256;
                e.CanTrust = expected.Length == 0 || string.Equals(expected, NormalizeFingerprint(actual), StringComparison.Ordinal);
            };

            try {
                await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
                return new Session(target, client, keyFile, path, "SHA256:" + actual);
            } catch (Exception ex) {
                client.Dispose();
                keyFile?.Dispose();
                if (expected.Length > 0 && actual.Length > 0 && expected != NormalizeFingerprint(actual)) {
                    // Entweder wurde der Server neu aufgesetzt, oder jemand gibt sich für ihn aus.
                    throw new InvalidOperationException(
                        $"Der Server weist sich mit einem anderen Schlüssel aus als hinterlegt (SHA256:{actual}). Die Verbindung wurde abgelehnt.", ex);
                }
                throw;
            }
        }

        /// <summary>Vergleichsform eines SHA256-Fingerabdrucks: ohne "SHA256:" und ohne Füllzeichen.</summary>
        internal static string NormalizeFingerprint(string? fingerprint) {
            string value = (fingerprint ?? string.Empty).Trim();
            if (value.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase)) {
                value = value.Substring(7);
            }
            return value.TrimEnd('=');
        }

        private sealed class Session : FolderSessionBase {
            private readonly SftpClient client;
            private readonly PrivateKeyFile? keyFile;
            private readonly string root;

            public Session(TransferTarget target, SftpClient client, PrivateKeyFile? keyFile, string path, string info) : base(target) {
                this.client = client;
                this.keyFile = keyFile;
                // Ohne führenden Schrägstrich gilt der Pfad ab dem Startordner des Benutzers.
                root = path.Replace('\\', '/').TrimEnd('/');
                if (root.Length == 0 && path.Replace('\\', '/').StartsWith('/')) {
                    root = "/";
                }
                Info = info;
                resumeScope = $"sftp|{target.Host.Trim()}|{target.Port}|{target.User.Trim()}|{root}";
            }

            private readonly string resumeScope;

            protected override string ResumeScope {
                get { return resumeScope; }
            }

            protected override async Task<long?> GetSizeAsync(string path, CancellationToken cancellationToken) {
                string remote = Remote(path);
                if (!await client.ExistsAsync(remote, cancellationToken).ConfigureAwait(false)) {
                    return null;
                }
                return client.GetAttributes(remote).Size;
            }

            private string Remote(string path) {
                if (root.Length == 0) {
                    return path.Length == 0 ? "." : path;
                }
                return path.Length == 0 ? root : root.TrimEnd('/') + "/" + path;
            }

            protected override Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) {
                return client.ExistsAsync(Remote(path), cancellationToken);
            }

            // SFTP legt nur eine Ebene auf einmal an.
            protected override async Task EnsureDirectoryAsync(string directory, CancellationToken cancellationToken) {
                string remote = Remote(directory);
                if (remote == "." || remote == "/" || await client.ExistsAsync(remote, cancellationToken).ConfigureAwait(false)) {
                    return;
                }

                string current = remote.StartsWith('/') ? "/" : string.Empty;
                foreach (string part in remote.Split('/', StringSplitOptions.RemoveEmptyEntries)) {
                    current = current.Length == 0 || current == "/" ? current + part : current + "/" + part;
                    if (!await client.ExistsAsync(current, cancellationToken).ConfigureAwait(false)) {
                        await client.CreateDirectoryAsync(current, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            protected override async Task PutAsync(string localPath, string path, CancellationToken cancellationToken) {
                string remote = Remote(path);
                using (var file = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true)) {
                    if (MayResume && await client.ExistsAsync(remote, cancellationToken).ConfigureAwait(false)) {
                        long done = client.GetAttributes(remote).Size;
                        if (done > 0 && done <= file.Length) {
                            // Fortsetzen: nur anhängen, was nach dem abgebrochenen Versuch noch fehlt.
                            file.Position = done;
                            using (Renci.SshNet.Sftp.SftpFileStream append = client.Open(remote, FileMode.Append, FileAccess.Write)) {
                                await Throttle(file).CopyToAsync(append, 81920, cancellationToken).ConfigureAwait(false);
                            }
                            return;
                        }
                    }
                    await client.UploadFileAsync(Throttle(file), remote, true, null, cancellationToken).ConfigureAwait(false);
                }
            }

            protected override async Task RemoveAsync(string path, CancellationToken cancellationToken) {
                string remote = Remote(path);
                if (await client.ExistsAsync(remote, cancellationToken).ConfigureAwait(false)) {
                    await client.DeleteFileAsync(remote, cancellationToken).ConfigureAwait(false);
                }
            }

            protected override async Task MoveAsync(string from, string to, CancellationToken cancellationToken) {
                string target = Remote(to);
                if (await client.ExistsAsync(target, cancellationToken).ConfigureAwait(false)) {
                    client.DeleteFile(target);
                }
                await client.RenameFileAsync(Remote(from), target, cancellationToken).ConfigureAwait(false);
            }

            public override ValueTask DisposeAsync() {
                try {
                    client.Disconnect();
                } catch (Exception ex) when (ex is SshException || ex is IOException || ex is ObjectDisposedException) {
                    // Die Dateien sind übertragen; ein Fehler beim Abmelden ändert daran nichts.
                }
                client.Dispose();
                keyFile?.Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
