using System.Net;
using System.Security.Authentication;
using Giom.VideoManager.Domain.Enums;
using Giom.VideoManager.Domain.Exceptions;
using Giom.VideoManager.Infrastructure.Resiliencia;
using Xunit;

namespace Giom.VideoManager.Infrastructure.Tests.Resiliencia;

public class ClassificadorMotivoFallbackTests
{
    [Fact]
    public void RateLimitExcedido_EhRateLimit() =>
        Assert.Equal(MotivoFallback.RateLimit, ClassificadorMotivoFallback.Classificar(new RateLimitExcedidoException("Kimi.Categorizacao")));

    [Fact]
    public void Http429_EhRateLimit() =>
        Assert.Equal(MotivoFallback.RateLimit, ClassificadorMotivoFallback.Classificar(
            new HttpRequestException("slow down", null, HttpStatusCode.TooManyRequests)));

    [Fact]
    public void Http400ComCreditBalance_EhCreditoInsuficiente() =>
        Assert.Equal(MotivoFallback.CreditoInsuficiente, ClassificadorMotivoFallback.Classificar(
            new HttpRequestException("Your credit balance is too low to access the Anthropic API. Please purchase credits.", null, HttpStatusCode.BadRequest)));

    [Fact]
    public void Http402_EhCreditoInsuficiente() =>
        Assert.Equal(MotivoFallback.CreditoInsuficiente, ClassificadorMotivoFallback.Classificar(
            new HttpRequestException("payment required", null, HttpStatusCode.PaymentRequired)));

    [Fact]
    public void Http400Generico_NaoEhCredito() =>
        Assert.Equal(MotivoFallback.Outro, ClassificadorMotivoFallback.Classificar(
            new HttpRequestException("invalid model", null, HttpStatusCode.BadRequest)));

    [Fact]
    public void Http500_EhServerError() =>
        Assert.Equal(MotivoFallback.ServerError, ClassificadorMotivoFallback.Classificar(
            new HttpRequestException("boom", null, HttpStatusCode.BadGateway)));

    [Fact]
    public void Timeout_EhTimeout() =>
        Assert.Equal(MotivoFallback.Timeout, ClassificadorMotivoFallback.Classificar(new TimeoutException("estourou")));

    [Fact]
    public void TaskCanceledSemOTokenDoChamador_EhTimeout() =>
        Assert.Equal(MotivoFallback.Timeout, ClassificadorMotivoFallback.Classificar(new TaskCanceledException("httpclient")));

    [Fact]
    public void NenhumaCategoriaValida_EhRespostaInvalida() =>
        Assert.Equal(MotivoFallback.RespostaInvalida, ClassificadorMotivoFallback.Classificar(
            new NenhumResultadoEncontradoException("Grok.Categorizacao", "nenhuma área teológica reconhecida")));

    [Fact]
    public void Http401_EhAutenticacao() =>
        Assert.Equal(MotivoFallback.Autenticacao, ClassificadorMotivoFallback.Classificar(
            new HttpRequestException("missing key", null, HttpStatusCode.Unauthorized)));

    [Fact]
    public void AuthenticationException_EhAutenticacao() =>
        Assert.Equal(MotivoFallback.Autenticacao, ClassificadorMotivoFallback.Classificar(
            new AuthenticationException("Anthropic rejected your authorization")));

    [Fact]
    public void FalhaNaoTransitoria_NaoViraMotivoQuePulaAFila_FicaOutro() =>
        Assert.Equal(MotivoFallback.Outro, ClassificadorMotivoFallback.Classificar(
            new FalhaNaoTransitoriaException("Whisper", "bloqueio", "sign_in_to_confirm_not_a_bot")));

    [Fact]
    public void RateLimitEmbrulhado_AindaEhRateLimit() =>
        Assert.Equal(MotivoFallback.RateLimit, ClassificadorMotivoFallback.Classificar(
            new InvalidOperationException("decorator", new RateLimitExcedidoException("OpenAI.Categorizacao"))));

    [Fact]
    public void InsufficientQuota_EhCreditoInsuficiente() =>
        Assert.Equal(MotivoFallback.CreditoInsuficiente, ClassificadorMotivoFallback.Classificar(
            new HttpRequestException("You exceeded your current quota", null, HttpStatusCode.BadRequest)));
}
