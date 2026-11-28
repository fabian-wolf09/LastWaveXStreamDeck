using BarRaider.SdTools;
using LastWaveStreamDeck.Services;

namespace LastWaveStreamDeck.Actions;

[PluginActionId("com.lastwave.streamdeck.playpause")]
public sealed class LastWavePlayPauseAction : KeypadBase
{
    private const int MaxTitleLength = 12;

    private readonly LastWaveSmtcService _smtc = LastWaveSmtcService.Instance;
    private int _isRefreshing;
    private string? _lastTitle;
    private string? _lastCoverDataUri;
    private bool _hasCustomImage;

    public LastWavePlayPauseAction(ISDConnection connection, InitialPayload payload)
        : base(connection, payload)
    {
        _ = RefreshAsync();
    }

    public override async void KeyPressed(KeyPayload payload)
    {
        try
        {
            var success = await _smtc.TogglePlayPauseAsync().ConfigureAwait(false);
            if (!success)
            {
                await Connection.ShowAlert().ConfigureAwait(false);
            }

            await RefreshAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Instance.LogMessage(TracingLevel.ERROR, $"PlayPause KeyPressed failed: {ex}");
        }
    }

    public override void KeyReleased(KeyPayload payload)
    {
    }

    public override async void OnTick()
    {
        await RefreshAsync().ConfigureAwait(false);
    }

    public override void ReceivedSettings(ReceivedSettingsPayload payload)
    {
    }

    public override void ReceivedGlobalSettings(ReceivedGlobalSettingsPayload payload)
    {
    }

    public override void Dispose()
    {
    }

    private async Task RefreshAsync()
    {
        if (Interlocked.Exchange(ref _isRefreshing, 1) == 1)
        {
            return;
        }

        try
        {
            var state = await _smtc.GetStateAsync().ConfigureAwait(false);

            if (!state.IsRunning)
            {
                if (_hasCustomImage)
                {
                    await Connection.SetDefaultImageAsync().ConfigureAwait(false);
                    _hasCustomImage = false;
                    _lastCoverDataUri = null;
                }

                await UpdateTitleIfChangedAsync("LastWave\nOffline").ConfigureAwait(false);
                return;
            }

            if (!string.IsNullOrEmpty(state.CoverDataUri))
            {
                if (!string.Equals(_lastCoverDataUri, state.CoverDataUri, StringComparison.Ordinal))
                {
                    await Connection.SetImageAsync(state.CoverDataUri).ConfigureAwait(false);
                    _lastCoverDataUri = state.CoverDataUri;
                    _hasCustomImage = true;
                }
            }
            else if (_hasCustomImage)
            {
                await Connection.SetDefaultImageAsync().ConfigureAwait(false);
                _hasCustomImage = false;
                _lastCoverDataUri = null;
            }

            var symbol = state.IsPlaying ? "▶" : "⏸";
            var shortTitle = TruncateTitle(state.Title, MaxTitleLength);
            var displayTitle = string.IsNullOrEmpty(shortTitle)
                ? $"{symbol}\nLastWave"
                : $"{symbol} {shortTitle}";

            await UpdateTitleIfChangedAsync(displayTitle).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Instance.LogMessage(TracingLevel.ERROR, $"PlayPause Refresh failed: {ex}");
        }
        finally
        {
            Interlocked.Exchange(ref _isRefreshing, 0);
        }
    }

    private async Task UpdateTitleIfChangedAsync(string title)
    {
        if (string.Equals(_lastTitle, title, StringComparison.Ordinal))
        {
            return;
        }

        _lastTitle = title;
        await Connection.SetTitleAsync(title).ConfigureAwait(false);
    }

    private static string TruncateTitle(string title, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var trimmed = title.Trim();
        if (trimmed.Length <= maxLength)
        {
            return trimmed;
        }

        return $"{trimmed[..(maxLength - 1)].TrimEnd()}…";
    }
}

[PluginActionId("com.lastwave.streamdeck.next")]
public sealed class LastWaveNextAction : KeypadBase
{
    private readonly LastWaveSmtcService _smtc = LastWaveSmtcService.Instance;

    public LastWaveNextAction(ISDConnection connection, InitialPayload payload)
        : base(connection, payload)
    {
    }

    public override async void KeyPressed(KeyPayload payload)
    {
        try
        {
            var success = await _smtc.NextAsync().ConfigureAwait(false);
            if (!success)
            {
                await Connection.ShowAlert().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.LogMessage(TracingLevel.ERROR, $"Next KeyPressed failed: {ex}");
        }
    }

    public override void KeyReleased(KeyPayload payload)
    {
    }

    public override void OnTick()
    {
    }

    public override void ReceivedSettings(ReceivedSettingsPayload payload)
    {
    }

    public override void ReceivedGlobalSettings(ReceivedGlobalSettingsPayload payload)
    {
    }

    public override void Dispose()
    {
    }
}

[PluginActionId("com.lastwave.streamdeck.previous")]
public sealed class LastWavePreviousAction : KeypadBase
{
    private readonly LastWaveSmtcService _smtc = LastWaveSmtcService.Instance;

    public LastWavePreviousAction(ISDConnection connection, InitialPayload payload)
        : base(connection, payload)
    {
    }

    public override async void KeyPressed(KeyPayload payload)
    {
        try
        {
            var success = await _smtc.PreviousAsync().ConfigureAwait(false);
            if (!success)
            {
                await Connection.ShowAlert().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.LogMessage(TracingLevel.ERROR, $"Previous KeyPressed failed: {ex}");
        }
    }

    public override void KeyReleased(KeyPayload payload)
    {
    }

    public override void OnTick()
    {
    }

    public override void ReceivedSettings(ReceivedSettingsPayload payload)
    {
    }

    public override void ReceivedGlobalSettings(ReceivedGlobalSettingsPayload payload)
    {
    }

    public override void Dispose()
    {
    }
}

public abstract class LastWaveVolumeStepActionBase : KeypadBase
{
    private static readonly TimeSpan TitleDisplayDuration = TimeSpan.FromSeconds(2);

    private readonly LastWaveWasapiService _wasapi = LastWaveWasapiService.Instance;
    private readonly float _delta;
    private DateTime? _clearTitleAtUtc;

    protected LastWaveVolumeStepActionBase(ISDConnection connection, InitialPayload payload, float delta)
        : base(connection, payload)
    {
        _delta = delta;
    }

    public override async void KeyPressed(KeyPayload payload)
    {
        try
        {
            var status = _wasapi.ChangeVolume(_delta);
            if (!status.IsFound)
            {
                await Connection.SetTitleAsync("Offline").ConfigureAwait(false);
                _clearTitleAtUtc = DateTime.UtcNow.Add(TitleDisplayDuration);
                await Connection.ShowAlert().ConfigureAwait(false);
                return;
            }

            await Connection.SetTitleAsync($"{status.VolumePercent}%").ConfigureAwait(false);
            _clearTitleAtUtc = DateTime.UtcNow.Add(TitleDisplayDuration);
        }
        catch (Exception ex)
        {
            Logger.Instance.LogMessage(TracingLevel.ERROR, $"VolumeStep KeyPressed failed: {ex}");
        }
    }

    public override void KeyReleased(KeyPayload payload)
    {
    }

    public override async void OnTick()
    {
        if (_clearTitleAtUtc is null || DateTime.UtcNow < _clearTitleAtUtc.Value)
        {
            return;
        }

        _clearTitleAtUtc = null;

        try
        {
            await Connection.SetTitleAsync(string.Empty).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Instance.LogMessage(TracingLevel.ERROR, $"VolumeStep OnTick failed: {ex}");
        }
    }

    public override void ReceivedSettings(ReceivedSettingsPayload payload)
    {
    }

    public override void ReceivedGlobalSettings(ReceivedGlobalSettingsPayload payload)
    {
    }

    public override void Dispose()
    {
    }
}

[PluginActionId("com.lastwave.streamdeck.volup")]
public sealed class LastWaveVolumeUpAction : LastWaveVolumeStepActionBase
{
    public LastWaveVolumeUpAction(ISDConnection connection, InitialPayload payload)
        : base(connection, payload, 0.05f)
    {
    }
}

[PluginActionId("com.lastwave.streamdeck.voldown")]
public sealed class LastWaveVolumeDownAction : LastWaveVolumeStepActionBase
{
    public LastWaveVolumeDownAction(ISDConnection connection, InitialPayload payload)
        : base(connection, payload, -0.05f)
    {
    }
}

[PluginActionId("com.lastwave.streamdeck.mute")]
public sealed class LastWaveMuteAction : KeypadBase
{
    private readonly LastWaveWasapiService _wasapi = LastWaveWasapiService.Instance;
    private int _isRefreshing;
    private string? _lastTitle;

    public LastWaveMuteAction(ISDConnection connection, InitialPayload payload)
        : base(connection, payload)
    {
        _ = UpdateDisplayAsync(_wasapi.GetStatus());
    }

    public override async void KeyPressed(KeyPayload payload)
    {
        try
        {
            var status = _wasapi.ToggleMute();
            await UpdateDisplayAsync(status).ConfigureAwait(false);

            if (!status.IsFound)
            {
                await Connection.ShowAlert().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.LogMessage(TracingLevel.ERROR, $"Mute KeyPressed failed: {ex}");
        }
    }

    public override void KeyReleased(KeyPayload payload)
    {
    }

    public override async void OnTick()
    {
        if (Interlocked.Exchange(ref _isRefreshing, 1) == 1)
        {
            return;
        }

        try
        {
            var status = _wasapi.GetStatus();
            await UpdateDisplayAsync(status).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Instance.LogMessage(TracingLevel.ERROR, $"Mute OnTick failed: {ex}");
        }
        finally
        {
            Interlocked.Exchange(ref _isRefreshing, 0);
        }
    }

    public override void ReceivedSettings(ReceivedSettingsPayload payload)
    {
    }

    public override void ReceivedGlobalSettings(ReceivedGlobalSettingsPayload payload)
    {
    }

    public override void Dispose()
    {
    }

    private async Task UpdateDisplayAsync(LastWaveAudioStatus status)
    {
        var title = !status.IsFound
            ? "Offline"
            : status.IsMuted
                ? "MUTED"
                : $"{status.VolumePercent}%";

        if (string.Equals(_lastTitle, title, StringComparison.Ordinal))
        {
            return;
        }

        _lastTitle = title;
        await Connection.SetTitleAsync(title).ConfigureAwait(false);
    }
}
