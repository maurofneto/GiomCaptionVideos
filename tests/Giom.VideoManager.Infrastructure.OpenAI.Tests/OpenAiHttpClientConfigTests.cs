using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Giom.VideoManager.Infrastructure.OpenAI.Tests;

public class OpenAiHttpClientConfigTests
{
    [Fact]
    public void BaseAddress_VemDaSecaoOpenAiCategorizacao_NaoDeUmHostFixoNoRegistro()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenAiCategorizacao:BaseUrl"] = "https://example.test/openai/",
            ["OpenAiCategorizacao:ApiKey"] = "test"
        }).Build();

        var services = new ServiceCollection();
        services.AddOpenAiCategorizacao(config);
        using var sp = services.BuildServiceProvider();
        var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("openai");

        Assert.Equal("https://example.test/openai/", client.BaseAddress!.AbsoluteUri);
    }

    [Fact]
    public void BaseAddress_SemConfig_UsaODefaultDaOptions()
    {
        var config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddOpenAiCategorizacao(config);
        using var sp = services.BuildServiceProvider();
        var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("openai");

        Assert.Equal(new OpenAiCategorizacaoOptions().BaseUrl, client.BaseAddress!.AbsoluteUri);
    }
}
