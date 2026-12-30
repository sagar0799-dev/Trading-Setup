namespace ATOS.Application.Configuration;

/// <summary>
/// Configurable thresholds for Market Intelligence detection, breakout pattern learning, and Hybrid Monitoring polling intervals.
/// </summary>
public sealed class MarketIntelligenceOptions
{
    public const string SectionName = "MarketIntelligence";

    public int TopMoversLimit { get; set; } = 20;
    public decimal[] GainerMoveThresholdsPercent { get; set; } = { 3.0m, 5.0m, 7.0m, 9.0m };
    public decimal[] VolumeSpikeMultipliers { get; set; } = { 2.0m, 3.0m, 5.0m, 10.0m };
    public decimal GapThresholdPercent { get; set; } = 2.0m;
    public decimal DeliverySpikePercent { get; set; } = 60.0m;
    public decimal CircuitBandPercent { get; set; } = 9.5m;
    public int MinOccurrencesForPatternDiscovery { get; set; } = 2;
    public decimal MinSurgeLearnPercent { get; set; } = 3.0m;
    public decimal BreakoutMinRvol { get; set; } = 2.5m;
    public int VolumeCompressionLookbackDays { get; set; } = 5;
    public decimal VolumeCompressionRatioThreshold { get; set; } = 0.78m;
    public decimal EarlyBreakoutMinPercent { get; set; } = 1.5m;
    public decimal EarlyBreakoutMaxPercent { get; set; } = 7.5m;
    public decimal MaxChaseMovePercent { get; set; } = 9.5m;
    public string DiscoveryUniverseCsv { get; set; } = "ARROWGREEN,UJINPHARMA,WOCKPHARMA,IPCALAB,TATAPOWER,BEL,HAL,CDSL,DIXON,TRENT";
    public bool AutoPromoteMoversToWatchlist { get; set; } = true;
    public int TopDailyWinnersCount { get; set; } = 10;
    public decimal DiscoveryMinChangePercent { get; set; } = 4.0m;
    public long DiscoveryMinVolume { get; set; } = 200_000;
    public decimal DiscoveryMinPriceInr { get; set; } = 20.0m;
    public int MarketWideDiscoveryIntervalMinutes { get; set; } = 15;
    public int NewsPollIntervalSeconds { get; set; } = 30;
    public int CorporateAnnouncementsPollIntervalSeconds { get; set; } = 60;
    public int FundamentalsPollIntervalSeconds { get; set; } = 1800;
    public string ShoonyaWebSocketUrl { get; set; } = "wss://api.shoonya.com/NorenWSTP/";
    public Dictionary<string, string> SymbolIndustries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
