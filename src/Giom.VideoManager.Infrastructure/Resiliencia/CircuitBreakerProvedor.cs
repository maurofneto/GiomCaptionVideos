using System.Collections.Concurrent;
using Giom.VideoManager.Domain.Enums;
using Microsoft.Extensions.Options;

namespace Giom.VideoManager.Infrastructure.Resiliencia;

public sealed class CircuitBreakerProvedorOptions
{
    /// <summary>Quanto um provedor sem crédito ou em 429 crônico fica fora da cadeia, no mesmo processo.</summary>
    public int DuracaoMinutos { get; init; } = 30;

    /// <summary>
    /// 429 que já escapou do retry curto do Polly (o elo esgotou as tentativas) conta aqui.
    /// 1 = o primeiro 429 que chega na cadeia abre o circuito.
    /// </summary>
    public int LimiteRateLimitConsecutivo { get; init; } = 1;

    public bool AbrirEmCreditoInsuficiente { get; init; } = true;

    public bool AbrirEmRateLimit { get; init; } = true;
}

public interface ICircuitBreakerProvedor
{
    bool EstaAberto(string provedor);

    TimeSpan? TempoRestante(string provedor);

    void RegistrarSucesso(string provedor);

    void RegistrarFalha(string provedor, MotivoFallback motivo);
}

/// <summary>
/// Circuit breaker em memória, por nome de provedor, no processo do worker (a task drena e sai).
/// Crédito esgotado abre na hora. 429 abre depois de N falhas consecutivas que já passaram do
/// retry do Polly. 5xx, timeout e resposta inválida não abrem — o próximo vídeo tenta de novo.
/// </summary>
public sealed class CircuitBreakerProvedor(IOptions<CircuitBreakerProvedorOptions> options, TimeProvider time) : ICircuitBreakerProvedor
{
    private readonly CircuitBreakerProvedorOptions _options = options.Value;
    private readonly ConcurrentDictionary<string, Estado> _estados = new(StringComparer.OrdinalIgnoreCase);

    public bool EstaAberto(string provedor)
    {
        var estado = _estados.GetOrAdd(provedor, _ => new Estado());
        lock (estado.Trava)
        {
            if (estado.AbertoAte is not { } ate) return false;
            if (time.GetUtcNow() >= ate)
            {
                estado.AbertoAte = null;
                estado.RateLimitsConsecutivos = 0;
                return false;
            }

            return true;
        }
    }

    public TimeSpan? TempoRestante(string provedor)
    {
        if (!_estados.TryGetValue(provedor, out var estado)) return null;

        lock (estado.Trava)
        {
            if (estado.AbertoAte is not { } ate) return null;
            var restante = ate - time.GetUtcNow();
            return restante > TimeSpan.Zero ? restante : null;
        }
    }

    public void RegistrarSucesso(string provedor)
    {
        var estado = _estados.GetOrAdd(provedor, _ => new Estado());
        lock (estado.Trava)
        {
            estado.RateLimitsConsecutivos = 0;
            estado.AbertoAte = null;
        }
    }

    public void RegistrarFalha(string provedor, MotivoFallback motivo)
    {
        var estado = _estados.GetOrAdd(provedor, _ => new Estado());
        lock (estado.Trava)
        {
            if (motivo == MotivoFallback.CreditoInsuficiente && _options.AbrirEmCreditoInsuficiente)
            {
                Abrir(estado);
                return;
            }

            if (motivo == MotivoFallback.RateLimit && _options.AbrirEmRateLimit)
            {
                estado.RateLimitsConsecutivos++;
                var limite = Math.Max(1, _options.LimiteRateLimitConsecutivo);
                if (estado.RateLimitsConsecutivos >= limite)
                    Abrir(estado);
            }
        }
    }

    private void Abrir(Estado estado)
    {
        var minutos = Math.Max(0, _options.DuracaoMinutos);
        estado.AbertoAte = time.GetUtcNow().AddMinutes(minutos);
    }

    private sealed class Estado
    {
        public readonly object Trava = new();
        public int RateLimitsConsecutivos;
        public DateTimeOffset? AbertoAte;
    }
}
