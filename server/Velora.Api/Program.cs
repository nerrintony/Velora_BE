using System.ClientModel;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.IdentityModel.Tokens;
using OpenAI;
using Velora.Api.Services;
using Velora.Database;

var builder = WebApplication.CreateBuilder(args);

var cfAccountId = builder.Configuration["AiSettings:CloudflareAccountId"];
if (string.IsNullOrWhiteSpace(cfAccountId))
    throw new InvalidOperationException("AiSettings:CloudflareAccountId is missing.");

var cfApiToken = builder.Configuration["AiSettings:CloudflareApiToken"];
if (string.IsNullOrWhiteSpace(cfApiToken))
    throw new InvalidOperationException("AiSettings:CloudflareApiToken is missing.");

var cfChatModel = builder.Configuration["AiSettings:CloudflareChatModel"];
    if (string.IsNullOrWhiteSpace(cfChatModel))
    throw new InvalidOperationException("AiSettings:CloudflareChatModel is missing.");

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException("ConnectionStrings:DefaultConnection is missing.");

var jwtKey = builder.Configuration["Jwt:Key"];
if (string.IsNullOrWhiteSpace(jwtKey) || Encoding.UTF8.GetByteCount(jwtKey) < 32)
    throw new InvalidOperationException("Jwt:Key must be configured and at least 32 bytes (256 bits) for HS256.");

var jwtIssuer = builder.Configuration["Jwt:Issuer"];
if (string.IsNullOrWhiteSpace(jwtIssuer))
    throw new InvalidOperationException("Jwt:Issuer is missing.");

var jwtAudience = builder.Configuration["Jwt:Audience"];
if (string.IsNullOrWhiteSpace(jwtAudience))
    throw new InvalidOperationException("Jwt:Audience is missing.");

var openAiClient = new OpenAIClient(
    new ApiKeyCredential(cfApiToken),
    new OpenAIClientOptions
    {
        Endpoint = new Uri($"https://api.cloudflare.com/client/v4/accounts/{cfAccountId}/ai/v1")
    }
);

builder.Services.AddSingleton<IChatClient>(
    openAiClient.GetChatClient(cfChatModel).AsIChatClient()
);

const string corsPolicyName = "VeloraFrontend";

var allowedOrigins = builder.Configuration
    .GetSection("Cors:AllowedOrigins")
    .Get<string[]>() ?? ["http://localhost:4200"];

builder.Services.AddCors(option =>
{
    option.AddPolicy(corsPolicyName, policy =>
    {
        policy.WithOrigins(allowedOrigins)
            .WithHeaders("Authorization", "Content-Type")
            .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS");
    });
});

builder.Services.AddRateLimiter(option =>
{
    option.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    option.AddPolicy("auth", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst
            }
        )
    );

    option.AddPolicy("search", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
           partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst
            }
        )
    );
});

builder.Services.AddScoped<IProductSearchService, ProductSearchServices>();
builder.Services.AddScoped<IFileStorageService, LocalFileStorageService>();

builder.Services.AddOptions<EmailSettings>()
    .Bind(builder.Configuration.GetSection("EmailSettings"))
    .Validate(s => s.Port is > 0 and <= 65535, "EmailSettings:Port must be between 1 and 65535")
    .Validate(s =>
    (builder.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(s.Host)) || 
    (!string.IsNullOrWhiteSpace(s.Host) && 
     !string.IsNullOrWhiteSpace(s.FromEmail) && 
     (string.IsNullOrWhiteSpace(s.Username) || !string.IsNullOrWhiteSpace(s.Password))),
     "EmailSettings:Host, FromEmail, and Password (when Username is set) must be configured outside Development.")
    .ValidateOnStart();

builder.Services.AddScoped<IEmailSender, SmtpEmailSender>();

builder.Services.AddProblemDetails();
// Add services to the container.
builder.Services.AddControllers().AddJsonOptions(options =>
{
    options.JsonSerializerOptions.WriteIndented = true;
});
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

builder.Services.AddDbContext<VeloraDbContext>(options => options.UseSqlServer(connectionString));

// --- 6. Authentication & Authorization ---
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtIssuer,
            ValidAudience = jwtAudience,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
            ClockSkew = TimeSpan.FromSeconds(30)
        };
    });

builder.Services.AddAuthorization();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}
else
{
    app.UseExceptionHandler();
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        ctx.Context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    }
});

app.UseRouting();
app.UseCors(corsPolicyName);
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.MapControllers();
app.Run();