using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Velora.Api.Models;
using Velora.Api.Services;
using Velora.Database;
using Velora.Database.Entities;

namespace Velora.Api.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class AuthController : ControllerBase
    {
        private readonly VeloraDbContext _context;
        private readonly PasswordHasher<User> _password_hasher = new();
        private readonly IConfiguration _config;
        private readonly IEmailSender _emailSender;
        private readonly EmailSettings _emailSettings;
        private readonly ILogger<AuthController> _logger;

        private static readonly HashSet<string> AllowedRegistrationRoles =
            new(StringComparer.OrdinalIgnoreCase) { UserRoles.Customer, UserRoles.Seller };

        public AuthController(
            VeloraDbContext context,
            IConfiguration config,
            IEmailSender emailSender,
            IOptions<EmailSettings> emailSettings,
            ILogger<AuthController> logger)
        {
            _context = context;
            _config = config;
            _emailSender = emailSender;
            _emailSettings = emailSettings.Value;
            _logger = logger;
        }

        // GET: api/auth/me (test api)
        [Authorize]
        [HttpGet("me")]
        public IActionResult TestAuth()
        {
            var user_id = User.FindFirstValue(ClaimTypes.NameIdentifier);
            var email = User.FindFirstValue(ClaimTypes.Email);
            var name = User.FindFirstValue(ClaimTypes.Name);
            var role = User.FindFirstValue(ClaimTypes.Role);

            return Ok(new
            {
                message = "Jwt is valid",
                user_id,
                email,
                name,
                role
            });
        }

        // POST: api/auth/register
        [EnableRateLimiting("auth")]
        [HttpPost("register")]
        public async Task<IActionResult> RegisterUser([FromBody] RegisterUserRequest request)
        {
            var requestedRole = string.IsNullOrWhiteSpace(request.Role)
                ? UserRoles.Customer
                : request.Role.Trim();

            if (!AllowedRegistrationRoles.Contains(requestedRole))
            {
                return BadRequest(new { message = "Role must be either 'Customer' or 'Seller'." });
            }

            var normalizedRole = requestedRole.Equals(UserRoles.Seller, StringComparison.OrdinalIgnoreCase)
                ? UserRoles.Seller
                : UserRoles.Customer;

            var normalized_email = request.Email.Trim().ToLowerInvariant();

            bool email_exists = await _context.Users.AnyAsync(u => u.Email == normalized_email);
            if (email_exists)
                return Conflict(new { message = "email exists" });

            var now = DateTime.UtcNow;
            var rawToken = GenerateVerificationToken();

            var user = new User
            {
                Name = request.Name.Trim(),
                Email = normalized_email,
                Role = normalizedRole,
                CreatedDttm = now,
                UpdatedDttm = now,
                IsActive = false,
                IsEmailVerified = false,
                VerificationToken = HashToken(rawToken),
                VerificationTokenExpiresAt = now.AddHours(24),
                LastVerificationEmailSentDttm = now
            };

            user.Password = _password_hasher.HashPassword(user, request.Password);

            _context.Users.Add(user);

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                return Conflict(new { message = "email exists" });
            }

            var emailSent = true;
            try
            {
                await SendVerificationEmailAsync(user, rawToken);
            }
            catch (Exception ex)
            {
                emailSent = false;
                _logger.LogError(ex, "Failed to send verification email to {Email}", user.Email);
            }

            return StatusCode(StatusCodes.Status201Created, new
            {
                id = user.Id,
                name = user.Name,
                email = user.Email,
                role = user.Role,
                isActive = user.IsActive,
                isEmailVerified = user.IsEmailVerified,
                createdDttm = user.CreatedDttm,
                message = emailSent
                    ? "Registration successful. Please verify your email before logging in."
                    : "Account created, but we could not send the verification email. Please use resend-verification."
            });
        }

        // POST: api/auth/login
        [EnableRateLimiting("auth")]
        [HttpPost("login")]
        public async Task<IActionResult> Login([FromBody] LoginRequest request)
        {
            var normalizedEmail = request.Email.Trim().ToLowerInvariant();
            var user = await _context.Users
                .FirstOrDefaultAsync(u => u.Email == normalizedEmail);

            if (user == null)
            {
                return Unauthorized(new { message = "Invalid email or password." });
            }

            var passwordResult = _password_hasher.VerifyHashedPassword(user, user.Password, request.Password);
            if (passwordResult == PasswordVerificationResult.Failed)
            {
                return Unauthorized(new { message = "Invalid email or password." });
            }

            if (!user.IsEmailVerified)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    message = "Please verify your email address before logging in."
                });
            }

            if (!user.IsActive)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    message = "Account is inactive."
                });
            }

            var token = GenerateJwtToken(user, out var expiresAt);

            return Ok(new
            {
                token,
                expiresAt,
                user = new
                {
                    id = user.Id,
                    name = user.Name,
                    email = user.Email,
                    role = user.Role
                }
            });
        }

        // POST: api/auth/verify-email
        [EnableRateLimiting("auth")]
        [HttpPost("verify-email")]
        public async Task<IActionResult> VerifyEmail([FromBody] VerifyEmailRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Token))
            {
                return BadRequest(new { message = "Invalid or expired verification link." });
            }

            var normalizedEmail = request.Email.Trim().ToLowerInvariant();
            var user = await _context.Users.FirstOrDefaultAsync(u => u.Email == normalizedEmail);

            if (user == null)
            {
                return BadRequest(new { message = "Invalid or expired verification link." });
            }

            if (user.IsEmailVerified)
            {
                return Ok(new { message = "Email is already verified." });
            }

            if (string.IsNullOrEmpty(user.VerificationToken) ||
                !user.VerificationTokenExpiresAt.HasValue ||
                user.VerificationTokenExpiresAt.Value < DateTime.UtcNow)
            {
                return BadRequest(new { message = "Invalid or expired verification link." });
            }

            var incomingHash = Encoding.UTF8.GetBytes(HashToken(request.Token));
            var storedHash = Encoding.UTF8.GetBytes(user.VerificationToken);

            if (incomingHash.Length != storedHash.Length ||
                !CryptographicOperations.FixedTimeEquals(incomingHash, storedHash))
            {
                return BadRequest(new { message = "Invalid or expired verification link." });
            }

            user.IsEmailVerified = true;
            user.IsActive = true;
            user.EmailVerifiedDttm = DateTime.UtcNow;
            user.UpdatedDttm = DateTime.UtcNow;
            user.VerificationToken = null;
            user.VerificationTokenExpiresAt = null;
            await _context.SaveChangesAsync();

            return Ok(new { message = "Email verified successfully. You can now log in." });
        }

        // POST: api/auth/resend-verification
        [HttpPost("resend-verification")]
        public async Task<IActionResult> ResendVerification([FromBody] ResendVerificationRequest request)
        {
            const string genericResponse = "If that account exists and is unverified, a verification link has been sent.";

            if (string.IsNullOrWhiteSpace(request.Email))
            {
                return Ok(new { message = genericResponse });
            }

            var normalizedEmail = request.Email.Trim().ToLowerInvariant();
            var user = await _context.Users.FirstOrDefaultAsync(u => u.Email == normalizedEmail);

            if (user == null || user.IsEmailVerified)
            {
                return Ok(new { message = genericResponse });
            }

            if (user.LastVerificationEmailSentDttm.HasValue &&
                user.LastVerificationEmailSentDttm.Value > DateTime.UtcNow.AddSeconds(-60))
            {
                return StatusCode(StatusCodes.Status429TooManyRequests, new
                {
                    message = "Please wait 60 seconds before requesting another verification email."
                });
            }

            var now = DateTime.UtcNow;
            var rawToken = GenerateVerificationToken();
            user.VerificationToken = HashToken(rawToken);
            user.VerificationTokenExpiresAt = now.AddHours(24);
            user.LastVerificationEmailSentDttm = now;
            user.UpdatedDttm = now;
            await _context.SaveChangesAsync();

            await SendVerificationEmailAsync(user, rawToken);

            return Ok(new { message = genericResponse });
        }

        private string GenerateJwtToken(User user, out DateTime expiresAt)
        {
            var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_config["Jwt:Key"]!));
            var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
            var expiryMinutes = double.Parse(_config["Jwt:ExpiryMinutes"] ?? "60");
            expiresAt = DateTime.UtcNow.AddMinutes(expiryMinutes);

            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Email, user.Email),
                new Claim(ClaimTypes.Name, user.Name),
                new Claim(ClaimTypes.Role, user.Role)
            };

            var jwt = new JwtSecurityToken(
                issuer: _config["Jwt:Issuer"],
                audience: _config["Jwt:Audience"],
                claims: claims,
                expires: expiresAt,
                signingCredentials: creds
            );

            return new JwtSecurityTokenHandler().WriteToken(jwt);
        }

        private static string GenerateVerificationToken() =>
            WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

        private static string HashToken(string token) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

        private async Task SendVerificationEmailAsync(User user, string rawToken)
        {
            var verifyUrl =
                $"{_emailSettings.ClientBaseUrl.TrimEnd('/')}/verify-email" +
                $"?email={Uri.EscapeDataString(user.Email)}&token={Uri.EscapeDataString(rawToken)}";

            var safeUrl = HtmlEncoder.Default.Encode(verifyUrl);
            var plainText = $"Verify your Velora account by opening this link (valid for 24 hours):\n{verifyUrl}";
            var html = $"<p>Verify your Velora account (link valid for 24 hours):</p><p><a href=\"{safeUrl}\">Verify Email</a></p>";

            await _emailSender.SendEmailAsync(user.Email, "Verify your Velora email", plainText, html);
        }
    }
}