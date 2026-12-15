using DiscordBot.Player;
using Lavalink4NET;
using Microsoft.Extensions.Logging;
using NetCord.Services.ComponentInteractions;
using NetCord;
using NetCord.Rest;

namespace DiscordBot.Commands;

public class MusicButtons(IAudioService audioService, ILogger<MusicButtons> logger) : ComponentInteractionModule<ButtonInteractionContext> {
    [ComponentInteraction("bt-skip")]
    public Task SkipAsync() => ExecuteAsync(player => player.SafeSkipAsync());

    [ComponentInteraction("bt-pausePlay")]
    public Task PausePlayAsync() => ExecuteAsync(player => player.SafeTogglePauseAsync());

    [ComponentInteraction("bt-shuffle")]
    public Task ShuffleAsync() => ExecuteAsync(player => player.SafeShuffleAsync());

    [ComponentInteraction("bt-loop")]
    public Task LoopAsync() => ExecuteAsync(player => player.SafeToggleLoopAsync());

    [ComponentInteraction("bt-stop")]
    public Task StopAsync() => ExecuteAsync(player => player.SafeStopAsync());

    private async Task ExecuteAsync(Func<CustomPlayer, Task> action) {
        // Responde antes de tudo: o Discord invalida a interação depois de 3 segundos
        await RespondAsync(InteractionCallback.DeferredModifyMessage);

        try {
            var player = await GetPlayerAsync();
            if (player is not null) await action(player);
        } catch (PlayerBusyException) {
            await SendErrorAsync("O player está ocupado processando outra ação. Tente novamente em instantes.");
        } catch (Exception e) {
            logger.LogError(e, "Erro ao executar o botão {CustomId}", Context.Interaction.Data.CustomId);
            await SendErrorAsync("Não foi possível executar esta ação. Tente novamente em instantes.");
        }
    }

    private async Task<CustomPlayer?> GetPlayerAsync() {
        if (Context.Guild is not { } guild) return null;

        var player = await audioService.Players.GetPlayerAsync<CustomPlayer>(guild.Id);

        if (player is null) {
            await SendErrorAsync("Não há nada tocando");
            return null;
        }

        if (player.IsGhost) {
            await player.SafeDisposeAsync();
            await SendErrorAsync("O player estava desconectado, então foi encerrado. Use /play para começar de novo");
            return null;
        }

        if (player.CurrentMessageId != Context.Message.Id) {
            await SendErrorAsync("Estes controles estão desatualizados");
            return null;
        }

        if (!guild.VoiceStates.TryGetValue(Context.User.Id, out var voiceState)
            || voiceState.ChannelId != player.VoiceChannelId) {
            await SendErrorAsync("Você precisa estar no mesmo canal de voz que o bot");
            return null;
        }

        return player;
    }

    private Task SendErrorAsync(string message) =>
        FollowupAsync(new InteractionMessageProperties()
            .WithContent(message)
            .WithFlags(MessageFlags.Ephemeral));
}
