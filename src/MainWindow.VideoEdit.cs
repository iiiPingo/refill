using System;
using System.Collections.Generic;

namespace Refill
{
    // what the video editor asks of the window: a place in the converter's queue, and ffmpeg when it isn't there
    partial class MainWindow
    {
        void ILookHost.QueueEdit(ConvertJob job)
        {
            lock (cvJobs) cvJobs.Add(job);
            RefreshConvert();
            RunQueue();
        }

        // off the list; one that is running is stopped by its own Cancel
        bool ILookHost.CancelEdit(ConvertJob job)
        {
            lock (cvJobs)
            {
                if (job.Running) return false;
                job.Removed = true;
                cvJobs.Remove(job);
            }
            RefreshConvert();
            return true;
        }

        void ILookHost.GetFfmpeg(Action<bool> done)
        {
            var pack = EnginePacks.For(Eng.Ffmpeg);
            InstallPacks(new List<EnginePack> { pack }, () => done(true), false, () => done(false));
        }
    }
}
