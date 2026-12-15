using Lavalink4NET.Players;

namespace DiscordBot.Player;

/// <summary>Estado de um player, usado para recriá-lo quando o Lavalink reinicia.</summary>
public sealed record PlayerSnapshot(
    ITrackQueueItem? Current,
    TimeSpan Position,
    IReadOnlyList<ITrackQueueItem> Queue,
    bool IsPaused,
    ulong VoiceChannelId,
    ulong TextChannelId);
