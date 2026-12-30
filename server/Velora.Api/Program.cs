using System.ClientModel;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.IdentityModel.Tokens;
using OpenAI;
using Velora.Api.Services;
using Velora.Database;

var builder = WebApplication.CreateBuilder(args);

var cfAccountId = builder.Configuration["AiSettings:CloudflareAccountId"]
    ?? throw new InvalidOperationException("CloudflareAccountId is missing.");
var cfApiToken = builder.Configuration["AiSettings:CloudflareApiToken"]
    ?? throw new InvalidOperationException("CloudflareApiToken is missing.");
var cfChatModel = builder.Configuration["AiSettings:CloudflareChatModel"]
    ?? "@cf/meta/llama-3.1-8b-instruct";

var openAiClient = new OpenAIClient(
    new ApiKeyCredential(cfApiToken),
    new OpenAIClientOptions
    {
        Endpoint = new Uri($"https://api.cloudflare.com/client/v4/accounts/{cfAccountId}/ai/v1")
    }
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
        .AllowAnyHeader()
        .AllowAnyMethod();
    });
});

builder.Services.AddSingleton<IChatClient>(
    openAiClient.GetChatClient(cfChatModel).AsIChatClient()
);

builder.Services.AddScoped<IProductSearchService, ProductSearchServices>();
builder.Services.AddScoped<IFileStorageService, LocalFileStorageService>();

// Add services to the container.
builder.Services.AddControllers().AddJsonOptions(options =>
{
    options.JsonSerializerOptions.WriteIndented = true;
});
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

builder.Services.AddDbContext<VeloraDbContext>(options => options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

var jwtKey = builder.Configuration["Jwt:Key"]!;

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new Microsoft.IdentityModel.Tokens.TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidAudience = builder.Configuration["Jwt:Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey))
        };
    });

builder.Services.Configure<EmailSettings>(builder.Configuration.GetSection("EmailSettings"));
builder.Services.AddScoped<IEmailSender, SmtpEmailSender>();

builder.Services.AddAuthorization();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseCors(corsPolicyName);
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.Run();