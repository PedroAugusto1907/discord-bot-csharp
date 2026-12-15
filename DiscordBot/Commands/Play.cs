using DiscordBot.Player;
using DiscordBot.Services;
using Lavalink4NET;
using Lavalink4NET.Players;
using Lavalink4NET.Rest.Entities.Tracks;
using Lavalink4NET.Tracks;
using Microsoft.Extensions.Logging;
using NetCord;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;

namespace DiscordBot.Commands;

public class Play(IAudioService audioService, PlayerService playerService, ILogger<Play> logger)
    : ApplicationCommandModule<SlashCommandContext> {
    [SlashCommand("play", "Toca uma música ou playlist do youtube!")]
    public async Task PlayAsync([SlashCommandParameter(Description = "Nome | Link")] string query) {
        await RespondAsync(InteractionCallback.DeferredMessage(MessageFlags.Ephemeral));

        if (Context.Guild is null) {
            await FollowupAsync("Este comando só pode ser usado dentro de um servidor");
            return;
        }

        if (!Context.Guild.VoiceStates.TryGetValue(Context.User.Id, out var voiceState)
            || voiceState.ChannelId is not { } voiceChannelId) {
            await FollowupAsync("Você não está em um canal de voz");
            return;
        }

        if (audioService.Players.TryGetPlayer<CustomPlayer>(Context.Guild.Id, out var existingPlayer) && existingPlayer is not null) {
            if (existingPlayer.IsGhost) {
                logger.LogWarning("Player fantasma detectado na guild {GuildId}, descartando antes de continuar", Context.Guild.Id);

                try {
                    await existingPlayer.SafeDisposeAsync();
                } catch (PlayerBusyException e) {
                    logger.LogError(e, "Não foi possível descartar o player fantasma na guild {GuildId} a tempo", Context.Guild.Id);
                    await FollowupAsync("O player anterior está ocupado demais para ser encerrado. Tente novamente em instantes.");
                    return;
                }
            } else if (existingPlayer.VoiceChannelId != voiceChannelId) {
                await FollowupAsync("Bot já está em uso em outro canal de voz");
                return;
            }
        }

        List<LavalinkTrack> validTracks;
        TrackLoadResult resultTracks;

        try {
            resultTracks = await audioService.Tracks.LoadTracksAsync(query, TrackSearchMode.YouTube);
        } catch (Exception e) {
            logger.LogError(e, "Erro ao tentar buscar musica com query {Query}", query);
            await FollowupAsync("Erro ao tentar buscar uma música a partir deste nome/link");
            return;
        }

        if (resultTracks.Exception is { } loadError) {
            logger.LogWarning("Falha ao carregar {Query}: [{Severity}] {Message} | Causa: {Cause}",
                query, loadError.Severity, loadError.Message, loadError.Cause);
            await FollowupAsync($"Não foi possível carregar a música: {loadError.Message ?? "motivo desconhecido"}");
            return;
        }

        if (!resultTracks.HasMatches) {
            await FollowupAsync("Nenhuma música encontrada");
            return;
        }

        validTracks = resultTracks
            .Tracks.Where(t => !t.IsLiveStream)
            .ToList();

        if (validTracks.Count == 0) {
            await FollowupAsync("Nenhuma música válida encontrada. OBS: Livestreams não são suportadas!");
            return;
        }

        PlayerResult<CustomPlayer> resultPlayer;

        try {
            resultPlayer = await playerService.RetrieveAsync(Context.Guild.Id, voiceChannelId, Context.Channel.Id);
        } catch (Exception e) {
            logger.LogError(e, "Erro ao conectar o player na guild {GuildId}", Context.Guild.Id);
            await FollowupAsync("Erro ao tentar conectar no canal de voz");
            return;
        }

        if (!resultPlayer.IsSuccess) {
            await FollowupAsync(GetErrorMessage(resultPlayer.Status));
            return;
        }

        var player = resultPlayer.Player;

        try {
            // Quem pediu pode ter saído enquanto a música carregava, antes de o player existir
            if (!playerService.HasOtherMembers(Context.Guild.Id, player.VoiceChannelId)) {
                await player.SafeDisposeAsync();
                await FollowupAsync("O canal de voz ficou vazio, então o bot saiu");
                return;
            }

            player.TextChannelId = Context.Channel.Id;

            if (resultTracks.Playlist is { } playlist) {
                await player.SafeEnqueueAndPlayAsync(validTracks, Context.User.Id);
                await FollowupAsync($"Playlist **{playlist.Name}** adicionada com {validTracks.Count} músicas");
            } else {
                var started = await player.SafeEnqueueAndPlayAsync([validTracks[0]], Context.User.Id);
                await FollowupAsync($"{(started ? "Tocando agora" : "Adicionado na fila")}: **{validTracks[0].Title}**");
            }
        } catch (PlayerBusyException) {
            await FollowupAsync("O player está ocupado processando outra ação. Tente novamente em instantes.");
        } catch (Exception e) {
            logger.LogError(e, "Erro ao adicionar musica(s) na fila da guild {GuildId}", Context.Guild.Id);
            await FollowupAsync("Erro ao adicionar a música na fila");
        }
    }

    private static string GetErrorMessage(PlayerRetrieveStatus retrieveStatus) =>
        retrieveStatus switch {
            PlayerRetrieveStatus.UserNotInVoiceChannel => "Você não está conectado em um canal de voz",
            PlayerRetrieveStatus.VoiceChannelMismatch => "Bot já está em uso em outro canal de voz",
            PlayerRetrieveStatus.UserInSameVoiceChannel => "Você já está no mesmo canal de voz que o bot",
            PlayerRetrieveStatus.BotNotConnected => "Bot não está conectado",
            PlayerRetrieveStatus.PreconditionFailed => "Não foi possível iniciar o player neste momento",
            _ => "Erro desconhecido"
        };
}