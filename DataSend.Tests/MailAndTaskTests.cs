using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;
using DataSend.Models;
using DataSend.Services;

namespace DataSend.Tests {
    [TestClass]
    public class PlaceholderFormatterTests {
        private static readonly PlaceholderContext Context = new PlaceholderContext {
            JobName = "Bericht",
            Now = new DateTime(2026, 11, 29, 9, 5, 0),
            Files = new[] {
                new CollectedFile(@"C:\x\a.pdf", 1024, DateTime.UtcNow),
                new CollectedFile(@"C:\x\b & c.pdf", 2048, DateTime.UtcNow)
            },
            Part = 2,
            PartCount = 3
        };

        [TestMethod]
        public void ReplacesKnownPlaceholders() {
            Assert.AreEqual("Bericht 29.11.2026 09:05 – 2 Dateien, 3 KB, Teil 2/3",
                PlaceholderFormatter.Format("{job} {date} {time} – {count} Dateien, {size}, Teil {part}/{parts}", Context));
        }

        [TestMethod]
        public void CustomDateFormatAndYesterday() {
            Assert.AreEqual("2026-11_28.11.2026_KW48", PlaceholderFormatter.Format("{date:yyyy-MM}_{yesterday}_KW{week}", Context));
        }

        [TestMethod]
        public void UnknownPlaceholdersAndBracesStay() {
            Assert.AreEqual("{unbekannt} { } {}", PlaceholderFormatter.Format("{unbekannt} { } {}", Context));
        }

        [TestMethod]
        public void FileList_PlainAndHtml() {
            Assert.AreEqual("  - a.pdf (1 KB)\r\n  - b & c.pdf (2 KB)", PlaceholderFormatter.Format("{files}", Context));
            Assert.AreEqual("<ul><li>a.pdf (1 KB)</li><li>b &amp; c.pdf (2 KB)</li></ul>", PlaceholderFormatter.Format("{files}", Context, html: true));
        }

        [TestMethod]
        public void Html_EncodesInsertedValues() {
            var context = new PlaceholderContext { JobName = "A <b> & C" };
            Assert.AreEqual("<p>A &lt;b&gt; &amp; C</p>", PlaceholderFormatter.Format("<p>{job}</p>", context, html: true));
        }

        [TestMethod]
        public void ExpandPath_ResolvesEnvironmentAndDate() {
            string expanded = PlaceholderFormatter.ExpandPath(@"%TEMP%\{date:yyyy}\x", new DateTime(2026, 3, 1));
            Assert.AreEqual(Environment.ExpandEnvironmentVariables(@"%TEMP%\2026\x"), expanded);
        }
    }

    [TestClass]
    public class MailAddressesTests {
        [TestMethod]
        public void Split_HandlesSeparatorsAndDuplicates() {
            CollectionAssert.AreEqual(new[] { "a@example.org", "b@example.org" },
                MailAddresses.Split(" a@example.org; b@example.org,\r\nA@example.org ;; "));
        }

        [TestMethod]
        public void Invalid_FindsBrokenAddresses() {
            CollectionAssert.AreEqual(new[] { "kein-at", "x@" }, MailAddresses.Invalid("a@example.org; kein-at; x@"));
            Assert.IsFalse(MailAddresses.IsValid(""));
            Assert.IsTrue(MailAddresses.IsValid("Müller <mueller@example.org>"));
        }
    }

    [TestClass]
    public class TaskXmlBuilderTests {
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        private static readonly DateTime Today = new DateTime(2026, 11, 29);

        private static XElement Build(SendSchedule schedule) {
            var job = new SendJob { Id = "abc", Name = "Bericht & Co", Schedule = schedule };
            string? xml = TaskXmlBuilder.Build(job, @"C:\Program Files\DataSend\DataSend.exe", "S-1-5-21-1", Today);
            Assert.IsNotNull(xml);
            return XDocument.Parse(xml.Substring(xml.IndexOf("<Task", StringComparison.Ordinal))).Root!;
        }

        [TestMethod]
        public void Action_StartsExeWithJobId() {
            XElement task = Build(new SendSchedule { Kind = ScheduleKind.Daily, Hour = 7, Minute = 30 });
            XElement exec = task.Descendants(Ns + "Exec").Single();
            Assert.AreEqual(@"C:\Program Files\DataSend\DataSend.exe", exec.Element(Ns + "Command")!.Value);
            Assert.AreEqual("/run=abc", exec.Element(Ns + "Arguments")!.Value);
            Assert.AreEqual("true", task.Descendants(Ns + "StartWhenAvailable").Single().Value);
            Assert.AreEqual("InteractiveToken", task.Descendants(Ns + "LogonType").Single().Value);
            Assert.AreEqual("2026-11-29T07:30:00", task.Descendants(Ns + "StartBoundary").Single().Value);
        }

        [TestMethod]
        public void Weekly_ListsSelectedDays() {
            XElement task = Build(new SendSchedule {
                Kind = ScheduleKind.Weekly,
                DaysOfWeek = new List<DayOfWeek> { DayOfWeek.Friday, DayOfWeek.Monday }
            });
            var days = task.Descendants(Ns + "DaysOfWeek").Single().Elements().Select(e => e.Name.LocalName).ToList();
            CollectionAssert.AreEqual(new[] { "Monday", "Friday" }, days);
        }

        [TestMethod]
        public void Monthly_DaysAndLast() {
            XElement task = Build(new SendSchedule { Kind = ScheduleKind.Monthly, DaysOfMonth = new List<int> { 15, 1 }, LastDayOfMonth = true });
            var days = task.Descendants(Ns + "Day").Select(e => e.Value).ToList();
            CollectionAssert.AreEqual(new[] { "1", "15", "Last" }, days);
            Assert.AreEqual(12, task.Descendants(Ns + "Months").Single().Elements().Count());
        }

        [TestMethod]
        public void MonthlyWeekday_ThirdFriday() {
            XElement task = Build(new SendSchedule { Kind = ScheduleKind.MonthlyWeekday, WeekOfMonth = 3, Weekday = DayOfWeek.Friday });
            XElement schedule = task.Descendants(Ns + "ScheduleByMonthDayOfWeek").Single();
            Assert.AreEqual("3", schedule.Descendants(Ns + "Week").Single().Value);
            Assert.AreEqual("Friday", schedule.Element(Ns + "DaysOfWeek")!.Elements().Single().Name.LocalName);
        }

        [TestMethod]
        public void Interval_RepeatsWithinDay() {
            XElement task = Build(new SendSchedule { Kind = ScheduleKind.Interval, IntervalMinutes = 90 });
            Assert.AreEqual("PT1H30M", task.Descendants(Ns + "Interval").Single().Value);
            Assert.AreEqual("P1D", task.Descendants(Ns + "Duration").Single().Value);
        }

        [TestMethod]
        public void Once_UsesItsOwnDate() {
            XElement task = Build(new SendSchedule { Kind = ScheduleKind.Once, OnceDate = new DateTime(2027, 1, 2), Hour = 6 });
            Assert.AreEqual("2027-01-02T06:00:00", task.Descendants(Ns + "TimeTrigger").Single().Element(Ns + "StartBoundary")!.Value);
        }

        [TestMethod]
        public void ManualLogonAndWatch_NeedNoTask() {
            foreach (ScheduleKind kind in new[] { ScheduleKind.Manual, ScheduleKind.AtLogon, ScheduleKind.Watch }) {
                var job = new SendJob { Schedule = new SendSchedule { Kind = kind } };
                Assert.IsNull(TaskXmlBuilder.Build(job, "x.exe", "S-1", Today), kind.ToString());
                Assert.IsFalse(SchedulerService.NeedsTask(job), kind.ToString());
            }
        }

        /// <summary>
        /// Legt wirklich Aufgaben in der Windows-Aufgabenplanung an und entfernt sie wieder.
        /// Läuft nur mit DATASEND_TEST_SCHEDULER=1, damit ein normaler Testlauf das System nicht anfasst.
        /// </summary>
        [TestMethod]
        public void Scheduler_AcceptsEveryTriggerKind() {
            if (Environment.GetEnvironmentVariable("DATASEND_TEST_SCHEDULER") != "1") {
                Assert.Inconclusive("Nur mit DATASEND_TEST_SCHEDULER=1.");
            }

            var schedules = new[] {
                new SendSchedule { Kind = ScheduleKind.Once, OnceDate = DateTime.Today.AddYears(1) },
                new SendSchedule { Kind = ScheduleKind.Interval, IntervalMinutes = 90 },
                new SendSchedule { Kind = ScheduleKind.Daily },
                new SendSchedule { Kind = ScheduleKind.Weekly, DaysOfWeek = new List<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Sunday } },
                new SendSchedule { Kind = ScheduleKind.Monthly, DaysOfMonth = new List<int> { 1, 15 }, LastDayOfMonth = true },
                new SendSchedule { Kind = ScheduleKind.MonthlyWeekday, WeekOfMonth = 3, Weekday = DayOfWeek.Friday },
                new SendSchedule { Kind = ScheduleKind.MonthlyWeekday, WeekOfMonth = 5, Weekday = DayOfWeek.Monday }
            };

            foreach (SendSchedule schedule in schedules) {
                var job = new SendJob { Id = "test" + Guid.NewGuid().ToString("N"), Name = "Test „äöü“ & <Co>", Schedule = schedule };
                try {
                    Assert.IsTrue(SchedulerService.Sync(job, out string message), $"{ScheduleCalculator.Describe(schedule)}: {message}");
                    Assert.IsTrue(SchedulerService.RegisteredJobIds().Contains(job.Id), ScheduleCalculator.Describe(schedule));
                } finally {
                    SchedulerService.Delete(job.Id);
                }
                Assert.IsFalse(SchedulerService.RegisteredJobIds().Contains(job.Id));
            }
        }
    }

    /// <summary>Sendet über MailKit an einen SMTP-Server, der nur für den Test auf localhost lauscht.</summary>
    [TestClass]
    public class SmtpMailTransportTests : TestEnvironment {
        [TestMethod]
        public async Task SendsMessageWithAttachmentOverSmtp() {
            string attachment = CreateFile("bericht.pdf", 300);
            using (var server = new FakeSmtpServer()) {
                var settings = new AppSettings { SmtpHost = "127.0.0.1", SmtpPort = server.Port, SmtpSecurity = SmtpSecurity.None, SmtpTimeoutSeconds = 10 };
                var mail = new OutgoingMail {
                    FromAddress = "versand@example.org",
                    FromName = "Versand",
                    To = new List<string> { "a@example.org" },
                    Bcc = new List<string> { "geheim@example.org" },
                    ReplyTo = new List<string> { "antwort@example.org" },
                    Subject = "Bericht Größe",
                    Body = "Hallo",
                    Priority = MailPriority.High,
                    RequestReadReceipt = true,
                    Attachments = new List<MailAttachment> { new MailAttachment(attachment, "Umbenannt.pdf") }
                };

                await new SmtpMailTransport().SendAsync(mail, settings, CancellationToken.None);
                string data = await server.Completed.WaitAsync(TimeSpan.FromSeconds(10));

                CollectionAssert.AreEquivalent(new[] { "<a@example.org>", "<geheim@example.org>" }, server.Recipients);
                StringAssert.Contains(data, "From: Versand <versand@example.org>");
                StringAssert.Contains(data, "Reply-To: antwort@example.org");
                StringAssert.Contains(data, "Importance: high");
                StringAssert.Contains(data, "Disposition-Notification-To: versand@example.org");
                StringAssert.Contains(data, "Umbenannt.pdf");
                Assert.IsFalse(data.Contains("geheim@example.org"), "Bcc-Empfänger dürfen nicht in den Kopfzeilen stehen.");
            }
        }

        private static OutgoingMail SimpleMail() {
            return new OutgoingMail { FromAddress = "box@example.org", To = new List<string> { "a@example.org" }, Subject = "Test", Body = "Hallo" };
        }

        [TestMethod]
        public async Task OAuth_Google_AuthenticatesWithAccessTokenInsteadOfPassword() {
            using (var tokens = new LocalHttpServer(call => {
                Assert.AreEqual("refresh_token", call.Form["grant_type"]);
                Assert.AreEqual("CLIENT", call.Form["client_id"]);
                Assert.AreEqual("SECRET", call.Form["client_secret"]);
                return call.Form["refresh_token"] == "RT"
                    ? LocalHttpServer.Reply.Ok("{\"access_token\":\"AT-MAIL\"}")
                    : LocalHttpServer.Reply.Error(400, "{\"error\":\"invalid_grant\",\"error_description\":\"Token has been expired or revoked.\"}");
            }))
            using (var server = new FakeSmtpServer { ExpectedToken = "AT-MAIL" }) {
                DataSend.Services.Transfers.CloudEndpoints.GoogleToken = tokens.Url + "/token";
                try {
                    var settings = new AppSettings {
                        SmtpHost = "127.0.0.1", SmtpPort = server.Port, SmtpSecurity = SmtpSecurity.None, SmtpTimeoutSeconds = 10,
                        SmtpAuth = SmtpAuthMode.Google, SmtpUser = "box@example.org", SmtpOAuthClientId = "CLIENT",
                        SmtpOAuthSecretEncrypted = SecureSettings.Encrypt("SECRET"),
                        // Ein altes Passwort darf bei OAuth keine Rolle mehr spielen.
                        SmtpPasswordEncrypted = SecureSettings.Encrypt("altes-passwort")
                    };
                    DataSend.Services.Transfers.TokenStore.Set(AppSettings.SmtpTokenId, "RT");

                    await new SmtpMailTransport().SendAsync(SimpleMail(), settings, CancellationToken.None);
                    await server.Completed.WaitAsync(TimeSpan.FromSeconds(10));

                    Assert.AreEqual("XOAUTH2", server.AuthMechanism);
                    Assert.AreEqual("user=box@example.org\u0001auth=Bearer AT-MAIL\u0001\u0001", server.AuthPayload);
                    CollectionAssert.AreEqual(new[] { "<a@example.org>" }, server.Recipients);

                    // Widerrufene Anmeldung: klare Meldung, wo neu anzumelden ist.
                    DataSend.Services.Transfers.TokenStore.Set(AppSettings.SmtpTokenId, "ABGELAUFEN");
                    InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                        () => SmtpMailTransport.GetOAuthTokenAsync(settings, CancellationToken.None));
                    StringAssert.Contains(ex.Message, "in den Einstellungen neu anmelden");
                } finally {
                    DataSend.Services.Transfers.CloudEndpoints.Reset();
                }
            }
        }

        [TestMethod]
        public async Task OAuth_Microsoft_AsksForMailScopeAndKeepsRotatedToken() {
            using (var tokens = new LocalHttpServer(call => {
                Assert.AreEqual("mandant/oauth2/v2.0/token", call.Path);
                Assert.AreEqual("https://outlook.office.com/SMTP.Send offline_access", call.Form["scope"]);
                Assert.AreEqual("RT0", call.Form["refresh_token"]);
                return LocalHttpServer.Reply.Ok("{\"access_token\":\"AT-MS\",\"refresh_token\":\"RT1\"}");
            }))
            using (var server = new FakeSmtpServer { ExpectedToken = "AT-MS" }) {
                DataSend.Services.Transfers.CloudEndpoints.MicrosoftLogin = tokens.Url;
                try {
                    var settings = new AppSettings {
                        SmtpHost = "127.0.0.1", SmtpPort = server.Port, SmtpSecurity = SmtpSecurity.None, SmtpTimeoutSeconds = 10,
                        SmtpAuth = SmtpAuthMode.Microsoft, SmtpUser = "box@example.org", SmtpOAuthClientId = "APP", SmtpOAuthTenant = "mandant"
                    };
                    DataSend.Services.Transfers.TokenStore.Set(AppSettings.SmtpTokenId, "RT0");

                    await new SmtpMailTransport().SendAsync(SimpleMail(), settings, CancellationToken.None);
                    await server.Completed.WaitAsync(TimeSpan.FromSeconds(10));

                    StringAssert.Contains(server.AuthPayload, "auth=Bearer AT-MS");
                    Assert.AreEqual("RT1", DataSend.Services.Transfers.TokenStore.Get(AppSettings.SmtpTokenId));
                    Assert.AreEqual(0, tokens.Failures.Count, string.Join("; ", tokens.Failures));
                } finally {
                    DataSend.Services.Transfers.CloudEndpoints.Reset();
                }
            }
        }

        [TestMethod]
        public async Task OAuth_WithoutSignInOrClientId_SaysWhatIsMissing() {
            var settings = new AppSettings { SmtpHost = "127.0.0.1", SmtpAuth = SmtpAuthMode.Microsoft, SmtpUser = "box@example.org" };
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => SmtpMailTransport.GetOAuthTokenAsync(settings, CancellationToken.None));
            StringAssert.Contains(ex.Message, "Client-ID");

            settings.SmtpOAuthClientId = "APP";
            ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SmtpMailTransport.GetOAuthTokenAsync(settings, CancellationToken.None));
            StringAssert.Contains(ex.Message, "noch niemand angemeldet");
        }

        [TestMethod]
        public async Task TestConnection_FailsFastWithoutServer() {
            int port;
            using (var probe = new TcpListener(IPAddress.Loopback, 0)) {
                probe.Start();
                port = ((IPEndPoint)probe.LocalEndpoint).Port;
            }
            var settings = new AppSettings { SmtpHost = "127.0.0.1", SmtpPort = port, SmtpSecurity = SmtpSecurity.None, SmtpTimeoutSeconds = 5 };
            await Assert.ThrowsAsync<SocketException>(() => SmtpMailTransport.TestConnectionAsync(settings, CancellationToken.None));
        }

        private sealed class FakeSmtpServer : IDisposable {
            private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly TaskCompletionSource<string> completed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

            public FakeSmtpServer() {
                listener.Start();
                _ = ServeAsync();
            }

            public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
            public List<string> Recipients { get; } = new List<string>();
            public Task<string> Completed => completed.Task;

            /// <summary>Gesetzt: Der Server verlangt die Anmeldung per OAuth mit genau diesem Zugriffstoken.</summary>
            public string? ExpectedToken { get; set; }
            public string AuthMechanism { get; private set; } = string.Empty;
            public string AuthPayload { get; private set; } = string.Empty;

            private async Task ServeAsync() {
                try {
                    using (TcpClient client = await listener.AcceptTcpClientAsync())
                    using (NetworkStream stream = client.GetStream())
                    using (var reader = new StreamReader(stream, Encoding.Latin1))
                    using (var writer = new StreamWriter(stream, Encoding.Latin1) { NewLine = "\r\n", AutoFlush = true }) {
                        await writer.WriteLineAsync("220 localhost ESMTP");
                        var data = new StringBuilder();
                        string? line;
                        while ((line = await reader.ReadLineAsync()) != null) {
                            if (line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase) && ExpectedToken != null) {
                                await writer.WriteLineAsync("250-localhost");
                                await writer.WriteLineAsync("250 AUTH XOAUTH2 PLAIN LOGIN");
                            } else if (line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase) || line.StartsWith("HELO", StringComparison.OrdinalIgnoreCase)) {
                                await writer.WriteLineAsync("250 localhost");
                            } else if (line.StartsWith("AUTH ", StringComparison.OrdinalIgnoreCase)) {
                                string[] parts = line.Split(' ');
                                AuthMechanism = parts[1];
                                string payload = parts.Length > 2 ? parts[2] : string.Empty;
                                if (payload.Length == 0) {
                                    await writer.WriteLineAsync("334 ");
                                    payload = await reader.ReadLineAsync() ?? string.Empty;
                                }
                                AuthPayload = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
                                bool accepted = AuthMechanism == "XOAUTH2" && AuthPayload.Contains("auth=Bearer " + ExpectedToken, StringComparison.Ordinal);
                                await writer.WriteLineAsync(accepted ? "235 2.7.0 Accepted" : "535 5.7.8 Username and Password not accepted");
                            } else if (line.StartsWith("RCPT TO:", StringComparison.OrdinalIgnoreCase)) {
                                Recipients.Add(line.Substring(8).Trim().Split(' ')[0]);
                                await writer.WriteLineAsync("250 OK");
                            } else if (line.StartsWith("DATA", StringComparison.OrdinalIgnoreCase)) {
                                await writer.WriteLineAsync("354 Go ahead");
                                while ((line = await reader.ReadLineAsync()) != null && line != ".") {
                                    data.AppendLine(line);
                                }
                                await writer.WriteLineAsync("250 OK");
                            } else if (line.StartsWith("QUIT", StringComparison.OrdinalIgnoreCase)) {
                                await writer.WriteLineAsync("221 Bye");
                                break;
                            } else {
                                await writer.WriteLineAsync("250 OK");
                            }
                        }
                        completed.TrySetResult(data.ToString());
                    }
                } catch (Exception ex) {
                    completed.TrySetException(ex);
                }
            }

            public void Dispose() {
                listener.Stop();
            }
        }
    }
}
