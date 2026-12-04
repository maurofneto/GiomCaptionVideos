using Giom.VideoManager.Infrastructure;
using Giom.VideoManager.Infrastructure.Resiliencia;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;

namespace Giom.VideoManager.Infrastructure.Kimi;

public static class ServiceCollectionExtensions
{
    private sealed class KimiHttpClientMarker;

    private static IServiceCollection AddKimiHttpClient(this IServiceCollection services, IConfiguration config)
    {
        if (services.Any(d => d.ServiceType == typeof(KimiHttpClientMarker)))
            return services;

        services.AddSingleton<KimiHttpClientMarker>();

        // "Thinking" sempre ligado — o default da options (90s por tentativa, 5min total) cobre
        // a latência de primeiro token. Kimi não passa pelo Helicone.
        var padrao = new KimiCategorizacaoOptions();
        var secoes = new[] { "KimiCategorizacao", "KimiResumo", "KimiAgent" };
        services.AddHttpClient("kimi", client =>
        {
            client.BaseAddress = ConfiguracaoHttpProvedor.BaseAddress(config, padrao.BaseUrl, secoes);
        }).AddStandardResilienceHandler(options => ConfiguracaoHttpProvedor.AplicarResiliencia(
            options, config,
            new TimeoutsHttpPadrao(padrao.AttemptTimeoutSeconds, padrao.TotalTimeoutSeconds, padrao.MaxRetryAttempts, padrao.SamplingDurationSeconds),
            aplicarPadrao: true, "Kimi", secoes));

        return services;
    }

    /// <summary>Registra o tipo concreto (não a interface) — a Composition decide como este elo entra na cadeia de fallback (US #124).</summary>
    public static IServiceCollection AddKimiSummary(this IServiceCollection services, IConfiguration config)
    {
        services.AddKimiHttpClient(config);
        services.AddContextoTelemetria();
        services.AddSessionContext();
        services.Configure<KimiResumoOptions>(config.GetSection("KimiResumo"));
        services.AddSingleton<KimiResumoService>();
        return services;
    }

    public static IServiceCollection AddKimiCategorizacao(this IServiceCollection services, IConfiguration config)
    {
        services.AddKimiHttpClient(config);
        services.AddContextoTelemetria();
        services.AddSessionContext();
        services.Configure<KimiCategorizacaoOptions>(config.GetSection("KimiCategorizacao"));
        services.AddSingleton<KimiCategorizacaoService>();
        return services;
    }

    /// <summary>US #126 — mesmo mecanismo de AddKimiSummary/AddKimiCategorizacao.</summary>
    public static IServiceCollection AddKimiAgent(this IServiceCollection services, IConfiguration config)
    {
        services.AddPromptLoader();
        services.AddKimiHttpClient(config);
        services.AddContextoTelemetria();
        services.AddSessionContext();
        services.AddOptions<KimiAgentOptions>()
            .Bind(config.GetSection("KimiAgent"))
            .Validate(o => o.MaxTokens > 0, "KimiAgent:MaxTokens deve ser maior que zero (padrão 4096 — remova a chave pra usar o padrão).")
            .ValidateOnStart();
        services.AddSingleton<KimiAgentService>();
        return services;
    }
}
