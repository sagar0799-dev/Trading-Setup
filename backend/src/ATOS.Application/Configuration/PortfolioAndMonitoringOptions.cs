namespace ATOS.Application.Configuration;

/// <summary>
/// Multi-stock portfolio diversification, allocation, and intelligent rotation parameters.
/// </summary>
public sealed class PortfolioOptions
{
    public const string SectionName = "Portfolio";

    public decimal MaxSingleStockAllocationPercent { get; set; } = 20.0m;
    public decimal MaxSectorAllocationPercent { get; set; } = 35.0m;
    public decimal MinCashReservePercent { get; set; } = 15.0m;
    public int MaxPortfolioHoldings { get; set; } = 8;
    public decimal MinConfidenceForAllocation { get; set; } = 70.0m;
    public decimal MinRotationConfidenceDelta { get; set; } = 14.0m;
    public decimal MaxRotationTurnoverCostPercent { get; set; } = 0.25m;
    public Dictionary<string, string> SymbolSectors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Paper trading evaluation period and transaction cost simulation parameters.
/// </summary>
public sealed class PaperTradingOptions
{
    public const string SectionName = "PaperTrading";

    public int EvaluationPeriodDays { get; set; } = 5;
    public decimal BrokeragePercent { get; set; } = 0.03m;
    public decimal TaxesAndChargesPercent { get; set; } = 0.025m;
    public decimal SlippagePercent { get; set; } = 0.02m;
    public decimal PassMinWinRatePercent { get; set; } = 55.0m;
    public decimal PassMaxDrawdownPercent { get; set; } = 1.0m;
    public decimal PassMinReturnPercent { get; set; } = 0.5m;
    public int PassMinTradesCount { get; set; } = 3;
    public bool AutoStartOnMarketDays { get; set; } = true;
    public string AutoStartTimeIst { get; set; } = "10:00";
    public string AutoStopTimeIst { get; set; } = "15:00";
    public bool RequireOneTimeBrokerCredentials { get; set; } = true;
    public bool RunDailyLearningAtStop { get; set; } = true;
}

/// <summary>
/// Continuous market monitoring and supervised background worker settings.
/// </summary>
public sealed class MonitoringOptions
{
    public const string SectionName = "Monitoring";

    public string Mode { get; set; } = "WebSocketPreferred"; // Tick, 1s, 5s, 15s, 60s, WebSocketPreferred
    public int PollIntervalSeconds { get; set; } = 5;
    public int WatchdogIntervalSeconds { get; set; } = 10;
    public int MaxWorkerRestartAttempts { get; set; } = 10;
    public int WorkerFailureBackoffSeconds { get; set; } = 3;
    public bool AutoRunMarketCloseProcessing { get; set; } = true;
    public int AutoTradeScanIntervalSeconds { get; set; } = 30;
    public bool AutoExitOnAiReversal { get; set; } = true;
    public bool AutoSquareOffIntradayBeforeClose { get; set; } = true;
    public int SquareOffBufferMinutesBeforeEnd { get; set; } = 5;
    public string PreMarketPrepStartIst { get; set; } = "09:00";
    public string PostCloseStandbyIst { get; set; } = "15:20";
    public int OffHoursPollIntervalSeconds { get; set; } = 300;
    public bool KeepLiveTelemetryInMemory { get; set; } = false;
    public int QuoteDbFlushIntervalMinutes { get; set; } = 0;
    public int CandleCacheSeconds { get; set; } = 45;
}
