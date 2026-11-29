# DataSend

A Windows program that sends or transfers a defined set of files automatically – by email, into a
folder or onto a network share, by FTP/FTPS, SFTP, WebDAV or HTTP upload, to Amazon S3, Azure Blob
Storage, Dropbox, OneDrive/SharePoint or Google Drive, to several targets at once if you like, and
encrypted. It runs on a schedule, at sign-in, or as soon as new files appear in a watched folder.
Its look and structure follow [DataClean](https://github.com/DSchuppelius/dataclean).

*Deutsch: [README.md](README.md) – the German guide is the more detailed one.*

![Overview](docs/uebersicht.png)

## Installation

[Releases](https://github.com/DSchuppelius/datasend/releases) offers an installer, the single
`DataSend.exe` and a ZIP. The exe runs on Windows x64 without any other files; .NET does not need
to be installed. What changed between versions is listed in [CHANGELOG.md](CHANGELOG.md) (German).

Windows SmartScreen warns on first start; “More info” lets you run the program. Signed packages
carry a self-issued certificate (“Daniel Jörg Schuppelius”): it proves the file comes unchanged
from the publisher, but Windows does not know the issuer, so the warning stays.

When a newer version is on GitHub, DataSend shows it in the footer (can be turned off in the
settings; manually via Settings → More … → Check for updates). For the installed copy, a click
downloads the installer, checks it and starts it; DataSend closes briefly and comes back with the
new version. The installer is only run if it matches the checksum GitHub states and – for signed
builds – carries the same signature as the running program. With the single exe or the ZIP you are
taken to the releases page and replace the file yourself.

The interface is available in **German and English**. DataSend follows the language of Windows;
you can fix it in the settings. On screens scaled to 150 % or 200 % DataSend draws itself at the
matching size and stays sharp.

## Using it

1. **Settings:** enter the outgoing mail server (SMTP) and the sender, then check with
   **Send test email**. Only needed if a job sends email.
2. **Jobs → New:** name the job and fill in the tabs.
3. **Preview** shows which files would go where, without sending anything. **Send now** runs the
   job once.

### Files

- **Sources:** one file, folder or pattern per line, e.g. `C:\Reports\*.pdf`. Environment
  variables (`%USERPROFILE%`) and date placeholders (`{date:yyyy-MM}`) are resolved.
- **Selection:** all files found, files changed since the last successful run, or files not sent
  yet. With **also detect by content**, a renamed but otherwise unchanged file is not sent again.
- **Filters:** exclude patterns (`*.tmp; ~$*`), regular expressions on the file name, minimum and
  maximum age, largest file, only the newest *n* files.

### Target

| Target | Notes |
|---|---|
| Email | Files go out as attachments; recipients and text are on the “Email” tab |
| Folder or network share | With its own user and password for shares, if needed |
| FTP / FTPS, SFTP | SFTP with password or key file; the server fingerprint can be pinned |
| WebDAV | Nextcloud, ownCloud, SharePoint |
| HTTP upload | POST (form) or PUT |
| Amazon S3 and compatible | MinIO, Wasabi, Backblaze B2, Google Cloud Storage (HMAC key) |
| Azure Blob Storage | With a SAS token for the container |
| Dropbox, OneDrive / SharePoint, Google Drive | Sign in once in the browser; needs your own app registration |

A job can serve **several targets** (the `+` next to “Target 1”). A file counts as sent only once
it has arrived everywhere; email goes last.

- **Already exists:** overwrite, store under a new name, or skip.
- **Upload as `.part` first**, then rename, so nobody picks up half a file (folder, FTP, SFTP,
  WebDAV).
- **Verify after upload:** “Verify size” (default) compares the size at the target with the local
  file; a mismatch counts as a failed attempt and is retried. “Verify size and checksum” also
  compares the content: folders are read back; FTP only if the server has a checksum command; S3
  and Azure reject altered data on arrival; Dropbox, Google Drive and personal OneDrive are
  compared with the checksum the service reports. SFTP, WebDAV, OneDrive for Business and
  SharePoint stay with the size.
- **Interrupted uploads are resumed** on FTP, SFTP, S3, Azure, Dropbox, OneDrive and Google Drive –
  within the retries of a run and, for files of 1 MB or more, by the next run (up to six days
  later) as long as the local file is unchanged. Files DataSend creates for sending (ZIP, PGP) are
  rebuilt on every run and are only resumed within the run.
- **Test connection** checks reachability and sign-in.

### Email

Recipients, subject and text with placeholders such as `{job}`, `{date}`, `{count}`, `{size}` and
`{files}`. Attachments can be zipped; a size limit per email splits them over several emails.
Sign-in at the mail server works with user and password or with OAuth for Microsoft 365 /
Outlook.com and Gmail / Google Workspace.

### Schedule

Manual, once, every *n* minutes, daily, weekly, monthly (fixed days or the *n*-th weekday), at
sign-in, or **folder watching**. Scheduled jobs are registered in Windows Task Scheduler and run
even when DataSend is not open; a missed run is made up at the next start. Folder watching and
“at sign-in” are handled by a small background agent in the notification area.

With **Settings → Run jobs even when nobody is signed in**, tasks and agent are set up with your
Windows password (kept by Windows, not by DataSend) and run without a session.

### Afterwards and advanced

- **After sending:** keep the files, move them to an archive folder, or delete them.
- **Retries** with a pause, and an **error email** to an address from the settings.
- **Name at target:** a pattern such as `{date:yyyy-MM-dd}_{name}{ext}`.
- **ZIP password** (AES-256) and **OpenPGP encryption** with the recipient's public key.
- **Command before / after** the run, via `cmd.exe`.
- **Bandwidth:** an upper limit in KB/s for the job's uploads.
- **Delete at target after … days:** DataSend remembers what the job uploaded and deletes those
  files again once the period has passed – only its own files, never other files in the target
  folder. On Google Drive and OneDrive they go to the service's recycle bin.

### Command line

```text
DataSend.exe /run=<ID or name>   run a job without a window
DataSend.exe /run-all            run all active jobs
DataSend.exe /dry-run            with /run: only determine, send nothing
DataSend.exe /agent              start the background agent (folder watching)
DataSend.exe /uninstall          remove scheduled tasks and autostart
```

Exit codes: 0 = sent or nothing to do, 1 = error while sending, 2 = job not found.

### Where the data lives

| Location | Content |
|---|---|
| `%APPDATA%\DataSend` | Jobs, settings, history, state of sent files, cloud sign-ins |
| `%LOCALAPPDATA%\DataSend\Logs` | Log files (German) |

Passwords and sign-ins are bound to the Windows account (DPAPI). To move to another computer or
account use **Settings → More … → Create backup**; the file is encrypted with a password you choose.

Scheduled tasks and the agent's autostart remember the path of the exe. If it is moved, DataSend
notices at the next start and switches the tasks over; manually via Settings → More … →
Re-register tasks.

## Development

Requires the .NET 10 SDK.

```powershell
dotnet build
dotnet test
```

The interface texts are German in the code; the English ones live in `Lang/en.txt`, one
`German text ==> English text` per line. Two tests keep that file complete: one builds the whole
interface in both languages, the other reads every message from the source code. How the packages
are built and signed is described in [packaging/README.md](packaging/README.md) (German).
