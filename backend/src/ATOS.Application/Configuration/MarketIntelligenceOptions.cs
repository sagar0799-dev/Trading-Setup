namespace ATOS.Application.Configuration;

/// <summary>
/// Configurable thresholds for Market Intelligence detection and Hybrid Monitoring polling intervals.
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
    public int NewsPollIntervalSeconds { get; set; } = 30;
    public int CorporateAnnouncementsPollIntervalSeconds { get; set; } = 60;
    public int FundamentalsPollIntervalSeconds { get; set; } = 1800;
    public string ShoonyaWebSocketUrl { get; set; } = "wss://api.shoonya.com/NorenWSTP/";
    public Dictionary<string, string> SymbolIndustries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
