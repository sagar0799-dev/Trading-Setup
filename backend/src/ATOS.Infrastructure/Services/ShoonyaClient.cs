using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using ATOS.Infrastructure.EventBus;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ATOS.Infrastructure.Services;

/// <summary>
/// Thread-safe singleton store retaining the active Shoonya session token across scoped HTTP requests.
/// </summary>
public sealed class ShoonyaSessionStore
{
    private readonly object _lock = new();
    public string? SessionToken { get; private set; }
    public string? UserId { get; private set; }
    public string Mode { get; private set; } = "Disconnected";
    public string? LastError { get; private set; }

    public bool IsConnected => !string.IsNullOrEmpty(SessionToken);

    public void SetSession(string token, string userId, string mode)
    {
        lock (_lock)
        {
            SessionToken = token;
            UserId = userId;
            Mode = mode;
            LastError = null;
        }
    }

    public void Clear(string? error = null)
    {
        lock (_lock)
        {
            SessionToken = null;
            UserId = null;
            Mode = "Disconnected";
            LastError = error;
        }
    }

    public ShoonyaConnectionStatus Snapshot()
    {
        lock (_lock)
        {
            return new ShoonyaConnectionStatus(!string.IsNullOrEmpty(SessionToken), Mode, UserId, LastError);
        }
    }
}

/// <summary>
/// Shoonya (Finvasia NorenRestApi) execution client configured via IOptions&lt;ProvidersOptions&gt;
/// and executed through IResilientHttpExecutor.
/// </summary>
public class ShoonyaClient : IShoonyaClient
{
    private readonly IResilientHttpExecutor _http;
    private readonly IAtosDbContext _db;
    private readonly IEventStreamPublisher _events;
    private readonly ShoonyaSessionStore _session;
    private readonly ShoonyaWebSocketClient _wsClient;
    private readonly ShoonyaProviderOptions _options;
    private readonly TradingDefaultsOptions _defaults;
    private readonly ILogger<ShoonyaClient> _logger;
    private readonly ISecretProtector? _protector;

    public ShoonyaClient(
        IResilientHttpExecutor http,
        IAtosDbContext db,
        IEventStreamPublisher events,
        ShoonyaSessionStore session,
        ShoonyaWebSocketClient wsClient,
        IOptions<ProvidersOptions> providers,
        IOptions<TradingDefaultsOptions> defaults,
        ILogger<ShoonyaClient> logger,
        ISecretProtector? protector = null)
    {
        _http = http;
        _db = db;
        _events = events;
        _session = session;
        _wsClient = wsClient;
        _options = providers.Value.Shoonya;
        _defaults = defaults.Value;
        _logger = logger;
        _protector = protector;
    }

    private string Unprotect(string? val) => _protector != null ? _protector.Unprotect(val) : (val ?? string.Empty);

    public bool IsConnected => _session.IsConnected;

    public ShoonyaConnectionStatus GetStatus() => _session.Snapshot();

    private string BaseUrl => _options.BaseUrl.TrimEnd('/') + "/";

    public async Task<(bool Success, string Message)> LoginAsync(
        SystemSettings settings,
        string? otpOverride = null,
        bool forceLiveAuth = false,
        CancellationToken ct = default)
    {
        var corrId = Guid.NewGuid().ToString("N")[..12];
        var sw = Stopwatch.StartNew();

        var rawPassword = Unprotect(settings.ShoonyaPassword);
        var rawApiKey = Unprotect(settings.ShoonyaApiKey);
        var rawTotpSecret = Unprotect(settings.ShoonyaTotpSecret);

        var hasLiveCredentials = !string.IsNullOrWhiteSpace(settings.ShoonyaUserId)
                                 && !string.IsNullOrWhiteSpace(rawPassword)
                                 && !string.IsNullOrWhiteSpace(settings.ShoonyaVendorCode)
                                 && !string.IsNullOrWhiteSpace(rawApiKey);

        if (!forceLiveAuth && (settings.PaperTradingMode || !hasLiveCredentials))
        {
            var token = $"PAPER-SESSION-{DateTime.UtcNow:yyyyMMddHHmmss}";
            var uid = string.IsNullOrWhiteSpace(settings.ShoonyaUserId) ? "PAPER_DESK" : settings.ShoonyaUserId;
            _session.SetSession(token, uid, "Paper");
            sw.Stop();
            await UpdateShoonyaSourceAsync(DataSourceStatus.Connected, sw.Elapsed.TotalMilliseconds, null, $"[{corrId}] Shoonya Paper-Execution Gateway Authenticated", ct);
            await _events.PublishAsync(EventCategory.DataSource, EventSeverity.Success, "ShoonyaClient",
                "Shoonya Connected (Paper Mode)", $"Authenticated user {uid} on Shoonya Paper Gateway.", correlationId: corrId, ct: ct);
            return (true, $"Connected in Paper Mode as {uid}.");
        }

        if (!hasLiveCredentials)
        {
            const string msg = "Missing Shoonya credentials: User ID, Password, Vendor Code, and API Key are all required.";
            _session.Clear(msg);
            return (false, msg);
        }

        var factor2 = !string.IsNullOrWhiteSpace(otpOverride)
            ? otpOverride.Trim()
            : !string.IsNullOrWhiteSpace(rawTotpSecret)
                ? TotpGenerator.ComputeTotp(rawTotpSecret)
                : Environment.GetEnvironmentVariable("SHOONYA_TOTP") ?? string.Empty;

        if (string.IsNullOrWhiteSpace(factor2))
        {
            const string msg = "Missing 2FA TOTP: provide either a 6-digit OTP or your Base32 TOTP Secret Key.";
            _session.Clear(msg);
            return (false, msg);
        }

        try
        {
            var appKeyRaw = $"{settings.ShoonyaUserId.Trim()}|{rawApiKey.Trim()}";
            var appKeyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(appKeyRaw))).ToLowerInvariant();
            var passwordHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawPassword))).ToLowerInvariant();

            var payload = new
            {
                apkversion = _options.ApkVersion,
                uid = settings.ShoonyaUserId.Trim(),
                pwd = passwordHash,
                factor2,
                vc = settings.ShoonyaVendorCode.Trim(),
                appkey = appKeyHash,
                imei = _options.Imei,
                source = _options.Source
            };

            var res = await _http.SendAsync("Shoonya API", _options, () => new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}QuickAuth")
            {
                Content = new StringContent($"jData={JsonSerializer.Serialize(payload)}", Encoding.UTF8, "application/x-www-form-urlencoded")
            }, correlationId: corrId, ct: ct);

            sw.Stop();
            if (!res.Success)
            {
                var err = res.ErrorMessage ?? "Shoonya QuickAuth HTTP request failed.";
                _session.Clear(err);
                await UpdateShoonyaSourceAsync(DataSourceStatus.Degraded, sw.Elapsed.TotalMilliseconds, err, $"[{corrId}] {err}", ct);
                return (false, err);
            }

            using var doc = JsonDocument.Parse(res.Body);
            if (doc.RootElement.TryGetProperty("stat", out var stat) && stat.GetString() == "Ok")
            {
                var token = doc.RootElement.GetProperty("susertoken").GetString() ?? string.Empty;
                var uid = settings.ShoonyaUserId.Trim();
                _session.SetSession(token, uid, "Live");

                await UpdateShoonyaSourceAsync(DataSourceStatus.Connected, res.LatencyMs, null, $"[{corrId}] Shoonya Live QuickAuth Ok", ct);
                await _events.PublishAsync(EventCategory.DataSource, EventSeverity.Success, "ShoonyaClient",
                    "Shoonya Connected (Live)", $"Live session active for {uid}. Starting WebSocket tick listener.", correlationId: corrId, ct: ct);

                var symbols = (settings.TrackedSymbolsCsv ?? _defaults.TrackedSymbolsCsv)
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList();
                _ = Task.Run(() => _wsClient.ConnectAndStreamAsync(uid, token, symbols, CancellationToken.None));

                return (true, $"Connected to Shoonya Live Account ({uid}).");
            }

            var emsg = doc.RootElement.TryGetProperty("emsg", out var eProp) ? eProp.GetString() ?? "QuickAuth rejected" : "QuickAuth failed";
            _session.Clear(emsg);
            await UpdateShoonyaSourceAsync(DataSourceStatus.Degraded, res.LatencyMs, emsg, $"[{corrId}] QuickAuth failed: {emsg}", ct);
            await _events.PublishAsync(EventCategory.DataSource, EventSeverity.Error, "ShoonyaClient",
                "Shoonya Login Failed", emsg, correlationId: corrId, ct: ct);
            return (false, emsg);
        }
        catch (Exception ex)
        {
            sw.Stop();
            _session.Clear(ex.Message);
            _logger.LogWarning(ex, "[{CorrelationId}] Shoonya live login failed.", corrId);
            await UpdateShoonyaSourceAsync(DataSourceStatus.Degraded, sw.Elapsed.TotalMilliseconds, ex.Message, ex.Message, ct);
            return (false, ex.Message);
        }
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        _session.Clear(null);
        await UpdateShoonyaSourceAsync(DataSourceStatus.Disconnected, 0, null, "Shoonya disconnected by operator", ct);
        await _events.PublishAsync(EventCategory.DataSource, EventSeverity.Info, "ShoonyaClient",
            "Shoonya Disconnected", "Broker session cleared by operator.", ct: ct);
    }

    public Task<MarketQuoteSnapshot?> GetQuoteAsync(string symbol, string exchange = "NSE", CancellationToken ct = default) =>
        _db.MarketQuotes.FirstOrDefaultAsync(q => q.Symbol == symbol.ToUpperInvariant(), ct);

    public async Task<ShoonyaOrderResponse> PlaceOrderAsync(ShoonyaOrderRequest request, CancellationToken ct = default)
    {
        var corrId = Guid.NewGuid().ToString("N")[..12];
        var snap = _session.Snapshot();
        var shoonyaPayload = new
        {
            uid = snap.UserId ?? "PAPER_DESK",
            actid = snap.UserId ?? "PAPER_DESK",
            exch = string.IsNullOrWhiteSpace(request.Exchange) ? _defaults.DefaultExchange : request.Exchange,
            tsym = $"{request.Symbol}-EQ",
            qty = request.Quantity.ToString(),
            prc = request.Price.ToString("F2"),
            trgprc = request.TriggerPrice.ToString("F2"),
            dscqty = "0",
            prd = string.IsNullOrWhiteSpace(request.ProductType) ? _options.DefaultProductType : request.ProductType,
            trantype = request.Direction == TradeDirection.Buy ? "B" : "S",
            prctyp = request.OrderType == "MARKET" ? "MKT" : "LMT",
            ret = _options.DefaultRetention,
            remarks = _options.OrderRemarks
        };

        var reqJson = JsonSerializer.Serialize(shoonyaPayload);

        if (request.IsPaperTrade || string.IsNullOrEmpty(_session.SessionToken) || _session.SessionToken.StartsWith("PAPER-"))
        {
            var orderId = $"SHN{DateTime.UtcNow:yyMMddHHmmss}{Random.Shared.Next(100, 999)}";
            var respPayload = new
            {
                stat = "Ok",
                norenordno = orderId,
                request_time = DateTime.UtcNow.AddMinutes(_defaults.IstOffsetMinutes).ToString("HH:mm:ss dd-MM-yyyy"),
                mode = "PAPER_SIMULATION",
                fill_price = request.Price
            };
            var respJson = JsonSerializer.Serialize(respPayload);
            await UpdateShoonyaSourceAsync(DataSourceStatus.Connected, 12.0, null, $"[{corrId}] PlaceOrder {orderId} ({request.Symbol}) Ok", ct);
            return new ShoonyaOrderResponse(true, orderId, OrderStatus.Filled, request.Price, reqJson, respJson, null);
        }

        var res = await _http.SendAsync("Shoonya API", _options, () => new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}PlaceOrder")
        {
            Content = new StringContent($"jData={reqJson}&jKey={_session.SessionToken}", Encoding.UTF8, "application/x-www-form-urlencoded")
        }, correlationId: corrId, ct: ct);

        if (!res.Success)
        {
            var errJson = JsonSerializer.Serialize(new { stat = "Not_Ok", emsg = res.ErrorMessage });
            return new ShoonyaOrderResponse(false, string.Empty, OrderStatus.Rejected, 0m, reqJson, errJson, res.ErrorMessage);
        }

        using var doc = JsonDocument.Parse(res.Body);
        var stat = doc.RootElement.TryGetProperty("stat", out var s) ? s.GetString() : "Not_Ok";
        if (stat == "Ok")
        {
            var ordNo = doc.RootElement.GetProperty("norenordno").GetString() ?? Guid.NewGuid().ToString("N")[..10];
            await UpdateShoonyaSourceAsync(DataSourceStatus.Connected, res.LatencyMs, null, $"[{corrId}] PlaceOrder {ordNo} ({request.Symbol}) Ok", ct);
            return new ShoonyaOrderResponse(true, ordNo, OrderStatus.Filled, request.Price, reqJson, res.Body, null);
        }

        var emsg = doc.RootElement.TryGetProperty("emsg", out var e) ? e.GetString() : "Order rejected by broker";
        return new ShoonyaOrderResponse(false, string.Empty, OrderStatus.Rejected, 0m, reqJson, res.Body, emsg);
    }

    public async Task<ShoonyaOrderResponse> ModifyOrderAsync(string brokerOrderId, decimal newPrice, decimal newTriggerPrice, int quantity, CancellationToken ct = default)
    {
        var reqObj = new { uid = _session.UserId ?? "PAPER_DESK", norenordno = brokerOrderId, prc = newPrice.ToString("F2"), trgprc = newTriggerPrice.ToString("F2"), qty = quantity.ToString() };
        var reqJson = JsonSerializer.Serialize(reqObj);
        if (string.IsNullOrEmpty(_session.SessionToken) || _session.SessionToken.StartsWith("PAPER-"))
        {
            var resp = JsonSerializer.Serialize(new { stat = "Ok", result = brokerOrderId });
            return new ShoonyaOrderResponse(true, brokerOrderId, OrderStatus.Pending, newPrice, reqJson, resp, null);
        }

        var res = await _http.SendAsync("Shoonya API", _options, () => new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}ModifyOrder")
        {
            Content = new StringContent($"jData={reqJson}&jKey={_session.SessionToken}", Encoding.UTF8, "application/x-www-form-urlencoded")
        }, ct: ct);

        return new ShoonyaOrderResponse(res.Success, brokerOrderId, res.Success ? OrderStatus.Pending : OrderStatus.Rejected, newPrice, reqJson, res.Body, res.ErrorMessage);
    }

    public async Task<ShoonyaOrderResponse> CancelOrderAsync(string brokerOrderId, CancellationToken ct = default)
    {
        var reqJson = JsonSerializer.Serialize(new { uid = _session.UserId ?? "PAPER_DESK", norenordno = brokerOrderId });
        if (string.IsNullOrEmpty(_session.SessionToken) || _session.SessionToken.StartsWith("PAPER-"))
        {
            var resp = JsonSerializer.Serialize(new { stat = "Ok", result = brokerOrderId });
            return new ShoonyaOrderResponse(true, brokerOrderId, OrderStatus.Cancelled, 0m, reqJson, resp, null);
        }

        var res = await _http.SendAsync("Shoonya API", _options, () => new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}CancelOrder")
        {
            Content = new StringContent($"jData={reqJson}&jKey={_session.SessionToken}", Encoding.UTF8, "application/x-www-form-urlencoded")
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
            _options.DefaultProductType,
            position.CurrentPrice,
            0m,
            0m,
            0m,
            string.IsNullOrEmpty(_session.SessionToken) || _session.SessionToken.StartsWith("PAPER-")), ct);
    }

    private async Task UpdateShoonyaSourceAsync(DataSourceStatus status, double latencyMs, string? error, string logMsg, CancellationToken ct)
    {
        var src = await _db.DataSourceStates.FirstOrDefaultAsync(d => d.SourceName == "Shoonya API", ct);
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
