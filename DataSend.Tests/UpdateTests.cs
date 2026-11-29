using DataSend.Models;
using DataSend.Pages;
using DataSend.Services;

namespace DataSend.Tests {
    /// <summary>Update aus dem Programm heraus, Signaturprüfung und das Wiederfinden verschobener Aufgaben.</summary>
    [TestClass]
    public class UpdateTests : TestEnvironment {
        private string originalLatest = string.Empty;
        private string originalPrefix = string.Empty;

        [TestInitialize]
        public void RememberAddresses() {
            originalLatest = UpdateChecker.LatestReleaseUrl;
            originalPrefix = UpdateChecker.DownloadPrefix;
        }

        [TestCleanup]
        public void RestoreAddresses() {
            UpdateChecker.LatestReleaseUrl = originalLatest;
            UpdateChecker.DownloadPrefix = originalPrefix;
        }

        [TestMethod]
        public async Task UpdateCheck_FindsTheInstallerOnlyUnderTheReleaseAddress() {
            string assets = "[{\"name\":\"DataSend.exe\",\"browser_download_url\":\"https://github.com/DSchuppelius/datasend/releases/download/v1.3.0/DataSend.exe\"}," +
                            "{\"name\":\"DataSend-Setup-1.3.0.exe\",\"size\":4711,\"digest\":\"sha256:ABCDEF\"," +
                            "\"browser_download_url\":\"https://github.com/DSchuppelius/datasend/releases/download/v1.3.0/DataSend-Setup-1.3.0.exe\"}]";
            string reply = "{\"tag_name\":\"v1.3.0\",\"html_url\":\"https://github.com/DSchuppelius/datasend/releases/tag/v1.3.0\",\"assets\":" + assets + "}";
            using (var server = new LocalHttpServer(call => new LocalHttpServer.Reply { Json = reply })) {
                UpdateChecker.LatestReleaseUrl = server.Url + "/latest";
                UpdateInfo update = (await UpdateChecker.CheckAsync(new Version(1, 2, 0), CancellationToken.None))!;
                StringAssert.EndsWith(update.InstallerUrl, "/v1.3.0/DataSend-Setup-1.3.0.exe");
                Assert.AreEqual("ABCDEF", update.InstallerSha256);
                Assert.AreEqual(4711, update.InstallerSize);

                // Ein Installer, der anderswo liegt, wird nicht angeboten – was auch immer die Antwort behauptet.
                reply = reply.Replace("https://github.com/DSchuppelius/datasend/releases/download/v1.3.0/DataSend-Setup", "https://example.org/DataSend-Setup");
                update = (await UpdateChecker.CheckAsync(new Version(1, 2, 0), CancellationToken.None))!;
                Assert.AreEqual(string.Empty, update.InstallerUrl);

                // Ohne Dateien am Release bleibt es beim Hinweis.
                reply = "{\"tag_name\":\"v1.3.0\",\"html_url\":\"https://github.com/DSchuppelius/datasend/releases/tag/v1.3.0\"}";
                Assert.AreEqual(string.Empty, (await UpdateChecker.CheckAsync(new Version(1, 2, 0), CancellationToken.None))!.InstallerUrl);
            }
        }

        [TestMethod]
        public async Task Download_ChecksAddressAndChecksum() {
            const string content = "kein echter Installer, aber gut genug für die Prüfsumme";
            string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)));
            using (var server = new LocalHttpServer(call => new LocalHttpServer.Reply { Json = content })) {
                UpdateChecker.DownloadPrefix = server.Url + "/dl/";
                var update = new UpdateInfo(new Version(9, 9, 9), "https://github.com/x", server.Url + "/dl/DataSend-Setup-9.9.9.exe", sha.ToLowerInvariant(),
                    System.Text.Encoding.UTF8.GetByteCount(content));
                var seen = new List<int>();

                // Das "laufende Programm" ist hier unsigniert; dann gibt es keine Signatur zu vergleichen.
                string unsigned = CreateFile("unsigniert.exe", 100);
                string file = await UpdateInstaller.DownloadAsync(update, new SyncProgress(seen.Add), unsigned, CancellationToken.None);
                try {
                    Assert.AreEqual(content, File.ReadAllText(file));
                    StringAssert.EndsWith(file, "DataSend-Setup-9.9.9.exe");
                    CollectionAssert.Contains(seen, 100);
                } finally {
                    File.Delete(file);
                }

                // Falsche Prüfsumme: Die Datei wird verworfen.
                InvalidOperationException damaged = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => UpdateInstaller.DownloadAsync(update with { InstallerSha256 = new string('0', 64) }, null, unsigned, CancellationToken.None));
                StringAssert.Contains(damaged.Message, "Prüfsumme");
                Assert.IsFalse(File.Exists(file));

                // Ein signiertes Programm nimmt keinen unsignierten Installer an.
                InvalidOperationException unsignedInstaller = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => UpdateInstaller.DownloadAsync(update, null, Environment.ProcessPath, CancellationToken.None));
                StringAssert.Contains(unsignedInstaller.Message, "nicht signiert");
                Assert.IsFalse(File.Exists(file));

                // Eine Adresse außerhalb des Releases wird gar nicht erst abgerufen.
                int calls = server.Calls.Count;
                await Assert.ThrowsAsync<InvalidOperationException>(
                    () => UpdateInstaller.DownloadAsync(update with { InstallerUrl = server.Url + "/anderswo/x.exe" }, null, unsigned, CancellationToken.None));
                Assert.AreEqual(calls, server.Calls.Count);
            }
        }

        private sealed class SyncProgress : IProgress<int> {
            private readonly Action<int> action;

            public SyncProgress(Action<int> action) {
                this.action = action;
            }

            public void Report(int value) {
                action(value);
            }
        }

        [TestMethod]
        public void Signature_IntactFileYieldsItsSignerAndAChangedFileDoesNot() {
            // Das Testprogramm selbst trägt eine Signatur von Microsoft.
            string signed = Environment.ProcessPath!;
            string? signer = Authenticode.IntactSigner(signed);
            Assert.IsNotNull(signer, $"{signed} sollte signiert sein.");

            string copy = Path.Combine(Root, "kopie.exe");
            File.Copy(signed, copy);
            Assert.AreEqual(signer, Authenticode.IntactSigner(copy));
            UpdateInstaller.Verify(copy, signed);

            // Ein einziges geändertes Byte im Programmteil bricht die Signatur.
            byte[] bytes = File.ReadAllBytes(copy);
            bytes[bytes.Length / 2] ^= 0xFF;
            string changed = Path.Combine(Root, "geaendert.exe");
            File.WriteAllBytes(changed, bytes);
            Assert.IsNull(Authenticode.IntactSigner(changed));
            StringAssert.Contains(Assert.Throws<InvalidOperationException>(() => UpdateInstaller.Verify(changed, signed)).Message, "verändert");

            Assert.IsNull(Authenticode.IntactSigner(CreateFile("text.exe", 500)));
            // Ein unsigniertes Programm (selbst gebaut) hat nichts, womit es vergleichen könnte.
            UpdateInstaller.Verify(changed, CreateFile("eigen.exe", 500));
        }

        [TestMethod]
        public void InstalledCopy_IsRecognizedByTheUninstallEntryOnly() {
            Assert.IsFalse(UpdateInstaller.IsInstallLocation(null));
            Assert.IsFalse(UpdateInstaller.IsInstallLocation(Root));
            Assert.IsNull(UpdateInstaller.InstallModeOf(Root));

            // Das Update muss die Art der Installation beibehalten, sonst entsteht daneben eine zweite.
            Assert.AreEqual("/SILENT /RELAUNCH=1 /CURRENTUSER", UpdateInstaller.LaunchArguments(true));
            Assert.AreEqual("/SILENT /RELAUNCH=1 /ALLUSERS", UpdateInstaller.LaunchArguments(false));
        }

        [TestMethod]
        public void MovedExe_PathsAreReadFromTaskAndAutostart() {
            string xml = "<Task><Actions Context=\"Author\"><Exec>\r\n  <Command>C:\\Program Files\\DataSend\\DataSend.exe</Command>\r\n" +
                         "  <Arguments>/run=abc</Arguments></Exec></Actions></Task>";
            Assert.AreEqual(@"C:\Program Files\DataSend\DataSend.exe", SchedulerService.CommandFromTaskXml(xml));
            Assert.AreEqual(@"C:\Müller & Söhne\DataSend.exe", SchedulerService.CommandFromTaskXml("<Command>\"C:\\Müller &amp; Söhne\\DataSend.exe\"</Command>"));
            Assert.IsNull(SchedulerService.CommandFromTaskXml("<Task />"));

            Assert.AreEqual(@"C:\Program Files\DataSend\DataSend.exe", AgentService.ExeFromCommandLine("\"C:\\Program Files\\DataSend\\DataSend.exe\" /agent /logon"));
            Assert.AreEqual(@"C:\Tools\DataSend.exe", AgentService.ExeFromCommandLine(@"C:\Tools\DataSend.exe /agent"));
            Assert.IsNull(AgentService.ExeFromCommandLine(null));

            Assert.IsTrue(JobActivation.SamePath(@"C:\Tools\DataSend.exe", @"c:\tools\.\DATASEND.EXE"));
            Assert.IsFalse(JobActivation.SamePath(@"C:\Tools\DataSend.exe", @"C:\Program Files\DataSend\DataSend.exe"));
        }

        [TestMethod]
        public void CsvExport_FollowsTheLanguageOfTheInterface() {
            var entry = new RunHistoryEntry {
                JobName = "Bericht", StartTime = new DateTime(2026, 11, 29, 8, 0, 0), EndTime = new DateTime(2026, 11, 29, 8, 0, 4),
                Status = RunStatus.Success, Message = "2 Datei(en) gesendet, 1,2 MB.", Unattended = true
            };
            try {
                string german = HistoryPage.BuildCsv(new[] { entry });
                StringAssert.StartsWith(german, "Start;Ende;Auftrag;Status;Meldung;Ziel;E-Mails;Dateien;Bytes;Automatisch;Dateiliste;Hinweise\r\n");
                StringAssert.Contains(german, ";ja;");

                L.Initialize("en");
                string english = HistoryPage.BuildCsv(new[] { entry });
                StringAssert.StartsWith(english, "Start;End;Job;Status;Message;Target;Emails;Files;Bytes;");
                StringAssert.Contains(english, "2 file(s) sent, 1,2 MB.");
                StringAssert.Contains(english, ";yes;");
            } finally {
                L.Initialize("de");
            }
        }
    }
}
