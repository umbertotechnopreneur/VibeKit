namespace VibeKit.StudioControls.Core;

public sealed partial class StudioLiveModel
{
    /// <summary>Consume one accepted Stop. The caller holds the session's OBS operation slot.</summary>
    public async Task<StudioStatus> ExecuteRequestedStopAsync(StudioService service, CancellationToken token)
    {
        MarkStopSent();
        try
        {
            var result = await service.SetRecordingAsync(false, token).ConfigureAwait(false);
            FinishStop(result);
            return result;
        }
        catch (ObsRequestException)
        {
            // OBS answered with an explicit rejection. A command was sent and its outcome is known.
            lock (gate) phase = StopPhase.Rejected;
            throw;
        }
        catch (Exception error)
        {
            // ObsClient wraps a timeout or disconnect after the send began with RequestSent=true.
            // A bare cancellation comes from waiting for the service/client slot before dispatch.
            FailStop(error is ObsConnectionException { RequestSent: true });
            throw;
        }
    }
}
