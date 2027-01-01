using ATOS.Application.Configuration;
using ATOS.Application.Features.Queries;
using ATOS.Application.Features.Trading;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ATOS.Api.Controllers;

[ApiController]
[Route("api")]
public class TradingController : ControllerBase
{
    private readonly IMediator _mediator;
    private readonly IEventStreamPublisher _events;
    private readonly IMarketDataCollector _collector;
    private readonly IAtosDbContext _db;
    private readonly TradingDefaultsOptions _defaults;

    public TradingController(
        IMediator mediator,
        IEventStreamPublisher events,
        IMarketDataCollector collector,
        IAtosDbContext db,
        IOptions<TradingDefaultsOptions> defaults)
    {
        _mediator = mediator;
        _events = events;
        _collector = collector;
        _db = db;
        _defaults = defaults.Value;
    }

    [HttpGet("scanner")]
    public async Task<IActionResult> GetScanner(CancellationToken ct) =>
        Ok(await _mediator.Send(new GetScannerQuery(), ct));

    [HttpPost("scanner/analyze/{symbol}")]
    public async Task<IActionResult> AnalyzeSymbol(string symbol, [FromQuery] bool execute = true, CancellationToken ct = default)
    {
        var decision = await _mediator.Send(new RunSymbolAnalysisCommand(symbol, execute, IsAutonomous: false), ct);
        return Ok(decision);
    }

    [HttpPost("scanner/analyze-all")]
    public async Task<IActionResult> AnalyzeAll([FromQuery] bool execute = false, CancellationToken ct = default)
    {
        await _collector.RefreshQuotesAsync(ct);

        var settings = await _db.SystemSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        var csv = !string.IsNullOrWhiteSpace(settings?.TrackedSymbolsCsv)
            ? settings.TrackedSymbolsCsv
            : _defaults.TrackedSymbolsCsv;

        var symbols = csv
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToUpperInvariant())
            .Distinct()
            .ToList();

        var decisions = new List<TradeDecision>();
        foreach (var sym in symbols)
        {
            try
            {
                var decision = await _mediator.Send(new RunSymbolAnalysisCommand(sym, execute, IsAutonomous: execute), ct);
                decisions.Add(decision);
            }
            catch
            {
                // Continue analyzing remaining symbols even if one provider fails for a symbol
            }
        }

        var quotes = await _mediator.Send(new GetScannerQuery(), ct);
        return Ok(new
        {
            analyzedCount = decisions.Count,
            quotes,
            decisions
        });
    }

    [HttpGet("decisions")]
    public async Task<IActionResult> GetDecisions([FromQuery] int limit = 50, CancellationToken ct = default) =>
        Ok(await _mediator.Send(new GetDecisionsQuery(limit), ct));

    [HttpGet("orders")]
    public async Task<IActionResult> GetOrders([FromQuery] string? status = null, CancellationToken ct = default) =>
        Ok(await _mediator.Send(new GetOrdersQuery(status), ct));

    [HttpPost("orders")]
    public async Task<IActionResult> PlaceOrder([FromBody] PlaceManualOrderCommand command, CancellationToken ct)
    {
        var order = await _mediator.Send(command, ct);
        return Ok(order);
    }

    public sealed record ClosePositionBody(decimal? ExitPrice, string? Reason);

    [HttpPost("positions/{id:guid}/close")]
    public async Task<IActionResult> ClosePosition(Guid id, [FromBody] ClosePositionBody? body, CancellationToken ct)
    {
        var pos = await _mediator.Send(new ClosePositionCommand(id, body?.ExitPrice, body?.Reason ?? "Manual Exit"), ct);
        if (pos == null) return NotFound();
        return Ok(pos);
    }

    public sealed record McpAuditEventBody(string ToolName, string? Symbol, string Summary, object? Payload);

    [HttpPost("mcp/audit")]
    public async Task<IActionResult> LogMcpToolCall([FromBody] McpAuditEventBody body, CancellationToken ct)
    {
        var evt = await _events.PublishAsync(
            EventCategory.Mcp,
            EventSeverity.Info,
            "TradingMCPServer",
            $"MCP Tool: {body.ToolName}",
            body.Summary,
            body.Symbol,
            body.Payload,
            ct: ct);
        return Ok(evt);
    }
}
