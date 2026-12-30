using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    // A job's heartbeat. Every sign of life (a line of helper output, a progress step, a file that grew) pulses it.
    // The helper runner and the queue guard both read it, so a helper that goes quiet is noticed in one place.
    sealed class Beat
    {
        long last = Stopwatch.GetTimestamp();
        readonly HashSet<int> pids = new HashSet<int>();

        [ThreadStatic] public static Beat Current;   // the job running on this thread, if a guard started it

        public void Pulse() => Interlocked.Exchange(ref last, Stopwatch.GetTimestamp());
        public double IdleSeconds => (Stopwatch.GetTimestamp() - Interlocked.Read(ref last)) / (double)Stopwatch.Frequency;
        public string Tool = "";   // the helper it is waiting on, for the message

        public void Add(int pid) { lock (pids) pids.Add(pid); }
        public void Remove(int pid) { lock (pids) pids.Remove(pid); }
        public void KillAll()
        {
            int[] all; lock (pids) { all = new int[pids.Count]; pids.CopyTo(all); pids.Clear(); }
            foreach (var p in all) Proc.KillTree(p);
        }
    }

    // How a guarded job ended.
    sealed class GuardEnd
    {
        public Exception Error;          // what the job threw (null = it finished)
        public bool Cancelled;           // stopped or removed by the user
        public bool Stalled;             // no sign of life for too long
        public bool Abandoned;           // it didn't wind down after being stopped: the queue moved on without it
        public string Tool = "";         // the helper it was waiting on
        public bool Finished => Error == null && !Cancelled && !Stalled;
        public string StalledText => (Tool.Length > 0 ? Tool : "A helper") + " stopped responding, so Refill stopped it. Pick Try again.";
    }

    // Runs one queued job so that it can never hold the queue: it goes on its own thread, a quiet helper is stopped,
    // and a job that was stopped (or removed) and still doesn't return is let go of, so the next one starts.
    static class Guard
    {
        public static double IdleSeconds = 300;    // no output, no progress, no growing file for this long = stuck (apart from each helper's own hard cap)
        public static double GraceSeconds = 4;     // after Stop: how long the job gets to wind down before the queue moves on anyway

        // shouldStop: asked about once a second; true = stop it now (it was cancelled or removed in another window)
        public static GuardEnd Run(Beat beat, CancellationTokenSource cts, Action<CancellationToken> work, double? idleSeconds = null, Func<bool> shouldStop = null)
        {
            double idle = idleSeconds ?? IdleSeconds;
            var end = new GuardEnd();
            var token = cts.Token;
            var task = new Task(() => { Beat.Current = beat; try { work(token); } finally { Beat.Current = null; } }, TaskCreationOptions.LongRunning);
            task.Start();
            DateTime? stopAt = null;
            var lastAsk = DateTime.UtcNow;
            var one = new[] { task };
            while (Task.WaitAny(one, 100) < 0)   // WaitAny never throws for a job that failed (Wait would): the failure is read below
            {
                if (shouldStop != null && !token.IsCancellationRequested && (DateTime.UtcNow - lastAsk).TotalSeconds >= 1)
                {
                    lastAsk = DateTime.UtcNow;
                    bool stop = false; try { stop = shouldStop(); } catch (Exception hid) { Log.Hidden(hid); }
                    if (stop) { try { cts.Cancel(); } catch (Exception hid) { Log.Hidden(hid); } }
                }
                if (token.IsCancellationRequested)
                {
                    if (stopAt == null) { stopAt = DateTime.UtcNow; beat.KillAll(); }   // its helpers go at once, whatever the job does next
                    else if ((DateTime.UtcNow - stopAt.Value).TotalSeconds > GraceSeconds)
                    {
                        beat.KillAll();   // one it started meanwhile
                        end.Abandoned = true; end.Cancelled = !end.Stalled; end.Tool = beat.Tool;
                        task.ContinueWith(t => { var _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);   // a late failure is nobody's news
                        return end;
                    }
                    continue;
                }
                if (idle > 0 && beat.IdleSeconds > idle)
                {
                    end.Stalled = true; end.Tool = beat.Tool;
                    beat.KillAll();
                    try { cts.Cancel(); } catch (Exception hid) { Log.Hidden(hid); }
                }
            }
            if (task.IsFaulted)
            {
                var ex = task.Exception.GetBaseException();
                if (ex is OperationCanceledException) { if (!end.Stalled) end.Cancelled = true; }
                else end.Error = ex;
            }
            else if (task.IsCanceled && !end.Stalled) end.Cancelled = true;
            if (end.Stalled) { end.Error = null; end.Cancelled = false; end.Tool = end.Tool.Length > 0 ? end.Tool : beat.Tool; }
            return end;
        }
    }
}
