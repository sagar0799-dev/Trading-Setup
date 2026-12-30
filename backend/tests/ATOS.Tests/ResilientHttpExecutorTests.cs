using System.Net;
using System.Text;
using ATOS.Application.Configuration;
using ATOS.Infrastructure.Resilience;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace ATOS.Tests;

public class ResilientHttpExecutorTests
{
    private sealed class FixedResponseHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        public FixedResponseHandler(HttpStatusCode status) => _status = status;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(_status)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            });
    }

    private sealed class TestHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpClient _client;
        public TestHttpClientFactory(HttpClient client) => _client = client;
        public HttpClient CreateClient(string name) => _client;
    }

    [Fact]
    public async Task SendAsync_DoesNotTripCircuitBreaker_OnSingleSymbol404()
    {
        using var client = new HttpClient(new FixedResponseHandler(HttpStatusCode.NotFound));
        var cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var executor = new ResilientHttpExecutor(new TestHttpClientFactory(client), cache, NullLogger<ResilientHttpExecutor>.Instance);
        var opts = new ProviderEndpointOptions
        {
            Enabled = true,
            RetryCount = 0,
            CircuitBreakerFailureThreshold = 2,
            CircuitBreakerBreakSeconds = 60,
            CacheDurationSeconds = 0,
            RateLimitPerMinute = 100
        };

        for (var i = 0; i < 5; i++)
        {
            var res = await executor.SendAsync("Yahoo Finance", opts, () => new HttpRequestMessage(HttpMethod.Get, "https://example.test/TATAMOTORS.NS"));
            Assert.False(res.Success);
            Assert.Equal(404, res.StatusCode); // Never turns into 503 Circuit breaker OPEN
        }
    }
}
