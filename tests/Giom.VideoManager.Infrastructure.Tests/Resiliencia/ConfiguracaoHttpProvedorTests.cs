using Giom.VideoManager.Infrastructure.Resiliencia;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Http.Resilience;
using Xunit;

namespace Giom.VideoManager.Infrastructure.Tests.Resiliencia;

public class ConfiguracaoHttpProvedorTests
{
    [Fact]
    public void BaseAddress_UsaASecaoQuandoExiste_EGaranteBarraFinal()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenAiCategorizacao:BaseUrl"] = "https://example.test/v1"
        }).Build();

        var uri = ConfiguracaoHttpProvedor.BaseAddress(config, "https://api.openai.com/", "OpenAiCategorizacao", "OpenAiResumo");

        Assert.Equal("https://example.test/v1/", uri.AbsoluteUri);
    }

    [Fact]
    public void BaseAddress_SemSecao_UsaOPadraoDaOptions()
    {
        var config = new ConfigurationBuilder().Build();

        var uri = ConfiguracaoHttpProvedor.BaseAddress(config, "https://api.x.ai", "GrokCategorizacao");

        Assert.Equal("https://api.x.ai/", uri.AbsoluteUri);
    }

    [Fact]
    public void FormatoApiAnthropic_EncostaNoHostConfigurado() =>
        Assert.Equal("https://api.anthropic.com/{0}/{1}", ConfiguracaoHttpProvedor.FormatoApiAnthropic("https://api.anthropic.com/"));

    [Fact]
    public void AplicarResiliencia_SemChaveESemPadrao_NaoMexeNoTimeoutDoHandler()
    {
        var options = new HttpStandardResilienceOptions();
        var antes = options.AttemptTimeout.Timeout;

        ConfiguracaoHttpProvedor.AplicarResiliencia(
            options, new ConfigurationBuilder().Build(),
            new TimeoutsHttpPadrao(90, 300, 3, 200),
            aplicarPadrao: false, "OpenAI", "OpenAiCategorizacao");

        Assert.Equal(antes, options.AttemptTimeout.Timeout);
    }

    [Fact]
    public void AplicarResiliencia_ComTimeoutNaConfig_SobeSamplingPraCaberNaTentativa()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenAiCategorizacao:AttemptTimeoutSeconds"] = "90",
            ["OpenAiCategorizacao:TotalTimeoutSeconds"] = "300",
            ["OpenAiCategorizacao:MaxRetryAttempts"] = "2"
        }).Build();
        var options = new HttpStandardResilienceOptions();

        ConfiguracaoHttpProvedor.AplicarResiliencia(
            options, config,
            new TimeoutsHttpPadrao(90, 300, 3, 200),
            aplicarPadrao: false, "OpenAI", "OpenAiCategorizacao");

        Assert.Equal(TimeSpan.FromSeconds(90), options.AttemptTimeout.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(300), options.TotalRequestTimeout.Timeout);
        Assert.True(options.CircuitBreaker.SamplingDuration >= TimeSpan.FromSeconds(180));
        Assert.Equal(2, options.Retry.MaxRetryAttempts);
    }
}
