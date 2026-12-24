using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Velora.Api.Services
{
    public class EmailSettings
    {
        public string Host { get; set; } = string.Empty;
        public int Port { get; set; } = 587;
        public string Username { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public string FromEmail { get; set; } = "noreply@velora.local";
        public string FromName { get; set; } = "Velora";
        public string ClientBaseUrl { get; set; } = "http://localhost:4200";
    }

    public interface IEmailSender
    {
        Task SendEmailAsync(
            string toEmail,
            string subject,
            string plainTextBody,
            string htmlBody,
            CancellationToken ct = default);
    }

    public class SmtpEmailSender : IEmailSender
    {
        private readonly EmailSettings _settings;
        private readonly ILogger<SmtpEmailSender> _logger;

        public SmtpEmailSender(IOptions<EmailSettings> settings, ILogger<SmtpEmailSender> logger)
        {
            _settings = settings.Value;
            _logger = logger;
        }

        public async Task SendEmailAsync(
            string toEmail,
            string subject,
            string plainTextBody,
            string htmlBody,
            CancellationToken ct = default)
        {
            // Dev fallback: log the verification link when SMTP isn't configured
            if (string.IsNullOrWhiteSpace(_settings.Host))
            {
                _logger.LogInformation(
                    "Email (no SMTP configured) | To: {To} | Subject: {Subject}\n{Body}",
                    toEmail, subject, plainTextBody);
                return;
            }

            var message = new MimeMessage();
            message.From.Add(new MailboxAddress(_settings.FromName, _settings.FromEmail));
            message.To.Add(MailboxAddress.Parse(toEmail));
            message.Subject = subject;
            message.Body = new BodyBuilder
            {
                TextBody = plainTextBody,
                HtmlBody = htmlBody
            }.ToMessageBody();

            var socketOptions = _settings.Port switch
            {
                465 => SecureSocketOptions.SslOnConnect,
                587 => SecureSocketOptions.StartTls,
                _ => SecureSocketOptions.StartTlsWhenAvailable
            };

            using var client = new SmtpClient();
            await client.ConnectAsync(_settings.Host, _settings.Port, socketOptions, ct);

            if (!string.IsNullOrWhiteSpace(_settings.Username))
                await client.AuthenticateAsync(_settings.Username, _settings.Password, ct);

            await client.SendAsync(message, ct);
            await client.DisconnectAsync(true, ct);
        }
    }
}