using NetCord;
using NetCord.Gateway;

namespace DiscordBot.Services;

public class ActivityService(GatewayClient client) {
    // Guardar os IDs, e não só a contagem, evita contar de novo um servidor que voltou de indisponibilidade
    private readonly HashSet<ulong> _guildIds = [];
    private readonly Lock _gate = new();

    public Task InitializeAsync(IEnumerable<ulong> guildIds) {
        int count;

        lock (_gate) {
            _guildIds.Clear();
            _guildIds.UnionWith(guildIds);
            count = _guildIds.Count;
        }

        return UpdatePresenceAsync(count);
    }

    public Task GuildJoinedAsync(ulong guildId) {
        int count;

        lock (_gate) {
            if (!_guildIds.Add(guildId)) return Task.CompletedTask;
            count = _guildIds.Count;
        }

        return UpdatePresenceAsync(count);
    }

    public Task GuildLeftAsync(ulong guildId) {
        int count;

        lock (_gate) {
            if (!_guildIds.Remove(guildId)) return Task.CompletedTask;
            count = _guildIds.Count;
        }

        return UpdatePresenceAsync(count);
    }

    private async Task UpdatePresenceAsync(int count) {
        // O tipo Listening já exibe "Ouvindo" antes do nome
        await client.UpdatePresenceAsync(new PresenceProperties(UserStatusType.Online)
            .WithActivities([
                new UserActivityProperties(
                    $"música em {count} servidor{(count != 1 ? "es" : "")}",
                    UserActivityType.Listening)
            ]));
    }
}
