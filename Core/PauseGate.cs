using System.Threading;
using System.Threading.Tasks;

namespace Core
{
    /// A latch the download workers await at safe points, so a run can be held in place without
    /// losing what it already fetched. Pausing never interrupts a request that is mid flight,
    /// it only stops the next one from starting
    public sealed class PauseGate
    {
        private readonly object gate = new();
        private TaskCompletionSource? held;

        public bool IsPaused
        {
            get { lock (gate) return held != null; }
        }

        public void Pause()
        {
            lock (gate)
                held ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void Resume()
        {
            TaskCompletionSource? release;
            lock (gate)
            {
                release = held;
                held = null;
            }
            release?.TrySetResult();
        }

        /// Completes straight away unless paused, and then only once resumed or cancelled
        public Task WaitAsync(CancellationToken ct)
        {
            Task waiting;
            lock (gate)
            {
                if (held == null) return Task.CompletedTask;
                waiting = held.Task;
            }
            return waiting.WaitAsync(ct);
        }
    }
}
