using DiscordBot.Player;
using Lavalink4NET;
using Lavalink4NET.Players;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetCord.Gateway;
using NetCord.Rest;
using VoiceState = NetCord.Gateway.VoiceState;

namespace DiscordBot.Services;

public class PlayerService(IAudioService audioService, RestClient restClient, GatewayClient client, ILogger<CustomPlayer> playerLogger) {
    public ValueTask<PlayerResult<CustomPlayer>> RetrieveAsync(ulong guildId, ulong voiceChannelId, ulong textChannelId) =>
        audioService.Players.RetrieveAsync(guildId,
            voiceChannelId,
            PlayerFactory.Create<CustomPlayer, CustomPlayerOptions>(properties =>
                new CustomPlayer(properties, restClient, client, playerLogger)),
            Options.Create(new CustomPlayerOptions { TextChannelId = textChannelId, SelfDeaf = true }),
            new PlayerRetrieveOptions(PlayerChannelBehavior.Join));

    /// <summary>Indica se há alguém além do bot no canal, segundo o cache.</summary>
    public bool HasOtherMembers(ulong guildId, ulong voiceChannelId) =>
        // Sem a guild no cache não dá para afirmar que o canal está vazio, então o bot permanece
        !client.Cache.Guilds.TryGetValue(guildId, out var guild)
        || HasOtherMembers(guild.VoiceStates.Values, voiceChannelId);

    public bool HasOtherMembers(IEnumerable<VoiceState> voiceStates, ulong voiceChannelId) =>
        voiceStates.Any(v => v.ChannelId == voiceChannelId && v.UserId != client.Id);
}
