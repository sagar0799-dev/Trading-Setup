using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ATOS.Infrastructure.Providers;

/// <summary>
/// Shared symbol extraction and keyword-based financial sentiment helper for news providers.
/// </summary>
public static class NewsContentAnalyzer
{
    private static readonly Regex HtmlTagRegex = new("<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex SeoBoilerplateRegex = new(
        @"\b(Share Price\s*-\s*Live|Share Price Today Live|Stock Price\s*&\s*Chart|Graph\s*&\s*Chart)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string CleanText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var decoded = WebUtility.HtmlDecode(raw);
        var noHtml = HtmlTagRegex.Replace(decoded, " ");
        var noZeroWidth = noHtml.Replace("\u200B", string.Empty).Replace("\uFEFF", string.Empty);
        return WhitespaceRegex.Replace(noZeroWidth, " ").Trim();
    }

    public static bool IsLowSignalBoilerplate(string title) =>
        !string.IsNullOrWhiteSpace(title) && SeoBoilerplateRegex.IsMatch(title);

    public static NewsArticle EnrichArticle(
        NewsArticle article,
        IEnumerable<string> trackedSymbols,
        RssNewsOptions rssOpts,
        PortfolioOptions portfolioOpts)
    {
        var combined = $"{article.Title} {article.Summary}";

        if (string.IsNullOrWhiteSpace(article.Symbol))
        {
            article.Symbol = DetectMatchedSymbol(combined, trackedSymbols, rssOpts.SymbolAliases);
        }

        if (!string.IsNullOrWhiteSpace(article.Symbol)
            && string.IsNullOrWhiteSpace(article.Sector)
            && portfolioOpts.SymbolSectors.TryGetValue(article.Symbol, out var sector))
        {
            article.Sector = sector;
        }

        var (posHits, negHits) = CountSentimentHits(combined, rssOpts.PositiveKeywords, rssOpts.NegativeKeywords);
        var net = posHits - negHits;
        if (net != 0)
        {
            article.SentimentScore = Math.Clamp(Math.Round(net * 0.25m, 2), -0.85m, 0.85m);
            article.Sentiment = net > 0 ? "Positive" : "Negative";
            article.ShortTermImpact = net > 0 ? "Bullish" : "Bearish";
            article.MediumTermImpact = Math.Abs(net) >= 2 ? (net > 0 ? "Bullish" : "Bearish") : "Neutral";
            article.LongTermImpact = "Neutral";
        }
        else if (string.IsNullOrWhiteSpace(article.Sentiment))
        {
            article.Sentiment = "Neutral";
        }

        return article;
    }

    public static string? DetectMatchedSymbol(
        string text,
        IEnumerable<string> trackedSymbols,
        IDictionary<string, string[]> symbolAliases)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        foreach (var rawSymbol in trackedSymbols)
        {
            var sym = rawSymbol.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(sym)) continue;

            if (symbolAliases.TryGetValue(sym, out var aliases))
            {
                foreach (var alias in aliases)
                {
                    if (!string.IsNullOrWhiteSpace(alias) && ContainsWholeTerm(text, alias, ignoreCase: true))
                    {
                        return sym;
                    }
                }
            }

            // Require exact uppercase boundary match for short 2-3 char tickers like LT/BEL/HAL to avoid English false positives
            var ignoreCase = sym.Length >= 4;
            if (ContainsWholeTerm(text, sym, ignoreCase))
            {
                return sym;
            }
        }

        return null;
    }

    private static (int Positive, int Negative) CountSentimentHits(
        string text,
        IReadOnlyList<string> positiveKeywords,
        IReadOnlyList<string> negativeKeywords)
    {
        var pos = 0;
        var neg = 0;
        foreach (var kw in positiveKeywords)
        {
            if (!string.IsNullOrWhiteSpace(kw) && ContainsWholeTerm(text, kw, ignoreCase: true)) pos++;
        }
        foreach (var kw in negativeKeywords)
        {
            if (!string.IsNullOrWhiteSpace(kw) && ContainsWholeTerm(text, kw, ignoreCase: true)) neg++;
        }
        return (pos, neg);
    }

    private static bool ContainsWholeTerm(string text, string term, bool ignoreCase)
    {
        var options = ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None;
        return Regex.IsMatch(text, $@"(?<![A-Za-z0-9]){Regex.Escape(term)}(?![A-Za-z0-9])", options);
    }
}

/// <summary>
/// Free, zero-key, real-time Indian financial RSS/Atom news provider (Economic Times, LiveMint, CNBC-TV18, BusinessLine, Google News India).
/// Strictly filters out stale or undated items so only verified latest headlines are ingested.
/// </summary>
public sealed class RssNewsProvider : INewsProvider
{
    private static readonly string[] TimezoneFormats =
    {
        "ddd, dd MMM yyyy HH:mm:ss zzz",
        "ddd, d MMM yyyy HH:mm:ss zzz",
        "dd MMM yyyy HH:mm:ss zzz",
        "yyyy-MM-ddTHH:mm:sszzz",
        "yyyy-MM-ddTHH:mm:ssZ"
    };

    private readonly IResilientHttpExecutor _http;
    private readonly RssNewsOptions _options;
    private readonly PortfolioOptions _portfolioOptions;
    private readonly ILogger<RssNewsProvider> _logger;

    public RssNewsProvider(
        IResilientHttpExecutor http,
        IOptions<ProvidersOptions> providers,
        IOptions<PortfolioOptions> portfolioOptions,
        ILogger<RssNewsProvider> logger)
    {
        _http = http;
        _options = providers.Value.RssNews;
        _portfolioOptions = portfolioOptions.Value;
        _logger = logger;
    }

    public string ProviderName => "Financial RSS";
    public bool IsEnabled => _options.Enabled && ((_options.FeedUrls?.Length ?? 0) > 0 || !string.IsNullOrWhiteSpace(_options.GoogleNewsSearchUrlTemplate));

    public async Task<IReadOnlyList<NewsArticle>> FetchNewsAsync(IEnumerable<string> symbols, string correlationId, CancellationToken ct = default)
    {
        if (!IsEnabled) return Array.Empty<NewsArticle>();

        var symbolList = symbols
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim().ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var urls = BuildFeedList(symbolList);
        if (urls.Count == 0) return Array.Empty<NewsArticle>();

        var nowUtc = DateTime.UtcNow;
        var minAllowedUtc = nowUtc.AddHours(-Math.Max(1, _options.MaxArticleAgeHours));
        var maxAllowedUtc = nowUtc.AddMinutes(15);

        var tasks = urls.Select(url => FetchSingleFeedAsync(url, symbolList, minAllowedUtc, maxAllowedUtc, correlationId, ct));
        var perFeedResults = await Task.WhenAll(tasks);

        var deduped = new Dictionary<string, NewsArticle>(StringComparer.OrdinalIgnoreCase);
        foreach (var article in perFeedResults.SelectMany(x => x).OrderByDescending(a => a.PublishedAtUtc))
        {
            var key = NormalizeTitleKey(article.Title);
            if (string.IsNullOrWhiteSpace(key)) continue;

            if (!deduped.TryGetValue(key, out var existing))
            {
                deduped[key] = article;
            }
            else if (existing.Symbol == null && article.Symbol != null)
            {
                deduped[key] = article;
            }
        }

        return deduped.Values
            .OrderByDescending(a => a.PublishedAtUtc)
            .Take(Math.Max(1, _options.MaxTotalArticles))
            .ToList();
    }

    private List<string> BuildFeedList(IReadOnlyList<string> symbolList)
    {
        var urls = new List<string>();
        if (_options.FeedUrls != null)
        {
            urls.AddRange(_options.FeedUrls.Where(u => !string.IsNullOrWhiteSpace(u)));
        }

        if (_options.IncludeGoogleNewsSymbolQuery
            && !string.IsNullOrWhiteSpace(_options.GoogleNewsSearchUrlTemplate)
            && symbolList.Count > 0)
        {
            var querySymbols = string.Join(" OR ", symbolList.Take(6));
            var rawQuery = $"({querySymbols}) (stock OR shares OR order OR earnings OR NSE) when:2d";
            var dynamicUrl = _options.GoogleNewsSearchUrlTemplate.Replace("{query}", Uri.EscapeDataString(rawQuery));
            urls.Add(dynamicUrl);
        }

        return urls.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private async Task<IReadOnlyList<NewsArticle>> FetchSingleFeedAsync(
        string url,
        IReadOnlyList<string> symbols,
        DateTime minAllowedUtc,
        DateTime maxAllowedUtc,
        string correlationId,
        CancellationToken ct)
    {
        var cacheKey = $"rss:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..12]}";
        var res = await _http.SendAsync(ProviderName, _options, () =>
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrWhiteSpace(_options.UserAgent))
            {
                req.Headers.TryAddWithoutValidation("User-Agent", _options.UserAgent);
            }
            return req;
        }, cacheKey: cacheKey, correlationId: correlationId, ct: ct);

        if (!res.Success || string.IsNullOrWhiteSpace(res.Body))
        {
            return Array.Empty<NewsArticle>();
        }

        return ParseFeedXml(res.Body, url, symbols, minAllowedUtc, maxAllowedUtc);
    }

    public IReadOnlyList<NewsArticle> ParseFeedXml(
        string xmlBody,
        string feedUrl,
        IReadOnlyList<string> symbols,
        DateTime minAllowedUtc,
        DateTime maxAllowedUtc)
    {
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, IgnoreComments = true };
            using var stringReader = new StringReader(xmlBody.TrimStart('\uFEFF', ' ', '\r', '\n', '\t'));
            using var xmlReader = XmlReader.Create(stringReader, settings);
            var doc = XDocument.Load(xmlReader);
            var root = doc.Root;
            if (root == null) return Array.Empty<NewsArticle>();

            var defaultSource = FormatFeedSourceName(feedUrl);
            var list = new List<NewsArticle>();
            var isAtom = root.Name.LocalName.Equals("feed", StringComparison.OrdinalIgnoreCase);

            IEnumerable<XElement> elements = isAtom
                ? root.Elements().Where(e => e.Name.LocalName.Equals("entry", StringComparison.OrdinalIgnoreCase))
                : root.Descendants().Where(e => e.Name.LocalName.Equals("item", StringComparison.OrdinalIgnoreCase));

            foreach (var item in elements.Take(Math.Max(1, _options.MaxArticlesPerFeed)))
            {
                var rawTitle = GetLocalElementValue(item, "title");
                var title = NewsContentAnalyzer.CleanText(rawTitle);
                if (string.IsNullOrWhiteSpace(title) || NewsContentAnalyzer.IsLowSignalBoilerplate(title)) continue;

                var rawDate = isAtom
                    ? (GetLocalElementValue(item, "published") ?? GetLocalElementValue(item, "updated"))
                    : (GetLocalElementValue(item, "pubDate") ?? GetLocalElementValue(item, "date"));

                if (!TryParseFeedTimestamp(rawDate, out var publishedUtc)) continue;
                if (publishedUtc < minAllowedUtc || publishedUtc > maxAllowedUtc) continue;

                var link = isAtom
                    ? item.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("link", StringComparison.OrdinalIgnoreCase))?.Attribute("href")?.Value ?? string.Empty
                    : GetLocalElementValue(item, "link") ?? string.Empty;

                var rawSummary = isAtom
                    ? (GetLocalElementValue(item, "summary") ?? GetLocalElementValue(item, "content"))
                    : (GetLocalElementValue(item, "description") ?? GetLocalElementValue(item, "encoded"));
                var summary = NewsContentAnalyzer.CleanText(rawSummary);
                if (summary.Length > 400) summary = summary[..400].TrimEnd() + "...";

                var publisher = GetLocalElementValue(item, "source");
                if (!string.IsNullOrWhiteSpace(publisher))
                {
                    var suffix = $" - {publisher.Trim()}";
                    if (title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        title = title[..^suffix.Length].Trim();
                    }
                }

                var sourceLabel = !string.IsNullOrWhiteSpace(publisher)
                    ? $"RSS ({publisher.Trim()})"
                    : defaultSource;

                var article = new NewsArticle
                {
                    Source = sourceLabel,
                    Title = title,
                    Summary = string.IsNullOrWhiteSpace(summary) ? title : summary,
                    Url = link.Trim(),
                    PublishedAtUtc = publishedUtc
                };

                list.Add(NewsContentAnalyzer.EnrichArticle(article, symbols, _options, _portfolioOptions));
            }

            return list;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed parsing RSS/Atom XML from {FeedUrl}", feedUrl);
            return Array.Empty<NewsArticle>();
        }
    }

    public static bool TryParseFeedTimestamp(string? rawDate, out DateTime utcTime)
    {
        utcTime = default;
        if (string.IsNullOrWhiteSpace(rawDate)) return false;

        var normalized = rawDate.Trim();
        normalized = Regex.Replace(normalized, @"\s+IST$", " +05:30", RegexOptions.IgnoreCase);
        normalized = Regex.Replace(normalized, @"\s+(GMT|UTC)$", " +00:00", RegexOptions.IgnoreCase);
        // Normalize "+0530" to "+05:30" if needed for strict DateTimeOffset formats
        normalized = Regex.Replace(normalized, @"([+-]\d{2})(\d{2})$", "$1:$2");

        if (DateTimeOffset.TryParseExact(normalized, TimezoneFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var exactDto)
            || DateTimeOffset.TryParse(normalized, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal, out exactDto))
        {
            utcTime = exactDto.UtcDateTime;
            return true;
        }

        return false;
    }

    private static string? GetLocalElementValue(XElement parent, string localName) =>
        parent.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))?.Value;

    private static string FormatFeedSourceName(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "RSS Feed";
        var host = uri.Host.ToLowerInvariant();
        if (host.Contains("economictimes")) return "RSS (Economic Times)";
        if (host.Contains("livemint")) return "RSS (LiveMint)";
        if (host.Contains("cnbctv18")) return "RSS (CNBC-TV18)";
        if (host.Contains("thehindubusinessline")) return "RSS (BusinessLine)";
        if (host.Contains("news.google.com")) return "RSS (Google News)";
        return $"RSS ({uri.Host})";
    }

    private static string NormalizeTitleKey(string title) =>
        Regex.Replace(title.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
}

/// <summary>
/// Real NewsAPI integration using configured endpoint and API key (appsettings / env / DB settings).
/// </summary>
public sealed class NewsApiProvider : INewsProvider
{
    private readonly IResilientHttpExecutor _http;
    private readonly ProviderEndpointOptions _options;
    private readonly RssNewsOptions _rssOptions;
    private readonly PortfolioOptions _portfolioOptions;
    private readonly IAtosDbContext _db;
    private readonly ISecretProtector? _protector;

    public NewsApiProvider(
        IResilientHttpExecutor http,
        IOptions<ProvidersOptions> providers,
        IOptions<PortfolioOptions> portfolioOptions,
        IAtosDbContext db,
        ISecretProtector? protector = null)
    {
        _http = http;
        _options = providers.Value.NewsApi;
        _rssOptions = providers.Value.RssNews;
        _portfolioOptions = portfolioOptions.Value;
        _db = db;
        _protector = protector;
    }

    public string ProviderName => "NewsAPI";
    public bool IsEnabled => _options.Enabled && !string.IsNullOrWhiteSpace(_options.BaseUrl);

    public async Task<IReadOnlyList<NewsArticle>> FetchNewsAsync(IEnumerable<string> symbols, string correlationId, CancellationToken ct = default)
    {
        if (!IsEnabled) return Array.Empty<NewsArticle>();
        var dbSettings = await _db.SystemSettings.FirstOrDefaultAsync(ct);
        var dbKey = _protector != null ? _protector.Unprotect(dbSettings?.NewsApiKey) : dbSettings?.NewsApiKey;
        var apiKey = !string.IsNullOrWhiteSpace(dbKey) ? dbKey : _options.ApiKey;
        if (string.IsNullOrWhiteSpace(apiKey)) return Array.Empty<NewsArticle>();

        var symbolList = symbols.ToList();
        var query = string.Join(" OR ", symbolList.Take(5));
        var url = $"{_options.BaseUrl.TrimEnd('/')}/everything?q={Uri.EscapeDataString(query + " NSE India")}&language=en&sortBy=publishedAt&pageSize=10";

        var res = await _http.SendAsync(ProviderName, _options, () =>
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("X-Api-Key", apiKey);
            return req;
        }, cacheKey: "newsapi:latest", correlationId: correlationId, ct: ct);

        if (!res.Success) return Array.Empty<NewsArticle>();

        try
        {
            using var doc = JsonDocument.Parse(res.Body);
            if (!doc.RootElement.TryGetProperty("articles", out var arr)) return Array.Empty<NewsArticle>();
            var list = new List<NewsArticle>();
            foreach (var item in arr.EnumerateArray())
            {
                var title = NewsContentAnalyzer.CleanText(item.TryGetProperty("title", out var t) ? t.GetString() : null);
                if (string.IsNullOrWhiteSpace(title)) continue;
                var article = new NewsArticle
                {
                    Source = ProviderName,
                    Title = title,
                    Summary = NewsContentAnalyzer.CleanText(item.TryGetProperty("description", out var d) ? d.GetString() : null),
                    Url = item.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "",
                    PublishedAtUtc = item.TryGetProperty("publishedAt", out var p) && p.TryGetDateTime(out var dt)
                        ? dt.ToUniversalTime() : DateTime.UtcNow
                };
                list.Add(NewsContentAnalyzer.EnrichArticle(article, symbolList, _rssOptions, _portfolioOptions));
            }
            return list;
        }
        catch
        {
            return Array.Empty<NewsArticle>();
        }
    }
}

/// <summary>
/// Real GNews API integration using configured endpoint and API key.
/// </summary>
public sealed class GNewsProvider : INewsProvider
{
    private readonly IResilientHttpExecutor _http;
    private readonly ProviderEndpointOptions _options;
    private readonly RssNewsOptions _rssOptions;
    private readonly PortfolioOptions _portfolioOptions;
    private readonly IAtosDbContext _db;
    private readonly ISecretProtector? _protector;

    public GNewsProvider(
        IResilientHttpExecutor http,
        IOptions<ProvidersOptions> providers,
        IOptions<PortfolioOptions> portfolioOptions,
        IAtosDbContext db,
        ISecretProtector? protector = null)
    {
        _http = http;
        _options = providers.Value.GNews;
        _rssOptions = providers.Value.RssNews;
        _portfolioOptions = portfolioOptions.Value;
        _db = db;
        _protector = protector;
    }

    public string ProviderName => "GNews";
    public bool IsEnabled => _options.Enabled && !string.IsNullOrWhiteSpace(_options.BaseUrl);

    public async Task<IReadOnlyList<NewsArticle>> FetchNewsAsync(IEnumerable<string> symbols, string correlationId, CancellationToken ct = default)
    {
        if (!IsEnabled) return Array.Empty<NewsArticle>();
        var dbSettings = await _db.SystemSettings.FirstOrDefaultAsync(ct);
        var dbKey = _protector != null ? _protector.Unprotect(dbSettings?.GNewsApiKey) : dbSettings?.GNewsApiKey;
        var apiKey = !string.IsNullOrWhiteSpace(dbKey) ? dbKey : _options.ApiKey;
        if (string.IsNullOrWhiteSpace(apiKey)) return Array.Empty<NewsArticle>();

        var symbolList = symbols.ToList();
        var url = $"{_options.BaseUrl.TrimEnd('/')}/search?q={Uri.EscapeDataString("NSE Nifty Reliance TCS")}&lang=en&country=in&max=10&apikey={Uri.EscapeDataString(apiKey)}";

        var res = await _http.SendAsync(ProviderName, _options, () => new HttpRequestMessage(HttpMethod.Get, url),
            cacheKey: "gnews:latest", correlationId: correlationId, ct: ct);

        if (!res.Success) return Array.Empty<NewsArticle>();

        try
        {
            using var doc = JsonDocument.Parse(res.Body);
            if (!doc.RootElement.TryGetProperty("articles", out var arr)) return Array.Empty<NewsArticle>();
            var list = new List<NewsArticle>();
            foreach (var item in arr.EnumerateArray())
            {
                var title = NewsContentAnalyzer.CleanText(item.TryGetProperty("title", out var t) ? t.GetString() : null);
                if (string.IsNullOrWhiteSpace(title)) continue;
                var article = new NewsArticle
                {
                    Source = ProviderName,
                    Title = title,
                    Summary = NewsContentAnalyzer.CleanText(item.TryGetProperty("description", out var d) ? d.GetString() : null),
                    Url = item.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "",
                    PublishedAtUtc = item.TryGetProperty("publishedAt", out var p) && p.TryGetDateTime(out var dt)
                        ? dt.ToUniversalTime() : DateTime.UtcNow
                };
                list.Add(NewsContentAnalyzer.EnrichArticle(article, symbolList, _rssOptions, _portfolioOptions));
            }
            return list;
        }
        catch
        {
            return Array.Empty<NewsArticle>();
        }
    }
}
