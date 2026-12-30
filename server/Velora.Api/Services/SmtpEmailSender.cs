using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Velora.Api.Services
{
    public class SmtpEmailSender : IEmailSender
    {
        private readonly EmailSettings _settings;
        private readonly IWebHostEnvironment _env;
        private readonly ILogger<SmtpEmailSender> _logger;

        public SmtpEmailSender(
            IOptions<EmailSettings> settings,
            IWebHostEnvironment env,
            ILogger<SmtpEmailSender> logger)
        {
            _settings = settings.Value;
            _env = env;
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
                if (_env.IsDevelopment())
                {
                    _logger.LogInformation(
                        "Email (no SMTP configured) | To: {To} | Subject: {Subject}\n{Body}",
                        toEmail, subject, plainTextBody);
                    return;
                }
                throw new InvalidOperationException("EmailSettings:Host is not configured.");
            }

            if (!string.IsNullOrWhiteSpace(_settings.Username) &&
                string.IsNullOrWhiteSpace(_settings.Password))
            {
                throw new InvalidOperationException("EmailSettings:Password is missing.");
            }   

            var message = new MimeMessage();
            message.From.Add(new MailboxAddress(_settings.FromName, _settings.FromEmail));
            message.To.Add(MailboxAddress.Parse(toEmail.Trim()));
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