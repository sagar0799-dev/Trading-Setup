using ATOS.Application.Features.Queries;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ATOS.Api.Controllers;

[ApiController]
[Route("api")]
public class IntelligenceController : ControllerBase
{
    private readonly IAtosDbContext _db;
    private readonly IMediator _mediator;
    private readonly IAiServiceClient _aiClient;
    private readonly IMarketDataCollector _collector;
    private readonly ISecretProtector _protector;

    public IntelligenceController(
        IAtosDbContext db,
        IMediator mediator,
        IAiServiceClient aiClient,
        IMarketDataCollector collector,
        ISecretProtector protector)
    {
        _db = db;
        _mediator = mediator;
        _aiClient = aiClient;
        _collector = collector;
        _protector = protector;
    }

    [HttpGet("learning")]
    public async Task<IActionResult> GetLearning([FromQuery] string? search = null, CancellationToken ct = default) =>
        Ok(await _mediator.Send(new GetLearningRecordsQuery(search), ct));

    [HttpPost("backtest")]
    public async Task<IActionResult> RunBacktest([FromBody] BacktestRequestDto request, CancellationToken ct)
    {
        var candles = await _collector.GetOrFetchHistoricalCandlesAsync(request.Symbol, "5m", Math.Clamp(request.LookbackDays * 20, 60, 400), ct);
        var result = await _aiClient.RunBacktestAsync(request, candles, ct);
        return Ok(result);
    }

    public sealed record AssistantQueryBody(string Question);

    [HttpPost("assistant/ask")]
    public async Task<IActionResult> AskAssistant([FromBody] AssistantQueryBody body, CancellationToken ct)
    {
        var decisions = await _db.TradeDecisions.OrderByDescending(d => d.TimestampUtc).Take(20).ToListAsync(ct);
        var learning = await _db.TradeLearningRecords.OrderByDescending(l => l.RecordedAtUtc).Take(25).ToListAsync(ct);
        var orders = await _db.TradeOrders.OrderByDescending(o => o.CreatedAtUtc).Take(20).ToListAsync(ct);

        var context = new
        {
            decisions = decisions.Select(d => new
            {
                d.Symbol,
                Decision = d.Decision.ToString(),
                d.FinalScore,
                d.RiskApproved,
                d.RiskRejectionReason,
                d.HumanExplanation,
                d.TimestampUtc
            }),
            learning = learning.Select(l => new
            {
                l.Symbol,
                l.Direction,
                l.Outcome,
                l.Pnl,
                l.PnlPercent,
                l.WhyTaken,
                l.LessonsLearned,
                l.AiReasoning
            }),
            orders = orders.Select(o => new { o.Symbol, o.Status, o.Price, o.Quantity, o.RejectionReason })
        };

        var answer = await _aiClient.AskAssistantAsync(body.Question, context, ct);
        return Ok(new { question = body.Question, answer });
    }

    [HttpGet("settings")]
    public async Task<IActionResult> GetSettings(CancellationToken ct)
    {
        var s = await _mediator.Send(new GetSettingsQuery(), ct);
        return Ok(SanitizeSettings(s));
    }

    [HttpPut("settings")]
    public async Task<IActionResult> UpdateSettings([FromBody] SystemSettings settings, CancellationToken ct)
    {
        var updated = await _mediator.Send(new UpdateSettingsCommand(settings), ct);
        return Ok(SanitizeSettings(updated));
    }

    private SystemSettings SanitizeSettings(SystemSettings s) => new()
    {
        Id = s.Id,
        TotalCapital = s.TotalCapital,
        MaxDailyLossPercent = s.MaxDailyLossPercent,
        MinDailyTargetPercent = s.MinDailyTargetPercent,
        MaxDailyTargetPercent = s.MaxDailyTargetPercent,
        MaxRiskPerTradePercent = s.MaxRiskPerTradePercent,
        MinRiskRewardRatio = s.MinRiskRewardRatio,
        MaxSimultaneousTrades = s.MaxSimultaneousTrades,
        ConfidenceThreshold = s.ConfidenceThreshold,
        KillSwitchActive = s.KillSwitchActive,
        PaperTradingMode = s.PaperTradingMode,
        PaperTradingStarted = s.PaperTradingStarted,
        PaperTradingStartedAtUtc = s.PaperTradingStartedAtUtc,
        AutoTradingEnabled = s.AutoTradingEnabled,
        AutoDailyPaperSchedule = s.AutoDailyPaperSchedule,
        LastAutoPaperSessionDateIst = s.LastAutoPaperSessionDateIst,
        TradingStartIst = s.TradingStartIst,
        TradingEndIst = s.TradingEndIst,
        ActiveStrategy = s.ActiveStrategy,
        LlmProvider = s.LlmProvider,
        LlmModel = s.LlmModel,
        ActiveBroker = s.ActiveBroker,
        GrowwSegment = s.GrowwSegment,
        GrowwAccessToken = _protector.Mask(s.GrowwAccessToken),
        ShoonyaUserId = s.ShoonyaUserId,
        ShoonyaPassword = _protector.Mask(s.ShoonyaPassword),
        ShoonyaVendorCode = s.ShoonyaVendorCode,
        ShoonyaApiKey = _protector.Mask(s.ShoonyaApiKey),
        ShoonyaTotpSecret = _protector.Mask(s.ShoonyaTotpSecret),
        NewsApiKey = _protector.Mask(s.NewsApiKey),
        GNewsApiKey = _protector.Mask(s.GNewsApiKey),
        NotificationWebhookUrl = s.NotificationWebhookUrl,
        TrackedSymbolsCsv = s.TrackedSymbolsCsv,
        UpdatedAtUtc = s.UpdatedAtUtc
    };
}
