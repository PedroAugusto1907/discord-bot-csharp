using DiscordBot.Player;
using DiscordBot.Services;
using Lavalink4NET;
using NetCord.Gateway;
using NetCord.Hosting.Gateway;

namespace DiscordBot.Events;

public class VoiceStateUpdate(IAudioService audioService, PlayerService playerService, GatewayClient client) : IVoiceStateUpdateGatewayHandler {
    public async ValueTask HandleAsync(VoiceState args) {
        if (!audioService.Players.TryGetPlayer(args.GuildId, out CustomPlayer? player) || player is null) return;

        // Se foi o bot que mudou de canal, o player ainda pode estar com o canal antigo
        var botChannelId = args.UserId == client.Id ? args.ChannelId : player.VoiceChannelId;
        if (botChannelId is null) return; // bot desconectado: o Lavalink4NET já encerra o player

        if (!client.Cache.Guilds.TryGetValue(args.GuildId, out var guild)) return;

        // O cache pode ainda não refletir este evento, então o estado recebido substitui o do cache
        var voiceStates = guild.VoiceStates.Values
            .Where(v => v.UserId != args.UserId)
            .Append(args);

        if (!playerService.HasOtherMembers(voiceStates, botChannelId.Value)) {
            await player.DisposeAsync();
        }
    }
}
