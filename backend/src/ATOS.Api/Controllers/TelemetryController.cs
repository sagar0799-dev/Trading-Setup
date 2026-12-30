using ATOS.Application.Features.Queries;
using ATOS.Application.Interfaces;
using ATOS.Domain.Enums;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ATOS.Api.Controllers;

[ApiController]
[Route("api")]
public class TelemetryController : ControllerBase
{
    private readonly IAtosDbContext _db;
    private readonly IMediator _mediator;
    private readonly IMarketDataCollector _collector;
    private readonly IEventStreamPublisher _events;
    private readonly ILiveRuntimeCache _runtimeCache;

    public TelemetryController(
        IAtosDbContext db,
        IMediator mediator,
        IMarketDataCollector collector,
        IEventStreamPublisher events,
        ILiveRuntimeCache runtimeCache)
    {
        _db = db;
        _mediator = mediator;
        _collector = collector;
        _events = events;
        _runtimeCache = runtimeCache;
    }

    [HttpGet("agents")]
    public async Task<IActionResult> GetAgents(CancellationToken ct) =>
        Ok(await _db.AgentStates.OrderBy(a => a.AgentName).ToListAsync(ct));

    [HttpPost("agents/{name}/trigger")]
    public async Task<IActionResult> TriggerAgent(string name, CancellationToken ct)
    {
        var agent = await _db.AgentStates.FirstOrDefaultAsync(a => a.AgentName == name, ct);
        if (agent == null) return NotFound();

        agent.Status = AgentStatus.Running;
        agent.LastExecutionUtc = DateTime.UtcNow;
        agent.DataProcessedCount += 15;
        agent.LastMessage = $"Manual cycle completed at {DateTime.UtcNow.AddHours(5.5):HH:mm:ss} IST";
        await _db.SaveChangesAsync(ct);

        await _events.BroadcastAgentStateAsync(agent, ct);
        await _events.PublishAsync(EventCategory.Agent, EventSeverity.Info, agent.AgentName,
            $"Agent Triggered: {agent.AgentName}", agent.LastMessage, ct: ct);

        return Ok(agent);
    }

    [HttpGet("data-sources")]
    public async Task<IActionResult> GetDataSources(CancellationToken ct)
    {
        var list = await _db.DataSourceStates.OrderBy(d => d.SourceName).ToListAsync(ct);
        _runtimeCache.ApplyDataSourceTelemetry(list);
        return Ok(list);
    }

    [HttpPost("data-sources/refresh")]
    public async Task<IActionResult> RefreshDataSources(CancellationToken ct)
    {
        var quotes = await _collector.RefreshQuotesAsync(ct);
        var news = await _collector.RefreshNewsAsync(ct);
        await _events.PublishAsync(EventCategory.DataSource, EventSeverity.Success, "MarketDataCollector",
            "Data Feeds Refreshed", $"Updated live quotes for {quotes.Count} NSE symbols and {news.Count} news items.", ct: ct);
        return Ok(new { refreshed = quotes.Count, newsCount = news.Count });
    }

    [HttpGet("events")]
    public async Task<IActionResult> GetEvents([FromQuery] int limit = 150, [FromQuery] string? category = null, [FromQuery] string? symbol = null, CancellationToken ct = default) =>
        Ok(await _mediator.Send(new GetEventsQuery(limit, category, symbol), ct));

    [HttpGet("time-travel")]
    public async Task<IActionResult> GetTimeTravel([FromQuery] string? date = null, CancellationToken ct = default) =>
        Ok(await _mediator.Send(new GetTimeTravelSessionQuery(date), ct));

    [HttpGet("news")]
    public async Task<IActionResult> GetNews(CancellationToken ct) =>
        Ok(await _db.NewsArticles.OrderByDescending(n => n.PublishedAtUtc).Take(30).ToListAsync(ct));
}
