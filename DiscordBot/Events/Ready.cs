using DiscordBot.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NetCord;
using NetCord.Gateway;
using NetCord.Hosting.Gateway;
using NetCord.Rest;

namespace DiscordBot.Events;

public class Ready(ActivityService activityService, RestClient restClient, ILogger<Ready> logger, IConfiguration config) : IReadyGatewayHandler {
    // Estático para valer por todo o processo: o Ready dispara de novo a cada nova sessão do gateway
    private static int _avatarUpdated;

    public async ValueTask HandleAsync(ReadyEventArgs args) {
        logger.LogInformation("Bot está rodando! Logado como {Username}#{Discriminator} | Servidores: {GuildCount}",
            args.User.Username,
            args.User.Discriminator,
            args.GuildIds.Count);

        await activityService.InitializeAsync(args.GuildIds);
        
        if (Interlocked.Exchange(ref _avatarUpdated, 1) == 0) await UpdateAvatarAsync();
    }

    private async Task UpdateAvatarAsync() {
        var fileName = config["Bot:AvatarFileName"];
        
        if (string.IsNullOrWhiteSpace(fileName)) {
            logger.LogWarning("Bot:AvatarFileName não configurado");
            return;
        }
        
        var avatarPath = Path.Combine(AppContext.BaseDirectory, fileName);

        if (!File.Exists(avatarPath)) {
            logger.LogWarning("Avatar não encontrado em {Path}", avatarPath);
            return;
        }

        try {
            var bytes = await File.ReadAllBytesAsync(avatarPath);
            await restClient.ModifyCurrentUserAsync(opt => opt.WithAvatar(new ImageProperties(ImageFormat.Gif, bytes)));

            logger.LogInformation("Avatar atualizado com sucesso");
        } catch (Exception ex) {
            Interlocked.Exchange(ref _avatarUpdated, 0); // tenta de novo no próximo Ready
            logger.LogWarning("Não foi possível atualizar o avatar: {Erro}", ex.Message);
        }
    }
}