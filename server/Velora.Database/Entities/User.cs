using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;

namespace Velora.Database.Entities
{
    public static class UserRoles
    {
        public const string Admin = "Admin";
        public const string Customer = "Customer";
        public const string Seller = "Seller";
    }

    [Index(nameof(Email), IsUnique = true)]
    public class User
    {
        [NotNull]
        public int Id { get; set; }

        [MaxLength(100), Required]
        public string Name { get; set; } = string.Empty;

        [MaxLength(255), Required]
        public string Email { get; set; } = string.Empty;

        [MaxLength(255), Required]
        public string Password { get; set; } = string.Empty;

        [MaxLength(20), Required]
        public string Role { get; set; } = UserRoles.Customer;

        public DateTime CreatedDttm { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedDttm { get; set; }

        public Boolean IsActive { get; set; } = false;
        public bool IsEmailVerified { get; set; } = false;

        [MaxLength(128)]
        public string? VerificationToken { get; set; }
        public DateTime? VerificationTokenExpiresAt { get; set; }
        public DateTime? EmailVerifiedDttm { get; set; }
        public DateTime? LastVerificationEmailSentDttm { get; set; }
    }
}