using Giom.VideoManager.Infrastructure;
using Giom.VideoManager.Infrastructure.Observabilidade;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Giom.VideoManager.Infrastructure.Tests.Observabilidade;

public class ArquivoEtapaProvedorConfigServiceTests
{
    public ArquivoEtapaProvedorConfigServiceTests()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Prompts");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "categorizacao.md"), "prompt-cat");
        File.WriteAllText(Path.Combine(dir, "resumo.md"), "prompt-res");
    }

    [Fact]
    public async Task Categorizacao_SemFallbackChain_UsaGrokOpenAiClaudeKimi()
    {
        var servico = new ArquivoEtapaProvedorConfigService(new ConfigurationBuilder().Build(), new PromptLoader());

        var cadeia = await servico.ObterCadeiaAsync("UCteste", "categorizacao");

        Assert.Equal(["Grok", "OpenAI", "Claude", "Kimi"], cadeia.Select(c => c.Provedor).ToArray());
    }

    [Fact]
    public async Task Resumo_SemFallbackChain_MantemClaudeGrokOpenAi()
    {
        var servico = new ArquivoEtapaProvedorConfigService(new ConfigurationBuilder().Build(), new PromptLoader());

        var cadeia = await servico.ObterCadeiaAsync("UCteste", "resumo");

        Assert.Equal(["Claude", "Grok", "OpenAI"], cadeia.Select(c => c.Provedor).ToArray());
    }

    [Fact]
    public async Task Categorizacao_ComSecao_RespeitaAOrdemDoArquivo()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Categorizacao:FallbackChain:0"] = "Kimi",
            ["Categorizacao:FallbackChain:1"] = "Grok"
        }).Build();
        var servico = new ArquivoEtapaProvedorConfigService(config, new PromptLoader());

        var cadeia = await servico.ObterCadeiaAsync("UCteste", "categorizacao");

        Assert.Equal(["Kimi", "Grok"], cadeia.Select(c => c.Provedor).ToArray());
    }
}
