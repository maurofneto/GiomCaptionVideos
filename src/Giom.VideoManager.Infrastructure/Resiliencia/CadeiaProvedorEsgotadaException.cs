namespace Giom.VideoManager.Infrastructure.Resiliencia;

/// <summary>
/// Nenhum elo da cadeia entregou. Não é <c>FalhaNaoTransitoriaException</c>: a mensagem continua
/// na fila (retry e, no fim, DLQ) em vez de ser apagada ou movida na primeira tentativa.
/// A <see cref="Exception.InnerException"/> preserva a falha do último elo que rodou, para o
/// consumer de fila ainda distinguir rate limit de falha transitória curta — desde que essa
/// falha não seja não-transitória (aí o inner é omitido de propósito).
/// </summary>
public sealed class CadeiaProvedorEsgotadaException : Exception
{
    public CadeiaProvedorEsgotadaException(string etapa, string? entidadeId, string resumo, Exception? inner = null)
        : base(Montar(etapa, entidadeId, resumo), inner)
    {
        Etapa = etapa;
        Resumo = resumo;
    }

    public string Etapa { get; }

    public string Resumo { get; }

    private static string Montar(string etapa, string? entidadeId, string resumo)
    {
        var quem = string.IsNullOrWhiteSpace(entidadeId) ? "" : $" para {entidadeId}";
        return $"Cadeia de {etapa} esgotada{quem}: {resumo} — mensagem volta pra fila/DLQ sem ser confirmada";
    }
}
