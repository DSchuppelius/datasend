using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DataSend.Services.Transfers;
using Microsoft.Win32;

namespace DataSend.Services {
    /// <summary>
    /// Lädt den Installer einer neueren Version von GitHub und startet ihn. Ausgeführt wird die
    /// Datei nur, wenn sie von der erwarteten Adresse kommt, zu ihrer Prüfsumme passt und – bei
    /// signierten Fassungen – dieselbe Signatur trägt wie das laufende Programm.
    /// </summary>
    public static class UpdateInstaller {
        // Der Eintrag, den der Installer (AppId aus DataSend.iss) unter "Programme" anlegt.
        private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{FE1C3AE5-8750-4452-90F7-4EF4ADF17F75}_is1";

        private const long MaxInstallerSize = 500L * 1024 * 1024;

        /// <summary>
        /// True, wenn das laufende Programm vom Installer eingerichtet wurde. Die einzelne Exe und das
        /// ZIP tauscht der Benutzer selbst aus; ein Installer würde daneben eine zweite Fassung anlegen.
        /// </summary>
        public static bool IsInstalledCopy() {
            string? exe = Environment.ProcessPath;
            return exe != null && IsInstallLocation(Path.GetDirectoryName(exe));
        }

        internal static bool IsInstallLocation(string? directory) {
            return InstallModeOf(directory) != null;
        }

        /// <summary>
        /// Wie der Ordner eingerichtet wurde: für alle Benutzer (<c>false</c>), nur für den
        /// angemeldeten (<c>true</c>) – oder gar nicht vom Installer (<c>null</c>).
        /// </summary>
        internal static bool? InstallModeOf(string? directory) {
            if (string.IsNullOrEmpty(directory)) {
                return null;
            }
            foreach ((string location, bool perUser) in InstallLocations()) {
                if (string.Equals(location.TrimEnd('\\'), directory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) {
                    return perUser;
                }
            }
            return null;
        }

        private static List<(string Location, bool PerUser)> InstallLocations() {
            var found = new List<(string, bool)>();
            foreach (bool perUser in new[] { true, false }) {
                try {
                    using (RegistryKey root = perUser
                        ? RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default)
                        : RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                    using (RegistryKey? key = root.OpenSubKey(UninstallKey)) {
                        if (key?.GetValue("InstallLocation") is string location && location.Length > 0) {
                            found.Add((location, perUser));
                        }
                    }
                } catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is IOException) {
                    // Ohne Einblick gilt das Programm als nicht installiert; der Benutzer bekommt die Download-Seite.
                }
            }
            return found;
        }

        /// <summary>Lädt den Installer in den Temp-Ordner und prüft ihn.</summary>
        /// <param name="progress">Fortschritt in Prozent, sofern GitHub die Größe nennt.</param>
        /// <returns>Pfad der geprüften Datei.</returns>
        public static Task<string> DownloadAsync(UpdateInfo update, IProgress<int>? progress, CancellationToken cancellationToken) {
            return DownloadAsync(update, progress, Environment.ProcessPath, cancellationToken);
        }

        /// <param name="runningExe">Das Programm, dessen Signatur der Installer tragen muss; Tests setzen hier eine Datei ein.</param>
        internal static async Task<string> DownloadAsync(UpdateInfo update, IProgress<int>? progress, string? runningExe, CancellationToken cancellationToken) {
            if (!update.InstallerUrl.StartsWith(UpdateChecker.DownloadPrefix, StringComparison.OrdinalIgnoreCase)) {
                throw new InvalidOperationException("Zu dieser Version gibt es keinen Installer zum Herunterladen.");
            }

            string directory = Path.Combine(Path.GetTempPath(), "DataSend-Update");
            Directory.CreateDirectory(directory);
            string file = Path.Combine(directory, $"DataSend-Setup-{update.Version}.exe");

            try {
                byte[] hash;
                using (var request = new HttpRequestMessage(HttpMethod.Get, update.InstallerUrl)) {
                    request.Headers.UserAgent.ParseAdd("DataSend");
                    using (HttpResponseMessage response = await CloudHttp.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false)) {
                        if (!response.IsSuccessStatusCode) {
                            throw new IOException($"GitHub liefert den Installer nicht: {(int)response.StatusCode} {response.ReasonPhrase}");
                        }
                        long expected = response.Content.Headers.ContentLength ?? update.InstallerSize;
                        using (Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                        using (var target = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                        using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)) {
                            var buffer = new byte[81920];
                            long total = 0;
                            int last = -1;
                            while (true) {
                                int read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                                if (read == 0) {
                                    break;
                                }
                                total += read;
                                if (total > MaxInstallerSize) {
                                    throw new IOException("Die Datei ist größer, als ein Installer von DataSend sein kann.");
                                }
                                sha.AppendData(buffer, 0, read);
                                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                                int percent = expected > 0 ? (int)Math.Min(100, total * 100 / expected) : -1;
                                if (percent != last) {
                                    last = percent;
                                    progress?.Report(percent);
                                }
                            }
                            hash = sha.GetHashAndReset();
                        }
                    }
                }

                if (update.InstallerSha256.Length > 0 && !Checksums.SameHex(hash, update.InstallerSha256)) {
                    throw new InvalidOperationException("Die heruntergeladene Datei ist beschädigt: Ihre Prüfsumme passt nicht zu der, die GitHub nennt.");
                }
                Verify(file, runningExe);
                return file;
            } catch {
                TryDelete(file);
                throw;
            }
        }

        /// <summary>
        /// Trägt das laufende Programm eine Signatur, muss der Installer dieselbe tragen. Ob Windows
        /// dem Aussteller vertraut, spielt dabei keine Rolle – entscheidend ist, dass beide Dateien
        /// unverändert vom selben Herausgeber stammen.
        /// </summary>
        internal static void Verify(string installer, string? runningExe) {
            string? own = runningExe == null ? null : Authenticode.IntactSigner(runningExe);
            if (own == null) {
                // Unsignierte Fassung (selbst gebaut): Es gibt nichts, womit sich vergleichen ließe.
                return;
            }
            string? theirs = Authenticode.IntactSigner(installer);
            if (theirs == null) {
                throw new InvalidOperationException("Der heruntergeladene Installer ist nicht signiert oder wurde verändert. Er wird nicht ausgeführt.");
            }
            if (!string.Equals(own, theirs, StringComparison.OrdinalIgnoreCase)) {
                throw new InvalidOperationException(
                    "Der heruntergeladene Installer trägt eine andere Signatur als diese Installation. Er wird nicht ausgeführt; bitte die neue Version von der Release-Seite laden.");
            }
        }

        /// <summary>
        /// Startet den Installer ohne Assistenten; er schließt DataSend, ersetzt die Dateien und
        /// startet es wieder. Bei einer Installation für alle Benutzer fragt Windows nach Administratorrechten.
        /// </summary>
        public static void Launch(string installer) {
            Process.Start(new ProcessStartInfo(installer, LaunchArguments(InstallModeOf(Path.GetDirectoryName(Environment.ProcessPath)))) { UseShellExecute = true })
                ?.Dispose();
        }

        // Ohne die Angabe richtete der Installer neben einer Installation "nur für mich" eine zweite für alle Benutzer ein.
        internal static string LaunchArguments(bool? perUser) {
            return "/SILENT /RELAUNCH=1" + (perUser == true ? " /CURRENTUSER" : perUser == false ? " /ALLUSERS" : string.Empty);
        }

        private static void TryDelete(string file) {
            try {
                File.Delete(file);
            } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                // Bleibt im Temp-Ordner liegen.
            }
        }
    }

    /// <summary>Prüft die Signatur einer Programmdatei (Authenticode).</summary>
    internal static class Authenticode {
        private static readonly Guid GenericVerify = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        private const int CertUntrustedRoot = unchecked((int)0x800B0109);
        private const int CertChaining = unchecked((int)0x800B010A);
        private const int CertExpired = unchecked((int)0x800B0101);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct FileInfo {
            public uint Size;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string Path;
            public IntPtr File;
            public IntPtr KnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TrustData {
            public uint Size;
            public IntPtr PolicyCallbackData;
            public IntPtr SipClientData;
            public uint UiChoice;
            public uint RevocationChecks;
            public uint UnionChoice;
            public IntPtr File;
            public uint StateAction;
            public IntPtr StateData;
            public IntPtr UrlReference;
            public uint ProvFlags;
            public uint UiContext;
            public IntPtr SignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, PreserveSig = true)]
        private static extern int WinVerifyTrust(IntPtr window, ref Guid action, IntPtr data);

        /// <summary>
        /// Fingerabdruck des Zertifikats, mit dem die Datei signiert ist – aber nur, wenn die Signatur
        /// zum Inhalt passt, die Datei also seit dem Signieren unverändert ist. Ein Aussteller, den
        /// Windows nicht kennt (selbst ausgestelltes Zertifikat), ist dabei kein Hindernis.
        /// </summary>
        /// <returns><c>null</c> bei fehlender oder gebrochener Signatur.</returns>
        public static string? IntactSigner(string path) {
            int result = Verify(path);
            if (result != 0 && result != CertUntrustedRoot && result != CertChaining && result != CertExpired) {
                return null;
            }
            try {
#pragma warning disable SYSLIB0057 // Für das Zertifikat einer signierten Datei gibt es keinen neueren Weg.
                using (X509Certificate signer = X509Certificate.CreateFromSignedFile(path))
                using (var certificate = new X509Certificate2(signer)) {
                    return certificate.Thumbprint;
                }
#pragma warning restore SYSLIB0057
            } catch (CryptographicException) {
                return null;
            }
        }

        private static int Verify(string path) {
            var file = new FileInfo { Size = (uint)Marshal.SizeOf<FileInfo>(), Path = path };
            IntPtr filePointer = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfo>());
            IntPtr dataPointer = Marshal.AllocHGlobal(Marshal.SizeOf<TrustData>());
            try {
                Marshal.StructureToPtr(file, filePointer, false);
                var data = new TrustData {
                    Size = (uint)Marshal.SizeOf<TrustData>(),
                    UiChoice = 2,           // keine Dialoge
                    RevocationChecks = 0,   // keine Sperrlisten: Die Prüfung soll ohne Netz auskommen
                    UnionChoice = 1,        // Datei
                    File = filePointer,
                    StateAction = 1,        // prüfen
                    ProvFlags = 0x1000 | 0x10 // nichts aus dem Netz nachladen, keine Sperrprüfung
                };
                Marshal.StructureToPtr(data, dataPointer, false);
                Guid action = GenericVerify;
                int result = WinVerifyTrust(IntPtr.Zero, ref action, dataPointer);

                // Den Zustand der Prüfung wieder freigeben.
                data = Marshal.PtrToStructure<TrustData>(dataPointer);
                data.StateAction = 2;
                Marshal.StructureToPtr(data, dataPointer, true);
                WinVerifyTrust(IntPtr.Zero, ref action, dataPointer);
                return result;
            } finally {
                Marshal.DestroyStructure<FileInfo>(filePointer);
                Marshal.FreeHGlobal(filePointer);
                Marshal.FreeHGlobal(dataPointer);
            }
        }
    }
}
