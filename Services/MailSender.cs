using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace DataSend.Services {
    /// <summary>Ein Anhang: Datei auf der Platte und der Name, unter dem sie in der E-Mail erscheint.</summary>
    public sealed class MailAttachment {
        public MailAttachment(string path, string name) {
            Path = path;
            Name = name;
        }

        public string Path { get; }
        public string Name { get; }
    }

    /// <summary>Eine fertig aufbereitete E-Mail, unabhängig von der Mail-Bibliothek.</summary>
    public sealed class OutgoingMail {
        public string FromAddress { get; set; } = string.Empty;
        public string FromName { get; set; } = string.Empty;
        public List<string> To { get; set; } = new List<string>();
        public List<string> Cc { get; set; } = new List<string>();
        public List<string> Bcc { get; set; } = new List<string>();
        public List<string> ReplyTo { get; set; } = new List<string>();
        public string Subject { get; set; } = string.Empty;
        public string Body { get; set; } = string.Empty;
        public bool IsHtml { get; set; }
        public Models.MailPriority Priority { get; set; }
        public bool RequestReadReceipt { get; set; }
        public List<MailAttachment> Attachments { get; set; } = new List<MailAttachment>();
    }

    /// <summary>Bringt eine E-Mail auf den Weg. Die Schnittstelle erlaubt Tests ohne Mailserver.</summary>
    public interface IMailTransport {
        Task SendAsync(OutgoingMail mail, AppSettings settings, CancellationToken cancellationToken);
    }

    /// <summary>Zerlegt und prüft Adresslisten, wie sie in den Empfängerfeldern stehen.</summary>
    public static class MailAddresses {
        private static readonly char[] Separators = { ';', ',', '\r', '\n' };

        public static List<string> Split(string? addresses) {
            return (addresses ?? string.Empty)
                .Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>Die Einträge, die keine gültige E-Mail-Adresse sind.</summary>
        public static List<string> Invalid(string? addresses) {
            return Split(addresses).Where(a => !IsValid(a)).ToList();
        }

        public static bool IsValid(string? address) {
            if (string.IsNullOrWhiteSpace(address) || !MailboxAddress.TryParse(address, out MailboxAddress? parsed)) {
                return false;
            }
            // MimeKit nimmt auch "name" ohne Domain an; für den Versand nach außen reicht das nicht.
            int at = parsed.Address.LastIndexOf('@');
            return at > 0 && at < parsed.Address.Length - 1;
        }
    }

    /// <summary>Versand über SMTP mit MailKit.</summary>
    public sealed class SmtpMailTransport : IMailTransport {
        public async Task SendAsync(OutgoingMail mail, AppSettings settings, CancellationToken cancellationToken) {
            using (MimeMessage message = Build(mail))
            using (SmtpClient client = await ConnectAsync(settings, cancellationToken).ConfigureAwait(false)) {
                await client.SendAsync(new MailKit.SendRequest(message), cancellationToken).ConfigureAwait(false);
                await client.DisconnectAsync(true, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Verbindet und meldet sich an, ohne etwas zu senden.</summary>
        public static async Task TestConnectionAsync(AppSettings settings, CancellationToken cancellationToken) {
            using (SmtpClient client = await ConnectAsync(settings, cancellationToken).ConfigureAwait(false)) {
                await client.DisconnectAsync(true, cancellationToken).ConfigureAwait(false);
            }
        }

        private static async Task<SmtpClient> ConnectAsync(AppSettings settings, CancellationToken cancellationToken) {
            if (string.IsNullOrWhiteSpace(settings.SmtpHost)) {
                throw new InvalidOperationException("Es ist kein Postausgangsserver eingerichtet (Einstellungen).");
            }

            var client = new SmtpClient { Timeout = Math.Max(5, settings.SmtpTimeoutSeconds) * 1000 };
            try {
                if (settings.AcceptInvalidCertificates) {
                    client.ServerCertificateValidationCallback = (sender, certificate, chain, errors) => true;
                }

                await client.ConnectAsync(settings.SmtpHost.Trim(), settings.SmtpPort, MapSecurity(settings.SmtpSecurity), cancellationToken).ConfigureAwait(false);

                if (settings.SmtpAuth != SmtpAuthMode.Password) {
                    // Microsoft 365 und Gmail nehmen statt eines Passworts ein kurzlebiges Zugriffstoken.
                    string accessToken = await GetOAuthTokenAsync(settings, cancellationToken).ConfigureAwait(false);
                    await client.AuthenticateAsync(new SaslMechanismOAuth2(settings.SmtpUser.Trim(), accessToken), cancellationToken).ConfigureAwait(false);
                } else if (!string.IsNullOrEmpty(settings.SmtpUser)) {
                    string password = SecureSettings.Decrypt(settings.SmtpPasswordEncrypted);
                    await client.AuthenticateAsync(settings.SmtpUser, password, cancellationToken).ConfigureAwait(false);
                }
                return client;
            } catch {
                client.Dispose();
                throw;
            }
        }

        internal static Task<string> GetOAuthTokenAsync(AppSettings settings, CancellationToken cancellationToken) {
            if (string.IsNullOrWhiteSpace(settings.SmtpUser)) {
                throw new InvalidOperationException("Für die Anmeldung am Postausgang fehlt der Benutzer (die E-Mail-Adresse des Postfachs).");
            }
            if (string.IsNullOrWhiteSpace(settings.SmtpOAuthClientId)) {
                throw new InvalidOperationException("Für die Anmeldung am Postausgang fehlt die Anwendungs- bzw. Client-ID (Einstellungen).");
            }
            const string where = "in den Einstellungen";
            string clientId = settings.SmtpOAuthClientId.Trim();
            return settings.SmtpAuth == SmtpAuthMode.Microsoft
                ? Transfers.MicrosoftAuth.GetAccessTokenAsync(settings.SmtpOAuthTenant, clientId, AppSettings.SmtpTokenId, cancellationToken,
                    Transfers.MicrosoftAuth.MailScope, "Microsoft (Postausgang)", where)
                : Transfers.GoogleAuth.GetAccessTokenAsync(clientId, SecureSettings.Decrypt(settings.SmtpOAuthSecretEncrypted),
                    Transfers.TokenStore.Get(AppSettings.SmtpTokenId), cancellationToken, "Google (Postausgang)", where);
        }

        private static SecureSocketOptions MapSecurity(SmtpSecurity security) {
            switch (security) {
                case SmtpSecurity.StartTls: return SecureSocketOptions.StartTls;
                case SmtpSecurity.Ssl: return SecureSocketOptions.SslOnConnect;
                case SmtpSecurity.None: return SecureSocketOptions.None;
                default: return SecureSocketOptions.Auto;
            }
        }

        internal static MimeMessage Build(OutgoingMail mail) {
            var message = new MimeMessage();
            try {
                message.From.Add(new MailboxAddress(mail.FromName ?? string.Empty, mail.FromAddress));
                AddAll(message.To, mail.To);
                AddAll(message.Cc, mail.Cc);
                AddAll(message.Bcc, mail.Bcc);
                AddAll(message.ReplyTo, mail.ReplyTo);
                message.Subject = mail.Subject;

                switch (mail.Priority) {
                    case Models.MailPriority.High:
                        message.Priority = MessagePriority.Urgent;
                        message.Importance = MessageImportance.High;
                        break;
                    case Models.MailPriority.Low:
                        message.Priority = MessagePriority.NonUrgent;
                        message.Importance = MessageImportance.Low;
                        break;
                }

                if (mail.RequestReadReceipt) {
                    message.Headers.Add(HeaderId.DispositionNotificationTo, mail.FromAddress);
                }

                var builder = new BodyBuilder();
                if (mail.IsHtml) {
                    builder.HtmlBody = mail.Body;
                } else {
                    builder.TextBody = mail.Body;
                }
                foreach (MailAttachment attachment in mail.Attachments) {
                    // Der Inhalt wird hier ganz gelesen: Die Datei ist danach wieder frei, auch wenn
                    // der Versand länger dauert oder wiederholt wird.
                    builder.Attachments.Add(attachment.Name, File.ReadAllBytes(attachment.Path));
                }
                message.Body = builder.ToMessageBody();
                return message;
            } catch {
                message.Dispose();
                throw;
            }
        }

        private static void AddAll(InternetAddressList target, IEnumerable<string> addresses) {
            foreach (string address in addresses) {
                target.Add(MailboxAddress.Parse(address));
            }
        }
    }
}
