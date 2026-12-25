using System;
using System.Collections.Generic;
using System.Linq;

namespace Refill
{
    // Download priority. High goes first and gets the speed, Low waits until the others are done.
    // It is worked out again at each look at aria2 (Refresh), so there is no timer of its own, and it always goes by what
    // aria2 says a download is doing: a restart in the middle puts itself right at the first look.
    static partial class Downloads
    {
        public const int High = 1, Low = -1;

        public static bool CanPrioritise(DlItem it) => it.Kind != "qbit" && it.Kind != "osu" && it.State != "done" && it.State != "place" && it.State != "error";

        public static string SetPriority(Settings st, IEnumerable<string> ids, int priority)
        {
            var set = new HashSet<string>(ids);
            DlStore.Update(l =>
            {
                bool any = false;
                foreach (var x in l.Where(x => (set.Contains(x.Id) || x.Parent.Length > 0 && set.Contains(x.Parent)) && CanPrioritise(x)))
                {
                    if (x.Priority == priority && x.Next == 0) continue;
                    x.Priority = priority; x.Next = 0; any = true;
                }
                return any;
            });
            Refresh(st, true, out _, out _);   // at once, not at the watcher's next look
            return null;
        }

        // downloading, or in line for it (a finished torrent that only shares is neither)
        static bool Going(DlItem x) => x.Kind != "osu" && x.Kind != "qbit" && (x.State == "active" || x.State == "waiting") && !(x.Size > 0 && x.Have >= x.Size);

        // a Low one starts when nothing of High or Normal is running or in line. Paused, failed and scheduled ones don't count
        internal static bool OthersFirst(List<DlItem> items) => items.Any(x => x.Priority >= 0 && Going(x));

        // the order they start in: "Start this one next", then High, Normal, Low; the oldest first inside each
        internal static IEnumerable<DlItem> InOrder(IEnumerable<DlItem> waiting) =>
            waiting.OrderByDescending(x => x.Next).ThenByDescending(x => x.Priority).ThenBy(x => x.Added);

        static bool Did(string method, params object[] a) { try { Aria2.Call(method, a); return true; } catch (Exception hid) { Log.Hidden(hid); return false; } }

        static readonly Dictionary<string, int> manyParts = new Dictionary<string, int>();   // aria2's id: how many looks in a row it had several connections
        static bool raised = true;   // aria2 may have one place more than the setting (not known yet when Refill starts)

        // called inside the list's lock with aria2's fresh answers. True when a row changed
        static bool Arrange(Settings st, List<DlItem> items, Dictionary<string, Dictionary<string, object>> all, List<string> queue)
        {
            if (!raised && !items.Any(x => x.Priority != 0 || x.Next != 0 || x.Held || x.Capped)) { manyParts.Clear(); return false; }
            bool changed = false;
            string Status(DlItem x) => MiniJson.Str(all[x.Gid], "status") ?? "";
            var aria = items.Where(x => x.InAria && !x.Pick && all.ContainsKey(x.Gid)).ToList();

            // several connections to one file two looks running: the server can carry on from the middle, so it may be interrupted.
            // One connection says nothing either way, and such a download is left to finish
            foreach (var x in aria)
                if (Status(x) == "active" && ParseL(MiniJson.Str(all[x.Gid], "connections")) > 1) { manyParts.TryGetValue(x.Gid, out int n); manyParts[x.Gid] = n + 1; }
                else manyParts.Remove(x.Gid);
            bool CarriesOn(DlItem x) => x.Kind == "torrent" || manyParts.TryGetValue(x.Gid, out int n) && n >= 2;

            bool others = OthersFirst(items);
            foreach (var x in aria)
            {
                string now = Status(x);
                bool hold = others && x.Priority < 0 && x.Next == 0 && x.State != "paused";
                if (hold && (now == "waiting" || now == "active" && Going(x) && CarriesOn(x)))
                {
                    if (!Did("aria2.forcePause", x.Gid)) continue;
                    x.Held = true; x.State = "waiting"; x.Speed = 0; changed = true;
                }
                else if (!hold && x.Held)
                {
                    if (x.State != "paused" && now == "paused" && !Did("aria2.unpause", x.Gid)) continue;
                    x.Held = false; changed = true;
                }
                else if (x.Held && now != "paused") { x.Held = false; changed = true; }
            }

            // the line
            var line = new Dictionary<string, int>();
            for (int i = 0; i < queue.Count; i++) if (!line.ContainsKey(queue[i])) line[queue[i]] = i;
            var want = InOrder(aria.Where(x => x.State == "waiting" && !x.Held && line.ContainsKey(x.Gid)).OrderBy(x => line[x.Gid])).Select(x => x.Gid).ToList();
            var mine = new HashSet<string>(want);
            if (!queue.Where(mine.Contains).SequenceEqual(want))
            {
                var q = queue.Distinct().ToList();
                for (int i = 0, moves = 0; i < want.Count && moves < 200; i++)
                {
                    if (q[i] == want[i]) continue;
                    if (!Did("aria2.changePosition", want[i], i, "POS_SET")) break;
                    q.Remove(want[i]); q.Insert(i, want[i]); moves++;
                }
            }

            // a High one doesn't wait for a place: with all taken it gets one more than the setting. Only while one is in line:
            // aria2 leaves what runs alone when the places go back, and nothing of the others can slip into the extra one
            int places = Math.Max(1, Math.Min(10, st.DlAtOnce)), run = aria.Count(x => !x.Held && x.State != "paused" && Status(x) == "active");
            var first = want.Count > 0 ? aria.First(x => x.Gid == want[0]) : null;
            bool inLine = first != null && first.Priority > 0, highRuns = aria.Any(x => x.Priority > 0 && x.State == "active");
            int give = !inLine || run < places ? places : highRuns ? places + 1 : run + 1;
            if (raised || give != places || aria.Any(x => x.Priority > 0))
                try
                {
                    string text = give.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if (MiniJson.Str(Aria2.Call("aria2.getGlobalOption") as Dictionary<string, object> ?? new Dictionary<string, object>(), "max-concurrent-downloads") != text)
                        Aria2.Call("aria2.changeGlobalOption", new Dictionary<string, object> { ["max-concurrent-downloads"] = text });
                    raised = give != places;
                }
                catch (Exception hid) { Log.Hidden(hid); raised = true; }

            return ShareSpeed(items, aria.Where(x => x.Priority <= 0 && !x.Held && x.State == "active" && Status(x) == "active" && Going(x)).ToList()) | changed;
        }

        // ------------------------------------------------------------ speed
        static readonly Dictionary<string, (int kb, int own)> caps = new Dictionary<string, (int kb, int own)>();
        static readonly HashSet<string> metHigh = new HashSet<string>();
        static readonly List<double> totals = new List<double>();   // the last looks at the whole speed
        static double lastHigh, lastLine;

        // what the others may use together while a High one runs, in bytes a second. line: what this connection does
        internal static double LeftForOthers(double line, double high, double before, bool fresh)
        {
            double least = line * .15;
            if (fresh) return least;   // it just started: room first, then see what it does with it
            // it had room and didn't grow into it: its own server holds it back, so slowing the others would only waste the rest
            bool still = high > 0 && Math.Abs(high - before) < high * .1;
            if (still && high < line * .5) return double.MaxValue;
            return Math.Max(least, line - high * (still ? 1.15 : 1.6));   // what it uses, and room to grow
        }

        static bool ShareSpeed(List<DlItem> items, List<DlItem> others)
        {
            bool changed = false;
            var highs = items.Where(x => x.Priority > 0 && x.State == "active" && Going(x)).ToList();
            var capped = new HashSet<DlItem>();
            if (highs.Count > 0 && others.Count > 0)
            {
                bool fresh = highs.Count(x => metHigh.Add(x.Id)) > 0;
                // aria2's first readings of a new download are bursts of its own making: they count for nothing here, and the
                // middle one of the last looks is taken, so one wild reading moves nothing
                double high = highs.Sum(x => (double)x.Speed), total = others.Sum(x => (double)x.Speed) + (fresh ? 0 : high);
                totals.Add(total); if (totals.Count > 7) totals.RemoveAt(0);
                // (never down in a hurry: while the others are held to less, the whole is less than the connection can do)
                double line = lastLine = Math.Max(totals.OrderBy(x => x).ElementAt(totals.Count / 2), lastLine * .99);
                double left = LeftForOthers(line, high, lastHigh, fresh);
                lastHigh = high;
                if (line > 0 && left < double.MaxValue)
                {
                    int each = (int)Math.Max(16, Math.Min(int.MaxValue / 2048, left / others.Count / 1024));
                    foreach (var x in others)
                    {
                        capped.Add(x);
                        int kb = x.LimitKB > 0 ? Math.Min(x.LimitKB, each) : each;   // his own limit for it always wins
                        string key = x.Id + "|" + x.Gid;
                        if (caps.TryGetValue(key, out var was) && was.own == x.LimitKB && Math.Abs(kb - was.kb) <= was.kb / 10) continue;
                        if (!Did("aria2.changeOption", x.Gid, new Dictionary<string, object> { ["max-download-limit"] = Aria2.Limit(kb) })) continue;
                        caps[key] = (kb, x.LimitKB);
                        if (!x.Capped) { x.Capped = true; changed = true; }   // remembered, so it is taken off again whatever happens in between
                    }
                }
            }
            else { lastHigh = lastLine = 0; totals.Clear(); metHigh.Clear(); }
            foreach (var x in items.Where(x => x.Capped && !capped.Contains(x)))
            {
                if (x.InAria && !Did("aria2.changeOption", x.Gid, new Dictionary<string, object> { ["max-download-limit"] = Aria2.Limit(x.LimitKB) })) continue;
                caps.Remove(x.Id + "|" + x.Gid);
                x.Capped = false; changed = true;
            }
            if (caps.Count > 0 && !items.Any(x => x.Capped)) caps.Clear();
            return changed;
        }

        // for a row: its mark, small and only when it isn't Normal
        public static string PriorityMark(DlItem it) => it.Priority == 0 || !CanPrioritise(it) ? "" : it.Priority > 0 ? "High priority" : "Low priority";
    }
}
