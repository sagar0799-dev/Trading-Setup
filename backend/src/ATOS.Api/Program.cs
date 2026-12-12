using System.Security.Claims;
using ATOS.Application;
using ATOS.Application.Configuration;
using ATOS.Infrastructure;
using ATOS.Infrastructure.Persistence;
using ATOS.Infrastructure.SignalR;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// Hierarchical configuration: appsettings.json -> appsettings.{Env}.json -> User Secrets -> Environment Variables
builder.Configuration
    .AddUserSecrets<Program>(optional: true)
    .AddEnvironmentVariables();

var otlpEndpoint = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
var hasOtlp = !string.IsNullOrWhiteSpace(otlpEndpoint);

builder.Host.UseSerilog((ctx, lc) => lc
    .ReadFrom.Configuration(ctx.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console(),
    writeToProviders: hasOtlp);

if (hasOtlp)
{
    builder.Logging.AddOpenTelemetry(logging =>
    {
        logging.IncludeFormattedMessage = true;
        logging.IncludeScopes = true;
        logging.SetResourceBuilder(ResourceBuilder.CreateDefault().AddService("ATOS.Api"));
        logging.AddOtlpExporter();
    });
}

builder.Services.AddControllers()
    .AddJsonOptions(opts =>
    {
        opts.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new() { Title = "ATOS - AI Trading Operating System API", Version = "v1" });
});

builder.Services.AddSignalR()
    .AddJsonProtocol(opts =>
    {
        opts.PayloadSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
    });

var securityOpts = builder.Configuration.GetSection(SecurityOptions.SectionName).Get<SecurityOptions>() ?? new SecurityOptions();
var microsoftAuth = builder.Configuration.GetSection(MicrosoftAuthOptions.SectionName).Get<MicrosoftAuthOptions>() ?? new MicrosoftAuthOptions();
builder.Services.Configure<MicrosoftAuthOptions>(builder.Configuration.GetSection(MicrosoftAuthOptions.SectionName));
var authEnforced = microsoftAuth.Enabled
    && !string.IsNullOrWhiteSpace(microsoftAuth.TenantId)
    && !string.IsNullOrWhiteSpace(microsoftAuth.ClientId);

if (authEnforced)
{
    var authority = $"{microsoftAuth.Instance.TrimEnd('/')}/{microsoftAuth.TenantId.Trim()}/v2.0";
    var validAudiences = new[]
    {
        microsoftAuth.ClientId.Trim(),
        $"api://{microsoftAuth.ClientId.Trim()}"
    };

    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options =>
        {
            options.Authority = authority;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuers = new[]
                {
                    authority,
                    $"https://sts.windows.net/{microsoftAuth.TenantId.Trim()}/"
                },
                ValidateAudience = true,
                ValidAudiences = validAudiences
            };
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    var accessToken = context.Request.Query["access_token"];
                    var path = context.HttpContext.Request.Path;
                    if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs"))
                    {
                        context.Token = accessToken;
                    }
                    return Task.CompletedTask;
                },
                OnTokenValidated = context =>
                {
                    if (microsoftAuth.AllowedObjectIds.Length > 0 || microsoftAuth.AllowedEmails.Length > 0)
                    {
                        var principal = context.Principal;
                        var oid = principal?.FindFirstValue("oid")
                            ?? principal?.FindFirstValue("http://schemas.microsoft.com/identity/claims/objectidentifier")
                            ?? string.Empty;
                        var emails = new[]
                        {
                            principal?.FindFirstValue("preferred_username"),
                            principal?.FindFirstValue(ClaimTypes.Email),
                            principal?.FindFirstValue("email"),
                            principal?.FindFirstValue(ClaimTypes.Upn)
                        }.Where(v => !string.IsNullOrWhiteSpace(v)).Cast<string>().ToArray();

                        var oidMatch = !string.IsNullOrEmpty(oid)
                            && microsoftAuth.AllowedObjectIds.Contains(oid, StringComparer.OrdinalIgnoreCase);
                        var emailMatch = emails.Any(e =>
                            microsoftAuth.AllowedEmails.Contains(e, StringComparer.OrdinalIgnoreCase));

                        if (!oidMatch && !emailMatch)
                        {
                            context.Fail("Microsoft account is not authorized to access this ATOS trading terminal.");
                        }
                    }
                    return Task.CompletedTask;
                }
            };
        });
    builder.Services.AddAuthorization();
}
builder.Services.AddCors(opts =>
{
    opts.AddPolicy("FrontendPolicy", policy =>
    {
        if (securityOpts.AllowedOrigins.Length > 0)
        {
            policy.WithOrigins(securityOpts.AllowedOrigins)
                  .AllowAnyHeader()
                  .AllowAnyMethod()
                  .AllowCredentials();
        }
        else
        {
            policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod();
        }
    });
});

builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("ATOS.Api"))
    .WithTracing(tracing =>
    {
        tracing
            .AddAspNetCoreInstrumentation(opts =>
            {
                opts.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health");
            })
            .AddHttpClientInstrumentation();
        if (hasOtlp) tracing.AddOtlpExporter();
    })
    .WithMetrics(metrics =>
    {
        metrics
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddRuntimeInstrumentation();
        if (hasOtlp) metrics.AddOtlpExporter();
    });

builder.Services.AddApplication();
var enableBgLoop = builder.Environment.EnvironmentName != "Testing";
builder.Services.AddInfrastructure(builder.Configuration, enableBackgroundLoop: enableBgLoop);

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AtosDbContext>();
    await db.Database.EnsureCreatedAsync();
    await DatabaseSeeder.SeedAsync(db);

    var protector = scope.ServiceProvider.GetRequiredService<ATOS.Application.Interfaces.ISecretProtector>();
    var existingSettings = await db.SystemSettings.FirstOrDefaultAsync();
    if (existingSettings != null)
    {
        var changed = false;
        string ProtectIfPlain(string val)
        {
            if (!string.IsNullOrWhiteSpace(val) && !val.StartsWith("ENC:v1:", StringComparison.Ordinal))
            {
                changed = true;
                return protector.Protect(val);
            }
            return val;
        }
        existingSettings.ShoonyaPassword = ProtectIfPlain(existingSettings.ShoonyaPassword);
        existingSettings.ShoonyaApiKey = ProtectIfPlain(existingSettings.ShoonyaApiKey);
        existingSettings.ShoonyaTotpSecret = ProtectIfPlain(existingSettings.ShoonyaTotpSecret);
        existingSettings.GrowwAccessToken = ProtectIfPlain(existingSettings.GrowwAccessToken);
        existingSettings.NewsApiKey = ProtectIfPlain(existingSettings.NewsApiKey);
        existingSettings.GNewsApiKey = ProtectIfPlain(existingSettings.GNewsApiKey);
        if (changed) await db.SaveChangesAsync();
    }
}

if (securityOpts.EnableSwagger)
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});

app.UseCors("FrontendPolicy");
app.UseSerilogRequestLogging();

if (authEnforced)
{
    app.UseAuthentication();
    app.UseAuthorization();
}

var controllers = app.MapControllers();
var hub = app.MapHub<TradingHub>("/hubs/events");
if (authEnforced)
{
    controllers.RequireAuthorization();
    hub.RequireAuthorization();
}

app.MapGet("/health", () => Results.Ok(new { status = "healthy", service = "ATOS.Api", utc = DateTime.UtcNow })).AllowAnonymous();

app.Run();

public partial class Program { }
