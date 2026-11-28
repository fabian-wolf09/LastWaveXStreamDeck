using BarRaider.SdTools;
using LastWaveStreamDeck.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LastWaveStreamDeck.Actions;

[PluginActionId("com.lastwave.streamdeck.playpause")]
public sealed class LastWavePlayPauseAction : KeypadBase
{
    private const string ModeNative = "native";
    private const string ModeOverlay = "overlay";
    private const int MaxNativeTitleLength = 12;

    private sealed class PlayPauseSettings
    {
        [JsonProperty("displayMode")]
        public string? DisplayMode { get; set; }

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

    private string _displayMode = ModeNative;
    private byte[]? _customPlayIconBytes;
    private byte[]? _customPauseIconBytes;
    private int _iconScalePercent = 46;
    private int _settingsVersion;

    private int _isRefreshing;
    private string? _lastRenderSignature;
    private string? _lastTitle;
    private uint? _lastState;
    private bool _hasCustomRenderedImage;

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
            else
            {
                await Task.Delay(150).ConfigureAwait(false);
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

        var mode = parsed.DisplayMode?.Trim().ToLowerInvariant() switch
        {
            ModeNative => ModeNative,
            ModeOverlay => ModeOverlay,
            _ => (playBytes is not null || pauseBytes is not null) ? ModeOverlay : ModeNative
        };

        lock (_settingsLock)
        {
            _displayMode = mode;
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
            var state = await _smtc.GetStateAsync().ConfigureAwait(false);

            string displayMode;
            byte[]? playIconBytes;
            byte[]? pauseIconBytes;
            int iconScalePercent;
            int settingsVersion;

            lock (_settingsLock)
            {
                displayMode = _displayMode;
                playIconBytes = _customPlayIconBytes;
                pauseIconBytes = _customPauseIconBytes;
                iconScalePercent = _iconScalePercent;
                settingsVersion = _settingsVersion;
            }

            // State 0 = Play (when paused/offline), State 1 = Pause (when playing).
            var targetState = state.IsRunning && state.IsPlaying ? 1u : 0u;
            if (forceRedraw || _lastState != targetState)
            {
                _lastState = targetState;
                await Connection.SetStateAsync(targetState).ConfigureAwait(false);
            }

            if (string.Equals(displayMode, ModeNative, StringComparison.Ordinal))
            {
                await RenderNativeModeAsync(state, forceRedraw).ConfigureAwait(false);
                return;
            }

            await RenderOverlayModeAsync(
                state,
                playIconBytes,
                pauseIconBytes,
                iconScalePercent,
                settingsVersion,
                forceRedraw).ConfigureAwait(false);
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

    private async Task RenderNativeModeAsync(LastWavePlaybackState state, bool forceRedraw)
    {
        if (_hasCustomRenderedImage || forceRedraw)
        {
            if (_hasCustomRenderedImage)
            {
                await Connection.SetDefaultImageAsync().ConfigureAwait(false);
                _hasCustomRenderedImage = false;
                _lastRenderSignature = null;
            }
        }

        var title = FormatNativeTitle(state);
        if (forceRedraw || !string.Equals(_lastTitle, title, StringComparison.Ordinal))
        {
            _lastTitle = title;
            await Connection.SetTitleAsync(title).ConfigureAwait(false);
        }
    }

    private async Task RenderOverlayModeAsync(
        LastWavePlaybackState state,
        byte[]? playIconBytes,
        byte[]? pauseIconBytes,
        int iconScalePercent,
        int settingsVersion,
        bool forceRedraw)
    {
        if (!string.Equals(_lastTitle, string.Empty, StringComparison.Ordinal))
        {
            _lastTitle = string.Empty;
            await Connection.SetTitleAsync(string.Empty).ConfigureAwait(false);
        }

        var elapsedSec = (int)state.Elapsed.TotalSeconds;
        var durationSec = (int)state.Duration.TotalSeconds;
        var coverLength = state.CoverBytes?.Length ?? 0;

        var signature =
            $"overlay|{state.IsRunning}|{state.IsPlaying}|{state.Title}|{state.Artist}|{coverLength}|{elapsedSec}|{durationSec}|{state.HasTimeline}|{settingsVersion}";

        if (!forceRedraw && _hasCustomRenderedImage && string.Equals(_lastRenderSignature, signature, StringComparison.Ordinal))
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
        _hasCustomRenderedImage = true;
    }

    private static string FormatNativeTitle(LastWavePlaybackState state)
    {
        if (!state.IsRunning)
        {
            return "LastWave\nOffline";
        }

        var shortTitle = TruncateTitle(state.Title, MaxNativeTitleLength);
        if (string.IsNullOrEmpty(shortTitle))
        {
            shortTitle = "LastWave";
        }

        var timeText = FormatCompactTime(state);
        return string.IsNullOrEmpty(timeText)
            ? shortTitle
            : $"{shortTitle}\n{timeText}";
    }

    private static string FormatCompactTime(LastWavePlaybackState state)
    {
        if (state.HasTimeline && state.Duration > TimeSpan.Zero)
        {
            var useHours = state.Duration.TotalHours >= 1 || state.Elapsed.TotalHours >= 1;
            var sep = useHours ? "/" : " / ";
            return $"{FormatTimeSpan(state.Elapsed, useHours)}{sep}{FormatTimeSpan(state.Duration, useHours)}";
        }

        if (state.Elapsed > TimeSpan.Zero)
        {
            return FormatTimeSpan(state.Elapsed, state.Elapsed.TotalHours >= 1);
        }

        return string.Empty;
    }

    private static string FormatTimeSpan(TimeSpan time, bool includeHours)
    {
        if (time < TimeSpan.Zero)
        {
            time = TimeSpan.Zero;
        }

        return includeHours
            ? $"{(int)time.TotalHours}:{time.Minutes:D2}:{time.Seconds:D2}"
            : $"{(int)time.TotalMinutes}:{time.Seconds:D2}";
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
