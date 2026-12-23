using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Refill;

// Sorting runs off the watcher's window thread: the queue it runs on, and one pass over the files that are waiting.
static partial class Test
{
    static void BackgroundWorkTests()
    {
        var lane = new FileLane();
        var order = new List<string>();
        int here = Thread.CurrentThread.ManagedThreadId, there = here, back = 0;
        var hold = new ManualResetEventSlim();
        lane.Run(() => { there = Thread.CurrentThread.ManagedThreadId; hold.Wait(5000); lock (order) order.Add("first"); },
                 () => { back = Thread.CurrentThread.ManagedThreadId; order.Add("after first"); });
        lane.Run(() => { throw new InvalidOperationException("a job that fails"); });
        lane.Run(() => { lock (order) order.Add("second"); });
        lock (order) Check(lane.Busy && order.Count == 0, "background: asking for work returns at once");
        hold.Set();
        Check(lane.Finish(TimeSpan.FromSeconds(10)), "background: the queue can be waited for");
        Check(there != here && back == 0, "background: the work is on another thread, and nothing is handed back until asked");
        lane.Drain();
        Check(back == here && string.Join(",", order) == "first,second,after first" && !lane.Busy,
            "background: one job at a time in order, a failed one doesn't stop the rest, the result comes back to the caller", string.Join(",", order));

        var e = NewEngine(out var st, "data-background");
        string mine = Path.Combine(dl, "background");
        string movie = Put(mine, "holiday.mp4", "a video"), odd = Put(mine, "thing.zzz-unknown", "?");
        st.Types[Kind.Other].On = false;
        e.Evaluate(movie, Mode.Auto);   // first sight: the quiet time starts
        Later(5);
        var files = new[] { (movie, "m"), (odd, "o") };
        var paused = e.SortPass(files, () => false);
        Check(paused.Count == 2 && paused[0].d == null && paused[1].d == null && File.Exists(movie), "background: a paused or closing Refill moves nothing");
        var done = e.SortPass(files, () => true);
        Check(done[0].moved != null && done[0].moved.State == MoveState.Done && !File.Exists(movie) && File.Exists(done[0].moved.To),
            "background: a pass moves what's ready", done[0].d?.ToString());
        Check(done[1].d != null && done[1].d.Verdict == Verdict.Leave && done[1].moved == null && File.Exists(odd) && done[1].stamp == "o",
            "background: and says why it left the rest", done[1].d?.ToString());
    }
}
