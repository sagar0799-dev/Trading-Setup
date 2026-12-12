using System.Text.Json;
using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ATOS.Infrastructure.Providers;

/// <summary>
/// Real NewsAPI integration using configured endpoint and API key (appsettings / env / DB settings).
/// </summary>
public sealed class NewsApiProvider : INewsProvider
{
    private readonly IResilientHttpExecutor _http;
    private readonly ProviderEndpointOptions _options;
    private readonly IAtosDbContext _db;
    private readonly ISecretProtector? _protector;

    public NewsApiProvider(IResilientHttpExecutor http, IOptions<ProvidersOptions> providers, IAtosDbContext db, ISecretProtector? protector = null)
    {
        _http = http;
        _options = providers.Value.NewsApi;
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

        var query = string.Join(" OR ", symbols.Take(5));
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
                var title = item.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(title)) continue;
                list.Add(new NewsArticle
                {
                    Source = ProviderName,
                    Title = title,
                    Summary = item.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "",
                    Url = item.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "",
                    PublishedAtUtc = item.TryGetProperty("publishedAt", out var p) && p.TryGetDateTime(out var dt)
                        ? dt.ToUniversalTime() : DateTime.UtcNow
                });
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
    private readonly IAtosDbContext _db;
    private readonly ISecretProtector? _protector;

    public GNewsProvider(IResilientHttpExecutor http, IOptions<ProvidersOptions> providers, IAtosDbContext db, ISecretProtector? protector = null)
    {
        _http = http;
        _options = providers.Value.GNews;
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
                var title = item.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(title)) continue;
                list.Add(new NewsArticle
                {
                    Source = ProviderName,
                    Title = title,
                    Summary = item.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "",
                    Url = item.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "",
                    PublishedAtUtc = item.TryGetProperty("publishedAt", out var p) && p.TryGetDateTime(out var dt)
                        ? dt.ToUniversalTime() : DateTime.UtcNow
                });
            }
            return list;
        }
        catch
        {
            return Array.Empty<NewsArticle>();
        }
    }
}
