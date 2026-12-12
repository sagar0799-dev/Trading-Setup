using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ATOS.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ATOS.Tests;

public class MicrosoftAuthEnabledWebFactory : WebApplicationFactory<Program>
{
    private readonly string _dbName = $"atos_auth_test_{Guid.NewGuid():N}.db";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Auth:Microsoft:Enabled", "true");
        builder.UseSetting("Auth:Microsoft:TenantId", "8e4f6933-48a1-420c-8da8-582b76a258fc");
        builder.UseSetting("Auth:Microsoft:ClientId", "d9206eaa-04e5-440d-a63c-badfaa6d3925");
        builder.UseSetting("Auth:Microsoft:Scope", "ATOS.Access");
        builder.UseSetting("Auth:Microsoft:AllowedEmails:0", "sagar.vyavhare0799@gmail.com");
        builder.ConfigureServices(services =>
        {
            var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<AtosDbContext>));
            if (descriptor != null) services.Remove(descriptor);

            services.AddDbContext<AtosDbContext>(opts => opts.UseSqlite($"Data Source={_dbName}"));
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { if (File.Exists(_dbName)) File.Delete(_dbName); } catch { }
    }
}

public class MicrosoftAuthTests : IClassFixture<MicrosoftAuthEnabledWebFactory>
{
    private readonly HttpClient _client;

    public MicrosoftAuthTests(MicrosoftAuthEnabledWebFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task AuthConfigAndHealth_ArePublic_WhileTradingEndpointsRequireJwt()
    {
        var health = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        var cfgResp = await _client.GetAsync("/api/auth/config");
        Assert.Equal(HttpStatusCode.OK, cfgResp.StatusCode);
        var cfg = await cfgResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(cfg.GetProperty("enabled").GetBoolean());
        Assert.Equal("8e4f6933-48a1-420c-8da8-582b76a258fc", cfg.GetProperty("tenantId").GetString());
        Assert.Equal("d9206eaa-04e5-440d-a63c-badfaa6d3925", cfg.GetProperty("clientId").GetString());
        Assert.Equal("api://d9206eaa-04e5-440d-a63c-badfaa6d3925/ATOS.Access", cfg.GetProperty("scope").GetString());

        var unauthDash = await _client.GetAsync("/api/dashboard");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthDash.StatusCode);

        var unauthSettings = await _client.GetAsync("/api/settings");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthSettings.StatusCode);

        var unauthMe = await _client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthMe.StatusCode);
    }
}
