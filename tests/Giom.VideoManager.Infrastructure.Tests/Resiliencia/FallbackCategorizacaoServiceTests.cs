using System.Net;
using System.Text.Json;
using Giom.VideoManager.Domain.Entities;
using Giom.VideoManager.Domain.Enums;
using Giom.VideoManager.Domain.Exceptions;
using Giom.VideoManager.Domain.Interfaces;
using Giom.VideoManager.Domain.ValueObjects;
using Giom.VideoManager.Infrastructure.Observabilidade;
using Giom.VideoManager.Infrastructure.Resiliencia;
using Giom.VideoManager.Infrastructure.Telemetria;
using Giom.VideoManager.Testes.Comuns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Giom.VideoManager.Infrastructure.Tests.Resiliencia;

public class FallbackCategorizacaoServiceTests
{
    private sealed class FakeConfig(IReadOnlyList<EtapaProvedorConfig> cadeia) : IEtapaProvedorConfigService
    {
        public Task<IReadOnlyList<EtapaProvedorConfig>> ObterCadeiaAsync(string channelId, string etapa, CancellationToken ct = default) =>
            Task.FromResult(cadeia);
    }

    private sealed class FakeProvedor(Func<Task<IReadOnlyList<CategoriaTeologica>>> fn, List<string> chamadas, string nome) : ICategorizacaoProvedorService
    {
        public Task<IReadOnlyList<CategoriaTeologica>> ClassificarAsync(Video video, EtapaProvedorConfig config, CancellationToken ct = default)
        {
            chamadas.Add(nome);
            return fn();
        }
    }

    private static EtapaProvedorConfig Config(string provedor, int ordem) =>
        new("UCteste", "categorizacao", provedor, ordem, $"prompt-{provedor}", Model: "modelo", MaxTokens: 128, UsarObservabilidade: false, Origem: "Repository");

    private static Video CriarVideo() => new() { Id = "vid-1", Title = "Aula", ChannelId = "UCteste" };

    private static CategoriaTeologica Categoria() => new()
    {
        VideoId = "vid-1", Area = AreaTeologica.Cristologia, Subcategoria = "pessoa de Cristo", Peso = 0.9m, ClassificadoEm = DateTime.UtcNow
    };

    private static (FallbackCategorizacaoService Servico, ContextoTelemetria Contexto, CircuitBreakerProvedor Breaker, FakeLogger<FallbackCategorizacaoService> Logger, FakeTimeProvider Tempo, List<string> Chamadas) Montar(
        CircuitBreakerProvedorOptions? opcoes,
        params (string Nome, Func<Task<IReadOnlyList<CategoriaTeologica>>> Fn)[] elos)
    {
        var chamadas = new List<string>();
        var services = new ServiceCollection();
        foreach (var (nome, fn) in elos)
            services.AddKeyedSingleton<ICategorizacaoProvedorService>(nome, new FakeProvedor(fn, chamadas, nome));

        var tempo = new FakeTimeProvider(new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.Zero));
        var breaker = new CircuitBreakerProvedor(Options.Create(opcoes ?? new CircuitBreakerProvedorOptions()), tempo);
        var contexto = new ContextoTelemetria();
        var logger = new FakeLogger<FallbackCategorizacaoService>();
        var cadeia = elos.Select((e, i) => Config(e.Nome, i + 1)).ToList();
        var servico = new FallbackCategorizacaoService(
            new FakeConfig(cadeia),
            services.BuildServiceProvider(),
            new SessionContext(),
            new CadeiaProvedorExecutor(breaker, contexto),
            logger);

        return (servico, contexto, breaker, logger, tempo, chamadas);
    }

    private static Task<IReadOnlyList<CategoriaTeologica>> Ok() => Task.FromResult<IReadOnlyList<CategoriaTeologica>>([Categoria()]);

    private static Task<IReadOnlyList<CategoriaTeologica>> Falha(Exception ex) => Task.FromException<IReadOnlyList<CategoriaTeologica>>(ex);

    [Fact]
    public async Task PrimeiroSucede_NaoChamaOResto()
    {
        var (servico, contexto, _, logger, _, chamadas) = Montar(null,
            ("Grok", Ok), ("OpenAI", Ok));
        var meta = contexto.IniciarEscopo();

        var resultado = await servico.ClassificarAsync(CriarVideo());

        Assert.Equal(AreaTeologica.Cristologia, resultado[0].Area);
        Assert.Equal(["Grok"], chamadas);
        Assert.DoesNotContain(logger.Entradas, e => e.Mensagem.Contains("Fallback acionado"));
        Assert.Equal("sucesso", meta.Tentativas[0].Resultado);
    }

    [Theory]
    [MemberData(nameof(MotivosQueCaemNoProximo))]
    public async Task MotivoDeFallback_TentaOProximoElo(Exception falha, string resultado)
    {
        var (servico, contexto, _, logger, _, chamadas) = Montar(null,
            ("Grok", () => Falha(falha)), ("OpenAI", Ok));
        var meta = contexto.IniciarEscopo();

        var categorias = await servico.ClassificarAsync(CriarVideo());

        Assert.Single(categorias);
        Assert.Equal(["Grok", "OpenAI"], chamadas);
        var tentativas = meta.Tentativas;
        Assert.Equal(resultado, tentativas[0].Resultado);
        Assert.Equal("sucesso", tentativas[1].Resultado);
        Assert.Contains(logger.Entradas, e => e.Mensagem.Contains("Fallback acionado") && e.Mensagem.Contains(resultado));
    }

    public static TheoryData<Exception, string> MotivosQueCaemNoProximo() => new()
    {
        { new RateLimitExcedidoException("Grok.Categorizacao"), nameof(MotivoFallback.RateLimit) },
        { new HttpRequestException("Your credit balance is too low", null, HttpStatusCode.BadRequest), nameof(MotivoFallback.CreditoInsuficiente) },
        { new HttpRequestException("payment required", null, HttpStatusCode.PaymentRequired), nameof(MotivoFallback.CreditoInsuficiente) },
        { new HttpRequestException("upstream", null, HttpStatusCode.InternalServerError), nameof(MotivoFallback.ServerError) },
        { new TimeoutException("estourou"), nameof(MotivoFallback.Timeout) },
        { new NenhumResultadoEncontradoException("Grok.Categorizacao", "nenhuma área teológica reconhecida"), nameof(MotivoFallback.RespostaInvalida) },
        { new HttpRequestException("chave ausente", null, HttpStatusCode.Unauthorized), nameof(MotivoFallback.Autenticacao) },
        { new HttpRequestException("invalid model", null, HttpStatusCode.BadRequest), nameof(MotivoFallback.Outro) },
    };

    [Fact]
    public async Task CreditoInsuficiente_AbreCircuito_SegundaMensagemNaoChamaOProvedor()
    {
        var (servico, _, breaker, _, _, chamadas) = Montar(new CircuitBreakerProvedorOptions { DuracaoMinutos = 30 },
            ("Claude", () => Falha(new HttpRequestException("credit balance is too low", null, HttpStatusCode.BadRequest))),
            ("Grok", Ok));

        await servico.ClassificarAsync(CriarVideo());
        await servico.ClassificarAsync(CriarVideo());

        Assert.Equal(["Claude", "Grok", "Grok"], chamadas);
        Assert.True(breaker.EstaAberto("Claude"));
        Assert.False(breaker.EstaAberto("Grok"));
    }

    [Fact]
    public async Task RateLimitAbaixoDoLimite_NaoAbre_NoLimiteAbre()
    {
        var (servico, _, breaker, _, _, chamadas) = Montar(
            new CircuitBreakerProvedorOptions { LimiteRateLimitConsecutivo = 2, DuracaoMinutos = 30 },
            ("Kimi", () => Falha(new RateLimitExcedidoException("Kimi.Categorizacao"))),
            ("OpenAI", Ok));

        await servico.ClassificarAsync(CriarVideo());
        Assert.False(breaker.EstaAberto("Kimi"));

        await servico.ClassificarAsync(CriarVideo());
        Assert.True(breaker.EstaAberto("Kimi"));

        await servico.ClassificarAsync(CriarVideo());
        Assert.Equal(["Kimi", "OpenAI", "Kimi", "OpenAI", "OpenAI"], chamadas);
    }

    [Fact]
    public async Task ServerErrorETimeout_NaoAbremCircuito()
    {
        var chamadasGrok = 0;
        var (servico, _, breaker, _, _, _) = Montar(null,
            ("Grok", () =>
            {
                chamadasGrok++;
                return Falha(chamadasGrok == 1
                    ? new HttpRequestException("503", null, HttpStatusCode.ServiceUnavailable)
                    : new TimeoutException("timeout"));
            }),
            ("OpenAI", Ok));

        await servico.ClassificarAsync(CriarVideo());
        await servico.ClassificarAsync(CriarVideo());

        Assert.Equal(2, chamadasGrok);
        Assert.False(breaker.EstaAberto("Grok"));
    }

    [Fact]
    public async Task CategoriaParcialmenteValida_AceitaENaoCaiNoProximo()
    {
        var (servico, _, _, _, _, chamadas) = Montar(null,
            ("Grok", () => Task.FromResult<IReadOnlyList<CategoriaTeologica>>([Categoria()])),
            ("OpenAI", Ok));

        var resultado = await servico.ClassificarAsync(CriarVideo());

        Assert.Single(resultado);
        Assert.Equal(["Grok"], chamadas);
    }

    [Fact]
    public async Task TodosFalham_RelancaComResumoDaCadeia_SemFalhaNaoTransitoria()
    {
        var (servico, contexto, _, logger, _, chamadas) = Montar(null,
            ("Grok", () => Falha(new RateLimitExcedidoException("Grok.Categorizacao"))),
            ("OpenAI", () => Falha(new HttpRequestException("credit balance is too low", null, HttpStatusCode.BadRequest))),
            ("Claude", () => Falha(new HttpRequestException("500", null, HttpStatusCode.InternalServerError))),
            ("Kimi", () => Falha(new TimeoutException("timeout"))));
        var meta = contexto.IniciarEscopo();

        var ex = await Assert.ThrowsAsync<CadeiaProvedorEsgotadaException>(() => servico.ClassificarAsync(CriarVideo()));

        Assert.Equal(["Grok", "OpenAI", "Claude", "Kimi"], chamadas);
        Assert.Contains("Grok RateLimit", ex.Resumo);
        Assert.Contains("OpenAI CreditoInsuficiente", ex.Resumo);
        Assert.Contains("Claude ServerError", ex.Resumo);
        Assert.Contains("Kimi Timeout", ex.Resumo);
        Assert.Contains("fila/DLQ", ex.Message);
        Assert.IsType<TimeoutException>(ex.InnerException);
        Assert.Null(Procurar<FalhaNaoTransitoriaException>(ex));
        Assert.Contains(logger.Entradas, e => e.Nivel == Microsoft.Extensions.Logging.LogLevel.Error && e.Mensagem.Contains("esgotada") && e.Mensagem.Contains("vid-1"));
        Assert.Equal(4, meta.Tentativas.Count);
    }

    [Fact]
    public async Task UltimoEloNaoTransitorio_NaoVazaPraFilaComoFalhaNaoTransitoria()
    {
        var (servico, _, _, _, _, _) = Montar(null,
            ("Grok", () => Falha(new FalhaNaoTransitoriaException("Grok", "nao deveria", "reason"))));

        var ex = await Assert.ThrowsAsync<CadeiaProvedorEsgotadaException>(() => servico.ClassificarAsync(CriarVideo()));

        Assert.Null(ex.InnerException);
        Assert.Null(Procurar<FalhaNaoTransitoriaException>(ex));
        Assert.Contains("Outro", ex.Resumo);
    }

    [Fact]
    public async Task CircuitosTodosAbertos_NaoChamaNinguem_InnerEhRateLimitPraFilaEsperar()
    {
        var (servico, _, _, logger, _, chamadas) = Montar(new CircuitBreakerProvedorOptions { DuracaoMinutos = 30 },
            ("Grok", () => Falha(new HttpRequestException("credit balance is too low", null, HttpStatusCode.BadRequest))),
            ("OpenAI", () => Falha(new RateLimitExcedidoException("OpenAI.Categorizacao"))));

        await Assert.ThrowsAsync<CadeiaProvedorEsgotadaException>(() => servico.ClassificarAsync(CriarVideo()));
        chamadas.Clear();

        var ex = await Assert.ThrowsAsync<CadeiaProvedorEsgotadaException>(() => servico.ClassificarAsync(CriarVideo()));

        Assert.Empty(chamadas);
        var rate = Assert.IsType<RateLimitExcedidoException>(ex.InnerException);
        Assert.True(rate.EsperaSugerida >= TimeSpan.FromMinutes(29));
        Assert.Contains(logger.Entradas, e => e.Mensagem.Contains("CircuitAberto") || e.Mensagem.Contains("circuito aberto"));
        Assert.Contains("fila/DLQ", ex.Message);
    }

    [Fact]
    public async Task CircuitoExpira_ProvedorVoltaASerChamado()
    {
        var (servico, _, breaker, _, tempo, chamadas) = Montar(new CircuitBreakerProvedorOptions { DuracaoMinutos = 30 },
            ("Claude", () => Falha(new HttpRequestException("credit balance is too low", null, HttpStatusCode.BadRequest))),
            ("Grok", Ok));

        await servico.ClassificarAsync(CriarVideo());
        tempo.Advance(TimeSpan.FromMinutes(30));
        Assert.False(breaker.EstaAberto("Claude"));

        await servico.ClassificarAsync(CriarVideo());
        Assert.Equal(["Claude", "Grok", "Claude", "Grok"], chamadas);
    }

    [Fact]
    public async Task Telemetria_GravaTentativasNoDetalheDoRegistro()
    {
        var contexto = new ContextoTelemetria();
        var chamadas = new List<string>();
        var services = new ServiceCollection();
        services.AddKeyedSingleton<ICategorizacaoProvedorService>("Grok", new FakeProvedor(
            () => Falha(new RateLimitExcedidoException("Grok.Categorizacao")), chamadas, "Grok"));
        services.AddKeyedSingleton<ICategorizacaoProvedorService>("OpenAI", new FakeProvedor(() =>
        {
            contexto.Registrar(provedor: "OpenAI", modelo: "gpt-4o-mini", tokensEntrada: 10, tokensSaida: 4, custoEstimadoUsd: 0.001m);
            return Ok();
        }, chamadas, "OpenAI"));

        var breaker = new CircuitBreakerProvedor(Options.Create(new CircuitBreakerProvedorOptions()), TimeProvider.System);
        var fallback = new FallbackCategorizacaoService(
            new FakeConfig([Config("Grok", 1), Config("OpenAI", 2)]),
            services.BuildServiceProvider(),
            new SessionContext(),
            new CadeiaProvedorExecutor(breaker, contexto),
            new FakeLogger<FallbackCategorizacaoService>());
        var telemetria = new FakeTelemetriaService();
        var decorado = new TelemetriaCategorizacaoService(fallback, telemetria, contexto, new FakeLogger<TelemetriaCategorizacaoService>());

        await decorado.ClassificarAsync(CriarVideo());

        var registro = Assert.Single(telemetria.Registros);
        Assert.True(registro.Sucesso);
        Assert.Equal("OpenAI", registro.Provedor);
        var json = JsonSerializer.Serialize(registro.Detalhes);
        Assert.Contains("OpenAI", json);
        Assert.Contains("RateLimit", json);
        Assert.Contains("sucesso", json);
        var detalhes = Assert.IsType<DetalhesTelemetriaCategorizacao>(registro.Detalhes);
        Assert.Equal("OpenAI", detalhes.Vencedor);
        Assert.Equal(["Grok", "OpenAI"], detalhes.Tentativas.Select(t => t.Provedor).ToArray());
    }

    [Fact]
    public async Task Telemetria_CadeiaEsgotada_AindaGravaTentativasERelanca()
    {
        var (servico, contexto, _, _, _, _) = Montar(null,
            ("Grok", () => Falha(new TimeoutException("timeout"))));
        var telemetria = new FakeTelemetriaService();
        var decorado = new TelemetriaCategorizacaoService(servico, telemetria, contexto, new FakeLogger<TelemetriaCategorizacaoService>());

        await Assert.ThrowsAsync<CadeiaProvedorEsgotadaException>(() => decorado.ClassificarAsync(CriarVideo()));

        var registro = Assert.Single(telemetria.Registros);
        Assert.False(registro.Sucesso);
        var detalhes = Assert.IsType<DetalhesTelemetriaCategorizacao>(registro.Detalhes);
        Assert.Null(detalhes.Vencedor);
        Assert.Equal("Timeout", Assert.Single(detalhes.Tentativas).Resultado);
    }

    private static T? Procurar<T>(Exception ex) where T : Exception
    {
        for (var atual = ex; atual is not null; atual = atual.InnerException)
        {
            if (atual is T achou) return achou;
        }

        return null;
    }
}
