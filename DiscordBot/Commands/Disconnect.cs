using DiscordBot.Player;
using Lavalink4NET;
using Microsoft.Extensions.Logging;
using NetCord;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;

namespace DiscordBot.Commands;

public class Disconnect(IAudioService audioService, ILogger<Disconnect> logger) : ApplicationCommandModule<SlashCommandContext> {
    [SlashCommand("dc", "Desconecta o bot")]
    public async Task DisconnectAsync() {
        await RespondAsync(InteractionCallback.DeferredMessage(flags: MessageFlags.Ephemeral));

        if (Context.Guild is null) {
            await FollowupAsync("Este comando só pode ser usado dentro de um servidor");
            return;
        }

        if (!Context.Guild.VoiceStates.TryGetValue(Context.User.Id, out var voiceState)
            || voiceState.ChannelId is not { } voiceChannelId) {
            await FollowupAsync("Você não está em um canal de voz");
            return;
        }

        if (!audioService.Players.HasPlayer(Context.Guild.Id)) {
            await FollowupAsync("Bot não está conectado");
            return;
        }

        var player = await audioService.Players.GetPlayerAsync<CustomPlayer>(Context.Guild.Id);

        if (player is null) {
            await FollowupAsync("Não foi possível obter o player");
            return;
        }

        var isGhost = player.IsGhost;

        if (!isGhost && player.VoiceChannelId != voiceChannelId) {
            await FollowupAsync("Você precisa estar no mesmo canal que o bot");
            return;
        }

        try {
            await player.SafeDisposeAsync();
        } catch (PlayerBusyException) {
            await FollowupAsync("O player está ocupado processando outra ação. Tente novamente em instantes.");
            return;
        } catch (Exception e) {
            logger.LogError(e, "Erro ao desconectar o player na guild {GuildId}", Context.Guild.Id);
            await FollowupAsync("Erro ao desconectar o bot");
            return;
        }

        await FollowupAsync(isGhost ? "Player fantasma detectado e desconectado com sucesso" : "Desconectado com sucesso");
    }
}