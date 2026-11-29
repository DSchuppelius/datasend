using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;

namespace DataSend.Services.Transfers {
    /// <summary>Ein begonnener Upload: Stand der lokalen Datei und, was das Ziel zum Weitermachen braucht.</summary>
    public sealed class UploadMark {
        /// <summary>Änderungszeit und Größe der lokalen Datei beim Beginn.</summary>
        public string State { get; set; } = string.Empty;

        /// <summary>
        /// Kennung des Uploads am Ziel (Upload-Adresse, Sitzung, Upload-ID), mit DPAPI verschlüsselt –
        /// bei Google Drive und OneDrive genügt die Adresse, um in die Datei zu schreiben.
        /// </summary>
        public string TokenEncrypted { get; set; } = string.Empty;

        public DateTime StartedUtc { get; set; }
    }

    /// <summary>
    /// Merkt sich begonnene Uploads, damit ein neuer Versuch an den Rest am Ziel anknüpfen kann –
    /// im selben Lauf und, bei größeren Dateien, auch im nächsten (uploads.json).
    /// </summary>
    internal static class UploadMarks {
        /// <summary>Erst ab dieser Größe lohnt der Vermerk auf der Platte; kleinere Dateien gehen neu hoch.</summary>
        internal const long PersistFrom = 1024 * 1024;

        // Die Ziele verwerfen angefangene Uploads nach etwa einer Woche.
        private static readonly TimeSpan MaxAge = TimeSpan.FromDays(6);

        private static readonly ConcurrentDictionary<string, UploadMark> Memory = new ConcurrentDictionary<string, UploadMark>(StringComparer.Ordinal);

        /// <summary>Vergisst, was nur dieser Prozess weiß – wie nach einem Neustart.</summary>
        internal static void Reset() {
            Memory.Clear();
        }

        public static string LocalState(string localPath) {
            var info = new FileInfo(localPath);
            return $"{info.LastWriteTimeUtc.Ticks}|{info.Length}";
        }

        // Der Schlüssel nennt Server und Benutzer; in der Datei steht nur sein Hash.
        private static string Id(string key) {
            return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
        }

        public static UploadMark? Get(string key) {
            string id = Id(key);
            if (!Memory.TryGetValue(id, out UploadMark? mark)) {
                try {
                    var all = JsonStore.Read<Dictionary<string, UploadMark>>(AppPaths.UploadsFile);
                    if (all == null || !all.TryGetValue(id, out mark) || mark == null) {
                        return null;
                    }
                } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Text.Json.JsonException) {
                    return null;
                }
            }
            return DateTime.UtcNow - mark.StartedUtc > MaxAge ? null : mark;
        }

        public static string Token(UploadMark? mark) {
            return mark == null ? string.Empty : SecureSettings.Decrypt(mark.TokenEncrypted);
        }

        public static void Set(string key, string state, string token, bool persist) {
            string id = Id(key);
            var mark = new UploadMark { State = state, TokenEncrypted = SecureSettings.Encrypt(token), StartedUtc = DateTime.UtcNow };
            Memory[id] = mark;
            if (!persist) {
                return;
            }
            Change(all => {
                // Bei der Gelegenheit fällt heraus, was kein Ziel mehr fortsetzen würde.
                foreach (string old in all.Where(p => p.Value == null || DateTime.UtcNow - p.Value.StartedUtc > MaxAge).Select(p => p.Key).ToList()) {
                    all.Remove(old);
                }
                all[id] = mark;
            });
        }

        public static void Remove(string key, bool persisted) {
            string id = Id(key);
            Memory.TryRemove(id, out _);
            if (persisted) {
                Change(all => all.Remove(id));
            }
        }

        private static void Change(Action<Dictionary<string, UploadMark>> change) {
            try {
                JsonStore.Update<Dictionary<string, UploadMark>>(AppPaths.UploadsFile, all => {
                    all ??= new Dictionary<string, UploadMark>();
                    change(all);
                    return all;
                });
            } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                // Ohne Vermerk beginnt der nächste Versuch von vorn; mehr hängt daran nicht.
                Logger.Warn($"Stand der Uploads nicht gespeichert: {ex.Message}", "UploadMarks");
            }
        }
    }

    /// <summary>
    /// Bremst alle Uploads einer Verbindung auf eine Rate. Gerechnet wird über die ganze Verbindung:
    /// Nach einer Pause (Anmeldung, Ordner anlegen) darf nicht aufgeholt werden.
    /// </summary>
    internal sealed class Pacer {
        private readonly long bytesPerSecond;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private long sent;

        public Pacer(long bytesPerSecond) {
            this.bytesPerSecond = bytesPerSecond;
        }

        /// <summary>So viel darf ein einzelner Lesezugriff höchstens holen, damit der Strom gleichmäßig fließt.</summary>
        public int Slice {
            get { return (int)Math.Clamp(bytesPerSecond / 8, 1024, 64 * 1024); }
        }

        /// <returns>Wie lange nach <paramref name="count"/> weiteren Bytes zu warten ist.</returns>
        public TimeSpan Account(int count) {
            lock (clock) {
                double due = (double)sent / bytesPerSecond;
                double now = clock.Elapsed.TotalSeconds;
                if (now - due > 1) {
                    // Länger nichts gesendet: neu ansetzen statt Guthaben anzusparen.
                    clock.Restart();
                    sent = 0;
                    now = 0;
                }
                sent += count;
                double wait = (double)sent / bytesPerSecond - now;
                return wait > 0 ? TimeSpan.FromSeconds(Math.Min(wait, 5)) : TimeSpan.Zero;
            }
        }
    }

    /// <summary>Liest aus einem Strom nicht schneller, als der <see cref="Pacer"/> erlaubt.</summary>
    internal sealed class ThrottledStream : Stream {
        private readonly Stream inner;
        private readonly Pacer pacer;

        public ThrottledStream(Stream inner, Pacer pacer) {
            this.inner = inner;
            this.pacer = pacer;
        }

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;

        public override long Position {
            get { return inner.Position; }
            set { inner.Position = value; }
        }

        public override int Read(byte[] buffer, int offset, int count) {
            int read = inner.Read(buffer, offset, Math.Min(count, pacer.Slice));
            TimeSpan wait = pacer.Account(read);
            if (wait > TimeSpan.Zero) {
                Thread.Sleep(wait);
            }
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
            int read = await inner.ReadAsync(buffer.Slice(0, Math.Min(buffer.Length, pacer.Slice)), cancellationToken).ConfigureAwait(false);
            TimeSpan wait = pacer.Account(read);
            if (wait > TimeSpan.Zero) {
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            }
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override long Seek(long offset, SeekOrigin origin) {
            return inner.Seek(offset, origin);
        }

        public override void Flush() {
        }

        public override void SetLength(long value) {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count) {
            throw new NotSupportedException();
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Prüfsummen, wie die Ziele sie nennen.</summary>
    internal static class Checksums {
        private static FileStream Open(string path) {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, useAsync: true);
        }

        public static async Task<byte[]> Sha256Async(string path, CancellationToken cancellationToken) {
            using (FileStream stream = Open(path)) {
                return await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
            }
        }

        public static async Task<byte[]> Sha1Async(string path, CancellationToken cancellationToken) {
            using (FileStream stream = Open(path)) {
                return await SHA1.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
            }
        }

        public static async Task<byte[]> Md5Async(string path, CancellationToken cancellationToken) {
            using (FileStream stream = Open(path)) {
                return await MD5.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// "content_hash" von Dropbox: SHA-256 über die aneinandergehängten SHA-256 der 4-MiB-Blöcke.
        /// </summary>
        public static async Task<string> DropboxAsync(string path, CancellationToken cancellationToken) {
            const int block = 4 * 1024 * 1024;
            using (FileStream stream = Open(path))
            using (var overall = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)) {
                var buffer = new byte[block];
                while (true) {
                    int read = await DropboxTransport.ReadFullAsync(stream, buffer, cancellationToken).ConfigureAwait(false);
                    if (read == 0) {
                        break;
                    }
                    overall.AppendData(SHA256.HashData(buffer.AsSpan(0, read)));
                }
                return Convert.ToHexString(overall.GetHashAndReset()).ToLowerInvariant();
            }
        }

        public static bool SameHex(byte[] hash, string hex) {
            return string.Equals(Convert.ToHexString(hash), hex.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
