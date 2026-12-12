using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using ATOS.Infrastructure.EventBus;
using ATOS.Infrastructure.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ATOS.Infrastructure.Services;

public sealed record GrowwConnectionStatus(bool IsConnected, string Mode, string Segment, string? LastError);

/// <summary>
/// Thread-safe singleton store retaining the active Groww Access Token across scoped HTTP requests.
/// </summary>
public sealed class GrowwSessionStore
{
    private readonly object _lock = new();
    public string? AccessToken { get; private set; }
    public string Mode { get; private set; } = "Disconnected";
    public string Segment { get; private set; } = "CASH";
    public string? LastError { get; private set; }

    public bool IsConnected => !string.IsNullOrWhiteSpace(AccessToken);

    public void SetSession(string accessToken, string mode, string segment = "CASH")
    {
        lock (_lock)
        {
            AccessToken = accessToken;
            Mode = mode;
            Segment = string.IsNullOrWhiteSpace(segment) ? "CASH" : segment.ToUpperInvariant();
            LastError = null;
        }
    }

    public void Clear(string? error = null)
    {
        lock (_lock)
        {
            AccessToken = null;
            Mode = "Disconnected";
            LastError = error;
        }
    }

    public GrowwConnectionStatus Snapshot()
    {
        lock (_lock)
        {
            return new GrowwConnectionStatus(!string.IsNullOrWhiteSpace(AccessToken), Mode, Segment, LastError);
        }
    }
}

/// <summary>
/// Pre-wired Groww Trading API v1 execution & account connectivity client.
/// Uses POST /v1/order/create, /v1/order/modify, /v1/order/cancel with Bearer token and X-API-VERSION: 1.0.
/// </summary>
public sealed class GrowwBrokerClient
{
    private readonly IResilientHttpExecutor _http;
    private readonly IAtosDbContext _db;
    private readonly IEventStreamPublisher _events;
    private readonly GrowwSessionStore _session;
    private readonly GrowwProviderOptions _options;
    private readonly TradingDefaultsOptions _defaults;
    private readonly ILogger<GrowwBrokerClient> _logger;
    private readonly ISecretProtector? _protector;

    public GrowwBrokerClient(
        IResilientHttpExecutor http,
        IAtosDbContext db,
        IEventStreamPublisher events,
        GrowwSessionStore session,
        IOptions<ProvidersOptions> providers,
        IOptions<TradingDefaultsOptions> defaults,
        ILogger<GrowwBrokerClient> logger,
        ISecretProtector? protector = null)
    {
        _http = http;
        _db = db;
        _events = events;
        _session = session;
        _options = providers.Value.Groww;
        _defaults = defaults.Value;
        _logger = logger;
        _protector = protector;
    }

    public bool IsConnected => _session.IsConnected;

    public GrowwConnectionStatus GetStatus() => _session.Snapshot();

    public async Task<(bool Success, string Message)> ConnectAsync(string? tokenOverride, string? segmentOverride = null, CancellationToken ct = default)
    {
        var corrId = Guid.NewGuid().ToString("N")[..12];
        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct);
        var storedToken = _protector != null
            ? _protector.Unprotect(settings?.GrowwAccessToken)
            : (settings?.GrowwAccessToken ?? string.Empty);

        var token = !string.IsNullOrWhiteSpace(tokenOverride) && !tokenOverride.StartsWith("****")
            ? tokenOverride.Trim()
            : !string.IsNullOrWhiteSpace(storedToken)
                ? storedToken.Trim()
                : _options.ApiKey.Trim();

        var segment = !string.IsNullOrWhiteSpace(segmentOverride)
            ? segmentOverride.Trim().ToUpperInvariant()
            : settings?.GrowwSegment ?? _options.DefaultSegment;

        if (string.IsNullOrWhiteSpace(token))
        {
            return (false, "Groww Access Token is not configured yet. Paste your Groww Access Token in Settings once approved.");
        }

        var testUrl = $"{_options.BaseUrl.TrimEnd('/')}/live-data/quote?exchange={_defaults.DefaultExchange}&segment={Uri.EscapeDataString(segment)}&trading_symbol=RELIANCE";
        var res = await _http.SendAsync("Groww API", _options, () =>
        {
            var req = new HttpRequestMessage(HttpMethod.Get, testUrl);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            req.Headers.TryAddWithoutValidation("X-API-VERSION", _options.ApiVersion);
            return req;
        }, correlationId: corrId, ct: ct);

        if (!res.Success)
        {
            var err = $"Groww verification failed ({res.StatusCode}): {res.ErrorMessage}";
            _session.Clear(err);
            await UpdateGrowwSourceAsync(DataSourceStatus.Degraded, res.LatencyMs, err, $"[{corrId}] {err}", ct);
            await _events.PublishAsync(EventCategory.DataSource, EventSeverity.Error, "GrowwBrokerClient",
                "Groww Connection Failed", err, correlationId: corrId, ct: ct);
            return (false, err);
        }

        _session.SetSession(token, "Live", segment);
        if (settings != null)
        {
            settings.GrowwAccessToken = _protector != null ? _protector.Protect(token) : token;
            settings.GrowwSegment = segment;
            settings.ActiveBroker = "Groww";
            settings.UpdatedAtUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
        }

        await UpdateGrowwSourceAsync(DataSourceStatus.Connected, res.LatencyMs, null, $"[{corrId}] Groww Live Session Verified ({segment})", ct);
        await _events.PublishAsync(EventCategory.DataSource, EventSeverity.Success, "GrowwBrokerClient",
            "Groww Connected (Live)", $"Groww Trading API v{_options.ApiVersion} session active for {segment}. Active broker set to Groww.", correlationId: corrId, ct: ct);

        return (true, $"Connected to Groww Trading API ({segment}). Active broker switched to Groww.");
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        _session.Clear(null);
        await UpdateGrowwSourceAsync(DataSourceStatus.Disconnected, 0, null, "Groww disconnected by operator", ct);
        await _events.PublishAsync(EventCategory.DataSource, EventSeverity.Info, "GrowwBrokerClient",
            "Groww Disconnected", "Groww Access Token cleared from active session.", ct: ct);
    }

    public async Task<MarketQuoteSnapshot?> GetQuoteAsync(string symbol, string exchange = "NSE", CancellationToken ct = default)
    {
        var token = ResolveActiveToken();
        if (string.IsNullOrWhiteSpace(token)) return null;

        var sym = symbol.ToUpperInvariant();
        var exch = string.IsNullOrWhiteSpace(exchange) ? _defaults.DefaultExchange : exchange.ToUpperInvariant();
        var segment = _session.Segment;
        var url = $"{_options.BaseUrl.TrimEnd('/')}/live-data/quote?exchange={Uri.EscapeDataString(exch)}&segment={Uri.EscapeDataString(segment)}&trading_symbol={Uri.EscapeDataString(sym)}";

        var res = await _http.SendAsync("Groww API", _options, () =>
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            req.Headers.TryAddWithoutValidation("X-API-VERSION", _options.ApiVersion);
            return req;
        }, cacheKey: $"groww:quote:{exch}:{sym}", ct: ct);

        return res.Success ? GrowwDataProvider.ParseQuoteJson(res.Body, sym, exch) : null;
    }

    public async Task<ShoonyaOrderResponse> PlaceOrderAsync(ShoonyaOrderRequest request, CancellationToken ct = default)
    {
        var corrId = Guid.NewGuid().ToString("N")[..12];
        var product = request.ProductType switch
        {
            "I" => "MIS",
            "MIS" => "MIS",
            "NRML" => "NRML",
            _ => _options.DefaultProduct
        };

        var growwOrderType = request.OrderType?.ToUpperInvariant() switch
        {
            "MARKET" => "MARKET",
            "SL" => "SL",
            "SL-M" => "SL_M",
            _ => "LIMIT"
        };

        var orderRef = $"ATOS{DateTime.UtcNow:yyMMddHHmmss}{Random.Shared.Next(100, 999)}";
        var growwPayload = new
        {
            trading_symbol = request.Symbol.ToUpperInvariant(),
            quantity = request.Quantity,
            price = growwOrderType == "MARKET" ? 0m : Math.Round(request.Price, 2),
            trigger_price = Math.Round(request.TriggerPrice, 2),
            validity = "DAY",
            exchange = string.IsNullOrWhiteSpace(request.Exchange) ? _defaults.DefaultExchange : request.Exchange.ToUpperInvariant(),
            segment = string.IsNullOrWhiteSpace(_session.Segment) ? _options.DefaultSegment : _session.Segment,
            product,
            order_type = growwOrderType,
            transaction_type = request.Direction == TradeDirection.Buy ? "BUY" : "SELL",
            order_reference_id = orderRef
        };

        var reqJson = JsonSerializer.Serialize(growwPayload);
        var token = ResolveActiveToken();

        if (request.IsPaperTrade || string.IsNullOrWhiteSpace(token))
        {
            var paperOrderId = $"GRW{DateTime.UtcNow:yyMMddHHmmss}{Random.Shared.Next(100, 999)}";
            var respPayload = new
            {
                status = "SUCCESS",
                payload = new
                {
                    groww_order_id = paperOrderId,
                    order_status = "COMPLETED",
                    order_reference_id = orderRef,
                    mode = "PAPER_SIMULATION",
                    fill_price = request.Price
                }
            };
            var respJson = JsonSerializer.Serialize(respPayload);
            await UpdateGrowwSourceAsync(
                string.IsNullOrWhiteSpace(token) ? DataSourceStatus.Disconnected : DataSourceStatus.Connected,
                10.0, null, $"[{corrId}] Paper Order {paperOrderId} ({request.Symbol} @ {request.Price:F2}) Ok", ct);
            return new ShoonyaOrderResponse(true, paperOrderId, OrderStatus.Filled, request.Price, reqJson, respJson, null);
        }

        var res = await _http.SendAsync("Groww API", _options, () =>
        {
            var req = new HttpRequestMessage(HttpMethod.Post, $"{_options.BaseUrl.TrimEnd('/')}/order/create")
            {
                Content = new StringContent(reqJson, Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            req.Headers.TryAddWithoutValidation("X-API-VERSION", _options.ApiVersion);
            return req;
        }, correlationId: corrId, ct: ct);

        if (!res.Success)
        {
            var errJson = JsonSerializer.Serialize(new { status = "FAILURE", error = res.ErrorMessage });
            return new ShoonyaOrderResponse(false, string.Empty, OrderStatus.Rejected, 0m, reqJson, errJson, res.ErrorMessage);
        }

        try
        {
            using var doc = JsonDocument.Parse(res.Body);
            var root = doc.RootElement;
            var status = root.TryGetProperty("status", out var s) ? s.GetString() : "FAILURE";
            if (string.Equals(status, "SUCCESS", StringComparison.OrdinalIgnoreCase))
            {
                var ordId = root.TryGetProperty("payload", out var payload) && payload.TryGetProperty("groww_order_id", out var idEl)
                    ? idEl.GetString() ?? orderRef
                    : orderRef;
                await UpdateGrowwSourceAsync(DataSourceStatus.Connected, res.LatencyMs, null, $"[{corrId}] Groww Order {ordId} ({request.Symbol}) Ok", ct);
                return new ShoonyaOrderResponse(true, ordId, OrderStatus.Filled, request.Price, reqJson, res.Body, null);
            }

            var errMsg = root.TryGetProperty("error", out var errEl) ? errEl.ToString() : "Groww rejected order";
            return new ShoonyaOrderResponse(false, string.Empty, OrderStatus.Rejected, 0m, reqJson, res.Body, errMsg);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[{CorrelationId}] Failed to parse Groww order response.", corrId);
            return new ShoonyaOrderResponse(false, string.Empty, OrderStatus.Rejected, 0m, reqJson, res.Body, ex.Message);
        }
    }

    public async Task<ShoonyaOrderResponse> ModifyOrderAsync(string brokerOrderId, decimal newPrice, decimal newTriggerPrice, int quantity, CancellationToken ct = default)
    {
        var payload = new
        {
            groww_order_id = brokerOrderId,
            segment = string.IsNullOrWhiteSpace(_session.Segment) ? _options.DefaultSegment : _session.Segment,
            quantity,
            price = Math.Round(newPrice, 2),
            trigger_price = Math.Round(newTriggerPrice, 2),
            order_type = "LIMIT"
        };
        var reqJson = JsonSerializer.Serialize(payload);
        var token = ResolveActiveToken();

        if (string.IsNullOrWhiteSpace(token))
        {
            var resp = JsonSerializer.Serialize(new { status = "SUCCESS", payload = new { groww_order_id = brokerOrderId, order_status = "OPEN" } });
            return new ShoonyaOrderResponse(true, brokerOrderId, OrderStatus.Pending, newPrice, reqJson, resp, null);
        }

        var res = await _http.SendAsync("Groww API", _options, () =>
        {
            var req = new HttpRequestMessage(HttpMethod.Post, $"{_options.BaseUrl.TrimEnd('/')}/order/modify")
            {
                Content = new StringContent(reqJson, Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            req.Headers.TryAddWithoutValidation("X-API-VERSION", _options.ApiVersion);
            return req;
        }, ct: ct);

        return new ShoonyaOrderResponse(res.Success, brokerOrderId, res.Success ? OrderStatus.Pending : OrderStatus.Rejected, newPrice, reqJson, res.Body, res.ErrorMessage);
    }

    public async Task<ShoonyaOrderResponse> CancelOrderAsync(string brokerOrderId, CancellationToken ct = default)
    {
        var payload = new
        {
            groww_order_id = brokerOrderId,
            segment = string.IsNullOrWhiteSpace(_session.Segment) ? _options.DefaultSegment : _session.Segment
        };
        var reqJson = JsonSerializer.Serialize(payload);
        var token = ResolveActiveToken();

        if (string.IsNullOrWhiteSpace(token))
        {
            var resp = JsonSerializer.Serialize(new { status = "SUCCESS", payload = new { groww_order_id = brokerOrderId, order_status = "CANCELLED" } });
            return new ShoonyaOrderResponse(true, brokerOrderId, OrderStatus.Cancelled, 0m, reqJson, resp, null);
        }

        var res = await _http.SendAsync("Groww API", _options, () =>
        {
            var req = new HttpRequestMessage(HttpMethod.Post, $"{_options.BaseUrl.TrimEnd('/')}/order/cancel")
            {
                Content = new StringContent(reqJson, Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            req.Headers.TryAddWithoutValidation("X-API-VERSION", _options.ApiVersion);
            return req;
        }, ct: ct);

        return new ShoonyaOrderResponse(res.Success, brokerOrderId, res.Success ? OrderStatus.Cancelled : OrderStatus.Rejected, 0m, reqJson, res.Body, res.ErrorMessage);
    }

    public Task<ShoonyaOrderResponse> ExitPositionAsync(Position position, CancellationToken ct = default)
    {
        var exitSide = position.Side == TradeDirection.Buy ? TradeDirection.Sell : TradeDirection.Buy;
        return PlaceOrderAsync(new ShoonyaOrderRequest(
            position.Symbol,
            position.Exchange,
            exitSide,
            position.Quantity,
            "MARKET",
            _options.DefaultProduct,
            position.CurrentPrice,
            0m,
            0m,
            0m,
            !IsConnected), ct);
    }

    private string? ResolveActiveToken() =>
        !string.IsNullOrWhiteSpace(_session.AccessToken)
            ? _session.AccessToken
            : (string.IsNullOrWhiteSpace(_options.ApiKey) ? null : _options.ApiKey.Trim());

    private async Task UpdateGrowwSourceAsync(DataSourceStatus status, double latencyMs, string? error, string logMsg, CancellationToken ct)
    {
        var src = await _db.DataSourceStates.FirstOrDefaultAsync(d => d.SourceName == "Groww API", ct);
        if (src != null)
        {
            src.Status = status;
            src.LatencyMs = Math.Round(latencyMs, 1);
            src.LastUpdateUtc = DateTime.UtcNow;
            src.RequestsToday += 1;
            src.RateLimitRemaining = Math.Max(0, src.RateLimitRemaining - 1);
            src.LastError = error;
            src.RecentLogsJson = JsonSerializer.Serialize(new[] { $"[{DateTime.UtcNow.AddMinutes(_defaults.IstOffsetMinutes):HH:mm:ss}] {logMsg}" });
            await _db.SaveChangesAsync(ct);
        }
    }
}

/// <summary>
/// Routes order execution to either ShoonyaClient or GrowwBrokerClient based on SystemSettings.ActiveBroker.
/// Keeps IShoonyaClient contract intact while giving Groww first-class paper/live execution.
/// </summary>
public sealed class BrokerExecutionRouter : IShoonyaClient
{
    private readonly ShoonyaClient _shoonya;
    private readonly GrowwBrokerClient _groww;
    private readonly IAtosDbContext _db;

    public BrokerExecutionRouter(ShoonyaClient shoonya, GrowwBrokerClient groww, IAtosDbContext db)
    {
        _shoonya = shoonya;
        _groww = groww;
        _db = db;
    }

    public bool IsConnected => _shoonya.IsConnected || _groww.IsConnected;

    public ShoonyaConnectionStatus GetStatus() => _shoonya.GetStatus();

    public Task<(bool Success, string Message)> LoginAsync(SystemSettings settings, string? otpOverride = null, bool forceLiveAuth = false, CancellationToken ct = default) =>
        _shoonya.LoginAsync(settings, otpOverride, forceLiveAuth, ct);

    public Task DisconnectAsync(CancellationToken ct = default) => _shoonya.DisconnectAsync(ct);

    public async Task<MarketQuoteSnapshot?> GetQuoteAsync(string symbol, string exchange = "NSE", CancellationToken ct = default)
    {
        if (await UseGrowwAsync(ct) && _groww.IsConnected)
        {
            var gq = await _groww.GetQuoteAsync(symbol, exchange, ct);
            if (gq != null) return gq;
        }
        return await _shoonya.GetQuoteAsync(symbol, exchange, ct);
    }

    public async Task<ShoonyaOrderResponse> PlaceOrderAsync(ShoonyaOrderRequest request, CancellationToken ct = default)
    {
        if (await UseGrowwAsync(ct))
            return await _groww.PlaceOrderAsync(request, ct);
        return await _shoonya.PlaceOrderAsync(request, ct);
    }

    public async Task<ShoonyaOrderResponse> ModifyOrderAsync(string brokerOrderId, decimal newPrice, decimal newTriggerPrice, int quantity, CancellationToken ct = default)
    {
        if (await UseGrowwAsync(ct))
            return await _groww.ModifyOrderAsync(brokerOrderId, newPrice, newTriggerPrice, quantity, ct);
        return await _shoonya.ModifyOrderAsync(brokerOrderId, newPrice, newTriggerPrice, quantity, ct);
    }

    public async Task<ShoonyaOrderResponse> CancelOrderAsync(string brokerOrderId, CancellationToken ct = default)
    {
        if (await UseGrowwAsync(ct))
            return await _groww.CancelOrderAsync(brokerOrderId, ct);
        return await _shoonya.CancelOrderAsync(brokerOrderId, ct);
    }

    public async Task<ShoonyaOrderResponse> ExitPositionAsync(Position position, CancellationToken ct = default)
    {
        if (await UseGrowwAsync(ct))
            return await _groww.ExitPositionAsync(position, ct);
        return await _shoonya.ExitPositionAsync(position, ct);
    }

    private async Task<bool> UseGrowwAsync(CancellationToken ct)
    {
        var active = await _db.SystemSettings
            .AsNoTracking()
            .Select(s => s.ActiveBroker)
            .FirstOrDefaultAsync(ct);
        return string.Equals(active, "Groww", StringComparison.OrdinalIgnoreCase);
    }
}
