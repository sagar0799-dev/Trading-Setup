using ATOS.Application.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ATOS.Api.Controllers;

[ApiController]
[Route("api/portfolio")]
public class PortfolioController : ControllerBase
{
    private readonly IPortfolioEngine _portfolio;
    private readonly IAtosDbContext _db;
    private readonly ILiveRuntimeCache _runtimeCache;

    public PortfolioController(IPortfolioEngine portfolio, IAtosDbContext db, ILiveRuntimeCache runtimeCache)
    {
        _portfolio = portfolio;
        _db = db;
        _runtimeCache = runtimeCache;
    }

    [HttpGet("allocation")]
    public async Task<IActionResult> GetAllocationPlan(CancellationToken ct) =>
        Ok(await _portfolio.BuildAllocationPlanAsync(ct));

    [HttpGet("rotations")]
    public async Task<IActionResult> GetRotations(CancellationToken ct) =>
        Ok(await _portfolio.EvaluateRotationsAsync(ct));

    [HttpGet("paper-summary")]
    public async Task<IActionResult> GetPaperSummary(CancellationToken ct) =>
        Ok(await _portfolio.GetPaperTradingSummaryAsync(ct));

    [HttpPost("paper-trading/start")]
    public async Task<IActionResult> StartPaperTrading(CancellationToken ct) =>
        Ok(await _portfolio.StartPaperTradingAsync(ct));

    [HttpPost("paper-trading/stop")]
    public async Task<IActionResult> StopPaperTrading(CancellationToken ct) =>
        Ok(await _portfolio.StopPaperTradingAsync(ct));

    [HttpGet("live-positions")]
    public async Task<IActionResult> GetLivePositions(CancellationToken ct) =>
        Ok(await _portfolio.GetLivePositionCardsAsync(ct));

    [HttpGet("ledger")]
    public async Task<IActionResult> GetLedger(
        [FromQuery] string? date = null,
        [FromQuery] string? strategy = null,
        [FromQuery] string? sector = null,
        [FromQuery] string? outcome = null,
        [FromQuery] string? symbol = null,
        CancellationToken ct = default)
    {
        var query = _db.TradeLedgers.AsQueryable();

        if (!string.IsNullOrWhiteSpace(symbol))
            query = query.Where(t => t.Symbol == symbol.Trim().ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(sector))
            query = query.Where(t => t.Sector.ToLower() == sector.Trim().ToLower());
        if (!string.IsNullOrWhiteSpace(strategy))
            query = query.Where(t => t.StrategyUsed.ToLower() == strategy.Trim().ToLower());

        var rows = await query.OrderByDescending(t => t.SellTimeUtc).Take(300).ToListAsync(ct);

        if (!string.IsNullOrWhiteSpace(date))
            rows = rows.Where(t => t.SellTimeUtc.AddMinutes(330).ToString("yyyy-MM-dd") == date.Trim()).ToList();

        if (!string.IsNullOrWhiteSpace(outcome))
        {
            if (outcome.Equals("PROFIT", StringComparison.OrdinalIgnoreCase))
                rows = rows.Where(t => t.NetPnl > 0).ToList();
            else if (outcome.Equals("LOSS", StringComparison.OrdinalIgnoreCase))
                rows = rows.Where(t => t.NetPnl < 0).ToList();
        }

        return Ok(rows);
    }

    [HttpPost("market-close")]
    public async Task<IActionResult> RunMarketClose(CancellationToken ct) =>
        Ok(await _portfolio.RunMarketCloseProcessingAsync(ct));

    [HttpGet("market-close-reports")]
    public async Task<IActionResult> GetMarketCloseReports(CancellationToken ct) =>
        Ok(await _db.MarketCloseReports.OrderByDescending(r => r.GeneratedAtUtc).Take(30).ToListAsync(ct));

    [HttpGet("services")]
    public async Task<IActionResult> GetSupervisedServices(CancellationToken ct)
    {
        var live = _runtimeCache.GetServiceHealths();
        if (live.Count > 0) return Ok(live);
        return Ok(await _db.BackgroundServiceHealths.OrderBy(s => s.ServiceName).ToListAsync(ct));
    }
}
