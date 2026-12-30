namespace Velora.Api.Services
{
    public interface IEmailSender
    {
        Task SendEmailAsync(
            string toEmail,
            string subject,
            string plainTextBody,
            string htmlBody,
            CancellationToken ct = default);
    }
}
