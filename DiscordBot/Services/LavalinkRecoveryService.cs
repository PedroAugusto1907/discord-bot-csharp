using DiscordBot.Player;
using Lavalink4NET;
using Lavalink4NET.Events;
using Lavalink4NET.Players;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DiscordBot.Services;

/// <summary>
/// Quando o Lavalink reinicia, os players ficam presos à sessão antiga e toda chamada falha com 404.
/// Este serviço recria esses players na sessão nova, retomando a música e a fila.
/// </summary>
public class LavalinkRecoveryService(
    IAudioService audioService,
    ILavalinkSessionProvider sessionProvider,
    PlayerService playerService,
    ILogger<LavalinkRecoveryService> logger) : IHostedService {
    private readonly SemaphoreSlim _gate = new(1, 1);

    public Task StartAsync(CancellationToken cancellationToken) {
        audioService.ConnectionReady += OnConnectionReady;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) {
        audioService.ConnectionReady -= OnConnectionReady;
        return Task.CompletedTask;
    }

    private Task OnConnectionReady(object sender, ConnectionReadyEventArgs args) {
        // Fora do loop de eventos do Lavalink, que não pode ficar parado durante a recuperação
        _ = Task.Run(RecoverAllAsync);
        return Task.CompletedTask;
    }

    private async Task RecoverAllAsync() {
        await _gate.WaitAsync();

        try {
            foreach (var player in audioService.Players.GetPlayers<CustomPlayer>().ToList()) {
                try {
                    await RecoverAsync(player);
                } catch (Exception e) {
                    logger.LogError(e, "Não foi possível recuperar o player da guild {GuildId}", player.GuildId);
                }
            }
        } finally {
            _gate.Release();
        }
    }

    private async Task RecoverAsync(CustomPlayer player) {
        var session = await sessionProvider.GetSessionAsync(player.GuildId);
        if (player.SessionId == session.SessionId) return; // sessão retomada, o player continua válido

        var shouldRejoin = !player.IsGhost && playerService.HasOtherMembers(player.GuildId, player.VoiceChannelId);
        var snapshot = await player.SafeDetachAsync();

        if (!shouldRejoin) return;

        logger.LogWarning("Lavalink reiniciou, recriando o player da guild {GuildId}", player.GuildId);

        var result = await playerService.RetrieveAsync(player.GuildId, snapshot.VoiceChannelId, snapshot.TextChannelId);

        if (!result.IsSuccess) {
            logger.LogError("Não foi possível recriar o player da guild {GuildId}: {Status}", player.GuildId, result.Status);
            return;
        }

        await result.Player.SafeRestoreAsync(snapshot);

        // Todos podem ter saído enquanto o bot reconectava
        if (!playerService.HasOtherMembers(player.GuildId, result.Player.VoiceChannelId)) {
            await result.Player.SafeDisposeAsync();
        }
    }
}
