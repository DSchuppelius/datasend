using DataSend.Models;
using DataSend.Services;
using DataSend.Services.Transfers;

namespace DataSend.Tests {
    /// <summary>Sicherung, Update-Hinweis, Aufgaben ohne Anmeldung und das Aufräumen von Anmeldungen.</summary>
    [TestClass]
    public class MaintenanceTests : TestEnvironment {
        // --- Sicherung ---

        private SendJob JobWithSecrets() {
            var job = new SendJob {
                Name = "Geheimes",
                Sources = new List<string> { Files },
                ZipPasswordEncrypted = SecureSettings.Encrypt("zip-pw"),
                Target = new TransferTarget { Kind = TransferKind.Sftp, Host = "server", User = "u", PasswordEncrypted = SecureSettings.Encrypt("sftp-pw") }
            };
            job.ExtraTargets.Add(new TransferTarget { Kind = TransferKind.Dropbox, User = "key", TokenId = "tok1" });
            return job;
        }

        [TestMethod]
        public void Backup_RoundTripRestoresSecretsUnderNewProtection() {
            SendJob job = JobWithSecrets();
            JobStore.Save(job);
            AppSettingsStore.Save(new AppSettings { SmtpHost = "smtp.example.org", SmtpPasswordEncrypted = SecureSettings.Encrypt("smtp-pw"), RunWithoutLogon = true });
            TokenStore.Set("tok1", "refresh-1");
            TokenStore.Set(AppSettings.SmtpTokenId, "refresh-smtp");
            JobStateStore.MarkSent(job.Id, new[] { new KeyValuePair<string, string>(@"C:\a.pdf", "1|2") });

            string file = Path.Combine(Root, "sicherung.dsbackup");
            BackupService.Create(file, "Kennwort äöü");
            string content = File.ReadAllText(file);
            foreach (string secret in new[] { "sftp-pw", "zip-pw", "smtp-pw", "refresh-1", "Geheimes", "smtp.example.org" }) {
                Assert.IsFalse(content.Contains(secret, StringComparison.Ordinal), $"Die Sicherung zeigt „{secret}“ im Klartext.");
            }

            // Ein anderes Konto: leere Ablage.
            AppPaths.OverrideDataDirectory(Path.Combine(Root, "neu"));
            AppSettingsStore.Reset();
            List<SendJob> restored = BackupService.Restore(file, "Kennwort äöü");

            Assert.AreEqual(1, restored.Count);
            SendJob loaded = JobStore.LoadAll().Single();
            Assert.AreEqual(job.Id, loaded.Id);
            Assert.AreEqual("sftp-pw", SecureSettings.Decrypt(loaded.Target.PasswordEncrypted));
            Assert.AreEqual("zip-pw", SecureSettings.Decrypt(loaded.ZipPasswordEncrypted));
            Assert.AreEqual("smtp-pw", SecureSettings.Decrypt(AppSettingsStore.Load().SmtpPasswordEncrypted));
            Assert.AreEqual("refresh-1", TokenStore.Get("tok1"));
            Assert.AreEqual("refresh-smtp", TokenStore.Get(AppSettings.SmtpTokenId));
            Assert.IsTrue(JobStateStore.Get(job.Id).SentFiles.ContainsKey(@"C:\a.pdf"));
            Assert.IsFalse(AppSettingsStore.Load().RunWithoutLogon, "Das Windows-Kennwort gehört zum alten Konto; die Option wird hier neu gesetzt.");
        }

        [TestMethod]
        public void Backup_WrongPassphraseOrForeignFileIsRejected() {
            JobStore.Save(JobWithSecrets());
            string file = Path.Combine(Root, "sicherung.dsbackup");
            BackupService.Create(file, "richtig");

            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => BackupService.Restore(file, "falsch"));
            StringAssert.Contains(ex.Message, "Kennwort");

            string other = Path.Combine(Root, "anderes.json");
            File.WriteAllText(other, "{\"Format\":\"etwas anderes\"}");
            StringAssert.Contains(Assert.Throws<InvalidOperationException>(() => BackupService.Restore(other, "x")).Message, "keine Sicherung");
            File.WriteAllText(other, "kein json");
            Assert.Throws<InvalidOperationException>(() => BackupService.Restore(other, "x"));
            Assert.Throws<InvalidOperationException>(() => BackupService.Create(file, string.Empty));
        }

        // --- Update-Hinweis ---

        [TestMethod]
        public async Task UpdateCheck_ReportsOnlyNewerReleasesAndOnlyGitHubLinks() {
            string reply = "{\"tag_name\":\"v1.2.0\",\"html_url\":\"https://github.com/DSchuppelius/datasend/releases/tag/v1.2.0\"}";
            int status = 200;
            using (var server = new LocalHttpServer(call => {
                Assert.AreEqual("DataSend", call.Headers["User-Agent"]);
                return new LocalHttpServer.Reply { Status = status, Json = reply };
            })) {
                string original = UpdateChecker.LatestReleaseUrl;
                UpdateChecker.LatestReleaseUrl = server.Url + "/latest";
                try {
                    UpdateInfo? update = await UpdateChecker.CheckAsync(new Version(1, 0, 0), CancellationToken.None);
                    Assert.AreEqual(new Version(1, 2, 0), update!.Version);
                    StringAssert.EndsWith(update.Url, "/tag/v1.2.0");

                    Assert.IsNull(await UpdateChecker.CheckAsync(new Version(1, 2, 0), CancellationToken.None));
                    Assert.IsNull(await UpdateChecker.CheckAsync(new Version(2, 0, 0), CancellationToken.None));

                    reply = "{\"tag_name\":\"v9.0.0\",\"html_url\":\"https://boese.example/setup.exe\"}";
                    Assert.AreEqual(UpdateChecker.ReleasesPage, (await UpdateChecker.CheckAsync(new Version(1, 0, 0), CancellationToken.None))!.Url);

                    reply = "{\"tag_name\":\"nightly\"}";
                    Assert.IsNull(await UpdateChecker.CheckAsync(new Version(1, 0, 0), CancellationToken.None));
                    reply = "kaputt";
                    Assert.IsNull(await UpdateChecker.CheckAsync(new Version(1, 0, 0), CancellationToken.None));
                    status = 403;
                    Assert.IsNull(await UpdateChecker.CheckAsync(new Version(1, 0, 0), CancellationToken.None));
                } finally {
                    UpdateChecker.LatestReleaseUrl = original;
                }
            }
            Assert.AreEqual(new Version(1, 2, 3), UpdateChecker.ParseTag("v1.2.3"));
            Assert.AreEqual(new Version(1, 2, 3), UpdateChecker.ParseTag("1.2.3"));
            Assert.IsNull(UpdateChecker.ParseTag("1.2"));
            Assert.IsNull(UpdateChecker.ParseTag(""));
        }

        // --- Aufgaben ohne Anmeldung ---

        [TestMethod]
        public void TaskXml_WithoutLogonUsesStoredPasswordAndAgentStartsAtBoot() {
            var job = new SendJob { Name = "Täglich", Schedule = new SendSchedule { Kind = ScheduleKind.Daily, Hour = 6 } };
            string interactive = TaskXmlBuilder.Build(job, @"C:\DataSend.exe", "S-1-5-21-1", new DateTime(2026, 11, 29))!;
            string stored = TaskXmlBuilder.Build(job, @"C:\DataSend.exe", "S-1-5-21-1", new DateTime(2026, 11, 29), withoutLogon: true)!;
            StringAssert.Contains(interactive, "<LogonType>InteractiveToken</LogonType>");
            StringAssert.Contains(stored, "<LogonType>Password</LogonType>");
            StringAssert.Contains(stored, "<ExecutionTimeLimit>PT2H</ExecutionTimeLimit>");

            string agent = TaskXmlBuilder.BuildAgent(@"C:\DataSend.exe", "S-1-5-21-1");
            StringAssert.Contains(agent, "<BootTrigger>");
            StringAssert.Contains(agent, "<LogonType>Password</LogonType>");
            StringAssert.Contains(agent, "<Arguments>/agent /service</Arguments>");
            StringAssert.Contains(agent, "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>");
            StringAssert.Contains(agent, "<RestartOnFailure>");
            // Die Reihenfolge der Elemente ist im Schema der Aufgabenplanung fest.
            Assert.IsTrue(agent.IndexOf("<Priority>", StringComparison.Ordinal) < agent.IndexOf("<RestartOnFailure>", StringComparison.Ordinal));
        }

        [TestMethod]
        public void WithoutLogon_NeedsThePasswordBeforeAnythingIsRegistered() {
            AppSettingsStore.Save(new AppSettings { RunWithoutLogon = true });
            SchedulerService.WindowsPassword = null;
            var job = new SendJob { Id = "test" + Guid.NewGuid().ToString("N"), Name = "x", Schedule = new SendSchedule { Kind = ScheduleKind.Daily } };
            Assert.IsFalse(SchedulerService.Sync(job, out string message));
            Assert.AreEqual(SchedulerService.PasswordNeededMessage, message);
        }

        /// <summary>
        /// Trägt eine Aufgabe über die COM-Schnittstelle ein – denselben Weg, den Aufgaben mit
        /// hinterlegtem Kennwort nehmen, hier aber ohne Kennwort für die eigene Sitzung.
        /// Läuft nur mit DATASEND_TEST_SCHEDULER=1.
        /// </summary>
        [TestMethod]
        public void Scheduler_RegistersThroughComInterface() {
            if (Environment.GetEnvironmentVariable("DATASEND_TEST_SCHEDULER") != "1") {
                Assert.Inconclusive("Nur mit DATASEND_TEST_SCHEDULER=1.");
            }
            var job = new SendJob { Id = "test" + Guid.NewGuid().ToString("N"), Name = "COM „äöü“", Schedule = new SendSchedule { Kind = ScheduleKind.Daily } };
            string sid;
            using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent()) {
                sid = identity.User!.Value;
            }
            string xml = TaskXmlBuilder.Build(job, Environment.ProcessPath!, sid, DateTime.Today)!;
            try {
                Assert.IsTrue(SchedulerService.RegisterViaCom(SchedulerService.TaskNameFor(job.Id), xml, null, null, logonType: 3, out string message), message);
                Assert.IsTrue(SchedulerService.RegisteredJobIds().Contains(job.Id));
            } finally {
                SchedulerService.Delete(job.Id);
            }
            Assert.IsFalse(SchedulerService.RegisteredJobIds().Contains(job.Id));
        }

        // --- Anmeldungen aufräumen ---

        [TestMethod]
        public void RemovedTarget_ForgetsItsSignInUnlessAnotherJobUsesIt() {
            SendJob job = JobWithSecrets();
            SendJob copy = JobWithSecrets();
            copy.ExtraTargets[0].TokenId = "tok2";
            TokenStore.Set("tok1", "r1");
            TokenStore.Set("tok2", "r2");
            JobStore.Save(job);
            JobStore.Save(copy);

            // Das Dropbox-Ziel fällt aus beiden Aufträgen weg; tok1 nutzt danach niemand mehr.
            SendJob previous = job.Clone();
            job.ExtraTargets.Clear();
            job.Schedule.Kind = ScheduleKind.Manual;
            JobStore.Save(job);
            JobActivation.Apply(job, previous);

            Assert.IsFalse(TokenStore.Has("tok1"));
            Assert.IsTrue(TokenStore.Has("tok2"));
        }

        [TestMethod]
        public void MarkAllAsSent_RecordsFilesAndHashesWithoutSending() {
            CreateFile("a.pdf");
            CreateFile("b.pdf");
            var job = new SendJob { Sources = new List<string> { Files }, Selection = FileSelection.NotYetSent, DetectByContent = true };
            var problems = new List<string>();

            Assert.AreEqual(2, JobActivation.MarkAllAsSent(job, problems));
            Assert.AreEqual(0, problems.Count);
            JobState state = JobStateStore.Get(job.Id);
            Assert.AreEqual(2, state.SentFiles.Count);
            // Beide Dateien haben denselben Inhalt (Nullen) und damit dieselbe Prüfsumme.
            Assert.AreEqual(1, state.SentHashes.Count);
            Assert.AreEqual(0, FileCollector.Collect(job, state, DateTime.Now).Files.Count);

            JobStateStore.Remove(job.Id);
            Assert.AreEqual(2, FileCollector.Collect(job, JobStateStore.Get(job.Id), DateTime.Now).Files.Count);
        }
    }
}
