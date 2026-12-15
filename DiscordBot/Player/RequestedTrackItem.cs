using Lavalink4NET.Players;
using Lavalink4NET.Players.Queued;
using Lavalink4NET.Tracks;

namespace DiscordBot.Player;

/// <summary>Faixa da fila que lembra quem a pediu.</summary>
public sealed record RequestedTrackItem(LavalinkTrack RequestedTrack, ulong RequesterId)
    : TrackQueueItem(new TrackReference(RequestedTrack));
