using ATOS.Application.Configuration;
using ATOS.Domain.Entities;

namespace ATOS.Application.Interfaces;

/// <summary>
/// Result envelope for resilient external HTTP calls with latency, cache, and correlation telemetry.
/// </summary>
public sealed record ResilientHttpResult(
    bool Success,
    int StatusCode,
    string Body,
    bool FromCache,
    double LatencyMs,
    string? ErrorMessage,
    string CorrelationId
);

/// <summary>
/// Shared resilience pipeline providing retry, timeout, circuit breaker, rate-limit tracking, caching, and structured logging.
/// </summary>
public interface IResilientHttpExecutor
{
    Task<ResilientHttpResult> SendAsync(
        string providerName,
        ProviderEndpointOptions options,
        Func<HttpRequestMessage> requestFactory,
        string? cacheKey = null,
        string? correlationId = null,
        CancellationToken ct = default);
}

/// <summary>
/// Encrypts and masks sensitive broker/API credentials at rest.
/// </summary>
public interface ISecretProtector
{
    string Protect(string? plainText);
    string Unprotect(string? protectedOrPlain);
    string Mask(string? protectedOrPlain);
}

/// <summary>
/// Abstraction for market data providers (Yahoo Finance, NSE India, TejHQ, Shoonya, etc.) following Open/Closed Principle.
/// </summary>
public interface IMarketDataProvider
{
    string ProviderName { get; }
    int Priority { get; }
    bool IsEnabled { get; }
    bool SupportsLiveQuotes { get; }
    bool SupportsHistoricalCandles { get; }

    Task<MarketQuoteSnapshot?> FetchQuoteAsync(string symbol, string exchange, string correlationId, CancellationToken ct = default);
    Task<IReadOnlyList<MarketCandle>> FetchCandlesAsync(string symbol, string timeframe, int count, string correlationId, CancellationToken ct = default);
}

/// <summary>
/// Optional batch-quote capability so providers like Yahoo Finance can fetch an entire watchlist in a single HTTP request.
/// </summary>
public interface IBatchMarketDataProvider
{
    Task<IReadOnlyDictionary<string, MarketQuoteSnapshot>> FetchQuotesBatchAsync(
        IReadOnlyList<string> symbols,
        string exchange,
        string correlationId,
        CancellationToken ct = default);
}

/// <summary>
/// Discovers live market-wide top gainers / high-return NSE stocks dynamically without relying solely on a static list.
/// </summary>
public interface IMarketMoverDiscoveryProvider
{
    string ProviderName { get; }
    bool IsEnabled { get; }

    Task<IReadOnlyList<(MarketQuoteSnapshot Quote, string CompanyName)>> FetchTopNseGainersAsync(
        int count,
        decimal minChangePercent,
        long minVolume,
        decimal minPriceInr,
        string correlationId,
        CancellationToken ct = default);
}

/// <summary>
/// Abstraction for financial news & corporate announcement providers (NewsAPI, GNews, NSE Announcements).
/// </summary>
public interface INewsProvider
{
    string ProviderName { get; }
    bool IsEnabled { get; }

    Task<IReadOnlyList<NewsArticle>> FetchNewsAsync(IEnumerable<string> symbols, string correlationId, CancellationToken ct = default);
}
