using Giom.VideoManager.Domain.Entities;
using Giom.VideoManager.Domain.Enums;
using Giom.VideoManager.Domain.Interfaces;
using Giom.VideoManager.Domain.ValueObjects;
using Google.Apis.Services;
using Google.Apis.YouTube.v3;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Xml;

namespace Giom.VideoManager.Infrastructure.YouTube;

/// <summary>
/// Implementação de IVideoSourceService usando a YouTube Data API v3. Desde a US #105, resolve
/// o YouTubeService keyed pelo canal ativo (IActiveChannelContext, AsyncLocal) em vez de um
/// campo fixo — um único worker pode processar N canais numa run, cada um com credencial
/// Google diferente (ver AddYouTubeVideoSourceMultiCanal). GetPlaylistPageAsync não recebe o
/// canal como parâmetro (a interface não muda), mas o AsyncLocal já está definido desde
/// GetUploadPlaylistIdAsync/ChannelProcessor e continua valendo por toda a paginação.
/// </summary>
public class YouTubeVideoSourceService(
    IServiceProvider serviceProvider,
    IActiveChannelContext activeChannelContext)
    : IVideoSourceService
{
    private (YouTubeService Youtube, ResilientYouTubeApiService Api) Resolver()
    {
        var channelId = activeChannelContext.Atual
            ?? throw new InvalidOperationException("IActiveChannelContext.Atual não definido — ChannelProcessor deveria ter chamado Definir() antes de usar IVideoSourceService.");

        var youtube = serviceProvider.GetRequiredKeyedService<YouTubeService>(channelId);
        var api = new ResilientYouTubeApiService(youtube, Microsoft.Extensions.Logging.Abstractions.NullLogger<ResilientYouTubeApiService>.Instance);
        return (youtube, api);
    }

    public async Task<string> GetUploadPlaylistIdAsync(ChannelConfig config, CancellationToken ct = default)
    {
        if (!string.IsNullOrEmpty(config.PlaylistId))
            return config.PlaylistId;

        var (youtube, api) = Resolver();
        var request = youtube.Channels.List("contentDetails");
        if (config.Mine)
            request.Mine = true;
        else
            request.Id = config.ChannelId;

        var response = await api.ListChannelsAsync(request);
        return response.Items?.FirstOrDefault()?.ContentDetails?.RelatedPlaylists?.Uploads ?? string.Empty;
    }

    public async Task<PlaylistPage> GetPlaylistPageAsync(string playlistId, int maxResults, string? pageToken, CancellationToken ct = default)
    {
        var (youtube, api) = Resolver();

        var request = youtube.PlaylistItems.List("contentDetails,snippet,status");
        request.PlaylistId = playlistId;
        request.MaxResults = maxResults;
        if (!string.IsNullOrEmpty(pageToken))
            request.PageToken = pageToken;

        var response = await api.ListPlaylistItemsAsync(request);

        if (response.Items == null || response.Items.Count == 0)
            return new PlaylistPage([], null);

        var videoIds = response.Items
            .Select(i => i.Snippet?.ResourceId?.VideoId)
            .Where(id => !string.IsNullOrEmpty(id))
            .ToList();

        var detailsRequest = youtube.Videos.List("contentDetails,snippet,status,liveStreamingDetails");
        detailsRequest.Id = string.Join(",", videoIds);
        var detailsResponse = await api.ListVideosAsync(detailsRequest);
        var details = detailsResponse.Items ?? [];

        var videos = response.Items
            .Select(item => MapToVideo(item, details))
            .ToList();

        return new PlaylistPage(videos, response.NextPageToken);
    }

    private static Video MapToVideo(
        Google.Apis.YouTube.v3.Data.PlaylistItem item,
        IList<Google.Apis.YouTube.v3.Data.Video> details)
    {
        var detail = details.FirstOrDefault(v => v.Id == item.Snippet?.ResourceId?.VideoId);

        return new Video
        {
            Id = item.Snippet?.ResourceId?.VideoId ?? "",
            PlaylistId = item.Snippet?.PlaylistId ?? "",
            ChannelId = item.Snippet?.ChannelId ?? "",
            ChannelTitle = item.Snippet?.ChannelTitle ?? "",
            Title = item.Snippet?.Title ?? "",
            Description = item.Snippet?.Description ?? "",
            Length = detail?.ContentDetails?.Duration is not null
                ? XmlConvert.ToTimeSpan(detail.ContentDetails.Duration).ToString()
                : "",
            PrivacyStatus = item.Status?.PrivacyStatus ?? "",
            UploadedAt = item.Snippet?.PublishedAtDateTimeOffset?.LocalDateTime,
            Type = DetectType(detail),
            Transmissao = DetectTransmissao(detail)
        };
    }

    /// <summary>
    /// Situação da transmissão ao vivo: "upcoming" = agendada (ainda não começou — sem legenda nem áudio
    /// pra baixar), "live" = em andamento; sem live ativa, uma transmissão com fim registrado é encerrada.
    /// </summary>
    private static Transmissao DetectTransmissao(Google.Apis.YouTube.v3.Data.Video? detail)
    {
        if (detail == null) return Transmissao.Nenhuma;

        return detail.Snippet?.LiveBroadcastContent switch
        {
            "upcoming" => Transmissao.Agendada,
            "live" => Transmissao.AoVivo,
            _ => detail.LiveStreamingDetails?.ActualEndTimeDateTimeOffset != null ? Transmissao.Encerrada : Transmissao.Nenhuma
        };
    }

    // Null quando a API não devolveu detalhes do vídeo: tipo desconhecido, não "Upload" (que seria gravado como fato).
    private static VideoType? DetectType(Google.Apis.YouTube.v3.Data.Video? detail)
    {
        if (detail == null) return null;

        // Live: tem liveStreamingDetails com actualStartTime (transmissão já ocorrida)
        if (detail.LiveStreamingDetails?.ActualStartTimeDateTimeOffset != null)
            return VideoType.Live;

        // Premiere: agendado como estreia (actualStartTime ausente mas scheduledStartTime presente)
        if (detail.LiveStreamingDetails?.ScheduledStartTimeDateTimeOffset != null)
            return VideoType.Premiere;

        // Short: duração <= 60 segundos
        if (detail.ContentDetails?.Duration is not null)
        {
            var duration = XmlConvert.ToTimeSpan(detail.ContentDetails.Duration);
            if (duration.TotalSeconds <= 60)
                return VideoType.Short;
        }

        return VideoType.Upload;
    }
}
