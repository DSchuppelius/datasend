using System.Diagnostics;
using System.Text;
using DataSend.Models;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;
using Org.BouncyCastle.Security;

namespace DataSend.Services {
    /// <summary>
    /// Verschlüsselt Dateien nach OpenPGP für einen Empfänger, dessen öffentlicher Schlüssel als
    /// Datei vorliegt (.asc oder .gpg). Entschlüsseln kann nur, wer den privaten Schlüssel hat –
    /// etwa mit GnuPG oder Kleopatra.
    /// </summary>
    public static class PgpEncryption {
        public const string Extension = ".pgp";

        /// <summary>Liest aus einer Schlüsseldatei den Schlüssel, mit dem verschlüsselt wird.</summary>
        /// <exception cref="InvalidOperationException">Die Datei fehlt, ist kein Schlüssel oder enthält keinen brauchbaren.</exception>
        public static PgpPublicKey ReadEncryptionKey(string keyFile) {
            if (!File.Exists(keyFile)) {
                throw new InvalidOperationException($"Die PGP-Schlüsseldatei wurde nicht gefunden: {keyFile}");
            }
            try {
                using (FileStream file = File.OpenRead(keyFile))
                using (Stream decoded = PgpUtilities.GetDecoderStream(file)) {
                    var bundle = new PgpPublicKeyRingBundle(decoded);
                    PgpPublicKey? fallback = null;
                    foreach (PgpPublicKeyRing ring in bundle.GetKeyRings()) {
                        foreach (PgpPublicKey key in ring.GetPublicKeys()) {
                            if (!key.IsEncryptionKey || key.HasRevocation() || IsExpired(key)) {
                                continue;
                            }
                            // Üblich ist ein eigener Unterschlüssel zum Verschlüsseln; der Hauptschlüssel signiert.
                            if (!key.IsMasterKey) {
                                return key;
                            }
                            fallback ??= key;
                        }
                    }
                    if (fallback != null) {
                        return fallback;
                    }
                }
            } catch (Exception ex) when (ex is IOException || ex is PgpException || ex is UnauthorizedAccessException) {
                throw new InvalidOperationException($"Die PGP-Schlüsseldatei lässt sich nicht lesen: {ex.Message}", ex);
            }
            throw new InvalidOperationException(
                "Die PGP-Schlüsseldatei enthält keinen gültigen öffentlichen Schlüssel zum Verschlüsseln (abgelaufen, widerrufen oder ein privater Schlüssel?).");
        }

        private static bool IsExpired(PgpPublicKey key) {
            long seconds = key.GetValidSeconds();
            return seconds > 0 && key.CreationTime.AddSeconds(seconds) < DateTime.UtcNow;
        }

        /// <param name="name">Name, unter dem die Datei nach dem Entschlüsseln wieder entsteht.</param>
        public static void EncryptFile(string inputPath, string outputPath, string name, string keyFile) {
            PgpPublicKey key = ReadEncryptionKey(keyFile);
            // Mit Integritätsschutz: Eine veränderte Datei fällt beim Entschlüsseln auf.
            var encryptor = new PgpEncryptedDataGenerator(SymmetricKeyAlgorithmTag.Aes256, true, new SecureRandom());
            encryptor.AddMethod(key);

            using (FileStream output = File.Create(outputPath))
            using (Stream encrypted = encryptor.Open(output, new byte[1 << 16])) {
                var compressor = new PgpCompressedDataGenerator(CompressionAlgorithmTag.Zip);
                using (Stream compressed = compressor.Open(encrypted)) {
                    var literal = new PgpLiteralDataGenerator();
                    using (Stream data = literal.Open(compressed, PgpLiteralData.Binary, name, File.GetLastWriteTimeUtc(inputPath), new byte[1 << 16]))
                    using (var input = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                        input.CopyTo(data);
                    }
                }
            }
        }
    }

    /// <summary>Ergebnis eines Befehls vor oder nach dem Lauf.</summary>
    public sealed class CommandResult {
        public int ExitCode { get; set; }
        public string Output { get; set; } = string.Empty;
        public bool TimedOut { get; set; }

        /// <summary>Kurzfassung für den Verlauf: Exitcode und die letzte Zeile der Ausgabe.</summary>
        public string Describe() {
            if (TimedOut) {
                return "Zeitlimit überschritten";
            }
            string last = Output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? string.Empty;
            if (last.Length > 200) {
                last = last.Substring(0, 200) + "…";
            }
            return last.Length > 0 ? $"Exitcode {ExitCode}: {last}" : $"Exitcode {ExitCode}";
        }
    }

    /// <summary>
    /// Führt die Befehlszeilen eines Auftrags über cmd.exe aus, ohne Fenster. Der Befehl erfährt
    /// über Umgebungsvariablen, zu welchem Auftrag er gehört und – nach dem Lauf – wie dieser ausging.
    /// </summary>
    public static class CommandRunner {
        public static async Task<CommandResult> RunAsync(string commandLine, SendJob job, RunHistoryEntry? entry, CancellationToken cancellationToken) {
            var start = new ProcessStartInfo {
                FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                // /S mit äußeren Anführungszeichen: Die Befehlszeile kommt unverändert an, auch mit eigenen Anführungszeichen.
                Arguments = "/S /C \"" + commandLine.Trim() + "\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.Environment["DATASEND_JOB"] = job.Name;
            start.Environment["DATASEND_JOB_ID"] = job.Id;
            if (entry != null) {
                start.Environment["DATASEND_STATUS"] = entry.Status.ToString();
                start.Environment["DATASEND_FILE_COUNT"] = entry.Files.Count.ToString();
                start.Environment["DATASEND_MESSAGE"] = entry.Message;
            }

            var output = new StringBuilder();
            var result = new CommandResult();
            using (var process = new Process { StartInfo = start }) {
                DataReceivedEventHandler collect = (sender, e) => {
                    if (e.Data != null) {
                        lock (output) {
                            if (output.Length < 16000) {
                                output.AppendLine(e.Data);
                            }
                        }
                    }
                };
                process.OutputDataReceived += collect;
                process.ErrorDataReceived += collect;
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)) {
                    timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, job.CommandTimeoutSeconds)));
                    try {
                        await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                        result.ExitCode = process.ExitCode;
                    } catch (OperationCanceledException) {
                        try {
                            process.Kill(entireProcessTree: true);
                        } catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception) {
                            // Schon beendet.
                        }
                        cancellationToken.ThrowIfCancellationRequested();
                        result.TimedOut = true;
                        result.ExitCode = -1;
                    }
                }
            }
            lock (output) {
                result.Output = output.ToString();
            }
            Logger.Info($"Befehl „{commandLine.Trim()}“: {result.Describe()}", "CommandRunner");
            return result;
        }
    }
}
