namespace Giom.VideoManager.Infrastructure.Observabilidade;

/// <summary>
/// Ordem usada só no modo <c>EtapaProvedorConfig:Provider=Arquivo</c>, quando a seção
/// <c>FallbackChain</c> não está no appsettings. O modo Repository (prod/dev real) ignora isto
/// e lê <c>etapa_provedor_config</c>. Categorização segue a ordem autorizada
/// Grok → OpenAI → Claude → Kimi; resumo mantém o default anterior.
/// </summary>
public static class CadeiaArquivoPadrao
{
    public static readonly string[] Categorizacao = ["Grok", "OpenAI", "Claude", "Kimi"];

    public static readonly string[] Resumo = ["Claude", "Grok", "OpenAI"];
}
