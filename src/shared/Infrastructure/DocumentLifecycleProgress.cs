using System;

namespace RvtMcp.Plugin
{
    internal sealed class DocumentLifecycleProgressSnapshot
    {
        public string OperationId { get; internal set; }
        public string Action { get; internal set; }
        public string Caption { get; internal set; }
        public int LowerRange { get; internal set; }
        public int UpperRange { get; internal set; }
        public int Position { get; internal set; }
        public double? Percent { get; internal set; }
        public string Stage { get; internal set; }
        public long Sequence { get; internal set; }
        public DateTime LastActivityUtc { get; internal set; }
        public long MaxSilenceMilliseconds { get; internal set; }
        public bool AwaitingUserDecision { get; internal set; }
        public string DialogId { get; internal set; }
        public string DialogType { get; internal set; }
        public string DialogMessage { get; internal set; }
        public DateTime? UserDecisionRequestedUtc { get; internal set; }
    }

    internal sealed class DocumentLifecycleProgressTracker
    {
        private readonly object _sync = new object();
        private readonly string _operationId;
        private readonly string _action;
        private string _caption;
        private int _lowerRange;
        private int _upperRange;
        private int _position;
        private string _stage;
        private long _sequence;
        private DateTime _lastActivityUtc;
        private long _maxSilenceMilliseconds;
        private bool _awaitingUserDecision;
        private string _dialogId;
        private string _dialogType;
        private string _dialogMessage;
        private DateTime? _userDecisionRequestedUtc;

        internal DocumentLifecycleProgressTracker(string operationId, string action, DateTime startedUtc)
        {
            _operationId = operationId;
            _action = action;
            _stage = "Queued";
            _lastActivityUtc = startedUtc;
        }

        internal void Update(string caption, int lowerRange, int upperRange, int position, string stage, DateTime activityUtc)
        {
            lock (_sync)
            {
                _caption = caption;
                _lowerRange = lowerRange;
                _upperRange = upperRange;
                _position = position;
                _stage = stage;
                RecordRevitActivity(activityUtc);
                _sequence++;
            }
        }

        internal void Touch(string stage, DateTime activityUtc)
        {
            lock (_sync)
            {
                _stage = stage;
                RecordRevitActivity(activityUtc);
                _sequence++;
            }
        }

        internal void AwaitUserDecision(
            string dialogId,
            string dialogType,
            string dialogMessage,
            DateTime requestedUtc)
        {
            lock (_sync)
            {
                if (_awaitingUserDecision)
                    _lastActivityUtc = requestedUtc;
                else
                    RecordActivity(requestedUtc);
                _stage = "AwaitingUserDecision";
                _awaitingUserDecision = true;
                _dialogId = dialogId;
                _dialogType = dialogType;
                _dialogMessage = dialogMessage;
                _userDecisionRequestedUtc = requestedUtc;
                _sequence++;
            }
        }

        internal DocumentLifecycleProgressSnapshot Snapshot()
        {
            lock (_sync)
            {
                return new DocumentLifecycleProgressSnapshot
                {
                    OperationId = _operationId,
                    Action = _action,
                    Caption = _caption,
                    LowerRange = _lowerRange,
                    UpperRange = _upperRange,
                    Position = _position,
                    Percent = CalculatePercent(_lowerRange, _upperRange, _position),
                    Stage = _stage,
                    Sequence = _sequence,
                    LastActivityUtc = _lastActivityUtc,
                    MaxSilenceMilliseconds = _maxSilenceMilliseconds,
                    AwaitingUserDecision = _awaitingUserDecision,
                    DialogId = _dialogId,
                    DialogType = _dialogType,
                    DialogMessage = _dialogMessage,
                    UserDecisionRequestedUtc = _userDecisionRequestedUtc
                };
            }
        }

        private void RecordRevitActivity(DateTime activityUtc)
        {
            if (_awaitingUserDecision)
            {
                _awaitingUserDecision = false;
                _dialogId = null;
                _dialogType = null;
                _dialogMessage = null;
                _userDecisionRequestedUtc = null;
                _lastActivityUtc = activityUtc;
                return;
            }

            RecordActivity(activityUtc);
        }

        private void RecordActivity(DateTime activityUtc)
        {
            var silence = activityUtc - _lastActivityUtc;
            if (silence > TimeSpan.Zero)
                _maxSilenceMilliseconds = Math.Max(_maxSilenceMilliseconds, (long)silence.TotalMilliseconds);
            _lastActivityUtc = activityUtc;
        }

        internal static double? CalculatePercent(int lowerRange, int upperRange, int position)
        {
            if (upperRange <= lowerRange) return null;
            var bounded = Math.Max(lowerRange, Math.Min(position, upperRange));
            return Math.Round((bounded - lowerRange) * 100d / (upperRange - lowerRange), 2);
        }
    }

    internal static class DocumentLifecycleInactivityPolicy
    {
        internal static bool HasExpired(
            DocumentLifecycleProgressSnapshot progress,
            DateTime nowUtc,
            TimeSpan inactivityTimeout) =>
            progress != null &&
            !progress.AwaitingUserDecision &&
            nowUtc - progress.LastActivityUtc >= inactivityTimeout;
    }

    /// <summary>
    /// Request-scoped progress source used by pipe/TCP waits. Unlike the UI
    /// coordinator it also covers lifecycle handlers (notably save) that execute
    /// synchronously inside the original ExternalEvent.
    /// </summary>
    internal static class DocumentLifecycleTransportActivity
    {
        private static readonly object Sync = new object();
        private static string _requestId;
        private static DocumentLifecycleProgressTracker _tracker;

        internal static void Begin(string requestId, string command)
        {
            lock (Sync)
            {
                _requestId = requestId;
                _tracker = new DocumentLifecycleProgressTracker(requestId, command, DateTime.UtcNow);
            }
        }

        internal static void Observe(string caption, int lowerRange, int upperRange, int position, string stage, DateTime activityUtc)
        {
            lock (Sync) _tracker?.Update(caption, lowerRange, upperRange, position, stage, activityUtc);
        }

        internal static void Touch(string stage, DateTime activityUtc)
        {
            lock (Sync) _tracker?.Touch(stage, activityUtc);
        }

        internal static void AwaitUserDecision(
            string dialogId,
            string dialogType,
            string dialogMessage,
            DateTime requestedUtc)
        {
            lock (Sync) _tracker?.AwaitUserDecision(
                dialogId, dialogType, dialogMessage, requestedUtc);
        }

        internal static DocumentLifecycleProgressSnapshot Snapshot()
        {
            lock (Sync) return _tracker?.Snapshot();
        }

        internal static void End(string requestId)
        {
            lock (Sync)
            {
                if (!string.Equals(_requestId, requestId, StringComparison.Ordinal)) return;
                _requestId = null;
                _tracker = null;
            }
        }
    }
}
