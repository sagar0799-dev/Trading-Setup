using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using ATOS.Infrastructure.EventBus;
using ATOS.Infrastructure.Persistence;
using ATOS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace ATOS.Tests;

public class ShoonyaAndTotpTests
{
    private sealed class CapturingExecutor : IResilientHttpExecutor
    {
        public string? LastBody { get; private set; }
        public string? LastUrl { get; private set; }
        private readonly string _responseJson;

        public CapturingExecutor(string responseJson) => _responseJson = responseJson;

        public async Task<ResilientHttpResult> SendAsync(
            string providerName,
            ProviderEndpointOptions options,
            Func<HttpRequestMessage> requestFactory,
            string? cacheKey = null,
            string? correlationId = null,
            CancellationToken ct = default)
        {
            using var req = requestFactory();
            LastUrl = req.RequestUri?.ToString();
            LastBody = req.Content != null ? await req.Content.ReadAsStringAsync(ct) : null;
            return new ResilientHttpResult(true, 200, _responseJson, false, 15.0, null, correlationId ?? "corr");
        }
    }

    private sealed class NoOpPublisher : IEventStreamPublisher
    {
        public Task<SystemEvent> PublishAsync(EventCategory category, EventSeverity severity, string source, string title, string message, string? symbol = null, object? payload = null, string? correlationId = null, CancellationToken ct = default) =>
            Task.FromResult(new SystemEvent());
        public Task BroadcastQuoteAsync(MarketQuoteSnapshot quote, CancellationToken ct = default) => Task.CompletedTask;
        public Task BroadcastAgentStateAsync(AgentState agent, CancellationToken ct = default) => Task.CompletedTask;
        public Task BroadcastDecisionAsync(TradeDecision decision, CancellationToken ct = default) => Task.CompletedTask;
        public Task BroadcastOrderAsync(TradeOrder order, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoOpBus : IMarketEventBus
    {
        public long PublishedEventsCount => 0;
        public long DispatchedHandlersCount => 0;
        public ValueTask PublishAsync(MarketBusEvent evt, CancellationToken ct = default) => ValueTask.CompletedTask;
    }

    [Fact]
    public void TotpGenerator_MatchesRfc6238Sha1Vector()
    {
        // RFC 6238 Appendix B test vector for ASCII "12345678901234567890" (Base32: GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ) at t=59s -> 94287082 mod 10^6 = 287082
        var otp = TotpGenerator.ComputeTotp("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", DateTimeOffset.FromUnixTimeSeconds(59));
        Assert.Equal("287082", otp);
    }

    [Fact]
    public async Task ShoonyaClient_LiveLogin_HashesPasswordSeparatelyAndPersistsSession()
    {
        var opts = new DbContextOptionsBuilder<AtosDbContext>()
            .UseInMemoryDatabase($"shoonya_{Guid.NewGuid():N}")
            .Options;
        await using var db = new AtosDbContext(opts);

        var executor = new CapturingExecutor("""{"stat":"Ok","susertoken":"LIVE-TOKEN-XYZ"}""");
        var store = new ShoonyaSessionStore();
        var intelOpts = Options.Create(new MarketIntelligenceOptions());
        var ws = new ShoonyaWebSocketClient(new NoOpBus(), intelOpts, NullLogger<ShoonyaWebSocketClient>.Instance);
        var provOpts = Options.Create(new ProvidersOptions { Shoonya = new ShoonyaProviderOptions { BaseUrl = "https://api.shoonya.com/NorenWClientTP/" } });
        var defaults = Options.Create(new TradingDefaultsOptions());

        var client = new ShoonyaClient(executor, db, new NoOpPublisher(), store, ws, provOpts, defaults, NullLogger<ShoonyaClient>.Instance);

        var settings = new SystemSettings
        {
            ShoonyaUserId = "FA12345",
            ShoonyaPassword = "MyRealPassword!",
            ShoonyaVendorCode = "FA12345_U",
            ShoonyaApiKey = "MyApiSecretKey",
            ShoonyaTotpSecret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ",
            PaperTradingMode = true
        };

        var (ok, _) = await client.LoginAsync(settings, otpOverride: null, forceLiveAuth: true);
        Assert.True(ok);
        Assert.True(client.IsConnected);
        Assert.Equal("Live", client.GetStatus().Mode);
        Assert.Equal("FA12345", client.GetStatus().UserId);

        var expectedPwdHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("MyRealPassword!"))).ToLowerInvariant();
        var expectedAppKeyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("FA12345|MyApiSecretKey"))).ToLowerInvariant();
        Assert.Contains(expectedPwdHash, executor.LastBody);
        Assert.Contains(expectedAppKeyHash, executor.LastBody);
    }

    [Fact]
    public async Task BrokerStatusAndSettings_MaskPasswordAndTotpSecret()
    {
        using var factory = new TradingApiWebFactory();
        using var client = factory.CreateClient();

        var statusResp = await client.GetAsync("/api/broker/shoonya/status");
        Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);

        var connectResp = await client.PostAsJsonAsync("/api/broker/shoonya/connect", new
        {
            userId = "PAPER_UID",
            password = "SuperSecretPass99",
            vendorCode = "VC1",
            apiKey = "ApiKeySecret88",
            totpSecret = "GEZDGNBVGY3TQOJQ",
            forceLiveAuth = false
        });
        Assert.Equal(HttpStatusCode.OK, connectResp.StatusCode);

        var settings = await client.GetFromJsonAsync<JsonElement>("/api/settings");
        Assert.Equal("****ss99", settings.GetProperty("shoonyaPassword").GetString());
        Assert.Equal("****QOJQ", settings.GetProperty("shoonyaTotpSecret").GetString());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AtosDbContext>();
        var stored = await db.SystemSettings.FirstAsync();
        Assert.StartsWith("ENC:v1:", stored.ShoonyaPassword);
        Assert.StartsWith("ENC:v1:", stored.ShoonyaApiKey);
        Assert.StartsWith("ENC:v1:", stored.ShoonyaTotpSecret);
    }
}
