using System.Windows.Forms;

namespace Refill
{
    // The Skins tab: the skin mixer lives here (its own branch replaces this whole file).
    partial class MainWindow
    {
        void BuildOsuMix(Panel host)
        {
            var k = new PageKit(host, s, 0);
            k.LaidOut += () => host.Height = k.Bottom + S(24);
            k.Section("Skins");
            k.Row("Skin mixer", "Coming with the next part of this build");
            k.Done();
        }
    }
}
