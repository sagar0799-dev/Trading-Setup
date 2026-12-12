using ATOS.Domain.Entities;
using ATOS.Domain.Enums;

namespace ATOS.Application.DTOs;

public sealed record DashboardDto(
    MarketStatus MarketStatus,
    string MarketRegime,
    decimal TodaysPnl,
    decimal TodaysPnlPercent,
    decimal Capital,
    decimal RiskUsedAmount,
    decimal RiskUsedPercent,
    decimal DailyLossRemainingAmount,
    decimal DailyTargetMinAmount,
    decimal DailyTargetMaxAmount,
    decimal DailyTargetProgressPercent,
    int ActiveTradesCount,
    bool KillSwitchActive,
    bool TradingHalted,
    string? HaltReason,
    string MarketSentiment,
    int ConnectedApisCount,
    int TotalApisCount,
    int RunningAgentsCount,
    int TotalAgentsCount,
    IReadOnlyList<Position> OpenPositions,
    IReadOnlyList<DataSourceState> DataSources,
    IReadOnlyList<AgentState> Agents
);

public sealed record TimeTravelSessionDto(
    string TradingDate,
    IReadOnlyList<string> AvailableDates,
    int TotalEvents,
    IReadOnlyList<SystemEvent> Events
);
