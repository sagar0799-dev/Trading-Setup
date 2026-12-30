using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Infrastructure.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace ATOS.Tests;

public class RssNewsProviderTests
{
    private sealed class StubHttpExecutor : IResilientHttpExecutor
    {
        private readonly Dictionary<string, string> _responses;

        public StubHttpExecutor(Dictionary<string, string> responses) => _responses = responses;

        public Task<ResilientHttpResult> SendAsync(
            string providerName,
            ProviderEndpointOptions options,
            Func<HttpRequestMessage> requestFactory,
            string? cacheKey = null,
            string? correlationId = null,
            CancellationToken ct = default)
        {
            using var req = requestFactory();
            var uri = req.RequestUri?.ToString() ?? string.Empty;
            if (_responses.TryGetValue(uri, out var body))
            {
                return Task.FromResult(new ResilientHttpResult(true, 200, body, false, 12.5, null, correlationId ?? "test"));
            }
            return Task.FromResult(new ResilientHttpResult(false, 404, string.Empty, false, 5.0, "Not mocked", correlationId ?? "test"));
        }
    }

    private static RssNewsOptions CreateTestOptions(params string[] feedUrls) => new()
    {
        Enabled = true,
        BaseUrl = "https://economictimes.indiatimes.com",
        MaxArticleAgeHours = 36,
        MaxArticlesPerFeed = 20,
        MaxTotalArticles = 25,
        IncludeGoogleNewsSymbolQuery = false,
        FeedUrls = feedUrls,
        SymbolAliases = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["RELIANCE"] = new[] { "reliance", "ril" },
            ["SBIN"] = new[] { "sbi", "state bank of india" },
            ["LT"] = new[] { "larsen & toubro", "l&t" }
        },
        PositiveKeywords = new[] { "jump", "jumps", "surge", "order win", "profit", "bullish", "upgrade" },
        NegativeKeywords = new[] { "fall", "falls", "drop", "slump", "penalty", "fine", "probe", "loss" }
    };

    private static PortfolioOptions CreatePortfolioOptions() => new()
    {
        SymbolSectors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["RELIANCE"] = "Energy",
            ["SBIN"] = "Banking",
            ["LT"] = "Infrastructure",
            ["BEL"] = "Defence"
        }
    };

    [Fact]
    public async Task FetchNewsAsync_RejectsStaleAndUndatedItems_ParsesLatestIstAndEnrichesSymbolSentiment()
    {
        var nowIst = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromMinutes(330));
        var freshPub = nowIst.AddMinutes(-25).ToString("ddd, dd MMM yyyy HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture).Replace(":", "");
        // Turn +0530 back into standard RSS format "+0530"
        freshPub = nowIst.AddMinutes(-25).ToString("ddd, dd MMM yyyy HH:mm:ss ", System.Globalization.CultureInfo.InvariantCulture) + "+0530";
        var olderFreshPub = nowIst.AddHours(-2).ToString("ddd, dd MMM yyyy HH:mm:ss ", System.Globalization.CultureInfo.InvariantCulture) + "+0530";
        var stalePub = "Tue, 23 Apr 2024 15:46:31 +0530";

        var etFeed = "https://economictimes.indiatimes.com/markets/stocks/rssfeeds/2146842.cms";
        var googleFeed = "https://news.google.com/rss/search?q=NSE&hl=en-IN&gl=IN&ceid=IN:en";

        var etXml = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <rss version="2.0">
              <channel>
                <item>
                  <title><![CDATA[Reliance shares jump 4% on strong profit &amp; refinery margin surge]]></title>
                  <link>https://economictimes.indiatimes.com/markets/reliance-1</link>
                  <description><![CDATA[<p>Analysts issue <b>upgrade</b> after quarterly results.</p>]]></description>
                  <pubDate>{freshPub}</pubDate>
                </item>
                <item>
                  <title>Stale 2024 headline must be dropped</title>
                  <link>https://economictimes.indiatimes.com/old</link>
                  <description>Old article</description>
                  <pubDate>{stalePub}</pubDate>
                </item>
                <item>
                  <title>Undated headline must be dropped</title>
                  <link>https://economictimes.indiatimes.com/nodate</link>
                  <description>No pubDate</description>
                </item>
                <item>
                  <title>The result stays below prior forecast without penalty</title>
                  <link>https://economictimes.indiatimes.com/generic</link>
                  <description>No ticker matched by English words result or below.</description>
                  <pubDate>{olderFreshPub}</pubDate>
                </item>
              </channel>
            </rss>
            """;

        var googleXml = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <rss version="2.0">
              <channel>
                <item>
                  <title>SBI faces RBI penalty fine warning; shares fall 3% - LiveMint</title>
                  <link>https://news.google.com/articles/sbi-1</link>
                  <description>Regulatory fine pressure weighs on banking stock.</description>
                  <pubDate>{nowIst.AddMinutes(-10).ToUniversalTime():R}</pubDate>
                  <source url="https://www.livemint.com">LiveMint</source>
                </item>
                <item>
                  <title>SBI Share Price - Live NSE: SBIN Stock Price &amp; Chart - Upstox</title>
                  <link>https://news.google.com/articles/seo</link>
                  <description>Boilerplate page</description>
                  <pubDate>{nowIst.AddMinutes(-5).ToUniversalTime():R}</pubDate>
                </item>
              </channel>
            </rss>
            """;

        var provider = new RssNewsProvider(
            new StubHttpExecutor(new Dictionary<string, string>
            {
                [etFeed] = etXml,
                [googleFeed] = googleXml
            }),
            Options.Create(new ProvidersOptions { RssNews = CreateTestOptions(etFeed, googleFeed) }),
            Options.Create(CreatePortfolioOptions()),
            NullLogger<RssNewsProvider>.Instance);

        var articles = await provider.FetchNewsAsync(new[] { "RELIANCE", "SBIN", "LT", "BEL" }, "corr-rss-1");

        Assert.Equal(3, articles.Count);

        // Ordered newest first: SBI warning (-10m) -> Reliance jump (-25m) -> generic (-2h)
        var sbi = articles[0];
        Assert.Equal("SBIN", sbi.Symbol);
        Assert.Equal("Banking", sbi.Sector);
        Assert.Equal("Negative", sbi.Sentiment);
        Assert.True(sbi.SentimentScore < 0m);
        Assert.Equal("RSS (LiveMint)", sbi.Source);
        Assert.DoesNotContain("- LiveMint", sbi.Title);

        var ril = articles[1];
        Assert.Equal("RELIANCE", ril.Symbol);
        Assert.Equal("Energy", ril.Sector);
        Assert.Equal("Positive", ril.Sentiment);
        Assert.True(ril.SentimentScore >= 0.5m);
        Assert.Equal("RSS (Economic Times)", ril.Source);
        Assert.DoesNotContain("<p>", ril.Summary);

        // Ensure English words "result" and "below" do NOT falsely match "LT" or "BEL"
        var generic = articles[2];
        Assert.Null(generic.Symbol);
    }

    [Fact]
    public void TryParseFeedTimestamp_HandlesIstAndOffsetFormats()
    {
        Assert.True(RssNewsProvider.TryParseFeedTimestamp("Wed, 30 Dec 2026 11:19:43 +0530", out var dt1));
        Assert.Equal(new DateTime(2026, 12, 30, 5, 49, 43, DateTimeKind.Utc), dt1);

        Assert.True(RssNewsProvider.TryParseFeedTimestamp("Wed, 30 Dec 2026 10:30:00 IST", out var dt2));
        Assert.Equal(new DateTime(2026, 12, 30, 5, 0, 0, DateTimeKind.Utc), dt2);

        Assert.False(RssNewsProvider.TryParseFeedTimestamp("", out _));
    }
}
