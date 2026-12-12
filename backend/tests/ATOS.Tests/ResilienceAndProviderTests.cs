using System.Net;
using System.Text;
using ATOS.Application.Configuration;
using ATOS.Infrastructure.Providers;
using ATOS.Infrastructure.Resilience;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace ATOS.Tests;

public class ResilienceAndProviderTests
{
    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;
        public StubHttpClientFactory(HttpMessageHandler handler) => _handler = handler;
        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private sealed class SequenceHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses;
        public int CallCount { get; private set; }

        public SequenceHandler(IEnumerable<Func<HttpRequestMessage, HttpResponseMessage>> responses) =>
            _responses = new Queue<Func<HttpRequestMessage, HttpResponseMessage>>(responses);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            var next = _responses.Count > 1 ? _responses.Dequeue() : _responses.Peek();
            return Task.FromResult(next(request));
        }
    }

    [Fact]
    public async Task ResilientExecutor_RetriesTransientError_AndCachesSuccess()
    {
        var handler = new SequenceHandler(new Func<HttpRequestMessage, HttpResponseMessage>[]
        {
            _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true}", Encoding.UTF8, "application/json") }
        });

        var cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var executor = new ResilientHttpExecutor(new StubHttpClientFactory(handler), cache, NullLogger<ResilientHttpExecutor>.Instance);
        var opts = new ProviderEndpointOptions { Enabled = true, RetryCount = 2, RetryBaseDelayMs = 10, CacheDurationSeconds = 60 };

        var first = await executor.SendAsync("TestProv", opts, () => new HttpRequestMessage(HttpMethod.Get, "https://example.test/data"), cacheKey: "k1");
        var second = await executor.SendAsync("TestProv", opts, () => new HttpRequestMessage(HttpMethod.Get, "https://example.test/data"), cacheKey: "k1");

        Assert.True(first.Success);
        Assert.False(first.FromCache);
        Assert.Equal(2, handler.CallCount);

        Assert.True(second.Success);
        Assert.True(second.FromCache);
        Assert.Equal(2, handler.CallCount); // Served from cache without additional HTTP call
    }

    [Fact]
    public async Task ResilientExecutor_OpensCircuitBreaker_AfterThresholdFailures()
    {
        var handler = new SequenceHandler(new Func<HttpRequestMessage, HttpResponseMessage>[]
        {
            _ => new HttpResponseMessage(HttpStatusCode.BadGateway)
        });

        var cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var executor = new ResilientHttpExecutor(new StubHttpClientFactory(handler), cache, NullLogger<ResilientHttpExecutor>.Instance);
        var opts = new ProviderEndpointOptions { Enabled = true, RetryCount = 0, CircuitBreakerFailureThreshold = 2, CircuitBreakerBreakSeconds = 60, CacheDurationSeconds = 0 };

        await executor.SendAsync("BreakerProv", opts, () => new HttpRequestMessage(HttpMethod.Get, "https://example.test/fail"));
        await executor.SendAsync("BreakerProv", opts, () => new HttpRequestMessage(HttpMethod.Get, "https://example.test/fail"));
        var third = await executor.SendAsync("BreakerProv", opts, () => new HttpRequestMessage(HttpMethod.Get, "https://example.test/fail"));

        Assert.False(third.Success);
        Assert.Equal(503, third.StatusCode);
        Assert.Contains("Circuit breaker OPEN", third.ErrorMessage);
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task YahooFinanceProvider_ParsesRealChartJsonPayload()
    {
        var sampleYahooJson = """
        {
          "chart": {
            "result": [{
              "meta": {
                "regularMarketPrice": 1302.55,
                "chartPreviousClose": 1280.00,
                "regularMarketDayHigh": 1308.00,
                "regularMarketDayLow": 1279.00,
                "regularMarketVolume": 5200000
              },
              "timestamp": [1733294700, 1733295000],
              "indicators": {
                "quote": [{
                  "open": [1281.0, 1295.0],
                  "high": [1297.0, 1308.0],
                  "low": [1279.0, 1294.0],
                  "close": [1295.0, 1302.55],
                  "volume": [120000, 185000]
                }]
              }
            }]
          }
        }
        """;

        var handler = new SequenceHandler(new Func<HttpRequestMessage, HttpResponseMessage>[]
        {
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sampleYahooJson, Encoding.UTF8, "application/json") }
        });

        var cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var executor = new ResilientHttpExecutor(new StubHttpClientFactory(handler), cache, NullLogger<ResilientHttpExecutor>.Instance);
        var provOpts = Options.Create(new ProvidersOptions
        {
            YahooFinance = new YahooFinanceOptions { Enabled = true, BaseUrl = "https://query1.finance.yahoo.com", ExchangeSuffix = ".NS", CacheDurationSeconds = 0 }
        });

        var provider = new YahooFinanceDataProvider(executor, provOpts);
        var quote = await provider.FetchQuoteAsync("RELIANCE", "NSE", "corr-1");
        var candles = await provider.FetchCandlesAsync("RELIANCE", "5m", 10, "corr-2");

        Assert.NotNull(quote);
        Assert.Equal(1302.55m, quote!.Ltp);
        Assert.Equal(5200000L, quote.Volume);
        Assert.Equal(2, candles.Count);
        Assert.Equal(1302.55m, candles[1].Close);
    }
}
