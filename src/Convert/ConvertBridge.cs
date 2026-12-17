using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Refill
{
    // For the big-update branch's ConvertHook ("Download and convert to..."): plain strings in and out, so the
    // two branches merge without either knowing the other's types. Wire after the merge, in Watcher's constructor:
    //   ConvertHook.Formats = name => ConvertBridge.Targets(st, name);
    //   ConvertHook.Run = item => item.Path = ConvertBridge.AfterDownload(st, item.Path, item.ConvertTo) ?? item.Path;
    static class ConvertBridge
    {
        // what a downloaded file could become (target ids like "pdf", "mp4", "pdf-ocr"); empty while the converter is off
        public static IReadOnlyList<string> Targets(Settings st, string fileName)
        {
            if (st?.Cv == null || !st.Cv.On || !Formats.Known(fileName)) return new string[0];
            return Formats.Ordered(Formats.Ext(fileName)).Take(6).ToList();
        }

        // the button text for a target id ("PDF", "Searchable PDF (OCR)")
        public static string Label(string target, string fileName) => Formats.TargetLabel(target, Formats.Ext(fileName));

        // convert a finished download beside itself; the new file's path, or null if it couldn't (the reason is logged)
        public static string AfterDownload(Settings st, string path, string target)
        {
            if (st?.Cv == null || !st.Cv.On || string.IsNullOrEmpty(path) || string.IsNullOrEmpty(target)) return null;
            try
            {
                var plan = Planner.Make(Formats.Ext(path), target, null, st.Cv.UseTesseract);
                if (!plan.Ok || plan.Missing.Count > 0) { Log.Write("convert after download skipped: " + (plan.Error ?? Planner.NeedsText(plan))); return null; }
                return Converter.Run(new ConvertJob { Src = path, Target = target }, st.Cv, null, CancellationToken.None);
            }
            catch (Exception ex) { Log.Write("convert after download: " + ex.Message); return null; }
        }
    }
}
