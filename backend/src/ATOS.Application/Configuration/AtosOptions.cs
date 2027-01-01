namespace ATOS.Application.Configuration;

/// <summary>
/// Root trading, market hours, risk defaults, and strategy configuration bound from hierarchical configuration.
/// </summary>
public sealed class TradingDefaultsOptions
{
    public const string SectionName = "TradingDefaults";

    public string DefaultExchange { get; set; } = "NSE";
    public string DefaultProductType { get; set; } = "I";
    public string DefaultTimeframe { get; set; } = "5m";
    public int DefaultCandleLookbackCount { get; set; } = 120;
    public int AnalysisCandleCount { get; set; } = 100;
    public int RecentNewsLimit { get; set; } = 10;
    public int PeerComparisonCount { get; set; } = 5;
    public string TrackedSymbolsCsv { get; set; } = "RELIANCE,TCS,HDFCBANK,INFY,ICICIBANK,SBIN,TATAMOTORS,BHARTIARTL,LT,AXISBANK";
    public string MarketPreOpenIst { get; set; } = "09:00:00";
    public string MarketOpenIst { get; set; } = "09:15:00";
    public string MarketCloseIst { get; set; } = "15:30:00";
    public int IstOffsetMinutes { get; set; } = 330;
    public int TradingLoopIntervalSeconds { get; set; } = 15;
    public int StartupDelaySeconds { get; set; } = 4;
    public decimal TrailingStopActivationGainPercent { get; set; } = 1.0m;
    public decimal TrailingStopDistancePercent { get; set; } = 0.7m;
    public int SameSymbolCooldownMinutes { get; set; } = 45;
    public int MaxTradesPerDay { get; set; } = 6;

    // Default risk & AI settings when initializing first DB record
    public decimal InitialCapital { get; set; } = 1_000_000m;
    public decimal MaxDailyLossPercent { get; set; } = 1.0m;
    public decimal MinDailyTargetPercent { get; set; } = 3.0m;
    public decimal MaxDailyTargetPercent { get; set; } = 4.0m;
    public decimal MaxRiskPerTradePercent { get; set; } = 0.5m;
    public decimal MinRiskRewardRatio { get; set; } = 1.8m;
    public int MaxSimultaneousTrades { get; set; } = 3;
    public decimal ConfidenceThreshold { get; set; } = 72.0m;
    public string ActiveStrategy { get; set; } = "AdaptiveMultiFactor";
    public string LlmProvider { get; set; } = "BuiltInQuantLLM";
    public string LlmModel { get; set; } = "gemini-2.5-flash";
    public string TradingStartIst { get; set; } = "10:00";
    public string TradingEndIst { get; set; } = "15:00";
    public bool PaperTradingMode { get; set; } = true;
    public bool AutoTradingEnabled { get; set; } = false;
    public bool AllowShortSelling { get; set; } = true;
}

/// <summary>
/// Resilience, retry, timeout, caching, and circuit-breaker configuration for an external provider.
/// </summary>
public class ProviderEndpointOptions
{
    public bool Enabled { get; set; } = true;
    public string BaseUrl { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 6;
    public int RetryCount { get; set; } = 2;
    public int RetryBaseDelayMs { get; set; } = 250;
    public int CircuitBreakerFailureThreshold { get; set; } = 4;
    public int CircuitBreakerBreakSeconds { get; set; } = 60;
    public int CacheDurationSeconds { get; set; } = 15;
    public int RateLimitPerMinute { get; set; } = 60;
    public string UserAgent { get; set; } = "ATOS-QuantDesk/1.0";
}

public sealed class ShoonyaProviderOptions : ProviderEndpointOptions
{
    public string ApkVersion { get; set; } = "1.0.0";
    public string Imei { get; set; } = "ATOS-TRADING-OS";
    public string Source { get; set; } = "API";
    public string DefaultProductType { get; set; } = "I";
    public string DefaultRetention { get; set; } = "DAY";
    public string OrderRemarks { get; set; } = "ATOS-AI-OS";
}

public sealed class YahooFinanceOptions : ProviderEndpointOptions
{
    public string ExchangeSuffix { get; set; } = ".NS";
    public string FallbackBaseUrl { get; set; } = "https://query2.finance.yahoo.com";
    public string BatchQuotePath { get; set; } = "/v7/finance/quote";
    public int CrumbCacheMinutes { get; set; } = 30;
    public string ScreenerCookieUrl { get; set; } = "https://fc.yahoo.com";
    public string ScreenerCrumbPath { get; set; } = "/v1/test/getcrumb";
    public string ScreenerPath { get; set; } = "/v1/finance/screener?lang=en-IN&region=IN";
}

public sealed class GrowwProviderOptions : ProviderEndpointOptions
{
    public string ApiVersion { get; set; } = "1.0";
    public string DefaultSegment { get; set; } = "CASH";
    public string DefaultProduct { get; set; } = "CNC";
}

public sealed class RssNewsOptions : ProviderEndpointOptions
{
    public string[] FeedUrls { get; set; } = Array.Empty<string>();
    public bool IncludeGoogleNewsSymbolQuery { get; set; } = true;
    public string GoogleNewsSearchUrlTemplate { get; set; } = string.Empty;
    public int MaxArticleAgeHours { get; set; } = 36;
    public int MaxArticlesPerFeed { get; set; } = 20;
    public int MaxTotalArticles { get; set; } = 40;
    public Dictionary<string, string[]> SymbolAliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string[] PositiveKeywords { get; set; } = Array.Empty<string>();
    public string[] NegativeKeywords { get; set; } = Array.Empty<string>();
}

public sealed class ProvidersOptions
{
    public const string SectionName = "Providers";

    public ShoonyaProviderOptions Shoonya { get; set; } = new();
    public GrowwProviderOptions Groww { get; set; } = new();
    public YahooFinanceOptions YahooFinance { get; set; } = new();
    public ProviderEndpointOptions NseIndia { get; set; } = new();
    public ProviderEndpointOptions TejHq { get; set; } = new();
    public ProviderEndpointOptions NewsApi { get; set; } = new();
    public ProviderEndpointOptions GNews { get; set; } = new();
    public RssNewsOptions RssNews { get; set; } = new();
    public ProviderEndpointOptions AiService { get; set; } = new();
}

public sealed class SecurityOptions
{
    public const string SectionName = "Security";

    public string[] AllowedOrigins { get; set; } = Array.Empty<string>();
    public bool EnableSwagger { get; set; } = true;
    public string EncryptionKey { get; set; } = string.Empty;
}

public sealed class MicrosoftAuthOptions
{
    public const string SectionName = "Auth:Microsoft";

    public bool Enabled { get; set; } = false;
    public string Instance { get; set; } = "https://login.microsoftonline.com/";
    public string TenantId { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public string Scope { get; set; } = "ATOS.Access";
    public string[] AllowedEmails { get; set; } = Array.Empty<string>();
    public string[] AllowedObjectIds { get; set; } = Array.Empty<string>();
}
