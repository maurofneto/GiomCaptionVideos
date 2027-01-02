using System.Net;
using System.Security.Authentication;
using Giom.VideoManager.Domain.Enums;
using Giom.VideoManager.Domain.Exceptions;

namespace Giom.VideoManager.Infrastructure.Resiliencia;

/// <summary>
/// Classifica a exceção de um elo (status HTTP + corpo conhecido, ou exceção de domínio já
/// mapeada pelo adapter) num <see cref="MotivoFallback"/>. Caminha a cadeia de
/// <see cref="Exception.InnerException"/> porque decorator e SDK embrulham a causa.
/// <see cref="FalhaNaoTransitoriaException"/> de um elo não encerra a cadeia — vira
/// <see cref="MotivoFallback.Outro"/> e o próximo elo ainda roda.
/// </summary>
public static class ClassificadorMotivoFallback
{
    public static MotivoFallback Classificar(Exception ex)
    {
        for (var atual = ex; atual is not null; atual = atual.InnerException)
        {
            if (atual is FalhaNaoTransitoriaException)
                return MotivoFallback.Outro;

            var motivo = ClassificarUma(atual);
            if (motivo is not null)
                return motivo.Value;
        }

        return MotivoFallback.Outro;
    }

    private static MotivoFallback? ClassificarUma(Exception ex)
    {
        if (ex is RateLimitExcedidoException)
            return MotivoFallback.RateLimit;

        if (ex is NenhumResultadoEncontradoException)
            return MotivoFallback.RespostaInvalida;

        if (ex is AuthenticationException)
            return MotivoFallback.Autenticacao;

        if (ex is TimeoutException || ex is TaskCanceledException)
            return MotivoFallback.Timeout;

        var nome = ex.GetType().Name;
        if (nome is "TimeoutRejectedException")
            return MotivoFallback.Timeout;

        if (nome is "BrokenCircuitException")
            return MotivoFallback.ServerError;

        if (nome is "JsonException" or "JsonReaderException" or "JsonSerializationException")
            return MotivoFallback.RespostaInvalida;

        if (ex is HttpRequestException http)
        {
            var status = http.StatusCode;
            if (status == HttpStatusCode.TooManyRequests)
                return MotivoFallback.RateLimit;

            if (status == HttpStatusCode.PaymentRequired)
                return MotivoFallback.CreditoInsuficiente;

            if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return MotivoFallback.Autenticacao;

            if (status == HttpStatusCode.RequestTimeout)
                return MotivoFallback.Timeout;

            if (status is { } codigo && (int)codigo >= 500)
                return MotivoFallback.ServerError;

            if ((status is null or HttpStatusCode.BadRequest or HttpStatusCode.PaymentRequired) && IndicaCredito(http.Message))
                return MotivoFallback.CreditoInsuficiente;
        }

        if (IndicaCredito(ex.Message))
            return MotivoFallback.CreditoInsuficiente;

        return null;
    }

    /// <summary>
    /// Frases estáveis de "sem crédito" (Anthropic <c>credit balance is too low</c>, OpenAI
    /// <c>insufficient_quota</c>, HTTP 402). 400 genérico não entra aqui.
    /// </summary>
    internal static bool IndicaCredito(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return false;

        var t = texto.ToLowerInvariant();
        return t.Contains("credit balance")
            || t.Contains("insufficient_quota")
            || t.Contains("insufficient quota")
            || t.Contains("insufficient credit")
            || t.Contains("out of credits")
            || t.Contains("purchase credits")
            || t.Contains("payment required")
            || t.Contains("exceeded your current quota")
            || t.Contains("billing_hard_limit")
            || t.Contains("credit_balance_too_low");
    }
}
