using DataSend.Services;

namespace DataSend.Tests {
    /// <summary>
    /// Eigener Ablage- und Arbeitsordner je Test, damit kein Test die echten Aufträge oder den
    /// echten Verlauf anfasst.
    /// </summary>
    public abstract class TestEnvironment {
        protected string Root { get; private set; } = string.Empty;

        /// <summary>Ordner für Quelldateien des Tests.</summary>
        protected string Files => Path.Combine(Root, "files");

        [TestInitialize]
        public void SetUpEnvironment() {
            Root = Path.Combine(Path.GetTempPath(), "DataSend.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Files);
            AppPaths.OverrideDataDirectory(Path.Combine(Root, "data"));
            AppSettingsStore.Reset();
            DataSend.Services.Transfers.UploadMarks.Reset();
            Logger.MinimumLevel = LogLevel.None;
        }

        [TestCleanup]
        public void TearDownEnvironment() {
            AppPaths.OverrideDataDirectory(null);
            AppSettingsStore.Reset();
            try {
                Directory.Delete(Root, true);
            } catch (IOException) {
                // Bleibt im Temp-Ordner liegen.
            }
        }

        protected string CreateFile(string name, int size = 10, DateTime? lastWriteUtc = null) {
            string path = Path.Combine(Files, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new byte[size]);
            if (lastWriteUtc.HasValue) {
                File.SetLastWriteTimeUtc(path, lastWriteUtc.Value);
            }
            return path;
        }
    }

    /// <summary>Merkt sich die E-Mails, statt sie zu senden, und scheitert auf Wunsch.</summary>
    public sealed class FakeTransport : IMailTransport {
        public List<OutgoingMail> Sent { get; } = new List<OutgoingMail>();

        /// <summary>Namen der Anhänge je E-Mail, festgehalten zum Zeitpunkt des Versands.</summary>
        public List<List<string>> AttachmentNames { get; } = new List<List<string>>();

        /// <summary>Wird vor jedem Versand gefragt; eine zurückgegebene Ausnahme lässt ihn scheitern.</summary>
        public Func<int, OutgoingMail, Exception?>? Fail { get; set; }

        public int Attempts { get; private set; }

        public Task SendAsync(OutgoingMail mail, AppSettings settings, CancellationToken cancellationToken) {
            Attempts++;
            Exception? failure = Fail?.Invoke(Attempts, mail);
            if (failure != null) {
                return Task.FromException(failure);
            }
            foreach (MailAttachment attachment in mail.Attachments) {
                Assert.IsTrue(File.Exists(attachment.Path), $"Anhang fehlt beim Versand: {attachment.Path}");
            }
            Sent.Add(mail);
            AttachmentNames.Add(mail.Attachments.Select(a => a.Name).ToList());
            return Task.CompletedTask;
        }
    }
}
