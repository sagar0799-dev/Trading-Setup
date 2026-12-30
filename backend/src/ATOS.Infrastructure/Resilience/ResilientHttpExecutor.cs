using System.Collections.Concurrent;
using System.Diagnostics;
using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;

namespace ATOS.Infrastructure.Resilience;

/// <summary>
/// Enterprise HTTP executor implementing exponential retry, timeout handling, circuit breaker,
/// sliding-window rate-limit checks, distributed caching (Cache Hit / Cache Miss logging), and correlation IDs.
/// </summary>
public sealed class ResilientHttpExecutor : IResilientHttpExecutor
{
    private sealed class CircuitState
    {
        public int ConsecutiveFailures;
        public DateTime? OpenUntilUtc;
        public readonly ConcurrentQueue<DateTime> RequestTimestamps = new();
    }

    private readonly IHttpClientFactory _httpFactory;
    private readonly IDistributedCache _cache;
    private readonly ILogger<ResilientHttpExecutor> _logger;
    private readonly ConcurrentDictionary<string, CircuitState> _circuits = new();

    public ResilientHttpExecutor(
        IHttpClientFactory httpFactory,
        IDistributedCache cache,
        ILogger<ResilientHttpExecutor> logger)
    {
        _httpFactory = httpFactory;
        _cache = cache;
        _logger = logger;
    }

    public async Task<ResilientHttpResult> SendAsync(
        string providerName,
        ProviderEndpointOptions options,
        Func<HttpRequestMessage> requestFactory,
        string? cacheKey = null,
        string? correlationId = null,
        CancellationToken ct = default)
    {
        var corrId = string.IsNullOrWhiteSpace(correlationId) ? Guid.NewGuid().ToString("N")[..12] : correlationId;

        if (!options.Enabled)
        {
            _logger.LogDebug("[{CorrelationId}] Provider {Provider} is disabled by configuration.", corrId, providerName);
            return new ResilientHttpResult(false, 0, string.Empty, false, 0, "Provider disabled by configuration.", corrId);
        }

        // 1. Distributed Cache Lookup
        if (!string.IsNullOrWhiteSpace(cacheKey) && options.CacheDurationSeconds > 0)
        {
            var cached = await _cache.GetStringAsync(cacheKey, ct);
            if (!string.IsNullOrEmpty(cached))
            {
                _logger.LogInformation("[{CorrelationId}] Cache HIT for {Provider} key={CacheKey}", corrId, providerName, cacheKey);
                return new ResilientHttpResult(true, 200, cached, true, 0.5, null, corrId);
            }
            _logger.LogDebug("[{CorrelationId}] Cache MISS for {Provider} key={CacheKey}", corrId, providerName, cacheKey);
        }

        var circuit = _circuits.GetOrAdd(providerName, _ => new CircuitState());

        // 2. Circuit Breaker Gate
        if (circuit.OpenUntilUtc.HasValue && DateTime.UtcNow < circuit.OpenUntilUtc.Value)
        {
            var msg = $"Circuit breaker OPEN for {providerName} until {circuit.OpenUntilUtc.Value:O}";
            _logger.LogWarning("[{CorrelationId}] {Message}", corrId, msg);
            return new ResilientHttpResult(false, 503, string.Empty, false, 0, msg, corrId);
        }

        // 3. Sliding-Window Rate Limit Check
        if (options.RateLimitPerMinute > 0)
        {
            var cutoff = DateTime.UtcNow.AddMinutes(-1);
            while (circuit.RequestTimestamps.TryPeek(out var oldest) && oldest < cutoff)
            {
                circuit.RequestTimestamps.TryDequeue(out _);
            }
            if (circuit.RequestTimestamps.Count >= options.RateLimitPerMinute)
            {
                var msg = $"Rate limit reached ({options.RateLimitPerMinute}/min) for {providerName}.";
                _logger.LogWarning("[{CorrelationId}] {Message}", corrId, msg);
                return new ResilientHttpResult(false, 429, string.Empty, false, 0, msg, corrId);
            }
        }

        var client = _httpFactory.CreateClient(providerName);
        var maxAttempts = Math.Max(1, options.RetryCount + 1);
        Exception? lastException = null;
        int lastStatus = 0;
        string lastError = string.Empty;
        var totalSw = Stopwatch.StartNew();

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                using var req = requestFactory();
                if (!req.Headers.UserAgent.Any() && !string.IsNullOrWhiteSpace(options.UserAgent))
                {
                    req.Headers.UserAgent.ParseAdd(options.UserAgent);
                }
                req.Headers.TryAddWithoutValidation("X-Correlation-ID", corrId);

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, options.TimeoutSeconds)));

                _logger.LogInformation("[{CorrelationId}] API Request -> {Provider} {Method} {Uri} (Attempt {Attempt}/{Max})",
                    corrId, providerName, req.Method, req.RequestUri, attempt, maxAttempts);

                circuit.RequestTimestamps.Enqueue(DateTime.UtcNow);
                using var resp = await client.SendAsync(req, timeoutCts.Token);
                var body = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
                lastStatus = (int)resp.StatusCode;

                if (resp.IsSuccessStatusCode)
                {
                    totalSw.Stop();
                    Interlocked.Exchange(ref circuit.ConsecutiveFailures, 0);
                    circuit.OpenUntilUtc = null;

                    if (!string.IsNullOrWhiteSpace(cacheKey) && options.CacheDurationSeconds > 0 && !string.IsNullOrWhiteSpace(body))
                    {
                        await _cache.SetStringAsync(cacheKey, body, new DistributedCacheEntryOptions
                        {
                            AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(options.CacheDurationSeconds)
                        }, ct);
                    }

                    _logger.LogInformation("[{CorrelationId}] API Response <- {Provider} Status={Status} Latency={LatencyMs:F1}ms",
                        corrId, providerName, lastStatus, totalSw.Elapsed.TotalMilliseconds);

                    return new ResilientHttpResult(true, lastStatus, body, false, totalSw.Elapsed.TotalMilliseconds, null, corrId);
                }

                lastError = $"HTTP {lastStatus} from {providerName}";
                _logger.LogWarning("[{CorrelationId}] API Non-Success <- {Provider} Status={Status} Attempt={Attempt}",
                    corrId, providerName, lastStatus, attempt);

                // Do not retry 4xx client errors except 429
                if (lastStatus >= 400 && lastStatus < 500 && lastStatus != 429)
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastException = ex;
                lastError = ex.Message;
                _logger.LogWarning(ex, "[{CorrelationId}] API Failure <- {Provider} Attempt={Attempt}/{Max}: {Error}",
                    corrId, providerName, attempt, maxAttempts, ex.Message);
            }

            if (attempt < maxAttempts)
            {
                var delayMs = options.RetryBaseDelayMs * (int)Math.Pow(2, attempt - 1);
                _logger.LogInformation("[{CorrelationId}] Retrying {Provider} in {DelayMs}ms...", corrId, providerName, delayMs);
                await Task.Delay(delayMs, ct);
            }
        }

        totalSw.Stop();
        // A single unknown/demerged ticker (404) is not a provider-wide outage; do not trip the circuit breaker for all symbols.
        if (lastStatus != 404)
        {
            var failures = Interlocked.Increment(ref circuit.ConsecutiveFailures);
            if (failures >= Math.Max(1, options.CircuitBreakerFailureThreshold))
            {
                circuit.OpenUntilUtc = DateTime.UtcNow.AddSeconds(Math.Max(5, options.CircuitBreakerBreakSeconds));
                _logger.LogError("[{CorrelationId}] Circuit breaker TRIPPED for {Provider} after {Failures} failures until {OpenUntil:O}",
                    corrId, providerName, failures, circuit.OpenUntilUtc);
            }
        }

        return new ResilientHttpResult(false, lastStatus, string.Empty, false, totalSw.Elapsed.TotalMilliseconds,
            lastError.Length > 0 ? lastError : lastException?.Message, corrId);
    }
}
