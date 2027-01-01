using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Http.Resilience;

namespace Giom.VideoManager.Infrastructure.Resiliencia;

/// <summary>
/// Timeouts e base URL do HttpClient de um provedor de IA. O host/timeout padrão mora no
/// default da classe de options (config), não como literal solto no registro do DI.
/// <c>AddStandardResilienceHandler</c> zera <c>HttpClient.Timeout</c> (<c>InfiniteTimeSpan</c>):
/// o tempo que vale é <c>AttemptTimeout</c>/<c>TotalRequestTimeout</c> da pipeline.
/// </summary>
public static class ConfiguracaoHttpProvedor
{
    public static Uri BaseAddress(IConfiguration config, string urlPadrao, params string[] secoes)
    {
        var url = (PrimeiroTexto(config, "BaseUrl", secoes) ?? urlPadrao).Trim();
        if (!url.EndsWith('/')) url += "/";
        return new Uri(url, UriKind.Absolute);
    }

    /// <summary>Anthropic.SDK monta a URL com <c>ApiUrlFormat</c> (<c>{0}/{1}</c>), não com <c>BaseAddress</c>.</summary>
    public static string FormatoApiAnthropic(string baseUrl) => baseUrl.Trim().TrimEnd('/') + "/{0}/{1}";

    public static void AplicarResiliencia(
        HttpStandardResilienceOptions options,
        IConfiguration config,
        TimeoutsHttpPadrao padrao,
        bool aplicarPadrao,
        string provedor,
        params string[] secoes)
    {
        var attempt = PrimeiroInteiro(config, "AttemptTimeoutSeconds", secoes);
        var totalExplicito = PrimeiroInteiro(config, "TotalTimeoutSeconds", secoes)
            ?? PrimeiroInteiro(config, "TimeoutSeconds", secoes);
        var retries = PrimeiroInteiro(config, "MaxRetryAttempts", secoes);

        if (aplicarPadrao || attempt.HasValue || totalExplicito.HasValue)
        {
            var attemptSeconds = attempt ?? padrao.AttemptTimeoutSeconds;
            var totalSeconds = Math.Max(totalExplicito ?? padrao.TotalTimeoutSeconds, attemptSeconds + 1);
            options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(attemptSeconds);
            options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(totalSeconds);
            var sampling = Math.Max(padrao.SamplingDurationSeconds, attemptSeconds * 2 + 10);
            options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(sampling);
        }

        if (retries.HasValue)
            options.Retry.MaxRetryAttempts = retries.Value;
        else if (aplicarPadrao)
            options.Retry.MaxRetryAttempts = padrao.MaxRetryAttempts;

        options.RegistrarEventoDeRetryNoSpan(provedor);
    }

    private static string? PrimeiroTexto(IConfiguration config, string chave, string[] secoes)
    {
        foreach (var secao in secoes)
        {
            var valor = config[$"{secao}:{chave}"];
            if (!string.IsNullOrWhiteSpace(valor)) return valor;
        }

        return null;
    }

    private static int? PrimeiroInteiro(IConfiguration config, string chave, string[] secoes)
    {
        foreach (var secao in secoes)
        {
            var raw = config[$"{secao}:{chave}"];
            if (int.TryParse(raw, out var valor) && valor > 0) return valor;
        }

        return null;
    }
}

public readonly record struct TimeoutsHttpPadrao(
    int AttemptTimeoutSeconds,
    int TotalTimeoutSeconds,
    int MaxRetryAttempts,
    int SamplingDurationSeconds);
