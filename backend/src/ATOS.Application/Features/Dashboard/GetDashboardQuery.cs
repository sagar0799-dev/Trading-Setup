using ATOS.Application.Configuration;
using ATOS.Application.DTOs;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using ATOS.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ATOS.Application.Features.Dashboard;

public sealed record GetDashboardQuery : IRequest<DashboardDto>;

public sealed class GetDashboardQueryHandler : IRequestHandler<GetDashboardQuery, DashboardDto>
{
    private readonly IAtosDbContext _db;
    private readonly IRiskManagementEngine _riskEngine;
    private readonly TradingDefaultsOptions _defaults;
    private readonly ILiveRuntimeCache? _runtimeCache;

    public GetDashboardQueryHandler(
        IAtosDbContext db,
        IRiskManagementEngine riskEngine,
        IOptions<TradingDefaultsOptions> defaults,
        ILiveRuntimeCache? runtimeCache = null)
    {
        _db = db;
        _riskEngine = riskEngine;
        _defaults = defaults.Value;
        _runtimeCache = runtimeCache;
    }

    public async Task<DashboardDto> Handle(GetDashboardQuery request, CancellationToken ct)
    {
        var settings = await _db.SystemSettings.FirstOrDefaultAsync(ct) ?? new SystemSettings();
        var (_, _, session) = await _riskEngine.CanTradeAsync(ct);

        var openPositions = await _db.Positions.Where(p => p.IsOpen).OrderByDescending(p => p.OpenedAtUtc).ToListAsync(ct);
        var agents = await _db.AgentStates.OrderBy(a => a.AgentName).ToListAsync(ct);
        var dataSources = await _db.DataSourceStates.OrderBy(d => d.SourceName).ToListAsync(ct);
        _runtimeCache?.ApplyDataSourceTelemetry(dataSources);
        var recentNews = await _db.NewsArticles.OrderByDescending(n => n.PublishedAtUtc).Take(10).ToListAsync(ct);
        var latestDecision = await _db.TradeDecisions.OrderByDescending(d => d.TimestampUtc).FirstOrDefaultAsync(ct);

        var unrealizedPnl = openPositions.Sum(p => p.UnrealizedPnl);
        var todaysPnl = session.RealizedPnl + unrealizedPnl;
        var capital = settings.TotalCapital <= 0 ? 1m : settings.TotalCapital;
        var todaysPnlPercent = Math.Round((todaysPnl / capital) * 100m, 2);

        var maxLossAmount = capital * (settings.MaxDailyLossPercent / 100m);
        var riskUsedAmount = openPositions.Sum(p => Math.Abs(p.AverageEntryPrice - p.StopLoss) * p.Quantity);
        if (todaysPnl < 0) riskUsedAmount += Math.Abs(todaysPnl);
        var riskUsedPercent = Math.Round((riskUsedAmount / capital) * 100m, 2);
        var dailyLossRemaining = Math.Max(0m, maxLossAmount - (todaysPnl < 0 ? Math.Abs(todaysPnl) : 0m));

        var targetMin = capital * (settings.MinDailyTargetPercent / 100m);
        var targetMax = capital * (settings.MaxDailyTargetPercent / 100m);
        var targetProgress = targetMin > 0 ? Math.Round((todaysPnl / targetMin) * 100m, 2) : 0m;

        var istNow = DateTime.UtcNow.AddMinutes(_defaults.IstOffsetMinutes);
        var isWeekday = istNow.DayOfWeek != DayOfWeek.Saturday && istNow.DayOfWeek != DayOfWeek.Sunday;
        var time = istNow.TimeOfDay;
        var preOpen = TimeSpan.TryParse(_defaults.MarketPreOpenIst, out var po) ? po : new TimeSpan(9, 0, 0);
        var openTime = TimeSpan.TryParse(_defaults.MarketOpenIst, out var mo) ? mo : new TimeSpan(9, 15, 0);
        var closeTime = TimeSpan.TryParse(_defaults.MarketCloseIst, out var mc) ? mc : new TimeSpan(15, 30, 0);

        var marketStatus = settings.KillSwitchActive || session.TradingHalted
            ? MarketStatus.Halted
            : isWeekday && time >= openTime && time <= closeTime
                ? MarketStatus.Open
                : isWeekday && time >= preOpen && time < openTime
                    ? MarketStatus.PreOpen
                    : MarketStatus.Closed;

        var marketSentiment = recentNews.Count == 0
            ? "Unavailable"
            : recentNews.Average(n => n.SentimentScore) switch
            {
                >= 0.2m => "Bullish",
                <= -0.2m => "Bearish",
                _ => "Neutral"
            };

        return new DashboardDto(
            marketStatus,
            latestDecision?.MarketRegime.ToString() ?? "Waiting for Market",
            Math.Round(todaysPnl, 2),
            todaysPnlPercent,
            capital,
            Math.Round(riskUsedAmount, 2),
            riskUsedPercent,
            Math.Round(dailyLossRemaining, 2),
            Math.Round(targetMin, 2),
            Math.Round(targetMax, 2),
            targetProgress,
            openPositions.Count,
            settings.KillSwitchActive,
            session.TradingHalted,
            session.HaltReason,
            marketSentiment,
            dataSources.Count(d => d.Status == DataSourceStatus.Connected),
            dataSources.Count,
            agents.Count(a => a.Status == AgentStatus.Running),
            agents.Count,
            openPositions,
            dataSources,
            agents
        );
    }
}
