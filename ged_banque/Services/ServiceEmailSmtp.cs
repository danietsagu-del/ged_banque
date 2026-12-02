using ged_banque.Options;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Mail;

namespace ged_banque.Services
{
    public class ServiceEmailSmtp : IServiceEmail
    {
        private readonly ILogger<ServiceEmailSmtp> _logger;
        private readonly string? _hote;
        private readonly int _port;
        private readonly bool _ssl;
        private readonly string _expediteur;
        private readonly string _nomExpediteur;
        private readonly string? _utilisateur;
        private readonly string? _motDePasse;
        private readonly bool _actif;
        private readonly TimeSpan _sendTimeout;

        public ServiceEmailSmtp(IOptions<EmailOptions> options, ILogger<ServiceEmailSmtp> logger)
        {
            _logger = logger;

            var email = options.Value;
            _hote = email.Host;
            _port = email.Port;
            _ssl = email.UseSsl;
            _expediteur = email.SenderAddress;
            _nomExpediteur = email.SenderName;
            _utilisateur = email.UserName;
            _motDePasse = email.Password;

            // Sans serveur configuré, on reste en mode « journalisation » : le contenu du
            // message est écrit dans les logs, rien n'est envoyé.
            _actif = email.Active && !string.IsNullOrWhiteSpace(_hote);
            _sendTimeout = TimeSpan.FromSeconds(email.SendTimeoutSeconds);
        }

        public bool IsActive => _actif;

        public async Task<string?> EnvoyerAsync(
            string destinataire, string sujet, string corps, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(destinataire))
                return "Aucune adresse de destination.";

            if (!_actif)
            {
                // Never the body: it can hold a link or a personal detail, and logs outlive the message.
                _logger.LogInformation(
                    "E-mail not sent (Email section inactive). To: {Recipient} | Subject: {Subject}",
                    ged_banque.Infrastructure.LogMasking.Email(destinataire), sujet);
                return null;
            }

            try
            {
                // SmtpClient suffit pour un envoi interne simple vers le relais de la banque
                // et évite d'ajouter une dépendance externe au projet.
                using var client = new SmtpClient(_hote, _port) { EnableSsl = _ssl };

                if (!string.IsNullOrWhiteSpace(_utilisateur))
                {
                    client.Credentials = new NetworkCredential(_utilisateur, _motDePasse);
                }

                using var message = new MailMessage
                {
                    From = new MailAddress(_expediteur, _nomExpediteur),
                    Subject = sujet,
                    Body = corps,
                    IsBodyHtml = false
                };
                message.To.Add(destinataire);

                // SmtpClient has no usable timeout of its own: one message gets a bounded time.
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(_sendTimeout);

                await client.SendMailAsync(message, timeout.Token);
                _logger.LogInformation("Courriel envoyé à {Destinataire} : {Sujet}", ged_banque.Infrastructure.LogMasking.Email(destinataire), sujet);
                return null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // application shutdown: not a failed attempt
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("E-mail to {Recipient} ({Subject}) timed out after {Seconds} s.", ged_banque.Infrastructure.LogMasking.Email(destinataire), sujet, _sendTimeout.TotalSeconds);
                return $"Délai d'envoi dépassé ({_sendTimeout.TotalSeconds:0} s).";
            }
            catch (Exception ex)
            {
                // The exception text can repeat the address or relay details: only its type and the SMTP status are logged.
                _logger.LogWarning("Échec d'envoi du courriel à {Destinataire} ({Sujet}) : {ExceptionType} {SmtpStatus}.",
                    ged_banque.Infrastructure.LogMasking.Email(destinataire), sujet, ex.GetType().Name, (ex as SmtpException)?.StatusCode);

                // A 5xx answer of the relay (mailbox unknown or refused...) will never succeed: no retry.
                bool permanent = ex is SmtpException smtp
                    && smtp.StatusCode is SmtpStatusCode.MailboxUnavailable or SmtpStatusCode.MailboxNameNotAllowed
                        or SmtpStatusCode.UserNotLocalTryAlternatePath or SmtpStatusCode.UserNotLocalWillForward
                        or SmtpStatusCode.TransactionFailed or SmtpStatusCode.ExceededStorageAllocation;
                return (permanent ? ExpeditionCourrielsService.PermanentFailureMarker : string.Empty) + ex.Message;
            }
        }
    }
}
