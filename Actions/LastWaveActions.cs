using BarRaider.SdTools;
using LastWaveStreamDeck.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LastWaveStreamDeck.Actions;

[PluginActionId("com.lastwave.streamdeck.playpause")]
public sealed class LastWavePlayPauseAction : KeypadBase
{
    private sealed class PlayPauseSettings
    {
        [JsonProperty("playIconDataUri")]
        public string? PlayIconDataUri { get; set; }

        [JsonProperty("playIconName")]
        public string? PlayIconName { get; set; }

        [JsonProperty("pauseIconDataUri")]
        public string? PauseIconDataUri { get; set; }

        [JsonProperty("pauseIconName")]
        public string? PauseIconName { get; set; }

        [JsonProperty("iconScalePercent")]
        public int IconScalePercent { get; set; } = 46;
    }

    private readonly LastWaveSmtcService _smtc = LastWaveSmtcService.Instance;
    private readonly object _settingsLock = new();

    private byte[]? _customPlayIconBytes;
    private byte[]? _customPauseIconBytes;
    private int _iconScalePercent = 46;
    private int _settingsVersion;

    private int _isRefreshing;
    private string? _lastRenderSignature;
    private bool _titleCleared;

    public LastWavePlayPauseAction(ISDConnection connection, InitialPayload payload)
        : base(connection, payload)
    {
        ApplySettings(payload?.Settings);
        _ = RefreshAsync(forceRedraw: true);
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

            await RefreshAsync(forceRedraw: true).ConfigureAwait(false);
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
        await RefreshAsync(forceRedraw: false).ConfigureAwait(false);
    }

    public override async void ReceivedSettings(ReceivedSettingsPayload payload)
    {
        try
        {
            ApplySettings(payload?.Settings);
            await RefreshAsync(forceRedraw: true).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Instance.LogMessage(TracingLevel.ERROR, $"PlayPause ReceivedSettings failed: {ex}");
        }
    }

    public override void ReceivedGlobalSettings(ReceivedGlobalSettingsPayload payload)
    {
    }

    public override void Dispose()
    {
    }

    private void ApplySettings(JObject? rawSettings)
    {
        PlayPauseSettings parsed;
        try
        {
            parsed = rawSettings?.ToObject<PlayPauseSettings>() ?? new PlayPauseSettings();
        }
        catch
        {
            parsed = new PlayPauseSettings();
        }

        var playBytes = DecodeDataUri(parsed.PlayIconDataUri);
        var pauseBytes = DecodeDataUri(parsed.PauseIconDataUri);
        var scale = parsed.IconScalePercent is >= 25 and <= 75 ? parsed.IconScalePercent : 46;

        lock (_settingsLock)
        {
            _customPlayIconBytes = playBytes;
            _customPauseIconBytes = pauseBytes;
            _iconScalePercent = scale;
            _settingsVersion++;
        }
    }

    private async Task RefreshAsync(bool forceRedraw)
    {
        if (Interlocked.Exchange(ref _isRefreshing, 1) == 1)
        {
            return;
        }

        try
        {
            if (!_titleCleared)
            {
                _titleCleared = true;
                await Connection.SetTitleAsync(string.Empty).ConfigureAwait(false);
            }

            var state = await _smtc.GetStateAsync().ConfigureAwait(false);

            byte[]? playIconBytes;
            byte[]? pauseIconBytes;
            int iconScalePercent;
            int settingsVersion;

            lock (_settingsLock)
            {
                playIconBytes = _customPlayIconBytes;
                pauseIconBytes = _customPauseIconBytes;
                iconScalePercent = _iconScalePercent;
                settingsVersion = _settingsVersion;
            }

            var elapsedSec = (int)state.Elapsed.TotalSeconds;
            var durationSec = (int)state.Duration.TotalSeconds;
            var coverLength = state.CoverBytes?.Length ?? 0;

            var signature =
                $"{state.IsRunning}|{state.IsPlaying}|{state.Title}|{state.Artist}|{coverLength}|{elapsedSec}|{durationSec}|{state.HasTimeline}|{settingsVersion}";

            if (!forceRedraw && string.Equals(_lastRenderSignature, signature, StringComparison.Ordinal))
            {
                return;
            }

            _lastRenderSignature = signature;

            using var bitmap = PlayButtonRenderer.Render(
                state,
                playIconBytes,
                pauseIconBytes,
                iconScalePercent);

            await Connection.SetImageAsync(bitmap).ConfigureAwait(false);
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

    private static byte[]? DecodeDataUri(string? dataUri)
    {
        if (string.IsNullOrWhiteSpace(dataUri))
        {
            return null;
        }

        try
        {
            var commaIndex = dataUri.IndexOf(',');
            var base64 = commaIndex >= 0 ? dataUri[(commaIndex + 1)..] : dataUri;
            var bytes = Convert.FromBase64String(base64);
            return bytes.Length > 0 ? bytes : null;
        }
        catch
        {
            return null;
        }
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
