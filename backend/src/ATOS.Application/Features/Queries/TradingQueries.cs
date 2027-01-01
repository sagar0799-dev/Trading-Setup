using ATOS.Application.DTOs;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace ATOS.Application.Features.Queries;

public sealed record GetEventsQuery(int Limit = 150, string? Category = null, string? Symbol = null) : IRequest<IReadOnlyList<SystemEvent>>;

public sealed class GetEventsQueryHandler : IRequestHandler<GetEventsQuery, IReadOnlyList<SystemEvent>>
{
    private readonly IAtosDbContext _db;
    public GetEventsQueryHandler(IAtosDbContext db) => _db = db;

    public async Task<IReadOnlyList<SystemEvent>> Handle(GetEventsQuery request, CancellationToken ct)
    {
        var query = _db.SystemEvents.AsQueryable();
        if (!string.IsNullOrWhiteSpace(request.Category) && Enum.TryParse<EventCategory>(request.Category, true, out var cat))
            query = query.Where(e => e.Category == cat);
        if (!string.IsNullOrWhiteSpace(request.Symbol))
            query = query.Where(e => e.Symbol == request.Symbol.ToUpperInvariant());

        return await query.OrderByDescending(e => e.TimestampUtc).Take(Math.Clamp(request.Limit, 1, 500)).ToListAsync(ct);
    }
}

public sealed record GetTimeTravelSessionQuery(string? TradingDate = null) : IRequest<TimeTravelSessionDto>;

public sealed class GetTimeTravelSessionQueryHandler : IRequestHandler<GetTimeTravelSessionQuery, TimeTravelSessionDto>
{
    private readonly IAtosDbContext _db;
    public GetTimeTravelSessionQueryHandler(IAtosDbContext db) => _db = db;

    public async Task<TimeTravelSessionDto> Handle(GetTimeTravelSessionQuery request, CancellationToken ct)
    {
        var availableDates = await _db.SystemEvents
            .Select(e => e.TradingDate)
            .Distinct()
            .OrderByDescending(d => d)
            .ToListAsync(ct);

        var targetDate = !string.IsNullOrWhiteSpace(request.TradingDate)
            ? request.TradingDate!
            : availableDates.FirstOrDefault() ?? DateTime.UtcNow.AddHours(5.5).ToString("yyyy-MM-dd");

        var events = await _db.SystemEvents
            .Where(e => e.TradingDate == targetDate)
            .OrderBy(e => e.TimestampUtc)
            .ToListAsync(ct);

        return new TimeTravelSessionDto(targetDate, availableDates, events.Count, events);
    }
}

public sealed record GetScannerQuery : IRequest<IReadOnlyList<MarketQuoteSnapshot>>;

public sealed class GetScannerQueryHandler : IRequestHandler<GetScannerQuery, IReadOnlyList<MarketQuoteSnapshot>>
{
    private readonly IAtosDbContext _db;
    private readonly ILiveRuntimeCache? _runtimeCache;

    public GetScannerQueryHandler(IAtosDbContext db, ILiveRuntimeCache? runtimeCache = null)
    {
        _db = db;
        _runtimeCache = runtimeCache;
    }

    public async Task<IReadOnlyList<MarketQuoteSnapshot>> Handle(GetScannerQuery request, CancellationToken ct)
    {
        var live = _runtimeCache?.GetQuotesSnapshot();
        var list = live is { Count: > 0 } ? live : await _db.MarketQuotes.AsNoTracking().ToListAsync(ct);
        return list.OrderByDescending(q => q.LatestAiScore).ThenBy(q => q.Symbol).ToList();
    }
}

public sealed record GetDecisionsQuery(int Limit = 50) : IRequest<IReadOnlyList<TradeDecision>>;

public sealed class GetDecisionsQueryHandler : IRequestHandler<GetDecisionsQuery, IReadOnlyList<TradeDecision>>
{
    private readonly IAtosDbContext _db;
    public GetDecisionsQueryHandler(IAtosDbContext db) => _db = db;

    public async Task<IReadOnlyList<TradeDecision>> Handle(GetDecisionsQuery request, CancellationToken ct) =>
        await _db.TradeDecisions.OrderByDescending(d => d.TimestampUtc).Take(request.Limit).ToListAsync(ct);
}

public sealed record GetOrdersQuery(string? Status = null) : IRequest<IReadOnlyList<TradeOrder>>;

public sealed class GetOrdersQueryHandler : IRequestHandler<GetOrdersQuery, IReadOnlyList<TradeOrder>>
{
    private readonly IAtosDbContext _db;
    public GetOrdersQueryHandler(IAtosDbContext db) => _db = db;

    public async Task<IReadOnlyList<TradeOrder>> Handle(GetOrdersQuery request, CancellationToken ct)
    {
        var query = _db.TradeOrders.AsQueryable();
        if (!string.IsNullOrWhiteSpace(request.Status) && Enum.TryParse<OrderStatus>(request.Status, true, out var status))
            query = query.Where(o => o.Status == status);
        return await query.OrderByDescending(o => o.CreatedAtUtc).Take(200).ToListAsync(ct);
    }
}

public sealed record GetLearningRecordsQuery(string? Search = null) : IRequest<IReadOnlyList<TradeLearningRecord>>;

public sealed class GetLearningRecordsQueryHandler : IRequestHandler<GetLearningRecordsQuery, IReadOnlyList<TradeLearningRecord>>
{
    private readonly IAtosDbContext _db;
    public GetLearningRecordsQueryHandler(IAtosDbContext db) => _db = db;

    public async Task<IReadOnlyList<TradeLearningRecord>> Handle(GetLearningRecordsQuery request, CancellationToken ct)
    {
        var query = _db.TradeLearningRecords.AsQueryable();
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim().ToLowerInvariant();
            query = query.Where(r =>
                r.Symbol.ToLower().Contains(term) ||
                r.WhyTaken.ToLower().Contains(term) ||
                r.AiReasoning.ToLower().Contains(term) ||
                r.LessonsLearned.ToLower().Contains(term) ||
                r.Outcome.ToLower().Contains(term));
        }
        return await query.OrderByDescending(r => r.RecordedAtUtc).Take(200).ToListAsync(ct);
    }
}

public sealed record GetSettingsQuery : IRequest<SystemSettings>;

public sealed class GetSettingsQueryHandler : IRequestHandler<GetSettingsQuery, SystemSettings>
{
    private readonly IAtosDbContext _db;
    public GetSettingsQueryHandler(IAtosDbContext db) => _db = db;

    public async Task<SystemSettings> Handle(GetSettingsQuery request, CancellationToken ct) =>
        await _db.SystemSettings.FirstOrDefaultAsync(ct) ?? new SystemSettings();
}

public sealed record UpdateSettingsCommand(SystemSettings Updated) : IRequest<SystemSettings>;

public sealed class UpdateSettingsCommandHandler : IRequestHandler<UpdateSettingsCommand, SystemSettings>
{
    private readonly IAtosDbContext _db;
    private readonly IEventStreamPublisher _events;
    private readonly IPortfolioEngine _portfolio;
    private readonly ISecretProtector _protector;

    public UpdateSettingsCommandHandler(
        IAtosDbContext db,
        IEventStreamPublisher events,
        IPortfolioEngine portfolio,
        ISecretProtector protector)
    {
        _db = db;
        _events = events;
        _portfolio = portfolio;
        _protector = protector;
    }

    public async Task<SystemSettings> Handle(UpdateSettingsCommand request, CancellationToken ct)
    {
        var current = await _db.SystemSettings.FirstOrDefaultAsync(ct);
        if (current == null)
        {
            current = request.Updated;
            current.GrowwAccessToken = _protector.Protect(current.GrowwAccessToken);
            current.ShoonyaPassword = _protector.Protect(current.ShoonyaPassword);
            current.ShoonyaApiKey = _protector.Protect(current.ShoonyaApiKey);
            current.ShoonyaTotpSecret = _protector.Protect(current.ShoonyaTotpSecret);
            current.NewsApiKey = _protector.Protect(current.NewsApiKey);
            current.GNewsApiKey = _protector.Protect(current.GNewsApiKey);
            _db.SystemSettings.Add(current);
        }
        else
        {
            var u = request.Updated;
            var capitalChanged = current.TotalCapital != u.TotalCapital && u.TotalCapital > 0;
            current.TotalCapital = u.TotalCapital;
            current.MaxDailyLossPercent = Math.Clamp(u.MaxDailyLossPercent, 0.1m, 5.0m);
            current.MinDailyTargetPercent = u.MinDailyTargetPercent;
            current.MaxDailyTargetPercent = u.MaxDailyTargetPercent;
            current.MaxRiskPerTradePercent = u.MaxRiskPerTradePercent;
            current.MinRiskRewardRatio = u.MinRiskRewardRatio;
            current.MaxSimultaneousTrades = u.MaxSimultaneousTrades;
            current.ConfidenceThreshold = u.ConfidenceThreshold;
            if (!u.PaperTradingMode && current.PaperTradingMode)
            {
                var paperSummary = await _portfolio.GetPaperTradingSummaryAsync(ct);
                if (paperSummary.Status != "READY FOR LIVE TRADING" && paperSummary.Status != "PASS")
                {
                    current.PaperTradingMode = true;
                    await _events.PublishAsync(EventCategory.Risk, EventSeverity.Warning, "PaperTradingGate",
                        "Live Trading Blocked",
                        $"Paper Trading evaluation status is {paperSummary.Status} ({paperSummary.DurationDays}/{paperSummary.EvaluationPeriodDays} days, WR={paperSummary.WinRatePercent}%). Must PASS before enabling Live Trading.",
                        ct: ct);
                }
                else
                {
                    current.PaperTradingMode = false;
                }
            }
            else
            {
                current.PaperTradingMode = u.PaperTradingMode;
            }
            current.AutoTradingEnabled = u.AutoTradingEnabled;
            current.AutoDailyPaperSchedule = u.AutoDailyPaperSchedule;
            current.TradingStartIst = u.TradingStartIst;
            current.TradingEndIst = u.TradingEndIst;
            current.ActiveStrategy = u.ActiveStrategy;
            current.LlmProvider = u.LlmProvider;
            current.LlmModel = u.LlmModel;
            current.ActiveBroker = string.IsNullOrWhiteSpace(u.ActiveBroker) ? current.ActiveBroker : u.ActiveBroker;
            current.GrowwSegment = string.IsNullOrWhiteSpace(u.GrowwSegment) ? current.GrowwSegment : u.GrowwSegment;
            if (!string.IsNullOrWhiteSpace(u.GrowwAccessToken) && !u.GrowwAccessToken.StartsWith("****")) current.GrowwAccessToken = _protector.Protect(u.GrowwAccessToken);
            current.ShoonyaUserId = u.ShoonyaUserId;
            if (!string.IsNullOrWhiteSpace(u.ShoonyaPassword) && !u.ShoonyaPassword.StartsWith("****")) current.ShoonyaPassword = _protector.Protect(u.ShoonyaPassword);
            current.ShoonyaVendorCode = u.ShoonyaVendorCode;
            if (!string.IsNullOrWhiteSpace(u.ShoonyaApiKey) && !u.ShoonyaApiKey.StartsWith("****")) current.ShoonyaApiKey = _protector.Protect(u.ShoonyaApiKey);
            if (!string.IsNullOrWhiteSpace(u.ShoonyaTotpSecret) && !u.ShoonyaTotpSecret.StartsWith("****")) current.ShoonyaTotpSecret = _protector.Protect(u.ShoonyaTotpSecret);
            if (!string.IsNullOrWhiteSpace(u.NewsApiKey) && !u.NewsApiKey.StartsWith("****")) current.NewsApiKey = _protector.Protect(u.NewsApiKey);
            if (!string.IsNullOrWhiteSpace(u.GNewsApiKey) && !u.GNewsApiKey.StartsWith("****")) current.GNewsApiKey = _protector.Protect(u.GNewsApiKey);
            current.NotificationWebhookUrl = u.NotificationWebhookUrl;
            current.TrackedSymbolsCsv = u.TrackedSymbolsCsv;
            current.UpdatedAtUtc = DateTime.UtcNow;

            if (capitalChanged)
            {
                var todayIst = DateTime.UtcNow.AddHours(5.5).ToString("yyyy-MM-dd");
                var todaySession = await _db.DailySessions.FirstOrDefaultAsync(s => s.TradingDate == todayIst, ct);
                if (todaySession != null)
                {
                    todaySession.StartingCapital = current.TotalCapital;
                    todaySession.RealizedPnl = 0m;
                    todaySession.DailyLossLimitReached = false;
                    todaySession.DailyTargetReached = false;
                    todaySession.TradingHalted = false;
                    todaySession.HaltReason = null;
                }
            }
        }

        await _db.SaveChangesAsync(ct);
        await _events.PublishAsync(EventCategory.System, EventSeverity.Info, "SettingsEngine",
            "Configuration Updated",
            $"Risk Limits: MaxDailyLoss={current.MaxDailyLossPercent}%, Target={current.MinDailyTargetPercent}-{current.MaxDailyTargetPercent}%, Threshold={current.ConfidenceThreshold}%, PaperMode={current.PaperTradingMode}.",
            ct: ct);

        return current;
    }
}
