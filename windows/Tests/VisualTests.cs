using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace DesignThrone
{
    internal static class VisualTests
    {
        static Clip Make(string path, bool image, double duration)
        {
            return new Clip { Id = 1, Source = new Asset { Path = path, IsImage = image, Duration = duration, Width = 96, Height = 64 }, SourceOut = duration, Duration = duration, Speed = 1, Style = new ClipStyle() };
        }
        static int Difference(Bitmap a, Bitmap b)
        {
            int changed = 0;
            for (int y = 0; y < a.Height; y++) for (int x = 0; x < a.Width; x++)
            {
                Color p = a.GetPixel(x, y), q = b.GetPixel(x, y);
                if (Math.Abs(p.R-q.R) + Math.Abs(p.G-q.G) + Math.Abs(p.B-q.B) > 40) changed++;
            }
            return changed;
        }
        static bool Near(Color a, Color b, int tolerance)
        {
            return Math.Abs(a.R-b.R) <= tolerance && Math.Abs(a.G-b.G) <= tolerance && Math.Abs(a.B-b.B) <= tolerance;
        }
        static void Solid(string file, Color color)
        {
            using (var b = new Bitmap(96, 64)) { using (Graphics g = Graphics.FromImage(b)) g.Clear(color); b.Save(file, System.Drawing.Imaging.ImageFormat.Png); }
        }
        static byte[] Audio(Clip c, ProjectOptions o)
        {
            using (var data = new MemoryStream()) { Renderer.PlayAudio(c, o, .3, chunk => data.Write(chunk, 0, chunk.Length), CancellationToken.None); return data.ToArray(); }
        }
        public static void Run(string root, string timed, string audible, string music, Action<bool,string> Assert)
        {
            var o = new ProjectOptions { Width = 96, Height = 64, Fps = 30 };
            string red = Path.Combine(root, "red.png"), blue = Path.Combine(root, "blue.png");
            Solid(red, Color.Red); Solid(blue, Color.Blue);
            string blueMovie = Path.Combine(root, "blue.mp4");
            ProcessTools.Run("ffmpeg", new[] { "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "color=blue:s=96x64:r=24:d=1.2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-threads", "1", blueMovie }, root, CancellationToken.None, null);
            var transitions = new List<Clip>();
            foreach (string kind in ClipStyle.Transitions)
            {
                Console.WriteLine("Testing " + kind);
                Clip c = Make(blue, true, 1.2);
                c.Previous = Make(red, true, 1.2); c.Style.Transition = kind; c.Style.TransitionSeconds = 1;
                using (Bitmap start = Renderer.Frame(c, o, 0, 96, 64, CancellationToken.None))
                {
                    Color p = start.GetPixel(48, 32);
                    Assert(kind == "Cut" ? p.B > 220 : p.R > 220 && p.B < 20, kind + " begins at held previous frame (Cut unchanged): " + p);
                }
                using (Bitmap mid = Renderer.Frame(c, o, .5, 96, 64, CancellationToken.None))
                {
                    Color p = mid.GetPixel(48, 32), left = mid.GetPixel(20, 32), right = mid.GetPixel(76, 32);
                    if (kind == "Dissolve") Assert(p.R > 95 && p.R < 165 && p.B > 95 && p.B < 165, "Dissolve blends both colors: " + p);
                    if (kind == "Wipe left" || kind == "Slide left") Assert(left.R > 220 && right.B > 220, kind + " moves incoming canvas right to left: " + left + " " + right);
                    if (kind == "Wipe right") Assert(left.B > 220 && right.R > 220, "Wipe right moves boundary left to right");
                    if (kind == "Dip black") Assert(p.R < 15 && p.G < 15 && p.B < 15, "Dip midpoint is neutral black: " + p);
                    if (kind == "Flash white") Assert(p.R > 240 && p.G > 240 && p.B > 240, "Flash midpoint is neutral white: " + p);
                }
                using (Bitmap end = Renderer.Frame(c, o, 1.1, 96, 64, CancellationToken.None)) Assert(end.GetPixel(48, 32).B > 220, kind + " finishes without extending clip");
                using (Bitmap sought = Renderer.Frame(c, o, .3, 96, 64, CancellationToken.None))
                {
                    int frames = 0;
                    Renderer.PlayVideo(c, o, .3, 96, 64, 30, b => {
                        using (b) { if (frames == 0) Assert(Difference(sought, b) < 100, kind + " preview seek matches still seek"); frames++; }
                    }, CancellationToken.None);
                    Assert(frames >= 26 && frames <= 28, kind + " bounded preview without framesync stall");
                }
                Clip moving = Make(blueMovie, false, 1.2); moving.Previous = c.Previous; moving.Style.Transition = kind; moving.Style.TransitionSeconds = 1;
                foreach (double t in new[] { .3, .5, .8 })
                    using (Bitmap expected = Renderer.Frame(c, o, t, 96, 64, CancellationToken.None))
                    using (Bitmap actual = Renderer.Frame(moving, o, t, 96, 64, CancellationToken.None))
                        Assert(Near(expected.GetPixel(20,32), actual.GetPixel(20,32), 5) && Near(expected.GetPixel(76,32), actual.GetPixel(76,32), 5), kind + " moving 24fps still seek matches requested effect time at " + t);
                c.Start = transitions.Count * 1.2; transitions.Add(c);
            }
            string movie = Path.Combine(root, "transitions.mp4");
            Renderer.Export(transitions, o, movie, 18, "ultrafast", null, CancellationToken.None);
            Clip decoded = Make(movie, false, transitions.Count * 1.2);
            string duration = "";
            ProcessTools.Run("ffprobe", new[] { "-v", "error", "-show_entries", "format=duration", "-of", "default=noprint_wrappers=1:nokey=1", movie }, root, CancellationToken.None, s => { using (var r = new StreamReader(s)) duration = r.ReadToEnd(); });
            Assert(Math.Abs(double.Parse(duration.Trim(), CultureInfo.InvariantCulture) - decoded.Duration) < .1, "All transitions preserve total export duration");
            for (int i = 0; i < transitions.Count; i++)
                foreach (double t in new[] { .1, .5, 1.1 })
                    using (Bitmap expected = Renderer.Frame(transitions[i], o, t, 96, 64, CancellationToken.None))
                    using (Bitmap actual = Renderer.Frame(decoded, o, i * 1.2 + t, 96, 64, CancellationToken.None))
                        Assert(Near(expected.GetPixel(20, 32), actual.GetPixel(20, 32), 30) && Near(expected.GetPixel(76, 32), actual.GetPixel(76, 32), 30), transitions[i].Style.Transition + " decoded export agrees with still at " + t + ": " + expected.GetPixel(20,32) + " " + actual.GetPixel(20,32));
            Clip noPrevious = Make(blue, true, .2); noPrevious.Style.Transition = "Dissolve";
            using (Bitmap b = Renderer.Frame(noPrevious, o, 0, 96, 64, CancellationToken.None)) Assert(b.GetPixel(48,32).B > 220, "No Previous leaves incoming unchanged");
            noPrevious.Previous = Make(red, true, 1); noPrevious.Style.TransitionSeconds = 2;
            using (Bitmap b = Renderer.Frame(noPrevious, o, .1, 96, 64, CancellationToken.None)) Assert(b.GetPixel(48,32).R > 95 && b.GetPixel(48,32).B > 95, "Transition duration clamps to incoming duration");
            Clip previousStyled = Make(blue, true, 1);
            previousStyled.Style.Transition = "Dissolve"; previousStyled.Previous = Make(timed, false, 2);
            previousStyled.Previous.Style.Filter = "Negative"; previousStyled.Previous.Previous = previousStyled;
            using (Bitmap b = Renderer.Frame(previousStyled, o, 0, 96, 64, CancellationToken.None)) { Color p = b.GetPixel(48,32); Assert(p.R > 220 && p.G > 220 && p.B < 30, "Held previous uses styled last source frame without Previous recursion"); }

            Clip stickerClip = Make(blue, true, 1.2);
            stickerClip.Style.Stickers.Add(new Sticker { Kind = "Rocket", X = .5, Y = .5, Size = .6, Start = .2, End = .8, Opacity = 1 });
            using (Bitmap baseline = Renderer.Frame(Make(blue, true, 1.2), o, .4, 96, 64, CancellationToken.None))
            {
                foreach (double t in new[] { 0, .2, .4, .8, 1.1 })
                    using (Bitmap b = Renderer.Frame(stickerClip, o, t, 96, 64, CancellationToken.None))
                    {
                        int changed = Difference(baseline, b);
                        Assert(t >= .2 && t < .8 ? changed > 100 : changed == 0, "Rocket still inclusive start/exclusive end at " + t + " changed=" + changed);
                        Assert(Near(b.GetPixel(0,0), baseline.GetPixel(0,0), 2), "Transparent sticker leaves canvas corners");
                    }
                int frames = 0;
                Renderer.PlayVideo(stickerClip, o, .1, 96, 64, 10, b => {
                    using (b) { double t = .1 + frames * .1; int changed = Difference(baseline,b); Assert(t >= .2 && t < .799 ? changed > 100 : changed == 0, "Rocket continuous timing at " + t + " changed=" + changed); frames++; }
                }, CancellationToken.None);
                string stickersMovie = Path.Combine(root, "stickers.mp4");
                Renderer.Export(new List<Clip> { stickerClip }, o, stickersMovie, 18, "ultrafast", null, CancellationToken.None);
                Clip stickerDecoded = Make(stickersMovie, false, 1.2);
                foreach (double t in new[] { .1, .2, .4, .8, 1.0 })
                    using (Bitmap b = Renderer.Frame(stickerDecoded, o, t, 96, 64, CancellationToken.None))
                        Assert(t >= .2 && t < .8 ? Difference(baseline,b) > 100 : Difference(baseline,b) < 10, "Decoded Rocket export timing at " + t);
                stickerClip.Style.Stickers[0].Opacity = .05;
                using (Bitmap faint = Renderer.Frame(stickerClip, o, .4, 96, 64, CancellationToken.None)) Assert(Difference(baseline,faint) < 100, "Sticker opacity affects PNG composition");
            }
            Clip movingSticker = Make(timed, false, 1.2); movingSticker.Style.Stickers.Add(new Sticker { Kind = "Rocket", Size = .6, Start = .2, End = .8 });
            using (Bitmap plain = Renderer.Frame(Make(timed, false, 1.2), o, .5, 96, 64, CancellationToken.None))
            using (Bitmap marked = Renderer.Frame(movingSticker, o, .5, 96, 64, CancellationToken.None)) Assert(Difference(plain, marked) > 100, "Sticker video seek uses clip-relative preroll time");
            foreach (double t in new[] { .2, .8 })
                using (Bitmap plain = Renderer.Frame(Make(timed, false, 1.2), o, t, 96, 64, CancellationToken.None))
                using (Bitmap marked = Renderer.Frame(movingSticker, o, t, 96, 64, CancellationToken.None)) Assert(t == .2 ? Difference(plain,marked) > 100 : Difference(plain,marked) == 0, "Moving sticker exact still seek boundary " + t);
            Clip eight = Make(blue,true,1.2);
            for (int i=0;i<8;i++) eight.Style.Stickers.Add(new Sticker { Kind="Rocket", X=(i%4+.5)/4, Y=(i/4+.5)/2, Size=.2, Start=.2, End=.8 });
            using (Bitmap b=Renderer.Frame(eight,o,.4,96,64,CancellationToken.None))
            using (Bitmap plain=Renderer.Frame(Make(blue,true,1.2),o,.4,96,64,CancellationToken.None)) Assert(Difference(plain,b)>300, "Eight centered stickers render with short-edge sizing");
            Renderer.Export(new List<Clip>{eight},o,Path.Combine(root,"eight.mp4"),18,"ultrafast",null,CancellationToken.None);
            stickerClip.Previous = Make(red,true,1.2); stickerClip.Style.Transition = "Dissolve";
            Assert(Audio(stickerClip,o).SequenceEqual(Audio(Make(blue,true,1.2),o)), "Stickers/transitions never modify source audio");
            Clip heldSticker = Make(blue,true,1.2); heldSticker.Style.Transition="Dissolve"; heldSticker.Previous=Make(red,true,1.2);
            heldSticker.Previous.Style.Stickers.Add(new Sticker { Kind="Rocket", Size=.6, Start=0, End=1.2 });
            using (Bitmap expected=Renderer.Frame(heldSticker.Previous,o,1.2-1.0/30,96,64,CancellationToken.None))
            using (Bitmap actual=Renderer.Frame(heldSticker,o,0,96,64,CancellationToken.None)) Assert(Difference(expected,actual)<10,"Held previous retains its timed styled stickers");
            Clip inertCut=Make(blue,true,1.2); inertCut.Previous=Make(Path.Combine(root,"missing.png"),true,1);
            using (Bitmap b=Renderer.Frame(inertCut,o,0,96,64,CancellationToken.None)) Assert(b.GetPixel(48,32).B>220,"Cut never reads an irrelevant Previous source");
            var mixed = new ProjectOptions { Width=96, Height=64, Fps=30, MusicPath=music, MusicVolume=.2 };
            Clip plainAudio=Make(audible,false,1.2); plainAudio.Source.HasAudio=true;
            Clip effectsAudio=plainAudio.Copy(); effectsAudio.Style.Transition="Dissolve"; effectsAudio.Previous=Make(red,true,1.2);
            effectsAudio.Style.Stickers.Add(new Sticker {Kind="Rocket",Size=.6,Start=.2,End=.8});
            Assert(Audio(plainAudio,mixed).SequenceEqual(Audio(effectsAudio,mixed)),"Effects preserve actual source PCM with project music");
            string plainMovie=Path.Combine(root,"plain-audio.mp4"), effectsMovie=Path.Combine(root,"effects-audio.mp4");
            Renderer.Export(new List<Clip>{plainAudio},mixed,plainMovie,18,"ultrafast",null,CancellationToken.None);
            Renderer.Export(new List<Clip>{effectsAudio},mixed,effectsMovie,18,"ultrafast",null,CancellationToken.None);
            Clip plainDecoded=Make(plainMovie,false,1.2), effectsDecoded=Make(effectsMovie,false,1.2);
            plainDecoded.Source.HasAudio=true; effectsDecoded.Source.HasAudio=true;
            Assert(Audio(plainDecoded,o).SequenceEqual(Audio(effectsDecoded,o)),"Decoded export PCM is identical with source audio/music and visual effects");
        }
    }
}
