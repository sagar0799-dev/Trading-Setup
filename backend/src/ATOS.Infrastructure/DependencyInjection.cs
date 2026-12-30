using ATOS.Application.Configuration;
using ATOS.Application.Interfaces;
using ATOS.Infrastructure.BackgroundServices;
using ATOS.Infrastructure.EventBus;
using ATOS.Infrastructure.Persistence;
using ATOS.Infrastructure.Providers;
using ATOS.Infrastructure.Resilience;
using ATOS.Infrastructure.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ATOS.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration, bool enableBackgroundLoop = true)
    {
        services.Configure<TradingDefaultsOptions>(configuration.GetSection(TradingDefaultsOptions.SectionName));
        services.Configure<ProvidersOptions>(configuration.GetSection(ProvidersOptions.SectionName));
        services.Configure<SecurityOptions>(configuration.GetSection(SecurityOptions.SectionName));

        var sqlConn = configuration.GetConnectionString("AzureSql") ?? configuration.GetConnectionString("SqlServer");
        var useAzureSql = !string.IsNullOrWhiteSpace(sqlConn)
            && (configuration.GetValue<bool>("UseAzureSql") || configuration.GetValue<bool>("UseSqlServer"));
        var pgConn = configuration.GetConnectionString("PostgreSQL");
        var usePostgres = !useAzureSql && !string.IsNullOrWhiteSpace(pgConn) && configuration.GetValue<bool>("UsePostgres");

        services.AddSingleton<ILiveRuntimeCache, InMemoryLiveRuntimeCache>();

        services.AddDbContext<AtosDbContext>(options =>
        {
            if (useAzureSql)
            {
                options.UseSqlServer(sqlConn, sql =>
                {
                    sql.CommandTimeout(45);
                    sql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(15), errorNumbersToAdd: null);
                });
            }
            else if (usePostgres)
            {
                options.UseNpgsql(pgConn);
            }
            else
            {
                options.UseSqlite(configuration.GetConnectionString("Sqlite") ?? "Data Source=atos_trading.db");
            }
        });

        services.AddHttpClient();
        var yahooCookies = new System.Net.CookieContainer();
        services.AddHttpClient("Yahoo Finance")
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                CookieContainer = yahooCookies,
                UseCookies = true,
                AllowAutoRedirect = true
            });
        services.AddHttpClient("YahooScreener")
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                CookieContainer = yahooCookies,
                UseCookies = true,
                AllowAutoRedirect = true
            });
        services.AddDataProtection()
            .SetApplicationName("ATOS-Trading-OS")
            .PersistKeysToDbContext<AtosDbContext>();
        services.AddSingleton<ISecretProtector, SecretProtector>();
        services.AddSingleton<IResilientHttpExecutor, ResilientHttpExecutor>();

        services.AddScoped<IAtosDbContext>(sp => sp.GetRequiredService<AtosDbContext>());
        services.AddScoped<IEventStreamPublisher, EventStreamPublisher>();
        services.AddScoped<IRiskManagementEngine, RiskManagementEngine>();

        // Real Market Data Providers (Open/Closed Principle: add new providers here without modifying MarketDataCollector)
        services.AddScoped<IMarketDataProvider, GrowwDataProvider>();
        services.AddScoped<IMarketDataProvider, YahooFinanceDataProvider>();
        services.AddScoped<IMarketMoverDiscoveryProvider, YahooFinanceDataProvider>();
        services.AddScoped<IMarketDataProvider, NseIndiaDataProvider>();
        services.AddScoped<IMarketDataProvider, TejHqDataProvider>();

        // Real News Providers (zero-key live RSS first, plus optional NewsAPI & GNews)
        services.AddScoped<INewsProvider, RssNewsProvider>();
        services.AddScoped<INewsProvider, NewsApiProvider>();
        services.AddScoped<INewsProvider, GNewsProvider>();

        services.AddSingleton<ShoonyaSessionStore>();
        services.AddSingleton<GrowwSessionStore>();
        services.AddScoped<ShoonyaClient>();
        services.AddScoped<GrowwBrokerClient>();
        services.AddScoped<IShoonyaClient, BrokerExecutionRouter>();
        services.AddScoped<IMarketDataCollector, MarketDataCollector>();
        services.AddScoped<IAiServiceClient, AiServiceClient>();
        services.AddScoped<IPortfolioEngine, PortfolioEngine>();
        services.AddScoped<IMarketIntelligenceEngine, MarketIntelligenceEngine>();
        services.AddScoped<DailyPaperScheduleService>();

        // Event-Driven Market Event Bus + Reactive Subscribers
        services.AddSingleton<InMemoryMarketEventBus>();
        services.AddSingleton<IMarketEventBus>(sp => sp.GetRequiredService<InMemoryMarketEventBus>());
        services.AddSingleton<ShoonyaWebSocketClient>();
        services.AddScoped<IMarketEventSubscriber, ReactivePositionMonitorSubscriber>();
        services.AddScoped<IMarketEventSubscriber, ReactiveOrderFlowVolumeSubscriber>();

        services.Configure<PortfolioOptions>(configuration.GetSection(PortfolioOptions.SectionName));
        services.Configure<PaperTradingOptions>(configuration.GetSection(PaperTradingOptions.SectionName));
        services.Configure<MonitoringOptions>(configuration.GetSection(MonitoringOptions.SectionName));
        services.Configure<MarketIntelligenceOptions>(configuration.GetSection(MarketIntelligenceOptions.SectionName));

        var redisConn = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redisConn))
        {
            services.AddStackExchangeRedisCache(opts => opts.Configuration = redisConn);
        }
        else
        {
            services.AddDistributedMemoryCache();
        }

        if (enableBackgroundLoop)
        {
            services.AddHostedService(sp => sp.GetRequiredService<InMemoryMarketEventBus>());
            services.AddHostedService<SupervisedServicesHost>();
        }

        return services;
    }
}
