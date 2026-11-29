using System.IO.Compression;
using DataSend.Models;
using DataSend.Services;

namespace DataSend.Tests {
    [TestClass]
    public class JobRunnerTests : TestEnvironment {
        private static readonly DateTime Now = new DateTime(2026, 11, 29, 12, 0, 0);
        private FakeTransport transport = new FakeTransport();
        private AppSettings settings = new AppSettings();

        [TestInitialize]
        public void SetUp() {
            transport = new FakeTransport();
            settings = new AppSettings { SmtpHost = "smtp.example.org", FromAddress = "versand@example.org", FromName = "Versand" };
        }

        private SendJob Job() {
            return new SendJob {
                Name = "Bericht",
                Sources = new List<string> { Files },
                To = "a@example.org; b@example.org",
                Subject = "{job} vom {date}",
                Body = "{count} Dateien:\r\n{files}",
                RetryDelaySeconds = 0
            };
        }

        private Task<RunHistoryEntry> Run(SendJob job, bool dryRun = false, bool unattended = false) {
            var runner = new JobRunner(transport, settings) {
                Clock = () => Now,
                Delay = (delay, token) => Task.CompletedTask
            };
            return runner.RunAsync(job, new RunOptions { DryRun = dryRun, Unattended = unattended }, null, CancellationToken.None);
        }

        [TestMethod]
        public async Task SendsFilesAndRecordsHistoryAndState() {
            CreateFile("a.pdf", 100);
            CreateFile("b.pdf", 200);
            SendJob job = Job();

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            OutgoingMail mail = transport.Sent.Single();
            Assert.AreEqual("versand@example.org", mail.FromAddress);
            CollectionAssert.AreEqual(new[] { "a@example.org", "b@example.org" }, mail.To);
            Assert.AreEqual("Bericht vom 29.11.2026", mail.Subject);
            StringAssert.Contains(mail.Body, "2 Dateien:");
            StringAssert.Contains(mail.Body, "a.pdf (100 B)");
            CollectionAssert.AreEqual(new[] { "a.pdf", "b.pdf" }, transport.AttachmentNames[0]);

            RunHistoryEntry stored = HistoryStore.LoadAll().Single();
            Assert.AreEqual(2, stored.Files.Count);
            Assert.AreEqual(300, stored.TotalBytes);
            Assert.AreEqual(1, stored.MailCount);

            JobState state = JobStateStore.Get(job.Id);
            Assert.AreEqual(Now.ToUniversalTime(), state.LastSuccessUtc);
            Assert.AreEqual(2, state.SentFiles.Count);
        }

        [TestMethod]
        public async Task NoFiles_IsSkippedWithoutMail() {
            RunHistoryEntry result = await Run(Job());
            Assert.AreEqual(RunStatus.Skipped, result.Status);
            Assert.AreEqual(0, transport.Sent.Count);
            Assert.AreEqual(1, HistoryStore.LoadAll().Count);
        }

        [TestMethod]
        public async Task NoFiles_SendWithoutFiles_SendsPlainMail() {
            SendJob job = Job();
            job.WhenEmpty = EmptyBehavior.SendWithoutFiles;
            RunHistoryEntry result = await Run(job);
            Assert.AreEqual(RunStatus.Success, result.Status);
            Assert.AreEqual(0, transport.Sent.Single().Attachments.Count);
        }

        [TestMethod]
        public async Task NoFiles_AsError_FailsAndSendsErrorMail() {
            settings.ErrorNotifyAddress = "admin@example.org";
            SendJob job = Job();
            job.WhenEmpty = EmptyBehavior.Error;

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Error, result.Status);
            OutgoingMail errorMail = transport.Sent.Single();
            CollectionAssert.AreEqual(new[] { "admin@example.org" }, errorMail.To);
            StringAssert.Contains(errorMail.Subject, "fehlgeschlagen");
        }

        [TestMethod]
        public async Task SkippedWatchRun_DoesNotFloodHistory() {
            SendJob job = Job();
            job.Schedule.Kind = ScheduleKind.Watch;
            await Run(job, unattended: true);
            Assert.AreEqual(0, HistoryStore.LoadAll().Count);
        }

        [TestMethod]
        public async Task TransientFailure_IsRetried() {
            CreateFile("a.pdf");
            transport.Fail = (attempt, mail) => attempt < 3 ? new IOException("Verbindung getrennt") : null;
            SendJob job = Job();
            job.RetryCount = 2;

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            Assert.AreEqual(3, transport.Attempts);
        }

        [TestMethod]
        public async Task PermanentFailure_KeepsFilesUnsentAndUntouched() {
            string path = CreateFile("a.pdf");
            transport.Fail = (attempt, mail) => new IOException("Server nicht erreichbar");
            SendJob job = Job();
            job.RetryCount = 1;
            job.AfterSend = AfterSendAction.Delete;

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Error, result.Status);
            StringAssert.Contains(result.Message, "Server nicht erreichbar");
            Assert.AreEqual(2, transport.Attempts);
            Assert.IsTrue(File.Exists(path), "Eine nicht gesendete Datei darf nicht gelöscht werden.");
            Assert.AreEqual(0, JobStateStore.Get(job.Id).SentFiles.Count);
            Assert.IsNull(JobStateStore.Get(job.Id).LastSuccessUtc);
        }

        [TestMethod]
        public async Task AuthenticationFailure_IsNotRetried() {
            CreateFile("a.pdf");
            transport.Fail = (attempt, mail) => new MailKit.Security.AuthenticationException("Falsches Passwort");
            SendJob job = Job();
            job.RetryCount = 5;

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Error, result.Status);
            Assert.AreEqual(1, transport.Attempts);
        }

        [TestMethod]
        public async Task MissingRecipient_FailsBeforeSending() {
            CreateFile("a.pdf");
            SendJob job = Job();
            job.To = " ";
            RunHistoryEntry result = await Run(job);
            Assert.AreEqual(RunStatus.Error, result.Status);
            Assert.AreEqual(0, transport.Attempts);
        }

        [TestMethod]
        public async Task SenderOverride_WinsOverSettings() {
            CreateFile("a.pdf");
            SendJob job = Job();
            job.FromAddress = "berichte@example.org";
            job.FromName = "Berichte";
            job.ReplyTo = "antwort@example.org";
            await Run(job);
            OutgoingMail mail = transport.Sent.Single();
            Assert.AreEqual("berichte@example.org", mail.FromAddress);
            Assert.AreEqual("Berichte", mail.FromName);
            CollectionAssert.AreEqual(new[] { "antwort@example.org" }, mail.ReplyTo);
        }

        [TestMethod]
        public async Task Zip_PacksAllFilesIntoOneAttachment() {
            CreateFile("a.pdf", 100);
            CreateFile(@"sub\a.pdf", 50);
            SendJob job = Job();
            job.IncludeSubfolders = true;
            job.ZipAttachments = true;
            job.ZipName = "{job}_{date:yyyy-MM-dd}";

            var entries = new List<string>();
            transport.Fail = (attempt, mail) => {
                using (ZipArchive archive = ZipFile.OpenRead(mail.Attachments.Single().Path)) {
                    entries.AddRange(archive.Entries.Select(e => e.Name));
                }
                return null;
            };
            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            Assert.AreEqual("Bericht_2026-11-29.zip", transport.AttachmentNames.Single().Single());
            // Gleichnamige Dateien aus zwei Ordnern dürfen sich im Archiv nicht überschreiben.
            CollectionAssert.AreEquivalent(new[] { "a.pdf", "a (2).pdf" }, entries);
        }

        [TestMethod]
        public async Task TooLarge_SplitsIntoNumberedMails() {
            CreateFile("a.bin", 700 * 1024);
            CreateFile("b.bin", 700 * 1024);
            CreateFile("c.bin", 100 * 1024);
            SendJob job = Job();
            job.MaxTotalSizeMb = 1;

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            Assert.AreEqual(2, transport.Sent.Count);
            Assert.AreEqual(2, result.MailCount);
            Assert.AreEqual("Bericht vom 29.11.2026 (Teil 1 von 2)", transport.Sent[0].Subject);
            CollectionAssert.AreEqual(new[] { "a.bin" }, transport.AttachmentNames[0]);
            CollectionAssert.AreEqual(new[] { "b.bin", "c.bin" }, transport.AttachmentNames[1]);
        }

        [TestMethod]
        public async Task SecondMailFails_FirstMailsFilesCountAsSent() {
            string first = CreateFile("a.bin", 700 * 1024);
            string second = CreateFile("b.bin", 700 * 1024);
            SendJob job = Job();
            job.MaxTotalSizeMb = 1;
            job.RetryCount = 0;
            job.Selection = FileSelection.NotYetSent;
            transport.Fail = (attempt, mail) => attempt == 2 ? new IOException("weg") : null;

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Error, result.Status);
            JobState state = JobStateStore.Get(job.Id);
            Assert.IsTrue(state.SentFiles.ContainsKey(first));
            Assert.IsFalse(state.SentFiles.ContainsKey(second));
            Assert.IsNull(state.LastSuccessUtc);

            // Der nächste Lauf holt nur die fehlende Datei nach.
            transport.Fail = null;
            await Run(job);
            CollectionAssert.AreEqual(new[] { "b.bin" }, transport.AttachmentNames.Last());
        }

        [TestMethod]
        public async Task TooLarge_WithoutSplit_FailsWithoutSending() {
            CreateFile("a.bin", 700 * 1024);
            CreateFile("b.bin", 700 * 1024);
            SendJob job = Job();
            job.MaxTotalSizeMb = 1;
            job.SplitWhenTooLarge = false;

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Error, result.Status);
            Assert.AreEqual(0, transport.Attempts);
        }

        [TestMethod]
        public async Task AfterSend_MovesToDatedArchiveWithoutOverwriting() {
            string source = CreateFile("a.pdf", 100);
            string archive = Path.Combine(Root, "archiv");
            string dated = Path.Combine(archive, "2026-11-29");
            Directory.CreateDirectory(dated);
            File.WriteAllText(Path.Combine(dated, "a.pdf"), "schon da");

            SendJob job = Job();
            job.AfterSend = AfterSendAction.Move;
            job.ArchiveFolder = archive;
            job.ArchiveDatedSubfolder = true;

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Success, result.Status, result.Message);
            Assert.IsFalse(File.Exists(source));
            Assert.AreEqual("schon da", File.ReadAllText(Path.Combine(dated, "a.pdf")));
            Assert.AreEqual(100, new FileInfo(Path.Combine(dated, "a (2).pdf")).Length);
        }

        [TestMethod]
        public async Task AfterSend_Delete_RemovesSentFiles() {
            string source = CreateFile("a.pdf");
            SendJob job = Job();
            job.AfterSend = AfterSendAction.Delete;
            await Run(job);
            Assert.IsFalse(File.Exists(source));
        }

        [TestMethod]
        public async Task AfterSend_FailureToMove_IsWarningNotError() {
            string source = CreateFile("a.pdf");
            SendJob job = Job();
            job.AfterSend = AfterSendAction.Move;
            // Eine Datei an der Stelle des Archivordners: Anlegen des Ordners scheitert.
            job.ArchiveFolder = CreateFile("kein-ordner");
            job.ExcludePatterns = "kein-ordner";

            RunHistoryEntry result = await Run(job);

            Assert.AreEqual(RunStatus.Warning, result.Status, result.Message);
            Assert.AreEqual(1, transport.Sent.Count);
            Assert.IsTrue(File.Exists(source));
        }

        [TestMethod]
        public async Task DryRun_SendsNothingAndChangesNothing() {
            string source = CreateFile("a.pdf");
            SendJob job = Job();
            job.AfterSend = AfterSendAction.Delete;

            RunHistoryEntry result = await Run(job, dryRun: true);

            Assert.AreEqual(RunStatus.Success, result.Status);
            Assert.IsTrue(result.DryRun);
            Assert.AreEqual(1, result.Files.Count);
            Assert.AreEqual(0, transport.Attempts);
            Assert.IsTrue(File.Exists(source));
            Assert.AreEqual(0, HistoryStore.LoadAll().Count);
            Assert.AreEqual(0, JobStateStore.Get(job.Id).SentFiles.Count);
        }

        [TestMethod]
        public async Task NotYetSent_SecondRunSendsOnlyNewFiles() {
            CreateFile("a.pdf");
            SendJob job = Job();
            job.Selection = FileSelection.NotYetSent;
            await Run(job);

            CreateFile("b.pdf");
            await Run(job);

            Assert.AreEqual(2, transport.Sent.Count);
            CollectionAssert.AreEqual(new[] { "b.pdf" }, transport.AttachmentNames[1]);
        }

        [TestMethod]
        public void WatchActivation_MarksExistingFilesAsSent() {
            CreateFile("alt.pdf");
            SendJob job = Job();
            job.Enabled = false;
            job.Schedule.Kind = ScheduleKind.Watch;
            job.Schedule.WatchSkipExisting = true;
            JobStore.Save(job);

            JobActivation.Apply(job, previous: null);

            CreateFile("neu.pdf");
            CollectResult result = FileCollector.Collect(job, JobStateStore.Get(job.Id), DateTime.Now);
            CollectionAssert.AreEqual(new[] { "neu.pdf" }, result.Files.Select(f => f.Name).ToList());
        }
    }

    [TestClass]
    public class StoreTests : TestEnvironment {
        [TestMethod]
        public void Jobs_RoundTripAndFindByName() {
            var job = new SendJob {
                Name = "Monatsbericht",
                Sources = new List<string> { @"C:\Berichte\*.pdf" },
                Schedule = new SendSchedule { Kind = ScheduleKind.MonthlyWeekday, WeekOfMonth = 3, Weekday = DayOfWeek.Friday }
            };
            Assert.IsTrue(JobStore.Save(job));

            SendJob loaded = JobStore.Find("monatsbericht")!;
            Assert.AreEqual(job.Id, loaded.Id);
            Assert.AreEqual(ScheduleKind.MonthlyWeekday, loaded.Schedule.Kind);
            Assert.AreEqual(DayOfWeek.Friday, loaded.Schedule.Weekday);

            loaded.Name = "Neu";
            JobStore.Save(loaded);
            Assert.AreEqual(1, JobStore.LoadAll().Count);

            JobStore.Delete(job.Id);
            Assert.AreEqual(0, JobStore.LoadAll().Count);
        }

        [TestMethod]
        public void Export_ImportGetsNewIds() {
            var job = new SendJob { Name = "A" };
            string file = Path.Combine(Root, "export.json");
            JobStore.Export(new[] { job }, file);
            SendJob imported = JobStore.ReadExport(file).Single();
            Assert.AreEqual("A", imported.Name);
            Assert.AreNotEqual(job.Id, imported.Id);
        }

        [TestMethod]
        public void History_NewestFirst() {
            HistoryStore.Append(new RunHistoryEntry { JobName = "alt", StartTime = new DateTime(2026, 1, 1) });
            HistoryStore.Append(new RunHistoryEntry { JobName = "neu", StartTime = new DateTime(2026, 2, 1) });
            Assert.AreEqual("neu", HistoryStore.LoadAll()[0].JobName);
            HistoryStore.Clear();
            Assert.AreEqual(0, HistoryStore.LoadAll().Count);
        }

        [TestMethod]
        public void Settings_PasswordIsStoredEncrypted() {
            var settings = new AppSettings { SmtpHost = "smtp.example.org", SmtpPasswordEncrypted = SecureSettings.Encrypt("geheim") };
            Assert.IsTrue(AppSettingsStore.Save(settings));
            string raw = File.ReadAllText(AppPaths.SettingsFile);
            Assert.IsFalse(raw.Contains("geheim"));
            Assert.AreEqual("geheim", SecureSettings.Decrypt(AppSettingsStore.Load().SmtpPasswordEncrypted));
        }
    }
}
