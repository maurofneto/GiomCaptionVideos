using Xunit;
using Giom.VideoManager.Domain.Entities;
using Giom.VideoManager.Domain.Enums;
using Giom.VideoManager.Infrastructure.Supabase;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Net;
using System.Text;

namespace Giom.VideoManager.Infrastructure.Tests.Supabase;

// US #193: o tipo do vídeo (live/upload/...) precisa ir e voltar do banco; desconhecido não vira Upload.
public class SupabaseVideoRepositoryTipoTests
{
    private sealed class HandlerFake(string respostaJson = "[]") : HttpMessageHandler
    {
        public string? UltimoCorpo { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            UltimoCorpo = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(respostaJson, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class FabricaHttp(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler) { BaseAddress = new Uri("http://supabase.test") };
    }

    private static SupabaseVideoRepository CriarRepo(HttpMessageHandler handler) =>
        new(Options.Create(new SupabaseOptions { Url = "http://supabase.test" }), new FabricaHttp(handler),
            NullLogger<SupabaseVideoRepository>.Instance);

    [Theory]
    [InlineData(VideoType.Live, "live")]
    [InlineData(VideoType.Upload, "upload")]
    [InlineData(VideoType.Short, "short")]
    [InlineData(VideoType.Premiere, "premiere")]
    public async Task Upsert_grava_o_tipo_em_minusculas(VideoType tipo, string esperado)
    {
        var handler = new HandlerFake();
        await CriarRepo(handler).UpsertAsync(new Video { Id = "v1", Type = tipo });

        Assert.Contains($"\"tipo\":\"{esperado}\"", handler.UltimoCorpo);
    }

    [Fact]
    public async Task Upsert_com_tipo_desconhecido_nao_envia_a_coluna_e_assim_nao_apaga_o_gravado()
    {
        var handler = new HandlerFake();
        await CriarRepo(handler).UpsertAsync(new Video { Id = "v1", Type = null });

        Assert.DoesNotContain("tipo", handler.UltimoCorpo);
    }

    [Theory]
    [InlineData("\"live\"", VideoType.Live)]
    [InlineData("\"upload\"", VideoType.Upload)]
    public async Task GetById_le_o_tipo_gravado(string tipoJson, VideoType esperado)
    {
        var handler = new HandlerFake($"[{{\"id\":\"v1\",\"tipo\":{tipoJson}}}]");
        var video = await CriarRepo(handler).GetByIdAsync("v1");

        Assert.Equal(esperado, video!.Type);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"valor-invalido\"")]
    public async Task GetById_sem_tipo_valido_fica_desconhecido_e_nao_assume_Upload(string tipoJson)
    {
        var handler = new HandlerFake($"[{{\"id\":\"v1\",\"tipo\":{tipoJson}}}]");
        var video = await CriarRepo(handler).GetByIdAsync("v1");

        Assert.Null(video!.Type);
    }
}
