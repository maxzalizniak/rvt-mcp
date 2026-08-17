using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace RvtMcp.Plugin
{
    internal static class TransportRequestWaiter
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(30);

        internal static bool Wait(
            Task<string> completion,
            string requestId,
            string command,
            int timeoutSeconds,
            Action<string> writeProgressFrame)
        {
            if (!TransportRequestTimeoutPolicy.IsDocumentLifecycleCommand(command))
                return completion.Wait(TimeSpan.FromSeconds(timeoutSeconds));

            var requestStartedUtc = DateTime.UtcNow;
            var lastFrameUtc = DateTime.MinValue;
            long lastSequence = long.MinValue;

            while (!completion.Wait(PollInterval))
            {
                var now = DateTime.UtcNow;
                var progress = DocumentLifecycleTransportActivity.Snapshot();
                var lastActivityUtc = progress?.LastActivityUtc ?? requestStartedUtc;
                var changed = progress != null && progress.Sequence != lastSequence;

                if (progress != null && (changed || now - lastFrameUtc >= HeartbeatInterval))
                {
                    try
                    {
                        writeProgressFrame?.Invoke(JsonConvert.SerializeObject(new
                        {
                            id = requestId,
                            type = "progress",
                            progress = new
                            {
                                operation_id = progress.OperationId,
                                action = progress.Action,
                                caption = progress.Caption,
                                lower_range = progress.LowerRange,
                                upper_range = progress.UpperRange,
                                position = progress.Position,
                                percent = progress.Percent,
                                stage = progress.Stage,
                                sequence = progress.Sequence,
                                last_activity_utc = progress.LastActivityUtc,
                                max_silence_ms = progress.MaxSilenceMilliseconds,
                                awaiting_user_decision = progress.AwaitingUserDecision,
                                dialog_id = progress.DialogId,
                                dialog_type = progress.DialogType,
                                dialog_message = progress.DialogMessage,
                                user_decision_requested_utc = progress.UserDecisionRequestedUtc
                            }
                        }));
                        lastFrameUtc = now;
                        lastSequence = progress.Sequence;
                    }
                    catch
                    {
                        // The final response write remains the transport's authority for
                        // deciding whether the client connection is still usable.
                    }
                }

                if (progress?.AwaitingUserDecision != true &&
                    now - lastActivityUtc >= TimeSpan.FromSeconds(timeoutSeconds))
                    return false;
            }

            return true;
        }
    }
}
