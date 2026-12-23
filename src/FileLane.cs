using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    // File work that can take long (a move to another drive, comparing two big files) runs here: one job at a time, in the
    // order asked, never on the thread that draws the popups and the tray. What has to happen afterwards waits for Drain(),
    // which the owner calls on its own thread.
    class FileLane
    {
        readonly object gate = new object();
        readonly ConcurrentQueue<Action> after = new ConcurrentQueue<Action>();
        Task tail = Task.FromResult(0);
        int running;

        public bool Busy => Volatile.Read(ref running) > 0 || !after.IsEmpty;

        public void Run(Action job, Action then = null)
        {
            Interlocked.Increment(ref running);
            lock (gate) tail = tail.ContinueWith(_ =>
            {
                try { job(); } catch (Exception ex) { Log.Crash(ex); }
                if (then != null) after.Enqueue(then);
                Interlocked.Decrement(ref running);
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        public void Drain()
        {
            while (after.TryDequeue(out var a)) try { a(); } catch (Exception ex) { Log.Crash(ex); }
        }

        // wait for what's running (on exit: a half-moved file would only be settled at the next start)
        public bool Finish(TimeSpan wait)
        {
            Task t; lock (gate) t = tail;
            return t.Wait(wait);
        }
    }
}
