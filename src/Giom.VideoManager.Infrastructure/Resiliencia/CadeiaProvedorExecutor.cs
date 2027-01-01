using Giom.VideoManager.Domain.Enums;
using Giom.VideoManager.Domain.Exceptions;
using Giom.VideoManager.Domain.Interfaces;
using Giom.VideoManager.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace Giom.VideoManager.Infrastructure.Resiliencia;

/// <summary>
/// Executa a cadeia de um provedor de IA com motivo de fallback, circuit breaker por provedor
/// e histórico de tentativas no <see cref="MetadadosTelemetria"/> do escopo atual.
///
/// Zero categorias válidas já chega como <see cref="NenhumResultadoEncontradoException"/>
/// (<see cref="MotivoFallback.RespostaInvalida"/>) e cai no próximo elo. Lista parcial — alguns
/// itens inválidos e outros válidos — continua sucesso: o adapter descarta só o item ilegível
/// (Bug #134). Não há regra de "qualquer item inválido descarta o resultado".
/// </summary>
public sealed class CadeiaProvedorExecutor(
    ICircuitBreakerProvedor circuitBreaker,
    IContextoTelemetria contextoTelemetria)
{
    public async Task<T> ExecutarAsync<T>(
        string etapa,
        string? entidadeId,
        IReadOnlyList<(string Nome, Func<CancellationToken, Task<T>> Executar)> elos,
        ILogger logger,
        CancellationToken ct)
    {
        if (elos.Count == 0) throw new ArgumentException("Cadeia de fallback vazia", nameof(elos));

        var meta = contextoTelemetria.IniciarEscopo(reaproveitarEscopoExistente: true);
        Exception? ultima = null;
        var algumRodou = false;

        foreach (var (nome, executar) in elos)
        {
            if (circuitBreaker.EstaAberto(nome))
            {
                var restante = circuitBreaker.TempoRestante(nome);
                meta.Tentativas.Add(new TentativaCadeiaTelemetria(nome, MotivoFallback.CircuitAberto.ToString(), Motivo: "circuito aberto"));
                logger.LogWarning(
                    "Provedor {Provider} com circuito aberto na etapa {Etapa} — pulando ({MinutosRestantes:F0} min restantes)",
                    nome, etapa, restante?.TotalMinutes ?? 0);
                continue;
            }

            LimparChamadaAtual(meta);
            algumRodou = true;

            try
            {
                var resultado = await executar(ct);
                meta.Tentativas.Add(TentativaSucesso(nome, meta));
                circuitBreaker.RegistrarSucesso(nome);
                return resultado;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var motivo = ClassificadorMotivoFallback.Classificar(ex);
                circuitBreaker.RegistrarFalha(nome, motivo);
                meta.Tentativas.Add(TentativaFalha(nome, meta, motivo, ex));
                ultima = ex;
                logger.LogError(ex,
                    "Fallback acionado: {Etapa} — provedor {Provider} falhou por {Motivo}, repassando pro próximo elo da cadeia",
                    etapa, nome, motivo);
            }
        }

        var resumo = Resumo(meta.Tentativas);
        logger.LogError(
            "Cadeia de {Etapa} esgotada para {EntidadeId}: {Resumo} — mensagem volta pra fila/DLQ sem ser confirmada",
            etapa, entidadeId, resumo);

        throw new CadeiaProvedorEsgotadaException(etapa, entidadeId, resumo, InnerParaFila(etapa, ultima, algumRodou, elos.Select(e => e.Nome)));
    }

    private Exception? InnerParaFila(string etapa, Exception? ultima, bool algumRodou, IEnumerable<string> nomes)
    {
        if (!algumRodou)
        {
            var espera = nomes
                .Select(circuitBreaker.TempoRestante)
                .Where(t => t is { } r && r > TimeSpan.Zero)
                .Select(t => t!.Value)
                .DefaultIfEmpty(TimeSpan.FromSeconds(1))
                .Max();
            return new RateLimitExcedidoException(etapa, espera < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : espera);
        }

        if (ultima is null || ContemFalhaNaoTransitoria(ultima))
            return null;

        return ultima;
    }

    private static bool ContemFalhaNaoTransitoria(Exception ex)
    {
        for (var atual = ex; atual is not null; atual = atual.InnerException)
        {
            if (atual is FalhaNaoTransitoriaException) return true;
        }

        return false;
    }

    private static void LimparChamadaAtual(MetadadosTelemetria meta)
    {
        meta.Provedor = null;
        meta.Modelo = null;
        meta.TokensEntrada = null;
        meta.TokensSaida = null;
        meta.CustoEstimadoUsd = null;
        meta.Detalhes = null;
        meta.RequestIdExterno = null;
    }

    private static TentativaCadeiaTelemetria TentativaSucesso(string nome, MetadadosTelemetria meta) =>
        new(nome, "sucesso", Modelo: meta.Modelo, TokensEntrada: meta.TokensEntrada, TokensSaida: meta.TokensSaida, CustoEstimadoUsd: meta.CustoEstimadoUsd);

    private static TentativaCadeiaTelemetria TentativaFalha(string nome, MetadadosTelemetria meta, MotivoFallback motivo, Exception ex) =>
        new(nome, motivo.ToString(), Motivo: Resumir(ex.Message), Modelo: meta.Modelo, TokensEntrada: meta.TokensEntrada, TokensSaida: meta.TokensSaida, CustoEstimadoUsd: meta.CustoEstimadoUsd);

    private static string Resumo(IReadOnlyList<TentativaCadeiaTelemetria> tentativas) =>
        string.Join(" → ", tentativas.Select(t => $"{t.Provedor} {t.Resultado}"));

    private static string Resumir(string mensagem) =>
        mensagem.Length <= 300 ? mensagem : mensagem[..300];
}
