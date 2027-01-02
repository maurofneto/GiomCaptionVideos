using Giom.VideoManager.Domain.ValueObjects;

namespace Giom.VideoManager.Infrastructure.Telemetria;

/// <summary>
/// Corpo de <c>interacao_log.detalhes</c> da categorização. O vencedor também fica nas colunas
/// do registro; aqui vai o histórico de cada elo (provedor, motivo, tokens/custo quando o
/// adapter chegou a registrar).
/// </summary>
public sealed class DetalhesTelemetriaCategorizacao
{
    public string? Vencedor { get; init; }

    public object? DetalhesProvedor { get; init; }

    public IReadOnlyList<TentativaCadeiaTelemetria> Tentativas { get; init; } = [];
}
