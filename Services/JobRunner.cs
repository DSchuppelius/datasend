using System.IO.Compression;
using System.Text;
using DataSend.Models;
using DataSend.Services.Transfers;

namespace DataSend.Services {
    public sealed class RunOptions {
        /// <summary>Lauf aus der Aufgabenplanung, ohne Fenster.</summary>
        public bool Unattended { get; set; }

        /// <summary>Vorschau: Dateien ermitteln und E-Mails aufbereiten, aber nichts senden oder verändern.</summary>
        public bool DryRun { get; set; }
    }

    /// <summary>
    /// Führt einen Auftrag aus: Dateien ermitteln, per E-Mail senden oder an das Ziel übertragen,
    /// nachbereiten und den Lauf im Verlauf festhalten.
    /// </summary>
    public sealed class JobRunner {
        private readonly IMailTransport transport;
        private readonly AppSettings settings;
        private readonly Func<TransferKind, IFileTransport> fileTransports;

        /// <param name="fileTransports">Liefert den Übertragungsweg je Zielart; Tests setzen hier Attrappen ein.</param>
        public JobRunner(IMailTransport transport, AppSettings settings, Func<TransferKind, IFileTransport>? fileTransports = null) {
            this.transport = transport;
            this.settings = settings;
            this.fileTransports = fileTransports ?? FileTransports.Create;
        }

        /// <summary>Wartezeit zwischen zwei Versuchen; Tests ersetzen sie durch eine ohne Warten.</summary>
        internal Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

        /// <summary>Uhr des Laufs; Tests stellen sie fest.</summary>
        internal Func<DateTime> Clock { get; set; } = () => DateTime.Now;

        public async Task<RunHistoryEntry> RunAsync(SendJob job, RunOptions options, IProgress<string>? progress, CancellationToken cancellationToken) {
            DateTime start = Clock();
            var entry = new RunHistoryEntry {
                JobId = job.Id,
                JobName = job.Name,
                StartTime = start,
                Unattended = options.Unattended,
                DryRun = options.DryRun,
                Recipients = FileTransports.Describe(job)
            };

            try {
                await ExecuteAsync(job, options, entry, start, progress, cancellationToken).ConfigureAwait(false);
            } catch (OperationCanceledException) {
                entry.Status = RunStatus.Error;
                entry.Message = "Abgebrochen.";
            } catch (Exception ex) {
                Logger.Error(ex, "JobRunner");
                entry.Status = RunStatus.Error;
                entry.Message = Describe(ex);
            }

            entry.EndTime = Clock();
            Logger.Info($"Auftrag '{job.Name}': {entry.Status} – {entry.Message}", "JobRunner");

            if (!options.DryRun) {
                // Überwachung und Intervall laufen ständig; "nichts zu senden" würde den Verlauf fluten.
                bool routineSkip = entry.Status == RunStatus.Skipped && options.Unattended
                    && (job.Schedule.Kind == ScheduleKind.Watch || job.Schedule.Kind == ScheduleKind.Interval);
                if (!routineSkip) {
                    HistoryStore.Append(entry);
                }
                if (entry.Status == RunStatus.Error) {
                    await SendErrorMailAsync(job, entry).ConfigureAwait(false);
                }
            }
            return entry;
        }

        private async Task ExecuteAsync(SendJob job, RunOptions options, RunHistoryEntry entry, DateTime start,
            IProgress<string>? progress, CancellationToken cancellationToken) {
            Validate(job);

            if (!options.DryRun && !string.IsNullOrWhiteSpace(job.PreCommand)) {
                progress?.Report("Befehl vor dem Lauf wird ausgeführt …");
                CommandResult before = await CommandRunner.RunAsync(job.PreCommand, job, null, cancellationToken).ConfigureAwait(false);
                if (before.ExitCode != 0) {
                    throw new InvalidOperationException($"Der Befehl vor dem Lauf ist gescheitert ({before.Describe()}). Es wurde nichts gesendet.");
                }
            }

            progress?.Report("Dateien werden ermittelt …");
            JobState state = JobStateStore.Get(job.Id);
            CollectResult collected = FileCollector.Collect(job, state, start);
            entry.Warnings.AddRange(collected.Warnings);

            string tempDirectory = Path.Combine(Path.GetTempPath(), "DataSend", Guid.NewGuid().ToString("N"));
            try {
                List<TransferTarget> targets = job.AllTargets();
                // Ohne Dateien entscheidet das letzte Ziel (die E-Mail, wenn es eine gibt), was geschieht.
                if (targets.Count == 1 || collected.Files.Count == 0) {
                    TransferTarget only = targets[targets.Count - 1];
                    if (only.Kind == TransferKind.Mail) {
                        await SendByMailAsync(job, options, entry, start, collected.Files, tempDirectory, false, progress, cancellationToken).ConfigureAwait(false);
                    } else {
                        await TransferAsync(job, only, options, entry, start, collected.Files, tempDirectory, false, progress, cancellationToken).ConfigureAwait(false);
                    }
                } else {
                    await DeliverToAllAsync(job, targets, options, entry, start, collected.Files, tempDirectory, progress, cancellationToken).ConfigureAwait(false);
                }
            } finally {
                TryDeleteDirectory(tempDirectory);
            }

            bool succeeded = entry.Status == RunStatus.Success || entry.Status == RunStatus.Warning;
            if (!options.DryRun && succeeded && !string.IsNullOrWhiteSpace(job.PostCommand)) {
                progress?.Report("Befehl nach dem Lauf wird ausgeführt …");
                CommandResult after = await CommandRunner.RunAsync(job.PostCommand, job, entry, cancellationToken).ConfigureAwait(false);
                if (after.ExitCode != 0) {
                    entry.Warnings.Add($"Die Dateien sind raus, aber der Befehl nach dem Lauf ist gescheitert ({after.Describe()}).");
                    entry.Status = RunStatus.Warning;
                }
            }
        }

        // --- Mehrere Ziele ---

        /// <summary>
        /// Beliefert jedes Ziel der Reihe nach. Als gesendet gilt nur, was überall angekommen ist;
        /// bricht ein Ziel ab, kommen die Dateien beim nächsten Lauf für alle Ziele wieder.
        /// </summary>
        private async Task DeliverToAllAsync(SendJob job, List<TransferTarget> targets, RunOptions options, RunHistoryEntry entry, DateTime start,
            List<CollectedFile> files, string tempDirectory, IProgress<string>? progress, CancellationToken cancellationToken) {
            HashSet<string>? everywhere = null;
            string? failure = null;

            for (int i = 0; i < targets.Count; i++) {
                TransferTarget target = targets[i];
                string label = $"Ziel {i + 1} ({FileTransports.KindName(target.Kind)})";
                var part = new RunHistoryEntry { Recipients = FileTransports.Describe(job, target) };
                string partTemp = Path.Combine(tempDirectory, "ziel" + (i + 1));

                if (target.Kind == TransferKind.Mail) {
                    await SendByMailAsync(job, options, part, start, files, partTemp, true, progress, cancellationToken).ConfigureAwait(false);
                } else {
                    await TransferAsync(job, target, options, part, start, files, partTemp, true, progress, cancellationToken).ConfigureAwait(false);
                }

                entry.Warnings.AddRange(part.Warnings.Select(w => options.DryRun ? w : $"{label}: {w}"));
                entry.MailCount += part.MailCount;
                if (part.Status == RunStatus.Error) {
                    failure = $"{label}: {part.Message}";
                    everywhere = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    break;
                }
                var delivered = new HashSet<string>(part.Files, StringComparer.OrdinalIgnoreCase);
                if (everywhere == null) {
                    everywhere = delivered;
                } else {
                    everywhere.IntersectWith(delivered);
                }
            }

            List<CollectedFile> sent = files.Where(f => everywhere != null && everywhere.Contains(f.Path)).ToList();
            entry.Files = sent.Select(f => f.Path).ToList();
            entry.TotalBytes = sent.Sum(f => f.Size);

            if (options.DryRun) {
                entry.Status = RunStatus.Success;
                entry.Message = $"Vorschau: {files.Count} Datei(en) würden an {targets.Count} Ziele gehen, {ByteFormatter.Format(files.Sum(f => f.Size))}.";
                return;
            }

            bool degraded = Finish(job, entry, start, sent, done: sent.Count > 0, failure, progress);
            if (failure != null) {
                return;
            }
            if (job.NotifyByMail && !targets.Any(t => t.Kind == TransferKind.Mail)) {
                var context = new PlaceholderContext { JobName = job.Name, Now = start, Files = files };
                degraded |= !await NotifyAsync(job, entry, context, tempDirectory, progress, cancellationToken).ConfigureAwait(false);
            }
            entry.Status = degraded ? RunStatus.Warning : RunStatus.Success;
            entry.Message = $"{sent.Count} Datei(en) an {targets.Count} Ziele übertragen, {ByteFormatter.Format(entry.TotalBytes)}.";
        }

        /// <returns>False, wenn die Benachrichtigung nicht rausging; der Lauf gilt dann als Erfolg mit Hinweis.</returns>
        private async Task<bool> NotifyAsync(SendJob job, RunHistoryEntry entry, PlaceholderContext context, string tempDirectory,
            IProgress<string>? progress, CancellationToken cancellationToken) {
            progress?.Report("Benachrichtigung wird gesendet …");
            try {
                await SendWithRetryAsync(job, BuildMail(job, context, tempDirectory, attach: false), "Benachrichtigung", progress, cancellationToken)
                    .ConfigureAwait(false);
                entry.MailCount++;
                return true;
            } catch (Exception ex) when (!(ex is OperationCanceledException)) {
                Logger.Error(ex, "JobRunner.Notify");
                entry.Warnings.Add($"Die Dateien sind übertragen, aber die Benachrichtigung ging nicht raus: {Describe(ex)}");
                return false;
            }
        }

        // --- Versand per E-Mail ---

        /// <param name="partial">
        /// Eines von mehreren Zielen: nur abliefern und im Eintrag vermerken, was raus ist. Merken,
        /// Nachbereiten und Benachrichtigen geschieht dann einmal für alle Ziele.
        /// </param>
        private async Task SendByMailAsync(SendJob job, RunOptions options, RunHistoryEntry entry, DateTime start,
            List<CollectedFile> collected, string tempDirectory, bool partial, IProgress<string>? progress, CancellationToken cancellationToken) {
            long maxBytes = job.MaxTotalSizeMb > 0 ? job.MaxTotalSizeMb * 1024L * 1024L : 0;
            List<List<CollectedFile>> parts = AttachmentPlanner.Plan(collected, maxBytes, job.SplitWhenTooLarge, entry.Warnings);

            if (parts.Count == 0) {
                switch (job.WhenEmpty) {
                    case EmptyBehavior.Error:
                        throw new InvalidOperationException("Es wurde keine Datei zum Senden gefunden.");
                    case EmptyBehavior.SendWithoutFiles:
                        parts.Add(new List<CollectedFile>());
                        break;
                    default:
                        entry.Status = RunStatus.Skipped;
                        entry.Message = "Keine Datei zu senden.";
                        return;
                }
            }

            var sent = new List<CollectedFile>();
            string? failure = null;

            for (int i = 0; i < parts.Count; i++) {
                cancellationToken.ThrowIfCancellationRequested();
                List<CollectedFile> files = parts[i];
                var context = new PlaceholderContext {
                    JobName = job.Name,
                    Now = start,
                    Files = files,
                    Part = i + 1,
                    PartCount = parts.Count
                };

                OutgoingMail mail = BuildMail(job, context, tempDirectory, attach: !options.DryRun);
                string label = parts.Count > 1 ? $"E-Mail {i + 1} von {parts.Count}" : "E-Mail";

                if (options.DryRun) {
                    entry.Warnings.Add($"{label}: „{mail.Subject}“ mit {files.Count} Datei(en), {ByteFormatter.Format(files.Sum(f => f.Size))}");
                } else {
                    progress?.Report($"{label} wird gesendet …");
                    try {
                        await SendWithRetryAsync(job, mail, label, progress, cancellationToken).ConfigureAwait(false);
                    } catch (Exception ex) when (!(ex is OperationCanceledException)) {
                        Logger.Error(ex, "JobRunner.Send");
                        failure = parts.Count > 1 ? $"{label} fehlgeschlagen: {Describe(ex)}" : Describe(ex);
                        break;
                    }
                }

                sent.AddRange(files);
                entry.MailCount++;
            }

            entry.Files = sent.Select(f => f.Path).ToList();
            entry.TotalBytes = sent.Sum(f => f.Size);

            if (options.DryRun) {
                entry.Status = RunStatus.Success;
                entry.Message = $"Vorschau: {entry.MailCount} E-Mail(s) mit {sent.Count} Datei(en), {ByteFormatter.Format(entry.TotalBytes)}.";
                return;
            }

            bool degraded = !partial && Finish(job, entry, start, sent, done: entry.MailCount > 0, failure, progress);
            if (failure != null) {
                entry.Status = RunStatus.Error;
                entry.Message = failure;
                return;
            }
            entry.Status = degraded ? RunStatus.Warning : RunStatus.Success;
            entry.Message = entry.MailCount == 1
                ? $"{sent.Count} Datei(en) gesendet, {ByteFormatter.Format(entry.TotalBytes)}."
                : $"{sent.Count} Datei(en) in {entry.MailCount} E-Mails gesendet, {ByteFormatter.Format(entry.TotalBytes)}.";
        }

        // --- Übertragung an Ordner, FTP, SFTP, WebDAV, HTTP ---

        private sealed class TransferItem {
            public string LocalPath = string.Empty;
            public string RelativePath = string.Empty;
            public List<CollectedFile> Sources = new List<CollectedFile>();
        }

        private async Task TransferAsync(SendJob job, TransferTarget target, RunOptions options, RunHistoryEntry entry, DateTime start,
            List<CollectedFile> files, string tempDirectory, bool partial, IProgress<string>? progress, CancellationToken cancellationToken) {
            string kindName = FileTransports.KindName(target.Kind);
            var context = new PlaceholderContext { JobName = job.Name, Now = start, Files = files };

            if (files.Count == 0) {
                if (job.WhenEmpty == EmptyBehavior.Error) {
                    throw new InvalidOperationException("Es wurde keine Datei zum Übertragen gefunden.");
                }
                if (job.WhenEmpty == EmptyBehavior.SendWithoutFiles && job.NotifyByMail && !options.DryRun) {
                    progress?.Report("Benachrichtigung wird gesendet …");
                    await SendWithRetryAsync(job, BuildMail(job, context, tempDirectory, attach: false), "Benachrichtigung", progress, cancellationToken)
                        .ConfigureAwait(false);
                    entry.MailCount = 1;
                    entry.Status = RunStatus.Success;
                    entry.Message = "Keine Datei zu übertragen; Benachrichtigung gesendet.";
                    return;
                }
                entry.Status = RunStatus.Skipped;
                entry.Message = "Keine Datei zu übertragen.";
                return;
            }

            string path = PlaceholderFormatter.ExpandPath(target.Path.Trim().Trim('"'), start, job.Name);
            List<TransferItem> items = BuildTransferItems(job, target, context, tempDirectory, pack: !options.DryRun);

            if (options.DryRun) {
                entry.Files = files.Select(f => f.Path).ToList();
                entry.TotalBytes = files.Sum(f => f.Size);
                entry.Warnings.Add($"Ziel ({kindName}): {entry.Recipients}");
                foreach (TransferItem item in items.Take(200)) {
                    entry.Warnings.Add($"  → {item.RelativePath}");
                }
                entry.Status = RunStatus.Success;
                entry.Message = $"Vorschau: {files.Count} Datei(en) würden per {kindName} übertragen, {ByteFormatter.Format(entry.TotalBytes)}.";
                return;
            }

            if (job.MaxKilobytesPerSecond > 0) {
                // Die Grenze steht im Auftrag und gilt für jedes seiner Ziele.
                target = target.Clone();
                target.RateLimitKb = job.MaxKilobytesPerSecond;
            }
            bool keepsTrack = job.TargetRetentionDays > 0 && target.Kind != TransferKind.Http;
            string targetKey = TargetKey(target);
            var uploaded = new List<UploadedFile>();

            var sent = new List<CollectedFile>();
            string? failure = null;
            int attempts = 1 + Math.Max(0, job.RetryCount);
            int attempt = 1;
            int index = 0;
            ITransferSession? session = null;

            try {
                while (index < items.Count) {
                    cancellationToken.ThrowIfCancellationRequested();
                    TransferItem item = items[index];
                    try {
                        if (session == null) {
                            progress?.Report($"Verbindung wird aufgebaut ({kindName}) …");
                            session = await fileTransports(target.Kind).OpenAsync(target, path, cancellationToken).ConfigureAwait(false);
                        }
                        progress?.Report($"{Path.GetFileName(item.RelativePath)} wird übertragen ({index + 1} von {items.Count}) …");
                        string? location = await session.UploadAsync(item.LocalPath, item.RelativePath, cancellationToken).ConfigureAwait(false);
                        if (location == null) {
                            entry.Warnings.Add($"Am Ziel schon vorhanden, ausgelassen: {item.RelativePath}");
                        } else if (keepsTrack) {
                            uploaded.Add(new UploadedFile { Target = targetKey, Root = path, Path = location, TimeUtc = start.ToUniversalTime() });
                        }
                        // Auch eine ausgelassene Datei ist erledigt; sonst käme sie bei jedem Lauf wieder.
                        sent.AddRange(item.Sources);
                        index++;
                        attempt = 1;
                    } catch (Exception ex) when (!(ex is OperationCanceledException)) {
                        if (session != null) {
                            await DisposeQuietlyAsync(session).ConfigureAwait(false);
                            session = null;
                        }
                        if (attempt >= attempts || !IsTransient(ex)) {
                            Logger.Error(ex, "JobRunner.Transfer");
                            failure = index > 0
                                ? $"Nach {index} von {items.Count} Dateien abgebrochen: {Describe(ex)}"
                                : Describe(ex);
                            break;
                        }
                        Logger.Warn($"Versuch {attempt} von {attempts} fehlgeschlagen: {ex.Message}", "JobRunner");
                        progress?.Report($"Versuch {attempt} fehlgeschlagen, neuer Versuch in {job.RetryDelaySeconds} s …");
                        attempt++;
                        await Delay(TimeSpan.FromSeconds(Math.Max(0, job.RetryDelaySeconds)), cancellationToken).ConfigureAwait(false);
                    }
                }
            } finally {
                if (session != null) {
                    await DisposeQuietlyAsync(session).ConfigureAwait(false);
                }
            }

            entry.Files = sent.Select(f => f.Path).ToList();
            entry.TotalBytes = sent.Sum(f => f.Size);
            JobStateStore.RecordUploads(job.Id, uploaded);

            bool degraded = !partial && Finish(job, entry, start, sent, done: sent.Count > 0, failure, progress);
            if (failure != null) {
                entry.Status = RunStatus.Error;
                entry.Message = failure;
                return;
            }

            int deleted = 0;
            if (keepsTrack) {
                (deleted, bool clean) = await DeleteExpiredAsync(job, target, targetKey, start, entry, progress, cancellationToken).ConfigureAwait(false);
                degraded |= !clean;
            }

            if (job.NotifyByMail && !partial) {
                degraded |= !await NotifyAsync(job, entry, context, tempDirectory, progress, cancellationToken).ConfigureAwait(false);
            }

            entry.Status = degraded ? RunStatus.Warning : RunStatus.Success;
            entry.Message = $"{sent.Count} Datei(en) per {kindName} übertragen, {ByteFormatter.Format(entry.TotalBytes)}.";
            if (deleted > 0) {
                entry.Message += $" {deleted} alte Datei(en) am Ziel gelöscht.";
            }
        }

        /// <summary>Kennzeichnet ein Ziel für die Liste der hochgeladenen Dateien – ohne Passwort und ohne Pfad.</summary>
        internal static string TargetKey(TransferTarget target) {
            return $"{target.Kind}|{target.Host.Trim()}|{target.Port}|{target.User.Trim()}|{target.Container.Trim()}".ToLowerInvariant();
        }

        /// <summary>
        /// Löscht am Ziel, was dieser Auftrag vor mehr als <see cref="SendJob.TargetRetentionDays"/> Tagen
        /// dorthin geliefert hat. Fremde Dateien im Zielordner bleiben unberührt.
        /// </summary>
        /// <returns>Anzahl der gelöschten Dateien und ob alles geklappt hat.</returns>
        private async Task<(int Deleted, bool Clean)> DeleteExpiredAsync(SendJob job, TransferTarget target, string targetKey, DateTime start,
            RunHistoryEntry entry, IProgress<string>? progress, CancellationToken cancellationToken) {
            DateTime cutoff = start.ToUniversalTime().AddDays(-job.TargetRetentionDays);
            List<UploadedFile> due = JobStateStore.Get(job.Id).Uploaded.Where(u => u.Target == targetKey && u.TimeUtc < cutoff).ToList();
            if (due.Count == 0) {
                return (0, true);
            }

            progress?.Report("Alte Dateien am Ziel werden gelöscht …");
            var gone = new List<UploadedFile>();
            var given = new List<UploadedFile>();
            string? problem = null;
            int failed = 0;

            // Ein Zielordner mit Datum im Namen war bei jedem Lauf ein anderer; je Ordner eine Verbindung.
            foreach (IGrouping<string, UploadedFile> group in due.GroupBy(u => u.Root, StringComparer.Ordinal)) {
                ITransferSession? session = null;
                try {
                    session = await fileTransports(target.Kind).OpenAsync(target, group.Key, cancellationToken).ConfigureAwait(false);
                    if (!(session is IRemoteCleanup cleanup)) {
                        given.AddRange(group);
                        continue;
                    }
                    foreach (UploadedFile file in group) {
                        cancellationToken.ThrowIfCancellationRequested();
                        try {
                            await cleanup.DeleteAsync(file.Path, cancellationToken).ConfigureAwait(false);
                            gone.Add(file);
                        } catch (Exception ex) when (!(ex is OperationCanceledException)) {
                            failed++;
                            problem ??= Describe(ex);
                            // Was sich einen Monat lang nicht löschen ließ, wird nicht ewig weiter versucht.
                            if (file.TimeUtc < cutoff.AddDays(-30)) {
                                given.Add(file);
                            }
                        }
                    }
                } catch (Exception ex) when (!(ex is OperationCanceledException)) {
                    failed += group.Count(f => !gone.Contains(f));
                    problem ??= Describe(ex);
                } finally {
                    if (session != null) {
                        await DisposeQuietlyAsync(session).ConfigureAwait(false);
                    }
                }
            }

            JobStateStore.ForgetUploads(job.Id, gone.Concat(given).ToList());
            if (failed > 0) {
                Logger.Warn($"Auftrag '{job.Name}': {failed} alte Datei(en) am Ziel nicht gelöscht: {problem}", "JobRunner");
                entry.Warnings.Add($"{failed} alte Datei(en) am Ziel ließen sich nicht löschen: {problem}");
            }
            return (gone.Count, failed == 0);
        }

        // Je Datei ein Eintrag mit ihrem Platz am Ziel – oder ein einziger für das ZIP-Archiv.
        private static List<TransferItem> BuildTransferItems(SendJob job, TransferTarget target, PlaceholderContext context, string tempDirectory, bool pack) {
            var items = new List<TransferItem>();
            if (job.ZipAttachments) {
                string zipName = ZipFileName(job, context);
                string zipPath = Path.Combine(tempDirectory, zipName);
                if (pack) {
                    Directory.CreateDirectory(tempDirectory);
                    CreateZip(zipPath, job, context);
                }
                items.Add(new TransferItem { LocalPath = zipPath, RelativePath = zipName, Sources = context.Files.ToList() });
            } else {
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (CollectedFile file in context.Files) {
                    string name = OutputName(job, file, context);
                    string relative = target.KeepFolderStructure ? file.RelativePath.Replace('\\', '/') : file.Name;
                    int slash = relative.LastIndexOf('/');
                    string directory = slash < 0 ? string.Empty : relative.Substring(0, slash + 1);
                    // Eindeutig je Ordner: gleichnamige Dateien aus verschiedenen Quellen überschreiben sich nicht.
                    string candidate = directory + name;
                    for (int i = 2; !used.Add(candidate); i++) {
                        candidate = $"{directory}{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
                    }
                    items.Add(new TransferItem { LocalPath = file.Path, RelativePath = candidate, Sources = new List<CollectedFile> { file } });
                }
            }

            if (UsesPgp(job)) {
                for (int i = 0; i < items.Count; i++) {
                    TransferItem item = items[i];
                    if (pack) {
                        item.LocalPath = EncryptToTemp(job, item.LocalPath, Path.GetFileName(item.RelativePath), tempDirectory, i);
                    }
                    item.RelativePath += PgpEncryption.Extension;
                }
            }
            return items;
        }

        private static bool UsesPgp(SendJob job) {
            return !string.IsNullOrWhiteSpace(job.PgpPublicKeyFile);
        }

        /// <summary>Verschlüsselt eine Datei für den Empfänger; das Original bleibt unberührt.</summary>
        private static string EncryptToTemp(SendJob job, string path, string name, string tempDirectory, int index) {
            string directory = Path.Combine(tempDirectory, "pgp", index.ToString());
            Directory.CreateDirectory(directory);
            string encrypted = Path.Combine(directory, name + PgpEncryption.Extension);
            PgpEncryption.EncryptFile(path, encrypted, name, Environment.ExpandEnvironmentVariables(job.PgpPublicKeyFile.Trim().Trim('"')));
            return encrypted;
        }

        /// <summary>Name der Datei am Ziel bzw. als Anhang: nach dem Namensmuster des Auftrags oder unverändert.</summary>
        internal static string OutputName(SendJob job, CollectedFile file, PlaceholderContext context) {
            if (string.IsNullOrWhiteSpace(job.NamePattern)) {
                return file.Name;
            }
            var withFile = new PlaceholderContext {
                JobName = context.JobName, Now = context.Now, Files = context.Files, Part = context.Part, PartCount = context.PartCount, Current = file
            };
            string name = PlaceholderFormatter.Format(job.NamePattern.Trim(), withFile).Trim();
            foreach (char invalid in Path.GetInvalidFileNameChars()) {
                name = name.Replace(invalid, '_');
            }
            // Ein Muster, das nichts übrig lässt, soll keine namenlose Datei erzeugen.
            return name.Trim('.', ' ').Length == 0 ? file.Name : name;
        }

        private static async Task DisposeQuietlyAsync(ITransferSession session) {
            try {
                await session.DisposeAsync().ConfigureAwait(false);
            } catch (Exception ex) {
                Logger.Warn($"Verbindung nicht sauber getrennt: {ex.Message}", "JobRunner");
            }
        }

        // --- Gemeinsames ---

        /// <summary>
        /// Hält fest, was raus ist, und bereitet die Dateien nach. Liefert true, wenn dabei etwas
        /// schiefging. Bei einem Fehlschlag des Laufs trägt die Methode ihn in den Eintrag ein.
        /// </summary>
        private static bool Finish(SendJob job, RunHistoryEntry entry, DateTime start, List<CollectedFile> sent, bool done, string? failure,
            IProgress<string>? progress) {
            bool degraded = false;

            // Was raus ist, gilt als gesendet – auch wenn danach etwas scheiterte.
            // Sonst gingen dieselben Dateien beim nächsten Lauf doppelt raus.
            if (done) {
                progress?.Report("Dateien werden nachbereitet …");
                var fingerprints = sent.Select(f => new KeyValuePair<string, string>(f.Path, f.Fingerprint)).ToList();
                // Die Prüfsummen müssen vor dem Verschieben oder Löschen gelesen sein.
                List<string>? hashes = job.DetectByContent ? sent.Select(f => f.ContentHash).Where(h => h.Length > 0).ToList() : null;
                if (failure == null) {
                    JobStateStore.RecordSuccess(job.Id, start.ToUniversalTime(), fingerprints, hashes);
                } else {
                    JobStateStore.MarkSent(job.Id, fingerprints, hashes);
                }
                degraded = !ApplyAfterSend(job, sent, start, entry.Warnings);
            }

            if (failure != null) {
                entry.Status = RunStatus.Error;
                entry.Message = failure;
            }
            return degraded;
        }

        private void Validate(SendJob job) {
            if (job.SendsMail) {
                if (MailAddresses.Split(job.To).Count == 0) {
                    throw new InvalidOperationException("Der Auftrag hat keinen Empfänger.");
                }
                foreach (string field in new[] { job.To, job.Cc, job.Bcc, job.ReplyTo }) {
                    List<string> invalid = MailAddresses.Invalid(field);
                    if (invalid.Count > 0) {
                        throw new InvalidOperationException($"Ungültige E-Mail-Adresse: {string.Join(", ", invalid)}");
                    }
                }
                if (!MailAddresses.IsValid(SenderAddress(job))) {
                    throw new InvalidOperationException("Es ist keine gültige Absenderadresse eingerichtet (Einstellungen).");
                }
            }
            // Bei den übrigen Zielen ist ein leerer Pfad der Hauptordner.
            foreach (TransferTarget target in job.AllTargets()) {
                bool needsPath = target.Kind == TransferKind.Folder || target.Kind == TransferKind.WebDav || target.Kind == TransferKind.Http;
                if (needsPath && string.IsNullOrWhiteSpace(target.Path)) {
                    throw new InvalidOperationException("Für die Übertragung fehlt das Ziel (Ordner bzw. Adresse).");
                }
            }
            if (job.AllTargets().Count(t => t.Kind == TransferKind.Mail) > 1) {
                throw new InvalidOperationException("Ein Auftrag kann nur ein E-Mail-Ziel haben; Empfänger und Text gibt es je Auftrag einmal.");
            }
            if (UsesPgp(job)) {
                // Früh prüfen: Ein unlesbarer Schlüssel soll auffallen, bevor Verbindungen aufgebaut werden.
                PgpEncryption.ReadEncryptionKey(Environment.ExpandEnvironmentVariables(job.PgpPublicKeyFile.Trim().Trim('"')));
            }
            if (job.AfterSend == AfterSendAction.Move && string.IsNullOrWhiteSpace(job.ArchiveFolder)) {
                throw new InvalidOperationException("Für das Verschieben nach dem Versand fehlt der Archivordner.");
            }
        }

        private string SenderAddress(SendJob job) {
            return string.IsNullOrWhiteSpace(job.FromAddress) ? settings.FromAddress : job.FromAddress.Trim();
        }

        /// <param name="attach">Dateien anhängen; false für die Vorschau und für Benachrichtigungen.</param>
        private OutgoingMail BuildMail(SendJob job, PlaceholderContext context, string tempDirectory, bool attach) {
            var mail = new OutgoingMail {
                FromAddress = SenderAddress(job),
                FromName = string.IsNullOrWhiteSpace(job.FromName) ? settings.FromName : job.FromName.Trim(),
                To = MailAddresses.Split(job.To),
                Cc = MailAddresses.Split(job.Cc),
                Bcc = MailAddresses.Split(job.Bcc),
                ReplyTo = MailAddresses.Split(job.ReplyTo),
                Subject = SingleLine(PlaceholderFormatter.Format(job.Subject, context)),
                Body = PlaceholderFormatter.Format(job.Body, context, job.BodyIsHtml),
                IsHtml = job.BodyIsHtml,
                Priority = job.Priority,
                RequestReadReceipt = job.RequestReadReceipt
            };

            if (context.PartCount > 1 && !(job.Subject ?? string.Empty).Contains("{part", StringComparison.OrdinalIgnoreCase)) {
                mail.Subject += " " + L.T($"(Teil {context.Part} von {context.PartCount})");
            }

            if (context.Files.Count == 0 || !attach) {
                return mail;
            }

            if (job.ZipAttachments) {
                string zipName = ZipFileName(job, context);
                Directory.CreateDirectory(tempDirectory);
                string zipPath = Path.Combine(tempDirectory, $"{context.Part}_{zipName}");
                CreateZip(zipPath, job, context);
                mail.Attachments.Add(new MailAttachment(zipPath, zipName));
            } else {
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (CollectedFile file in context.Files) {
                    mail.Attachments.Add(new MailAttachment(file.Path, UniqueName(OutputName(job, file, context), names)));
                }
            }

            if (UsesPgp(job)) {
                string pgpDirectory = Path.Combine(tempDirectory, "mail" + context.Part);
                for (int i = 0; i < mail.Attachments.Count; i++) {
                    MailAttachment plain = mail.Attachments[i];
                    mail.Attachments[i] = new MailAttachment(EncryptToTemp(job, plain.Path, plain.Name, pgpDirectory, i), plain.Name + PgpEncryption.Extension);
                }
            }
            return mail;
        }

        internal static string ZipFileName(SendJob job, PlaceholderContext context) {
            string name = PlaceholderFormatter.Format(job.ZipName, context).Trim();
            foreach (char invalid in Path.GetInvalidFileNameChars()) {
                name = name.Replace(invalid, '_');
            }
            if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) {
                name = name.Substring(0, name.Length - 4);
            }
            if (name.Length == 0) {
                name = "Dateien";
            }
            if (context.PartCount > 1 && !(job.ZipName ?? string.Empty).Contains("{part", StringComparison.OrdinalIgnoreCase)) {
                name += $"_Teil{context.Part}";
            }
            return name + ".zip";
        }

        private static void CreateZip(string zipPath, SendJob job, PlaceholderContext context) {
            IReadOnlyList<CollectedFile> files = context.Files;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string password = SecureSettings.Decrypt(job.ZipPasswordEncrypted);

            if (password.Length > 0) {
                // Die ZIP-Unterstützung von .NET kann nicht verschlüsseln; AES-256 liefert SharpZipLib.
                using (var zip = new ICSharpCode.SharpZipLib.Zip.ZipOutputStream(File.Create(zipPath))) {
                    zip.SetLevel(9);
                    zip.Password = password;
                    foreach (CollectedFile file in files) {
                        var zipEntry = new ICSharpCode.SharpZipLib.Zip.ZipEntry(UniqueName(OutputName(job, file, context), names)) {
                            DateTime = file.LastWriteUtc.ToLocalTime(),
                            AESKeySize = 256,
                            IsUnicodeText = true
                        };
                        zip.PutNextEntry(zipEntry);
                        using (var source = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                            source.CopyTo(zip);
                        }
                        zip.CloseEntry();
                    }
                }
                return;
            }

            using (ZipArchive archive = ZipFile.Open(zipPath, ZipArchiveMode.Create)) {
                foreach (CollectedFile file in files) {
                    ZipArchiveEntry zipEntry = archive.CreateEntry(UniqueName(OutputName(job, file, context), names), CompressionLevel.Optimal);
                    zipEntry.LastWriteTime = file.LastWriteUtc.ToLocalTime();
                    using (Stream target = zipEntry.Open())
                    using (var source = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                        source.CopyTo(target);
                    }
                }
            }
        }

        // Gleichnamige Dateien aus verschiedenen Ordnern bekommen einen Zähler: "Bericht (2).pdf".
        internal static string UniqueName(string name, HashSet<string> used) {
            string candidate = name;
            for (int i = 2; !used.Add(candidate); i++) {
                candidate = $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
            }
            return candidate;
        }

        private async Task SendWithRetryAsync(SendJob job, OutgoingMail mail, string label, IProgress<string>? progress, CancellationToken cancellationToken) {
            int attempts = 1 + Math.Max(0, job.RetryCount);
            for (int attempt = 1; ; attempt++) {
                try {
                    await transport.SendAsync(mail, settings, cancellationToken).ConfigureAwait(false);
                    return;
                } catch (Exception ex) when (attempt < attempts && !(ex is OperationCanceledException) && IsTransient(ex)) {
                    Logger.Warn($"Versuch {attempt} von {attempts} fehlgeschlagen: {ex.Message}", "JobRunner");
                    progress?.Report($"{label}: Versuch {attempt} fehlgeschlagen, neuer Versuch in {job.RetryDelaySeconds} s …");
                    await Delay(TimeSpan.FromSeconds(Math.Max(0, job.RetryDelaySeconds)), cancellationToken).ConfigureAwait(false);
                }
            }
        }

        // Falsches Passwort, abgelehnte Empfänger oder ein falscher Pfad werden durch Wiederholen nicht besser.
        private static bool IsTransient(Exception ex) {
            if (ex is MailKit.Security.AuthenticationException || ex is InvalidOperationException || ex is FileNotFoundException
                || ex is NotSupportedException || ex is UnauthorizedAccessException
                || ex is Renci.SshNet.Common.SshAuthenticationException || ex is FluentFTP.Exceptions.FtpAuthenticationException) {
                return false;
            }
            if (ex is MailKit.Net.Smtp.SmtpCommandException command) {
                return (int)command.StatusCode < 500;
            }
            if (ex is Amazon.Runtime.AmazonServiceException aws && (int)aws.StatusCode >= 400 && (int)aws.StatusCode < 500) {
                return false;
            }
            if (ex is HttpRequestException http && http.StatusCode.HasValue) {
                int status = (int)http.StatusCode.Value;
                return status >= 500 || status == 408 || status == 429;
            }
            return true;
        }

        /// <returns>False, wenn mindestens eine Datei nicht verschoben oder gelöscht werden konnte.</returns>
        private static bool ApplyAfterSend(SendJob job, List<CollectedFile> files, DateTime start, List<string> warnings) {
            if (job.AfterSend == AfterSendAction.Keep || files.Count == 0) {
                return true;
            }

            string? archive = null;
            if (job.AfterSend == AfterSendAction.Move) {
                archive = PlaceholderFormatter.ExpandPath(job.ArchiveFolder.Trim().Trim('"'), start, job.Name);
                if (job.ArchiveDatedSubfolder) {
                    archive = Path.Combine(archive, start.ToString("yyyy-MM-dd"));
                }
            }

            bool ok = true;
            foreach (CollectedFile file in files) {
                try {
                    if (archive == null) {
                        File.Delete(file.Path);
                        continue;
                    }
                    Directory.CreateDirectory(archive);
                    File.Move(file.Path, FreeTargetPath(archive, file.Name));
                } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException) {
                    warnings.Add($"Nachbereitung fehlgeschlagen: {file.Name} ({ex.Message})");
                    ok = false;
                }
            }
            return ok;
        }

        // Im Archiv wird nichts überschrieben; eine vorhandene Datei bekommt einen Zähler im Namen.
        private static string FreeTargetPath(string directory, string name) {
            string target = Path.Combine(directory, name);
            for (int i = 2; File.Exists(target); i++) {
                target = Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
            }
            return target;
        }

        private async Task SendErrorMailAsync(SendJob job, RunHistoryEntry entry) {
            if (!MailAddresses.IsValid(settings.ErrorNotifyAddress) || !MailAddresses.IsValid(settings.FromAddress)) {
                return;
            }

            var body = new StringBuilder();
            body.AppendLine($"Der Auftrag „{job.Name}“ auf {Environment.MachineName} ist fehlgeschlagen.");
            body.AppendLine();
            body.AppendLine($"Zeit:   {entry.StartTime:dd.MM.yyyy HH:mm:ss}");
            body.AppendLine($"Ziel:   {entry.Recipients}");
            body.AppendLine($"Fehler: {entry.Message}");
            if (entry.Warnings.Count > 0) {
                body.AppendLine();
                body.AppendLine("Hinweise:");
                foreach (string warning in entry.Warnings) {
                    body.AppendLine("  - " + warning);
                }
            }

            var mail = new OutgoingMail {
                FromAddress = settings.FromAddress,
                FromName = string.IsNullOrWhiteSpace(settings.FromName) ? "DataSend" : settings.FromName,
                To = new List<string> { settings.ErrorNotifyAddress.Trim() },
                Subject = L.T($"DataSend: Auftrag „{job.Name}“ fehlgeschlagen"),
                Body = L.T(body.ToString()),
                Priority = MailPriority.High
            };

            try {
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(10, settings.SmtpTimeoutSeconds)))) {
                    await transport.SendAsync(mail, settings, timeout.Token).ConfigureAwait(false);
                }
            } catch (Exception ex) {
                // Meist ist der Mailserver selbst die Fehlerursache; dann bleibt nur das Protokoll.
                Logger.Warn($"Fehlermail nicht gesendet: {ex.Message}", "JobRunner");
            }
        }

        private static string SingleLine(string text) {
            return text.Replace("\r", " ").Replace("\n", " ").Trim();
        }

        /// <summary>Fehlermeldung für den Verlauf, mit der Ursache, wenn die äußere Meldung nichts sagt.</summary>
        public static string Describe(Exception ex) {
            string message = ex.Message;
            if (ex.InnerException != null && !message.Contains(ex.InnerException.Message, StringComparison.Ordinal)) {
                message += " – " + ex.InnerException.Message;
            }
            return message;
        }

        private static void TryDeleteDirectory(string directory) {
            try {
                if (Directory.Exists(directory)) {
                    Directory.Delete(directory, true);
                }
            } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                Logger.Warn($"Temporärer Ordner nicht gelöscht: {directory} ({ex.Message})", "JobRunner");
            }
        }
    }
}
