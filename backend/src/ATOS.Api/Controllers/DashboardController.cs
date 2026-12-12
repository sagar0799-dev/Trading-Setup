using ATOS.Application.Configuration;
using ATOS.Application.Features.Dashboard;
using ATOS.Application.Features.Trading;
using ATOS.Application.Interfaces;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace ATOS.Api.Controllers;

[ApiController]
[Route("api/dashboard")]
public class DashboardController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly IMarketDataCollector _collector;
    private readonly TradingDefaultsOptions _defaults;

    public DashboardController(IMediator mediator, IMarketDataCollector collector, IOptions<TradingDefaultsOptions> defaults)
    {
        _mediator = mediator;
        _collector = collector;
        _defaults = defaults.Value;
    }

    [HttpGet]
    public async Task<IActionResult> GetDashboard(CancellationToken ct)
    {
        var result = await _mediator.Send(new GetDashboardQuery(), ct);
        return Ok(result);
    }

    public sealed record KillSwitchBody(bool Activate, string? Reason);

    [HttpPost("kill-switch")]
    public async Task<IActionResult> ToggleKillSwitch([FromBody] KillSwitchBody body, CancellationToken ct)
    {
        var active = await _mediator.Send(new ToggleKillSwitchCommand(body.Activate, body.Reason ?? "Operator Override"), ct);
        return Ok(new { killSwitchActive = active });
    }

    public sealed record AutoTradingBody(bool Enable);

    [HttpPost("auto-trading")]
    public async Task<IActionResult> ToggleAutoTrading([FromBody] AutoTradingBody body, CancellationToken ct)
    {
        var settings = await _mediator.Send(new ToggleAutoTradingCommand(body.Enable), ct);
        return Ok(new
        {
            autoTradingEnabled = settings.AutoTradingEnabled,
            paperTradingMode = settings.PaperTradingMode,
            paperTradingStarted = settings.PaperTradingStarted
        });
    }

    [HttpGet("candles/{symbol}")]
    public async Task<IActionResult> GetCandles(string symbol, [FromQuery] string? timeframe = null, [FromQuery] int? count = null, CancellationToken ct = default)
    {
        var candles = await _collector.GetOrFetchHistoricalCandlesAsync(
            symbol,
            timeframe ?? _defaults.DefaultTimeframe,
            count ?? _defaults.DefaultCandleLookbackCount,
            ct);
        return Ok(candles);
    }
}
