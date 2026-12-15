using DiscordBot.Player;
using DiscordBot.Services;
using Lavalink4NET;
using Microsoft.Extensions.Logging;
using NetCord.Gateway;
using NetCord.Hosting.Gateway;

namespace DiscordBot.Events;

public class GuildJoin(ActivityService activityService, IAudioService audioService, PlayerService playerService, ILogger<GuildJoin> logger)
    : IGuildCreateGatewayHandler {
    public async ValueTask HandleAsync(GuildCreateEventArgs args) {
        if (args.Guild is not { } guild) return; // servidor indisponível no momento

        logger.LogInformation("Bot online no servidor: {GuildName} (ID: {GuildId}) — Membros: {UserCount}",
            guild.Name,
            guild.Id,
            guild.UserCount);

        await activityService.GuildJoinedAsync(args.GuildId);

        // Numa nova sessão do gateway, as saídas ocorridas durante a queda não geram evento de voz
        if (audioService.Players.TryGetPlayer(args.GuildId, out CustomPlayer? player)
            && player is not null
            && !playerService.HasOtherMembers(guild.VoiceStates.Values, player.VoiceChannelId)) {
            await player.DisposeAsync();
        }
    }
}
