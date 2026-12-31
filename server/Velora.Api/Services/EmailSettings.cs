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
}
