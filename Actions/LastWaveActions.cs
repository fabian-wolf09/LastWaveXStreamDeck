using BarRaider.SdTools;
using LastWaveStreamDeck.Services;

namespace LastWaveStreamDeck.Actions;

public abstract class LastWaveTileActionBase : KeypadBase
{
    protected readonly LastWaveTileLayoutManager LayoutManager = LastWaveTileLayoutManager.Instance;
    protected readonly string ContextId;

    protected LastWaveTileActionBase(
        ISDConnection connection,
        InitialPayload payload,
        LastWaveActionKind kind)
        : base(connection, payload)
    {
        ContextId = connection.ContextId;

        var coords = payload?.Coordinates;
        LayoutManager.Register(new TileRegistration
        {
            ContextId = connection.ContextId,
            DeviceId = connection.DeviceId ?? string.Empty,
            Column = coords?.Column ?? 0,
            Row = coords?.Row ?? 0,
            HasCoordinates = coords is not null,
            Kind = kind,
            Connection = connection
        });
    }

    public override void KeyReleased(KeyPayload payload)
    {
    }

    public override async void OnTick()
    {
        try
        {
            await LayoutManager.NotifyTickAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Instance.LogMessage(TracingLevel.ERROR, $"OnTick failed: {ex}");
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
        LayoutManager.Unregister(ContextId);
    }
}

[PluginActionId("com.lastwave.streamdeck.playpause")]
public sealed class LastWavePlayPauseAction : LastWaveTileActionBase
{
    private readonly LastWaveSmtcService _smtc = LastWaveSmtcService.Instance;

    public LastWavePlayPauseAction(ISDConnection connection, InitialPayload payload)
        : base(connection, payload, LastWaveActionKind.PlayPause)
    {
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
                await Task.Delay(120).ConfigureAwait(false);
            }

            await LayoutManager.RequestRefreshAsync(force: true).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Instance.LogMessage(TracingLevel.ERROR, $"PlayPause KeyPressed failed: {ex}");
        }
    }
}

[PluginActionId("com.lastwave.streamdeck.next")]
public sealed class LastWaveNextAction : LastWaveTileActionBase
{
    private readonly LastWaveSmtcService _smtc = LastWaveSmtcService.Instance;

    public LastWaveNextAction(ISDConnection connection, InitialPayload payload)
        : base(connection, payload, LastWaveActionKind.Next)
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
            else
            {
                await Task.Delay(150).ConfigureAwait(false);
                await LayoutManager.RequestRefreshAsync(force: true).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.LogMessage(TracingLevel.ERROR, $"Next KeyPressed failed: {ex}");
        }
    }
}

[PluginActionId("com.lastwave.streamdeck.previous")]
public sealed class LastWavePreviousAction : LastWaveTileActionBase
{
    private readonly LastWaveSmtcService _smtc = LastWaveSmtcService.Instance;

    public LastWavePreviousAction(ISDConnection connection, InitialPayload payload)
        : base(connection, payload, LastWaveActionKind.Previous)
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
            else
            {
                await Task.Delay(150).ConfigureAwait(false);
                await LayoutManager.RequestRefreshAsync(force: true).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.LogMessage(TracingLevel.ERROR, $"Previous KeyPressed failed: {ex}");
        }
    }
}

public abstract class LastWaveVolumeStepActionBase : LastWaveTileActionBase
{
    private static readonly TimeSpan LabelDisplayDuration = TimeSpan.FromSeconds(2);

    private readonly LastWaveWasapiService _wasapi = LastWaveWasapiService.Instance;
    private readonly float _delta;

    protected LastWaveVolumeStepActionBase(
        ISDConnection connection,
        InitialPayload payload,
        LastWaveActionKind kind,
        float delta)
        : base(connection, payload, kind)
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
                LayoutManager.SetTransientLabel(ContextId, "Offline", LabelDisplayDuration);
                await Connection.ShowAlert().ConfigureAwait(false);
                return;
            }

            LayoutManager.SetTransientLabel(ContextId, $"{status.VolumePercent}%", LabelDisplayDuration);
        }
        catch (Exception ex)
        {
            Logger.Instance.LogMessage(TracingLevel.ERROR, $"VolumeStep KeyPressed failed: {ex}");
        }
    }
}

[PluginActionId("com.lastwave.streamdeck.volup")]
public sealed class LastWaveVolumeUpAction : LastWaveVolumeStepActionBase
{
    public LastWaveVolumeUpAction(ISDConnection connection, InitialPayload payload)
        : base(connection, payload, LastWaveActionKind.VolumeUp, 0.05f)
    {
    }
}

[PluginActionId("com.lastwave.streamdeck.voldown")]
public sealed class LastWaveVolumeDownAction : LastWaveVolumeStepActionBase
{
    public LastWaveVolumeDownAction(ISDConnection connection, InitialPayload payload)
        : base(connection, payload, LastWaveActionKind.VolumeDown, -0.05f)
    {
    }
}

[PluginActionId("com.lastwave.streamdeck.mute")]
public sealed class LastWaveMuteAction : LastWaveTileActionBase
{
    private readonly LastWaveWasapiService _wasapi = LastWaveWasapiService.Instance;

    public LastWaveMuteAction(ISDConnection connection, InitialPayload payload)
        : base(connection, payload, LastWaveActionKind.Mute)
    {
    }

    public override async void KeyPressed(KeyPayload payload)
    {
        try
        {
            var status = _wasapi.ToggleMute();
            await LayoutManager.RequestRefreshAsync(force: true).ConfigureAwait(false);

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
}
