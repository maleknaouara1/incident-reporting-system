using IncidentReporting.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Infrastructure.Repositories;
using FluentValidation;
using FluentValidation.AspNetCore;
using IncidentReporting.Application.Incidents.Validators;
using IncidentReporting.Application.Incidents.Services;
using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Infrastructure.Identity;
using IncidentReporting.Application.Auth;
using IncidentReporting.Application.Users;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using System.Text;
using System.Threading.RateLimiting;
using IncidentReporting.API.Services;
using IncidentReporting.API.ExceptionHandling;
using IncidentReporting.API.Startup;
using IncidentReporting.Application.AI;
using IncidentReporting.Infrastructure.AI;
using IncidentReporting.Infrastructure.Knowledge;
using IncidentReporting.Application.Knowledge;
using IncidentReporting.Infrastructure.Integrations;
using IncidentReporting.Application.Integrations;
using IncidentReporting.Application.Incidents.Sla;
using IncidentReporting.Application.Incidents.Major;
using IncidentReporting.Application.Insights;
using IncidentReporting.Application.Copilot;
using IncidentReporting.API.Mcp;
using IncidentReporting.API.Realtime;
using IncidentReporting.Application.Privacy;
using IncidentReporting.Application.Regulatory;
using IncidentReporting.Infrastructure.Privacy;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.API.Filters;
using Microsoft.AspNetCore.RateLimiting;
using IncidentReporting.Application.Incidents.Attachments;
using IncidentReporting.Infrastructure.Email;
using IncidentReporting.Infrastructure.Storage;
using Microsoft.AspNetCore.HttpOverrides;
using IncidentReporting.Application.Incidents.Mailbox;

var builder = WebApplication.CreateBuilder(args);

// Behind a reverse proxy (Docker deployment) the API only sees the proxy's address and plain HTTP.
// Trust X-Forwarded-For/Proto so rate limiting is per real client and HTTPS is detected (Secure cookies).
// Only enable this when the API is reachable exclusively through the proxy.
var reverseProxySection = builder.Configuration.GetSection("ReverseProxy");
var behindReverseProxy = reverseProxySection.GetValue<bool>("Enabled");

if (behindReverseProxy)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        // One hop per proxy in front of the API (Caddy + nginx = 2)
        options.ForwardLimit = reverseProxySection.GetValue("ForwardLimit", 1);
        // The proxies live on the private Docker network, whose addresses aren't known in advance
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    });
}

builder.Services.Configure<JwtSettings>(builder.Configuration.GetSection(JwtSettings.SectionName));

var jwtSettings = builder.Configuration.GetSection(JwtSettings.SectionName).Get<JwtSettings>()
    ?? throw new InvalidOperationException("Jwt configuration section is missing.");

if (string.IsNullOrWhiteSpace(jwtSettings.Key) || jwtSettings.Key.Length < 32)
{
    throw new InvalidOperationException(
        "Jwt:Key is missing or too short (minimum 32 characters). " +
        "Set it via `dotnet user-secrets set \"Jwt:Key\" \"<value>\"` (dev) or an environment variable (prod) " +
        "— never commit it to appsettings.json.");
}

builder.Services.AddControllers();

builder.Services.Configure<FrontendSettings>(builder.Configuration.GetSection(FrontendSettings.SectionName));
var frontendSettings = builder.Configuration.GetSection(FrontendSettings.SectionName).Get<FrontendSettings>() ?? new FrontendSettings();

builder.Services.AddCors(options =>
{
    options.AddPolicy("FrontendCorsPolicy", policy =>
    {
        policy.WithOrigins(frontendSettings.BaseUrl.TrimEnd('/'))
              .AllowAnyHeader()
              .AllowAnyMethod()
              // Lets the browser send the HttpOnly refresh token cookie to /api/auth
              .AllowCredentials();
    });
});

// Live updates: every saved incident change is announced to the browsers allowed to see it
builder.Services.AddSignalR();
builder.Services.AddSingleton<IIncidentChangeNotifier, SignalRIncidentNotifier>();
builder.Services.AddScoped<IncidentChangeInterceptor>();
builder.Services.AddDbContext<AppDbContext>((provider, options) => options
    .UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"))
    .AddInterceptors(provider.GetRequiredService<IncidentChangeInterceptor>()));
builder.AddTelemetry();

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    // Browsers cannot set headers on a WebSocket: the live-update hub, and only it, reads the query string
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = context =>
        {
            if (context.Request.Path.StartsWithSegments(IncidentHub.Path) && context.Request.Query["access_token"] is { Count: > 0 } token)
                context.Token = token;
            return Task.CompletedTask;
        }
    };
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ClockSkew = TimeSpan.FromSeconds(30),

        ValidIssuer = jwtSettings.Issuer,
        ValidAudience = jwtSettings.Audience,

        IssuerSigningKey = new SymmetricSecurityKey(
            Encoding.UTF8.GetBytes(jwtSettings.Key))
    };
});

builder.Services.AddAuthorization();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // Partitioned by client IP so one noisy/abusive client can't exhaust the
    // auth quota for every other user (a plain AddFixedWindowLimiter here would
    // create a single bucket shared by all callers).
    // Knowledge search runs an embedding per call (a paid API call with an external model)
    options.AddPolicy("knowledge", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.User.Identity?.Name
                ?? httpContext.Connection.RemoteIpAddress?.ToString()
                ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                Window = TimeSpan.FromMinutes(1),
                PermitLimit = 60,
                QueueLimit = 0
            }));

    // n8n calls (digest, activity notes)
    options.AddPolicy("integration", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                Window = TimeSpan.FromMinutes(1),
                PermitLimit = 120,
                QueueLimit = 0
            }));

    // Each copilot answer is a model call (cost, latency)
    options.AddPolicy("copilot", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                ?? httpContext.Connection.RemoteIpAddress?.ToString()
                ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                Window = TimeSpan.FromMinutes(1),
                PermitLimit = 20,
                QueueLimit = 0
            }));

    options.AddPolicy("auth", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                Window = TimeSpan.FromMinutes(1),
                PermitLimit = 10,
                QueueLimit = 0,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst
            }));
});

builder.Services.AddHsts(options =>
{
    options.Preload = true;
    options.IncludeSubDomains = true;
    options.MaxAge = TimeSpan.FromDays(60);
});

builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();

builder.Services.AddScoped<IJwtTokenGenerator, JwtTokenGenerator>();
builder.Services.AddScoped<IPasswordHasher, PasswordHasher>();
builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
builder.Services.AddScoped<IPasswordResetTokenRepository, PasswordResetTokenRepository>();
builder.Services.AddScoped<IIncidentRepository, IncidentRepository>();
builder.Services.AddScoped<IIncidentService, IncidentService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IUserManagementService, UserManagementService>();
builder.Services.AddScoped<IIncidentAttachmentRepository, IncidentAttachmentRepository>();
builder.Services.AddScoped<IIncidentAttachmentService, IncidentAttachmentService>();

builder.Services.Configure<AttachmentSettings>(builder.Configuration.GetSection(AttachmentSettings.SectionName));
builder.Services.AddScoped<IAttachmentStorage, LocalFileAttachmentStorage>();

builder.Services.Configure<SmtpSettings>(builder.Configuration.GetSection(SmtpSettings.SectionName));
builder.Services.AddScoped<MockEmailSender>();
builder.Services.AddScoped<SmtpEmailSender>();
builder.Services.AddScoped<IEmailSender>(provider =>
{
    var settings = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<SmtpSettings>>().Value;
    return settings.IsMockEnabled
        ? provider.GetRequiredService<MockEmailSender>()
        : provider.GetRequiredService<SmtpEmailSender>();
});

// AI: any OpenAI-compatible model (OpenAI, Azure, Ollama...) when configured; otherwise keyword
// rules, local embeddings and extractive suggestions, so everything works offline and for free
builder.Services.Configure<AiSettings>(builder.Configuration.GetSection(AiSettings.SectionName));
builder.Services.AddSingleton<AiClientFactory>();
builder.Services.AddScoped<RuleBasedIncidentAnalyzer>();
builder.Services.AddScoped<IAiIncidentAnalyzer>(provider => new LlmIncidentAnalyzer(
    provider.GetRequiredService<AiClientFactory>().ChatClient,
    provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<AiSettings>>(),
    provider.GetRequiredService<ILogger<LlmIncidentAnalyzer>>(),
    provider.GetRequiredService<RuleBasedIncidentAnalyzer>()));
builder.Services.AddScoped<IResolutionAdvisor>(provider => new LlmResolutionAdvisor(
    provider.GetRequiredService<AiClientFactory>().ChatClient,
    provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<AiSettings>>(),
    provider.GetRequiredService<ILogger<LlmResolutionAdvisor>>()));
builder.Services.AddScoped<IAiDecisionLogRepository, AiDecisionLogRepository>();

// Knowledge base (RAG): resolved incidents and articles, embedded and searched by meaning
builder.Services.AddSingleton<IEmbeddingService>(provider =>
{
    var generator = provider.GetRequiredService<AiClientFactory>().EmbeddingGenerator;
    return generator is null
        ? new LocalHashingEmbeddingService()
        : new RemoteEmbeddingService(generator, provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<AiSettings>>());
});
builder.Services.AddSingleton<IKnowledgeVectorStore, InMemoryKnowledgeVectorStore>();
builder.Services.AddSingleton<KnowledgeIndexQueue>();
builder.Services.AddSingleton<IKnowledgeIndexQueue>(provider => provider.GetRequiredService<KnowledgeIndexQueue>());
builder.Services.AddScoped<IKnowledgeChunkRepository, KnowledgeChunkRepository>();
builder.Services.AddScoped<IKnowledgeArticleRepository, KnowledgeArticleRepository>();
builder.Services.AddScoped<KnowledgeIndexer>();
builder.Services.AddScoped<IKnowledgeSearchService, KnowledgeSearchService>();
builder.Services.AddScoped<IKnowledgeArticleService, KnowledgeArticleService>();
builder.Services.AddHostedService<KnowledgeIndexingService>();
// Automation (n8n): incident events go to an outbox and are delivered signed, with retries
builder.Services.Configure<N8nSettings>(builder.Configuration.GetSection(N8nSettings.SectionName));
builder.Services.Configure<SlaSettings>(builder.Configuration.GetSection(SlaSettings.SectionName));
builder.Services.Configure<IntegrationSettings>(builder.Configuration.GetSection(IntegrationSettings.SectionName));
builder.Services.AddScoped<IIntegrationEventRepository, IntegrationEventRepository>();
builder.Services.AddScoped<IntegrationEventPublisher>();
builder.Services.AddScoped<IN8nService>(provider => provider.GetRequiredService<IntegrationEventPublisher>());
builder.Services.AddHttpClient<IntegrationEventDispatcher>(client => client.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddHostedService<IntegrationEventDispatcherService>();
builder.Services.AddScoped<SlaMonitor>();
builder.Services.AddHostedService<SlaMonitorService>();
builder.Services.AddScoped<AutomationService>();
builder.Services.AddScoped<IntegrationApiKeyFilter>();

// Insights: waves of reports become major incidents, trends, outside events (via n8n)
builder.Services.Configure<StormSettings>(builder.Configuration.GetSection(StormSettings.SectionName));
builder.Services.Configure<InsightsSettings>(builder.Configuration.GetSection(InsightsSettings.SectionName));
builder.Services.AddScoped<IncidentSimilarity>();
builder.Services.AddScoped<StormDetector>();
builder.Services.AddHostedService<StormMonitorService>();
builder.Services.AddScoped<IExternalSignalRepository, ExternalSignalRepository>();
builder.Services.AddScoped<ExternalSignalService>();
builder.Services.AddScoped<InsightsService>();

// Engineer copilot (proposes, never acts) and MCP server for AI assistants (read-only)
builder.Services.AddScoped<IncidentContextBuilder>();
builder.Services.AddScoped<ICopilotModel>(provider => new LlmCopilotModel(
    provider.GetRequiredService<AiClientFactory>().ChatClient,
    provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<AiSettings>>(),
    provider.GetRequiredService<IKnowledgeSearchService>(),
    provider.GetRequiredService<InsightsService>(),
    provider.GetRequiredService<ILogger<LlmCopilotModel>>()));
builder.Services.AddScoped<CopilotService>();

// Compliance: NIS2 deadlines, personal data
builder.Services.AddScoped<IRegulatoryCaseRepository, RegulatoryCaseRepository>();
builder.Services.AddScoped<RegulatoryService>();
builder.Services.Configure<PrivacySettings>(builder.Configuration.GetSection(PrivacySettings.SectionName));
builder.Services.AddScoped<IPrivacyService, PrivacyService>();
builder.Services.AddHostedService<ComplianceService>();
builder.Services.Configure<McpSettings>(builder.Configuration.GetSection(McpSettings.SectionName));
var mcpEnabled = builder.Configuration.GetValue<bool>("Mcp:Enabled");
builder.Services.AddAuthentication()
    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, McpApiKeyAuthenticationHandler>(McpApiKeyAuthenticationHandler.SchemeName, null);
builder.Services.AddAuthorization(options => options.AddPolicy("mcp", policy => policy
    .AddAuthenticationSchemes(McpApiKeyAuthenticationHandler.SchemeName)
    .RequireAuthenticatedUser()));
builder.Services.AddMcpServer()
    .WithHttpTransport(options => options.Stateless = true)
    .WithTools<IncidentMcpTools>();
builder.Services.Configure<EmailIntakeSettings>(builder.Configuration.GetSection(EmailIntakeSettings.SectionName));
builder.Services.AddScoped<IEmailIncidentService, EmailIncidentService>();

// Reads the incident mailbox and turns incident emails into auto-assigned incidents
builder.Services.Configure<MailboxSettings>(builder.Configuration.GetSection(MailboxSettings.SectionName));
builder.Services.AddScoped<IMailboxClient, ImapMailboxClient>();
builder.Services.AddSingleton<MailboxIntakeState>();
builder.Services.AddScoped<MailboxIntakeProcessor>();
builder.Services.AddHostedService<MailboxPollingService>();
builder.Services.AddScoped<EmailIntakeApiKeyFilter>();
builder.Services.AddFluentValidationAutoValidation();
builder.Services.AddValidatorsFromAssemblyContaining<CreateIncidentRequestValidator>();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "AI Incident Reporting API",
        Version = "v1"
    });

    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter your JWT token only. Example: eyJhbGciOi..."
    });

    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = []
    });
});
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
var app = builder.Build();

using (var startupScope = app.Services.CreateScope())
{
    var emailIntakeSettings = startupScope.ServiceProvider
        .GetRequiredService<Microsoft.Extensions.Options.IOptions<EmailIntakeSettings>>().Value;

    if (emailIntakeSettings.IsEnabled)
    {
        if (string.IsNullOrWhiteSpace(emailIntakeSettings.ApiKey))
        {
            throw new InvalidOperationException(
                "EmailIntake is enabled but no API key is configured. Set EmailIntake:ApiKey via an environment variable or user secrets.");
        }

        var userRepository = startupScope.ServiceProvider.GetRequiredService<IUserRepository>();
        var systemUser = await userRepository.GetByIdAsync(emailIntakeSettings.SystemUserId);

        if (systemUser is null || !systemUser.IsActive)
        {
            throw new InvalidOperationException(
                "EmailIntake is enabled but EmailIntake:SystemUserId does not resolve to an existing, active user.");
        }
    }

    await AdminSeeder.SeedAsync(startupScope.ServiceProvider, app.Configuration);
}

if (behindReverseProxy)
{
    // Must run first so everything after sees the real client IP and scheme
    app.UseForwardedHeaders();
}

app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
else
{
    app.UseHsts();
}

if (!behindReverseProxy)
{
    // Behind the proxy, HTTP→HTTPS redirection is the proxy's job
    app.UseHttpsRedirection();
}

app.UseCors("FrontendCorsPolicy");
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
// The connection ends with the access token; the browser reconnects with a fresh one
app.MapHub<IncidentHub>(IncidentHub.Path, options => options.CloseOnAuthenticationExpiration = true);
if (mcpEnabled)
{
    // Read-only tools for AI assistants, authenticated by the MCP key
    app.MapMcp("/mcp").RequireAuthorization("mcp").RequireRateLimiting("integration");
}

app.Run();
