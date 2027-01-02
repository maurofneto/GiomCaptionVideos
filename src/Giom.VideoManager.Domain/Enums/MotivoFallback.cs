namespace Giom.VideoManager.Domain.Enums;

/// <summary>
/// Por que um elo da cadeia de provedores de IA não entregou e o próximo pode ser tentado.
/// Falha de um elo do meio é transitória para a fila: não vira
/// <c>FalhaNaoTransitoriaException</c> (isso mandaria o item direto pra DLQ e pularia o resto).
/// </summary>
public enum MotivoFallback
{
    RateLimit,
    CreditoInsuficiente,
    Timeout,
    ServerError,
    RespostaInvalida,
    Autenticacao,
    Outro,
    CircuitAberto
}
