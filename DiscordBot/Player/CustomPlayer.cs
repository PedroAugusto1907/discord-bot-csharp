using Lavalink4NET.Players;
using Lavalink4NET.Players.Queued;
using Lavalink4NET.Protocol.Payloads.Events;
using Lavalink4NET.Tracks;
using Microsoft.Extensions.Logging;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;

namespace DiscordBot.Player;

public sealed class PlayerBusyException(string message) : Exception(message);

public class CustomPlayer(
    IPlayerProperties<CustomPlayer, CustomPlayerOptions> properties,
    RestClient restClient,
    GatewayClient gatewayClient,
    ILogger<CustomPlayer> logger) : QueuedLavalinkPlayer(properties) {
    /// <summary>Canal que recebe as próximas mensagens do player (o do último /play).</summary>
    public ulong TextChannelId { get; set; } = properties.Options.Value.TextChannelId;

    public ulong? CurrentMessageId { get; private set; }

    // A mensagem atual pode estar num canal diferente do TextChannelId
    private ulong _currentMessageChannelId;
    private ITrackQueueItem? _currentMessageItem;
    
    private readonly SemaphoreSlim _lock = new(1, 1);
    
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(3);

    private const int MaxNextTitleLength = 200;

    private readonly Lock _messageQueueGate = new();
    private Task _messageQueue = Task.CompletedTask;

    public bool IsManualSkip { get; private set; }

    private int _disposedFlag = 0;
    public bool IsDisposed => _disposedFlag == 1;
    
    public bool IsGhost {
        get {
            if (State == PlayerState.Destroyed || IsDisposed) return true;

            if (!gatewayClient.Cache.Guilds.TryGetValue(GuildId, out var guild)) return true;

            if (!guild.VoiceStates.TryGetValue(gatewayClient.Id, out var botVoiceState)) return true;

            return botVoiceState.ChannelId is null;
        }
    }

    protected override async ValueTask NotifyTrackStartedAsync(ITrackQueueItem trackItem, CancellationToken cancellationToken = default) {
        await base.NotifyTrackStartedAsync(trackItem, cancellationToken);

        using var _ = await TryAcquireLockAsync();

        if (RepeatMode == TrackRepeatMode.Track && !IsManualSkip) {
            EnqueueMessageUpdate(UpdateMessageAsync);
            return;
        }

        RepeatMode = TrackRepeatMode.None;
        IsManualSkip = false;

        if (trackItem.Track is null) return;

        EnqueueMessageUpdate(() => SendNowPlayingAsync(trackItem));
    }

    private async Task SendNowPlayingAsync(ITrackQueueItem item) {
        if (IsDisposed) return;

        var channelId = TextChannelId;
        var msg = await restClient.SendMessageAsync(channelId,
            new MessageProperties()
                .WithEmbeds([BuildEmbed(item, includeNext: true)])
                .WithComponents([BuildControlRow()]));

        _currentMessageChannelId = channelId;
        _currentMessageItem = item;
        CurrentMessageId = msg.Id;

        if (IsDisposed) {
            await DisableControlsAsync();
        }
    }

    protected override async ValueTask NotifyTrackEndedAsync(ITrackQueueItem trackItem, TrackEndReason endReason, CancellationToken cancellationToken = default) {
        // O lock cobre também o avanço da fila feito pela classe base, para não concorrer com /play e botões
        using var _ = await TryAcquireLockAsync();

        // Uma faixa que falha ao carregar seria repetida para sempre se o loop continuasse ligado
        if (endReason == TrackEndReason.LoadFailed && RepeatMode == TrackRepeatMode.Track) {
            logger.LogWarning("Faixa em loop falhou ao carregar na guild {GuildId}, desligando o loop", GuildId);
            RepeatMode = TrackRepeatMode.None;
        }

        // Se um /play já iniciou outra faixa enquanto este evento esperava o lock, avançar de novo a pularia
        var alreadyAdvanced = endReason is TrackEndReason.Finished or TrackEndReason.LoadFailed
            && CurrentItem is not null && !ReferenceEquals(CurrentItem, trackItem);
        if (!alreadyAdvanced) await base.NotifyTrackEndedAsync(trackItem, endReason, cancellationToken);

        if (RepeatMode == TrackRepeatMode.Track && !IsManualSkip) {
            return;
        }

        EnqueueMessageUpdate(DisableControlsAsync);
    }

    protected override async ValueTask NotifyTrackStuckAsync(ITrackQueueItem trackItem, TimeSpan threshold, CancellationToken cancellationToken = default) {
        await base.NotifyTrackStuckAsync(trackItem, threshold, cancellationToken);

        using var _ = await TryAcquireLockAsync();

        if (!ReferenceEquals(CurrentItem, trackItem)) return; // já trocou de faixa

        logger.LogWarning("Faixa travada há {Threshold} na guild {GuildId}, pulando", threshold, GuildId);
        IsManualSkip = true;
        await SkipAsync(cancellationToken: cancellationToken);
    }

    public override async ValueTask StopAsync(CancellationToken cancellationToken = default) {
        await base.StopAsync(cancellationToken);

        // O Lavalink mantém a pausa ao parar, e a próxima faixa começaria pausada
        if (IsPaused) await ResumeAsync(cancellationToken);
    }

    protected override async ValueTask DisposeAsyncCore() {
        if (Interlocked.Exchange(ref _disposedFlag, 1) == 1) return;

        try {
            await base
                .DisposeAsyncCore()
                .ConfigureAwait(false);
        } catch (Exception e) {
            // Sem o Lavalink (fora do ar ou reiniciado), a classe base falha antes de sair do canal de voz
            logger.LogWarning("Lavalink não confirmou o fim do player na guild {GuildId}: {Erro}", GuildId, e.Message);
            await LeaveVoiceChannelAsync();
        }

        // Aqui vale esperar: no desligamento do bot, os botões precisam sair antes do processo encerrar
        EnqueueMessageUpdate(DisableControlsAsync);
        await _messageQueue;
    }

    private async Task LeaveVoiceChannelAsync() {
        try {
            await DiscordClient.SendVoiceUpdateAsync(GuildId, null);
        } catch (Exception e) {
            logger.LogError(e, "Não foi possível sair do canal de voz na guild {GuildId}", GuildId);
        }
    }

    // ---- Fila de atualizações da mensagem no Discord ----
    // Os eventos do Lavalink são processados um a um para todas as guilds, então as chamadas ao Discord
    // rodam fora desse fluxo. A fila mantém a ordem (remover botões antigos -> enviar nova mensagem).
    private void EnqueueMessageUpdate(Func<Task> update) {
        lock (_messageQueueGate) {
            _messageQueue = RunAfterAsync(_messageQueue, update);
        }
    }

    private async Task RunAfterAsync(Task previous, Func<Task> update) {
        await previous.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

        try {
            await update();
        } catch (Exception e) {
            logger.LogError(e, "Erro ao atualizar a mensagem do player na guild {GuildId}", GuildId);
        }
    }

    private EmbedProperties BuildEmbed(ITrackQueueItem item, bool includeNext) {
        var track = item.Track!;
        var fields = new List<EmbedFieldProperties>();

        if (item is RequestedTrackItem { RequesterId: var requesterId }) {
            // Menções dentro de embeds não notificam a pessoa
            fields.Add(new EmbedFieldProperties().WithName("Pedida por").WithValue($"<@{requesterId}>").WithInline());
        }

        if (includeNext && GetNextText() is { } next) {
            fields.Add(new EmbedFieldProperties().WithName("Próxima").WithValue(next).WithInline());
        }

        return new EmbedProperties()
            .WithColor(new Color(0, 200, 100))
            .WithTitle("Tocando agora 🎵")
            .WithDescription($"[{track.Title} | {FormatDuration(track.Duration)}]({track.Uri})")
            .WithThumbnail(new EmbedThumbnailProperties(track.ArtworkUri?.ToString() ?? ""))
            .WithFields(fields);
    }

    private string? GetNextText() {
        if (RepeatMode == TrackRepeatMode.Track) return "🔁 Esta música, em loop";
        if (Queue.Peek()?.Track is not { } next) return null;

        // O Discord recusa a mensagem inteira se um campo passar de 1024 caracteres
        var title = next.Title.Length > MaxNextTitleLength ? $"{next.Title[..MaxNextTitleLength]}…" : next.Title;
        return $"{title} | {FormatDuration(next.Duration)}";
    }

    public ActionRowProperties BuildControlRow() {
        var pauseStyle = State == PlayerState.Paused ? ButtonStyle.Success : ButtonStyle.Primary;
        var loopStyle = RepeatMode == TrackRepeatMode.Track ? ButtonStyle.Success : ButtonStyle.Primary;

        return new ActionRowProperties().WithComponents([
            new ButtonProperties("bt-skip", EmojiProperties.Standard("⏭️"), ButtonStyle.Primary),
            new ButtonProperties("bt-pausePlay", EmojiProperties.Standard("⏯️"), pauseStyle),
            new ButtonProperties("bt-shuffle", EmojiProperties.Standard("🔀"), ButtonStyle.Primary),
            new ButtonProperties("bt-loop", EmojiProperties.Standard("🔁"), loopStyle),
            new ButtonProperties("bt-stop", EmojiProperties.Standard("⏹️"), ButtonStyle.Danger),
        ]);
    }

    private async Task UpdateMessageAsync() {
        if (CurrentMessageId is null || _currentMessageItem is not { } item) return;

        await restClient.ModifyMessageAsync(_currentMessageChannelId, CurrentMessageId.Value, msg => msg
            .WithEmbeds([BuildEmbed(item, includeNext: true)])
            .WithComponents([BuildControlRow()]));
    }

    private async Task DisableControlsAsync() {
        if (CurrentMessageId is null || _currentMessageItem is not { } item) return;

        try {
            // A mensagem fica no histórico do chat, onde a "Próxima" deixaria de fazer sentido
            await restClient.ModifyMessageAsync(_currentMessageChannelId, CurrentMessageId.Value, msg => msg
                .WithEmbeds([BuildEmbed(item, includeNext: false)])
                .WithComponents([]));
        } catch (Exception e) {
            logger.LogError(e, "Não foi possível remover botões da mensagem {MessageId}", CurrentMessageId);
        } finally {
            CurrentMessageId = null;
            _currentMessageItem = null;
        }
    }

    // ---- Operações protegidas por lock ----
    public async Task SafeSkipAsync() {
        using var _ = await AcquireLockAsync();
        IsManualSkip = true;
        await SkipAsync();
    }
    
    public async Task SafeTogglePauseAsync() {
        using var _ = await AcquireLockAsync();

        if (State == PlayerState.Paused) {
            await ResumeAsync();
        } else {
            await PauseAsync();
        }

        EnqueueMessageUpdate(UpdateMessageAsync);
    }
    
    public async Task SafeShuffleAsync() {
        using var _ = await AcquireLockAsync();
        await Queue.ShuffleAsync();
        EnqueueMessageUpdate(UpdateMessageAsync);
    }

    public async Task SafeToggleLoopAsync() {
        using var _ = await AcquireLockAsync();
        RepeatMode = RepeatMode == TrackRepeatMode.Track ? TrackRepeatMode.None : TrackRepeatMode.Track;
        EnqueueMessageUpdate(UpdateMessageAsync);
    }
    
    public async Task SafeStopAsync() {
        using var _ = await AcquireLockAsync();
        await StopAsync();
    }
    
    public async Task SafeDisposeAsync() {
        using var _ = await AcquireLockAsync();
        await DisposeAsync();
    }
    
    /// <summary>Adiciona as faixas na fila e começa a tocar se o player estiver parado.</summary>
    /// <returns><c>true</c> se a reprodução foi iniciada por esta chamada.</returns>
    public async Task<bool> SafeEnqueueAndPlayAsync(IReadOnlyList<LavalinkTrack> tracks, ulong requesterId) {
        using var _ = await AcquireLockAsync();

        await Queue.AddRangeAsync(tracks.Select(t => new RequestedTrackItem(t, requesterId)).ToList());

        if (State != PlayerState.NotPlaying) {
            EnqueueMessageUpdate(UpdateMessageAsync);
            return false;
        }

        IsManualSkip = true;
        await SkipAsync();
        return true;
    }

    /// <summary>Encerra o player e devolve o estado necessário para recriá-lo.</summary>
    public async Task<PlayerSnapshot> SafeDetachAsync() {
        using var _ = await TryAcquireLockAsync();

        // Última posição informada pelo Lavalink; Position.Position continuaria avançando durante a queda
        var snapshot = new PlayerSnapshot(CurrentItem,
            Position?.UnstretchedRelativePosition ?? TimeSpan.Zero,
            Queue.ToList(),
            IsPaused,
            VoiceChannelId,
            TextChannelId);

        await DisposeAsync();
        return snapshot;
    }

    /// <summary>Retoma a música e a fila de um player anterior. O loop volta desligado.</summary>
    public async Task SafeRestoreAsync(PlayerSnapshot snapshot) {
        using var _ = await AcquireLockAsync();

        if (snapshot.Current is null || CurrentItem is not null) {
            // Nada tocava antes, ou um /play chegou primeiro: só devolve as faixas para a fila
            if (snapshot.Current is not null) await Queue.AddAsync(snapshot.Current);
            await Queue.AddRangeAsync(snapshot.Queue);
            EnqueueMessageUpdate(UpdateMessageAsync);
            return;
        }

        await Queue.AddRangeAsync(snapshot.Queue);
        await PlayAsync(snapshot.Current, enqueue: false, new TrackPlayProperties(StartPosition: snapshot.Position));

        if (snapshot.IsPaused) await PauseAsync();
    }

    /// <summary>Para eventos do Lavalink, que precisam ser processados mesmo se o lock não vier a tempo.</summary>
    private async Task<IDisposable?> TryAcquireLockAsync() {
        try {
            return await AcquireLockAsync();
        } catch (PlayerBusyException) {
            return null; // o timeout já foi registrado no log
        }
    }

    private async Task<IDisposable> AcquireLockAsync() {
        if (await _lock.WaitAsync(LockTimeout)) {
            return new LockReleaser(_lock);
        }

        logger.LogError("Timeout ao aguardar o lock do player na guild {GuildId}", GuildId);

        throw new PlayerBusyException(
            "O player está processando outra ação no momento. Tente novamente em instantes.");
    }
    
    private sealed class LockReleaser(SemaphoreSlim semaphore) : IDisposable {
        private int _released;

        public void Dispose() {
            if (Interlocked.Exchange(ref _released, 1) == 0) semaphore.Release();
        }
    }

    private static string FormatDuration(TimeSpan d) {
        if (d == TimeSpan.MaxValue) return "∞";
        if (d.Hours > 0) return $"{d.Hours}h {d.Minutes}m {d.Seconds}s";
        if (d.Minutes > 0) return $"{d.Minutes}m {d.Seconds}s";
        return $"{d.Seconds}s";
    }
}