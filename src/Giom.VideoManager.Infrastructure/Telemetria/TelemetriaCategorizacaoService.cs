using System.Diagnostics;
using Giom.VideoManager.Domain.Entities;
using Giom.VideoManager.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Giom.VideoManager.Infrastructure.Telemetria;

/// <summary>Decorator genérico — ver TelemetriaResumoService para a explicação do padrão.</summary>
public class TelemetriaCategorizacaoService(ICategorizacaoService inner, ITelemetriaService telemetria, ContextoTelemetria contextoTelemetria, ILogger<TelemetriaCategorizacaoService> logger) : ICategorizacaoService
{
    public async Task<IReadOnlyList<CategoriaTeologica>> ClassificarAsync(Video video, CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var meta = contextoTelemetria.IniciarEscopo();
        try
        {
            var resultado = await inner.ClassificarAsync(video, ct);
            await telemetria.RegistrarAsync(new RegistroTelemetria(
                Tipo: "categorizacao",
                EntidadeId: video.Id,
                TempoMs: stopwatch.ElapsedMilliseconds,
                Sucesso: true,
                Provedor: meta.Provedor,
                Modelo: meta.Modelo,
                TokensEntrada: meta.TokensEntrada,
                TokensSaida: meta.TokensSaida,
                CustoEstimadoUsd: meta.CustoEstimadoUsd,
                Detalhes: MontarDetalhes(meta, sucesso: true)
            ), ct);
            return resultado;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Erro ao classificar vídeo {VideoId}", video.Id);
            await telemetria.RegistrarAsync(new RegistroTelemetria(
                Tipo: "categorizacao",
                EntidadeId: video.Id,
                TempoMs: stopwatch.ElapsedMilliseconds,
                Sucesso: false,
                Provedor: meta.Provedor,
                Modelo: meta.Modelo,
                TokensEntrada: meta.TokensEntrada,
                TokensSaida: meta.TokensSaida,
                CustoEstimadoUsd: meta.CustoEstimadoUsd,
                Detalhes: MontarDetalhes(meta, sucesso: false)
            ), ct);
            throw;
        }
    }

    private static DetalhesTelemetriaCategorizacao MontarDetalhes(MetadadosTelemetria meta, bool sucesso) => new()
    {
        Vencedor = sucesso ? meta.Provedor : null,
        DetalhesProvedor = meta.Detalhes,
        Tentativas = meta.Tentativas.ToList()
    };
}
