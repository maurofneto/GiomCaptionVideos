using Giom.VideoManager.Infrastructure;
using Giom.VideoManager.Infrastructure.Resiliencia;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;

namespace Giom.VideoManager.Infrastructure.Grok;

public static class ServiceCollectionExtensions
{
    private sealed class GrokHttpClientMarker;

    private static IServiceCollection AddGrokHttpClient(this IServiceCollection services, IConfiguration config)
    {
        if (services.Any(d => d.ServiceType == typeof(GrokHttpClientMarker)))
            return services;

        services.AddSingleton<GrokHttpClientMarker>();

        var padrao = new GrokCategorizacaoOptions();
        var secoes = new[] { "GrokCategorizacao", "GrokResumo", "GrokAgent" };
        services.AddHttpClient("grok", client =>
        {
            client.BaseAddress = ConfiguracaoHttpProvedor.BaseAddress(config, padrao.BaseUrl, secoes);
        }).AddStandardResilienceHandler(options => ConfiguracaoHttpProvedor.AplicarResiliencia(
            options, config,
            new TimeoutsHttpPadrao(padrao.AttemptTimeoutSeconds, padrao.TotalTimeoutSeconds, padrao.MaxRetryAttempts, padrao.SamplingDurationSeconds),
            aplicarPadrao: true, "Grok", secoes));

        return services;
    }

    /// <summary>Registra o tipo concreto (não a interface) — a Composition decide como este elo entra na cadeia de fallback (Feature #101).</summary>
    public static IServiceCollection AddGrokAgent(this IServiceCollection services, IConfiguration config)
    {
        services.AddPromptLoader();
        services.AddGrokHttpClient(config);
        services.AddContextoTelemetria();
        services.AddSessionContext();
        services.AddOptions<GrokAgentOptions>()
            .Bind(config.GetSection("GrokAgent"))
            .Validate(o => o.MaxTokens > 0, "GrokAgent:MaxTokens deve ser maior que zero (padrão 4096 — remova a chave pra usar o padrão).")
            .ValidateOnStart();
        services.AddSingleton<GrokAgentService>();
        return services;
    }

    public static IServiceCollection AddGrokSummary(this IServiceCollection services, IConfiguration config)
    {
        services.AddGrokHttpClient(config);
        services.AddContextoTelemetria();
        services.AddSessionContext();
        services.Configure<GrokResumoOptions>(config.GetSection("GrokResumo"));
        services.AddSingleton<GrokResumoService>();
        return services;
    }

    public static IServiceCollection AddGrokCategorizacao(this IServiceCollection services, IConfiguration config)
    {
        services.AddGrokHttpClient(config);
        services.AddContextoTelemetria();
        services.AddSessionContext();
        services.Configure<GrokCategorizacaoOptions>(config.GetSection("GrokCategorizacao"));
        services.AddSingleton<GrokCategorizacaoService>();
        return services;
    }
}
