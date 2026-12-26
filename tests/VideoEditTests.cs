using System.Drawing;
using Refill;

// the video editor's ffmpeg line: plain text, no video needed
static partial class Test
{
    static void VideoEditArgsTests()
    {
        var clip = new ClipInfo { W = 1920, H = 1080, Seconds = 21, Fps = 30, Audio = true };
        var p = new ClipPlan { Start = 6, End = 21, Turn = 1, Speed = 2, Size = 720 };
        p.Crop = new RectangleF(0, .25f, 1, .5f);
        string a = p.Args(clip, "in.mp4", "out.tmp");
        Check(a.Contains(" -ss 6 -t 15 -i \"in.mp4\""), "the cut is made before the file is read", a);
        Check(a.Contains("-vf \"transpose=1,crop=1080:960:0:480,scale=810:720:flags=lanczos,setpts=PTS/2\""), "turn, then crop, then size (short side), then speed", a);
        Check(a.Contains("-af atempo=2") && a.EndsWith("-f mp4 \"out.tmp\""), "the sound keeps its pitch", a);
        p.Sound = false;
        Check(p.Args(clip, "in.mp4", "out.tmp").Contains(" -an "), "muted: no sound stream");

        var whole = new ClipPlan { End = 21 };
        a = whole.Args(clip, "in.mp4", "out.tmp", 3800);
        Check(!a.Contains(" -ss ") && !a.Contains(" -t ") && !a.Contains("-vf"), "nothing changed: nothing cut or filtered", a);
        Check(a.Contains("-b:v 3800k") && a.Contains("-b:a 96k"), "under 10 MB: a bitrate, not a quality", a);
        Check(new ClipPlan { End = 1000 }.TooLongForSmall() && !whole.TooLongForSmall(), "too long to fit is known before the run");

        var gif = new ClipInfo { W = 480, H = 270, Seconds = 4, Fps = 15, Gif = true, Alpha = true, Loop = 3 };
        a = new ClipPlan { End = 4, Format = ClipFormat.Gif, GifWidth = 320, GifFps = 10 }.Args(gif, "in.gif", "out.tmp");
        Check(a.Contains("scale=320:180:flags=lanczos,fps=10,split[a][b];[a]palettegen=reserve_transparent=1[p];[b][p]paletteuse=alpha_threshold=128"), "a GIF's palette keeps the see-through parts", a);
        Check(a.Contains("-loop 3 -f gif"), "a GIF keeps its loop", a);

        var odd = new ClipPlan { End = 4 }.OutSize(new ClipInfo { W = 501, H = 333, Seconds = 4 });
        Check(odd.Width == 500 && odd.Height == 332, "sizes are even, inside the picture", odd.ToString());
    }
}
