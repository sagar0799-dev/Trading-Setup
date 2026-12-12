using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Infrastructure.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ATOS.Api.Controllers;

[ApiController]
[Route("api/broker/shoonya")]
public class BrokerController : ControllerBase
{
    private readonly IShoonyaClient _shoonya;
    private readonly IAtosDbContext _db;
    private readonly ISecretProtector _protector;

    public BrokerController(IShoonyaClient shoonya, IAtosDbContext db, ISecretProtector protector)
    {
        _shoonya = shoonya;
        _db = db;
        _protector = protector;
    }

    [HttpGet("status")]
    public IActionResult GetStatus() => Ok(_shoonya.GetStatus());

    public sealed record ConnectShoonyaRequest(
        string? UserId,
        string? Password,
        string? VendorCode,
        string? ApiKey,
        string? TotpSecret,
        string? OtpCode,
        bool ForceLiveAuth = true,
        bool EnableAutoTrading = false
    );

    [HttpPost("connect")]
    public async Task<IActionResult> Connect([FromBody] ConnectShoonyaRequest body, CancellationToken ct)
    {
        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct);
        if (settings == null)
        {
            settings = new SystemSettings();
            _db.SystemSettings.Add(settings);
        }

        if (!string.IsNullOrWhiteSpace(body.UserId)) settings.ShoonyaUserId = body.UserId.Trim();
        if (!string.IsNullOrWhiteSpace(body.Password) && !body.Password.StartsWith("****")) settings.ShoonyaPassword = _protector.Protect(body.Password);
        if (!string.IsNullOrWhiteSpace(body.VendorCode)) settings.ShoonyaVendorCode = body.VendorCode.Trim();
        if (!string.IsNullOrWhiteSpace(body.ApiKey) && !body.ApiKey.StartsWith("****")) settings.ShoonyaApiKey = _protector.Protect(body.ApiKey.Trim());
        if (!string.IsNullOrWhiteSpace(body.TotpSecret) && !body.TotpSecret.StartsWith("****")) settings.ShoonyaTotpSecret = _protector.Protect(body.TotpSecret.Trim());
        if (body.EnableAutoTrading)
        {
            settings.AutoTradingEnabled = true;
            if (settings.PaperTradingMode && !settings.PaperTradingStarted)
            {
                settings.PaperTradingStarted = true;
                settings.PaperTradingStartedAtUtc = DateTime.UtcNow;
            }
        }
        settings.UpdatedAtUtc = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);

        var (success, message) = await _shoonya.LoginAsync(settings, body.OtpCode, body.ForceLiveAuth, ct);
        return Ok(new
        {
            success,
            message,
            autoTradingEnabled = settings.AutoTradingEnabled,
            paperTradingMode = settings.PaperTradingMode,
            status = _shoonya.GetStatus()
        });
    }

    [HttpPost("disconnect")]
    public async Task<IActionResult> Disconnect(CancellationToken ct)
    {
        await _shoonya.DisconnectAsync(ct);
        return Ok(_shoonya.GetStatus());
    }
}

[ApiController]
[Route("api/broker/groww")]
public class GrowwBrokerController : ControllerBase
{
    private readonly GrowwBrokerClient _groww;
    private readonly IAtosDbContext _db;
    private readonly ISecretProtector _protector;

    public GrowwBrokerController(GrowwBrokerClient groww, IAtosDbContext db, ISecretProtector protector)
    {
        _groww = groww;
        _db = db;
        _protector = protector;
    }

    [HttpGet("status")]
    public IActionResult GetStatus() => Ok(_groww.GetStatus());

    public sealed record ConnectGrowwRequest(string? AccessToken, string? Segment);

    [HttpPost("connect")]
    public async Task<IActionResult> Connect([FromBody] ConnectGrowwRequest body, CancellationToken ct)
    {
        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct);
        if (settings == null)
        {
            settings = new SystemSettings();
            _db.SystemSettings.Add(settings);
        }

        if (!string.IsNullOrWhiteSpace(body.AccessToken) && !body.AccessToken.StartsWith("****"))
            settings.GrowwAccessToken = _protector.Protect(body.AccessToken.Trim());
        if (!string.IsNullOrWhiteSpace(body.Segment))
            settings.GrowwSegment = body.Segment.Trim().ToUpperInvariant();
        settings.UpdatedAtUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        var (success, message) = await _groww.ConnectAsync(body.AccessToken, body.Segment, ct);
        return Ok(new
        {
            success,
            message,
            status = _groww.GetStatus()
        });
    }

    [HttpPost("disconnect")]
    public async Task<IActionResult> Disconnect(CancellationToken ct)
    {
        await _groww.DisconnectAsync(ct);
        return Ok(_groww.GetStatus());
    }
}
