using System.Collections.Generic;

namespace Refill
{
    // Ctrl+C and Ctrl+X on the lists (Home, History, Downloads, Clean up, Left alone), the same as in the Gallery and search
    partial class MainWindow
    {
        void ListFileKeys(List<string> files, bool cut)
        {
            if (cut && !MayAll(files, out _)) return;   // says why (a look-only linked folder, a never-touch file)
            if (!FileActions.ToClipboard(files, cut)) Say("Another app is holding the clipboard. Try again.");
            else Say(cut ? "Cut " + Many(files.Count) + ". Paste moves them." : "Copied " + Many(files.Count));
        }
    }
}
