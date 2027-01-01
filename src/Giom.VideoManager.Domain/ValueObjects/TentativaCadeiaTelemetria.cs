namespace Giom.VideoManager.Domain.ValueObjects;

/// <summary>
/// Uma tentativa de um elo da cadeia, gravada em <c>interacao_log.detalhes</c> (jsonb já existente).
/// <see cref="Resultado"/> é <c>sucesso</c> ou o nome de <see cref="Enums.MotivoFallback"/>.
/// </summary>
public sealed record TentativaCadeiaTelemetria(
    string Provedor,
    string Resultado,
    string? Motivo = null,
    string? Modelo = null,
    int? TokensEntrada = null,
    int? TokensSaida = null,
    decimal? CustoEstimadoUsd = null);
