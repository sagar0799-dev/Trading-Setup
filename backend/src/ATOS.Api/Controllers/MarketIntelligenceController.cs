using ATOS.Application.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ATOS.Api.Controllers;

[ApiController]
[Route("api/intelligence")]
public class MarketIntelligenceController : ControllerBase
{
    private readonly IMarketIntelligenceEngine _intel;
    private readonly IMarketEventBus _eventBus;
    private readonly IAtosDbContext _db;

    public MarketIntelligenceController(
        IMarketIntelligenceEngine intel,
        IMarketEventBus eventBus,
        IAtosDbContext db)
    {
        _intel = intel;
        _eventBus = eventBus;
        _db = db;
    }

    [HttpGet("snapshot")]
    public async Task<IActionResult> GetSnapshot(CancellationToken ct) =>
        Ok(await _intel.GetSnapshotAsync(ct));

    [HttpGet("memory")]
    public async Task<IActionResult> GetMarketMemory(
        [FromQuery] string? symbol = null,
        [FromQuery] string? sector = null,
        [FromQuery] string? category = null,
        CancellationToken ct = default)
    {
        var query = _db.MarketMemories.AsQueryable();
        if (!string.IsNullOrWhiteSpace(symbol))
            query = query.Where(m => m.Symbol == symbol.Trim().ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(sector))
            query = query.Where(m => m.Sector.ToLower() == sector.Trim().ToLower());
        if (!string.IsNullOrWhiteSpace(category))
            query = query.Where(m => m.MoveCategory.ToLower().Contains(category.Trim().ToLower()));

        return Ok(await query.OrderByDescending(m => m.TimestampUtc).Take(200).ToListAsync(ct));
    }

    [HttpGet("patterns")]
    public async Task<IActionResult> GetPatterns(CancellationToken ct)
    {
        var list = await _db.DiscoveredPatterns.ToListAsync(ct);
        return Ok(list.OrderByDescending(p => p.ConfidenceScore).ToList());
    }

    [HttpPost("discover")]
    public async Task<IActionResult> DiscoverPatterns(CancellationToken ct) =>
        Ok(await _intel.RunPatternDiscoveryAsync(ct));

    [HttpPost("learn/{symbol}")]
    public async Task<IActionResult> LearnFromSymbolBreakouts(string symbol, [FromQuery] string? catalyst = null, CancellationToken ct = default) =>
        Ok(await _intel.LearnFromSymbolBreakoutsAsync(symbol, catalyst, ct));

    [HttpPost("learn-universe")]
    public async Task<IActionResult> LearnFromDiscoveryUniverse(CancellationToken ct = default) =>
        Ok(await _intel.LearnFromDiscoveryUniverseAsync(ct));

    [HttpGet("daily-winners")]
    public async Task<IActionResult> GetDailyWinners([FromQuery] string? date = null, CancellationToken ct = default) =>
        Ok(await _intel.GetDailyWinnersAsync(date, ct));

    [HttpPost("analyze-daily-winners")]
    public async Task<IActionResult> AnalyzeDailyWinners(CancellationToken ct = default) =>
        Ok(await _intel.AnalyzeDailyTopGainersAsync(ct));

    [HttpGet("similar/{symbol}")]
    public async Task<IActionResult> SearchSimilar(string symbol, [FromQuery] string? category = null, CancellationToken ct = default) =>
        Ok(await _intel.SearchSimilarPatternsAsync(symbol, category, ct));

    [HttpGet("event-bus")]
    public IActionResult GetEventBusMetrics() =>
        Ok(new
        {
            publishedEventsCount = _eventBus.PublishedEventsCount,
            dispatchedHandlersCount = _eventBus.DispatchedHandlersCount
        });
}
