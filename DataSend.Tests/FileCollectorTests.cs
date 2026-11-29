using DataSend.Models;
using DataSend.Services;

namespace DataSend.Tests {
    [TestClass]
    public class FileCollectorTests : TestEnvironment {
        private static readonly DateTime Now = new DateTime(2026, 11, 29, 12, 0, 0);

        private SendJob Job(params string[] sources) {
            return new SendJob { Name = "Test", Sources = sources.ToList() };
        }

        private static List<string> Names(CollectResult result) {
            return result.Files.Select(f => f.Name).ToList();
        }

        [TestMethod]
        public void Folder_ReturnsAllFilesSortedByPath() {
            CreateFile("b.pdf");
            CreateFile("a.txt");
            CollectResult result = FileCollector.Collect(Job(Files), new JobState(), Now);
            CollectionAssert.AreEqual(new[] { "a.txt", "b.pdf" }, Names(result));
            Assert.AreEqual(0, result.Warnings.Count);
        }

        [TestMethod]
        public void Wildcard_FiltersByPattern() {
            CreateFile("a.pdf");
            CreateFile("b.txt");
            CollectResult result = FileCollector.Collect(Job(Path.Combine(Files, "*.pdf")), new JobState(), Now);
            CollectionAssert.AreEqual(new[] { "a.pdf" }, Names(result));
        }

        [TestMethod]
        public void Subfolders_OnlyWhenRequested() {
            CreateFile("top.pdf");
            CreateFile(@"sub\deep.pdf");
            SendJob job = Job(Path.Combine(Files, "*.pdf"));
            Assert.AreEqual(1, FileCollector.Collect(job, new JobState(), Now).Files.Count);
            job.IncludeSubfolders = true;
            Assert.AreEqual(2, FileCollector.Collect(job, new JobState(), Now).Files.Count);
        }

        [TestMethod]
        public void SameFileFromTwoSources_IsCollectedOnce() {
            string path = CreateFile("a.pdf");
            CollectResult result = FileCollector.Collect(Job(Files, path), new JobState(), Now);
            Assert.AreEqual(1, result.Files.Count);
        }

        [TestMethod]
        public void MissingSource_IsReportedAsWarning() {
            CollectResult result = FileCollector.Collect(Job(Path.Combine(Files, "fehlt.pdf")), new JobState(), Now);
            Assert.AreEqual(0, result.Files.Count);
            Assert.AreEqual(1, result.Warnings.Count);
            StringAssert.Contains(result.Warnings[0], "Quelle nicht gefunden");
        }

        [TestMethod]
        public void DatePlaceholderInPath_IsResolved() {
            CreateFile(@"2026-11\bericht.pdf");
            CreateFile(@"2026-10\alt.pdf");
            CollectResult result = FileCollector.Collect(Job(Path.Combine(Files, "{date:yyyy-MM}")), new JobState(), Now);
            CollectionAssert.AreEqual(new[] { "bericht.pdf" }, Names(result));
        }

        [TestMethod]
        public void ExcludePatterns_ByNameAndByPath() {
            CreateFile("a.pdf");
            CreateFile("a.tmp");
            CreateFile("~$a.docx");
            CreateFile(@"alt\b.pdf");
            SendJob job = Job(Files);
            job.IncludeSubfolders = true;
            job.ExcludePatterns = @"*.tmp; ~$*; *\alt\*";
            CollectionAssert.AreEqual(new[] { "a.pdf" }, Names(FileCollector.Collect(job, new JobState(), Now)));
        }

        [TestMethod]
        public void NameRegex_KeepsOnlyMatchingNames() {
            CreateFile("Rechnung_202611.pdf");
            CreateFile("rechnung_202612.PDF");
            CreateFile("Rechnung_2026.pdf");
            CreateFile("Rechnung_202611_Entwurf.pdf");
            CreateFile("Angebot_202611.pdf");
            SendJob job = Job(Files);
            job.NameRegex = @"^Rechnung_\d{6}\.pdf$";
            // Groß-/Kleinschreibung zählt nicht, wie bei Dateinamen unter Windows üblich.
            CollectionAssert.AreEqual(new[] { "Rechnung_202611.pdf", "rechnung_202612.PDF" },
                Names(FileCollector.Collect(job, new JobState(), Now)));

            // Ohne Anker genügt ein Treffer irgendwo im Namen.
            job.NameRegex = @"\d{6}";
            job.ExcludeRegex = "_Entwurf|^Angebot";
            CollectionAssert.AreEqual(new[] { "Rechnung_202611.pdf", "rechnung_202612.PDF" },
                Names(FileCollector.Collect(job, new JobState(), Now)));
        }

        [TestMethod]
        public void NameRegex_MatchesNameNotPath_AndCombinesWithWildcards() {
            CreateFile(@"Rechnungen\a.pdf");
            CreateFile(@"Rechnungen\Rechnung1.pdf");
            CreateFile(@"Rechnungen\Rechnung2.txt");
            SendJob job = Job(Path.Combine(Files, "*.pdf"));
            job.IncludeSubfolders = true;
            job.NameRegex = "^Rechnung";
            CollectionAssert.AreEqual(new[] { "Rechnung1.pdf" }, Names(FileCollector.Collect(job, new JobState(), Now)));
        }

        [TestMethod]
        public void InvalidRegex_StopsInsteadOfSendingUnfiltered() {
            CreateFile("a.pdf");
            SendJob job = Job(Files);
            job.NameRegex = "Rechnung(";
            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => FileCollector.Collect(job, new JobState(), Now));
            StringAssert.Contains(ex.Message, "ungültig");
            Assert.IsNotNull(FileCollector.RegexError("["));
            Assert.IsNull(FileCollector.RegexError(@"^\d+$"));
            Assert.IsNull(FileCollector.RegexError("  "));
        }

        [TestMethod]
        public void RunawayRegex_IsReportedInsteadOfHanging() {
            CreateFile(new string('a', 40) + "!.pdf");
            SendJob job = Job(Files);
            job.NameRegex = "^(a+)+$";
            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => FileCollector.Collect(job, new JobState(), Now));
            StringAssert.Contains(ex.Message, "zu lange");
        }

        [TestMethod]
        public void ChangedSinceLastSend_SkipsOlderFiles() {
            DateTime lastSend = Now.ToUniversalTime().AddHours(-1);
            CreateFile("alt.pdf", lastWriteUtc: lastSend.AddMinutes(-5));
            CreateFile("neu.pdf", lastWriteUtc: lastSend.AddMinutes(5));
            SendJob job = Job(Files);
            job.Selection = FileSelection.ChangedSinceLastSend;

            CollectionAssert.AreEqual(new[] { "neu.pdf" }, Names(FileCollector.Collect(job, new JobState { LastSuccessUtc = lastSend }, Now)));
            // Vor dem ersten Versand gilt alles als neu.
            Assert.AreEqual(2, FileCollector.Collect(job, new JobState(), Now).Files.Count);
        }

        [TestMethod]
        public void NotYetSent_ResendsFileOnlyAfterChange() {
            string path = CreateFile("a.pdf", lastWriteUtc: Now.ToUniversalTime().AddHours(-2));
            SendJob job = Job(Files);
            job.Selection = FileSelection.NotYetSent;

            CollectedFile first = FileCollector.Collect(job, new JobState(), Now).Files.Single();
            var state = new JobState();
            state.SentFiles[first.Path] = first.Fingerprint;
            Assert.AreEqual(0, FileCollector.Collect(job, state, Now).Files.Count);

            File.WriteAllBytes(path, new byte[99]);
            File.SetLastWriteTimeUtc(path, Now.ToUniversalTime().AddHours(-1));
            Assert.AreEqual(1, FileCollector.Collect(job, state, Now).Files.Count);
        }

        [TestMethod]
        public void WatchJob_TreatsAllAsNotYetSent() {
            SendJob job = Job(Files);
            job.Schedule.Kind = ScheduleKind.Watch;
            Assert.AreEqual(FileSelection.NotYetSent, FileCollector.EffectiveSelection(job));
            job.Selection = FileSelection.ChangedSinceLastSend;
            Assert.AreEqual(FileSelection.ChangedSinceLastSend, FileCollector.EffectiveSelection(job));
        }

        [TestMethod]
        public void AgeFilters_UseLastWriteTime() {
            DateTime nowUtc = Now.ToUniversalTime();
            CreateFile("frisch.pdf", lastWriteUtc: nowUtc.AddMinutes(-2));
            CreateFile("passt.pdf", lastWriteUtc: nowUtc.AddDays(-1));
            CreateFile("uralt.pdf", lastWriteUtc: nowUtc.AddDays(-40));
            SendJob job = Job(Files);
            job.MinAgeMinutes = 10;
            job.MaxAgeDays = 30;
            CollectionAssert.AreEqual(new[] { "passt.pdf" }, Names(FileCollector.Collect(job, new JobState(), Now)));
        }

        [TestMethod]
        public void MaxFileSize_SkipsWithWarning() {
            CreateFile("klein.pdf", size: 100);
            CreateFile("gross.pdf", size: 2 * 1024 * 1024);
            SendJob job = Job(Files);
            job.MaxFileSizeMb = 1;
            CollectResult result = FileCollector.Collect(job, new JobState(), Now);
            CollectionAssert.AreEqual(new[] { "klein.pdf" }, Names(result));
            StringAssert.Contains(result.Warnings.Single(), "gross.pdf");
        }

        [TestMethod]
        public void NewestCount_KeepsMostRecentFiles() {
            DateTime nowUtc = Now.ToUniversalTime();
            CreateFile("1.pdf", lastWriteUtc: nowUtc.AddDays(-3));
            CreateFile("2.pdf", lastWriteUtc: nowUtc.AddDays(-2));
            CreateFile("3.pdf", lastWriteUtc: nowUtc.AddDays(-1));
            SendJob job = Job(Files);
            job.NewestCount = 2;
            CollectionAssert.AreEqual(new[] { "2.pdf", "3.pdf" }, Names(FileCollector.Collect(job, new JobState(), Now)));
        }

        [TestMethod]
        public void LockedFile_IsSkippedWithWarning() {
            string path = CreateFile("offen.pdf");
            CreateFile("frei.pdf");
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
                CollectResult result = FileCollector.Collect(Job(Files), new JobState(), Now);
                CollectionAssert.AreEqual(new[] { "frei.pdf" }, Names(result));
                StringAssert.Contains(result.Warnings.Single(), "offen.pdf");
            }
        }

        [TestMethod]
        public void WatchTargets_DeriveFolderAndFilter() {
            SendJob job = Job(Files, Path.Combine(Files, "*.pdf"), Path.Combine(Files, "kommt-noch.csv"));
            job.IncludeSubfolders = true;
            List<FileCollector.WatchTarget> targets = FileCollector.WatchTargets(job, Now);

            Assert.AreEqual(new FileCollector.WatchTarget(Files, "*", true), targets[0]);
            Assert.AreEqual(new FileCollector.WatchTarget(Files, "*.pdf", true), targets[1]);
            Assert.AreEqual(new FileCollector.WatchTarget(Files, "kommt-noch.csv", false), targets[2]);
        }
    }

    [TestClass]
    public class AttachmentPlannerTests {
        private static CollectedFile File(string name, long size) {
            return new CollectedFile(@"C:\x\" + name, size, DateTime.UtcNow);
        }

        [TestMethod]
        public void UnderLimit_OneMail() {
            var warnings = new List<string>();
            var parts = AttachmentPlanner.Plan(new[] { File("a", 40), File("b", 50) }, 100, true, warnings);
            Assert.AreEqual(1, parts.Count);
            Assert.AreEqual(2, parts[0].Count);
        }

        [TestMethod]
        public void OverLimit_SplitsInOrder() {
            var warnings = new List<string>();
            var parts = AttachmentPlanner.Plan(new[] { File("a", 60), File("b", 30), File("c", 50), File("d", 50) }, 100, true, warnings);
            Assert.AreEqual(2, parts.Count);
            CollectionAssert.AreEqual(new[] { "a", "b" }, parts[0].Select(f => f.Name).ToList());
            CollectionAssert.AreEqual(new[] { "c", "d" }, parts[1].Select(f => f.Name).ToList());
        }

        [TestMethod]
        public void SingleFileOverLimit_IsSkippedWithWarning() {
            var warnings = new List<string>();
            var parts = AttachmentPlanner.Plan(new[] { File("riese", 500), File("b", 30) }, 100, true, warnings);
            Assert.AreEqual(1, parts.Count);
            Assert.AreEqual("b", parts[0].Single().Name);
            StringAssert.Contains(warnings.Single(), "riese");
        }

        [TestMethod]
        public void OverLimit_WithoutSplit_Throws() {
            Assert.ThrowsExactly<InvalidOperationException>(
                () => AttachmentPlanner.Plan(new[] { File("a", 60), File("b", 60) }, 100, false, new List<string>()));
        }

        [TestMethod]
        public void NoLimit_OneMail() {
            var parts = AttachmentPlanner.Plan(new[] { File("a", long.MaxValue / 4), File("b", 1) }, 0, true, new List<string>());
            Assert.AreEqual(1, parts.Count);
        }
    }
}
