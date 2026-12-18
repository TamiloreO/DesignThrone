using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace DesignThrone
{
    internal static class RenderTests
    {
        static string root;
        static int assertions;
        static void Assert(bool value, string message) { assertions++; if (!value) throw new Exception(message); }
        static void Tool(string name, params string[] args) { ProcessTools.Run(name, args, root, CancellationToken.None, null); }
        static string Probe(string path, string entries)
        {
            string result = "";
            ProcessTools.Run("ffprobe", new[] { "-v", "error", "-show_entries", entries, "-of", "default=noprint_wrappers=1", path }, root, CancellationToken.None, s => { using (var r = new StreamReader(s)) result = r.ReadToEnd(); });
            return result;
        }
        static Clip Make(string path, bool image, bool audio, double duration)
        {
            return new Clip { Id = 1, Source = new Asset { Path = path, IsImage = image, HasAudio = audio, Duration = image ? 10 : 2, Width = 96, Height = 64 }, SourceIn = 0, SourceOut = duration, Duration = duration, Speed = 1, Style = new ClipStyle() };
        }
        static byte[] Audio(Clip c, ProjectOptions o, double time)
        {
            using (var data = new MemoryStream()) { Renderer.PlayAudio(c, o, time, chunk => { Assert(chunk.Length % 4 == 0, "PCM is stereo-aligned"); data.Write(chunk, 0, chunk.Length); }, CancellationToken.None); return data.ToArray(); }
        }
        static double Rms(byte[] bytes, int start, int count)
        {
            double sum = 0; count = Math.Min(count, (bytes.Length - start) / 2);
            for (int i = 0; i < count; i++) { int n = BitConverter.ToInt16(bytes, start + i * 2); sum += (double)n * n; }
            return count == 0 ? 0 : Math.Sqrt(sum / count);
        }
        public static int Main()
        {
            root = Path.Combine(Path.GetTempPath(), "render11", "dt-render-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try { Run(); Console.WriteLine("Renderer integration tests passed (" + assertions + " assertions)."); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { try { Directory.Delete(root, true); } catch { } }
        }
        static void Run()
        {
            string timed = Path.Combine(root, "source O'Brien 雪.mp4");
            string sound = Path.Combine(root, "sound with spaces.wav");
            string image = Path.Combine(root, "still '雪'.png");
            string portrait = Path.Combine(root, "portrait.mp4");
            Tool("ffmpeg", "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "color=red:s=96x64:r=30:d=1", "-f", "lavfi", "-i", "color=blue:s=96x64:r=30:d=1", "-filter_complex", "[0:v][1:v]concat=n=2:v=1:a=0[v]", "-map", "[v]", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-threads", "1", timed);
            Tool("ffmpeg", "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=44100:duration=0.3", "-ac", "2", sound);
            Tool("ffmpeg", "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "color=lime:s=48x96", "-frames:v", "1", "-threads", "1", image);
            Tool("ffmpeg", "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "color=yellow:s=48x96:r=30:d=2", "-f", "lavfi", "-i", "sine=frequency=660:sample_rate=44100:duration=2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-threads", "1", portrait);
            var o = new ProjectOptions { Width = 96, Height = 64, Fps = 30 };
            Clip seek = Make(timed, false, false, .7); seek.SourceIn = .3; seek.SourceOut = 1.7; seek.Speed = 2;
            using (Bitmap b = Renderer.Frame(seek, o, .5, 95, 63, CancellationToken.None)) { Color p = b.GetPixel(47, 31); Assert(p.B > 150 && p.R < 80, "Accurate fast seek includes source-in and speed; odd-width BGR rows work"); }
            seek.Style.Filter = "Negative";
            using (Bitmap b = Renderer.Frame(seek, o, .5, 96, 64, CancellationToken.None)) { Color p = b.GetPixel(48, 32); Assert(p.R > 150 && p.G > 150 && p.B < 80, "Negative filter changes decoded pixels"); }
            seek.Style.Filter = "None"; seek.Style.FadeIn = .5;
            using (Bitmap b = Renderer.Frame(seek, o, 0, 96, 64, CancellationToken.None)) { Color p = b.GetPixel(48, 32); Assert(p.R < 15 && p.G < 15 && p.B < 15, "Picture fade begins black"); }
            seek.Style.FadeIn = 0;
            using (Bitmap b = Renderer.Frame(seek, o, seek.Duration, 96, 64, CancellationToken.None)) Assert(b.GetPixel(48, 32).B > 150, "Scrubbing at the endpoint returns the last available frame");
            bool endpointCalled = false;
            Renderer.PlayVideo(seek, o, seek.Duration, 96, 64, 30, b => { endpointCalled = true; b.Dispose(); }, CancellationToken.None);
            Renderer.PlayAudio(seek, o, seek.Duration, b => endpointCalled = true, CancellationToken.None);
            Assert(!endpointCalled, "Playback at endpoint immediately returns without callbacks");
            int frames = 0;
            Renderer.PlayVideo(seek, o, .2, 96, 64, 20, b => { Assert(b.Width == 96 && b.Height == 64, "Preview frame geometry"); frames++; b.Dispose(); }, CancellationToken.None);
            Assert(frames >= 9 && frames <= 11, "Preview streams only remaining duration at requested fps");
            Clip still = Make(image, true, false, 1);
            using (Bitmap b = Renderer.Frame(still, o, .4, 96, 64, CancellationToken.None)) { Assert(b.GetPixel(2, 32).R < 10 && b.GetPixel(48, 32).G > 180, "Portrait still is letterboxed"); }
            still.Style.Fill = true; still.Style.Rotation = 90; still.Style.Mirror = true; still.Style.Zoom = 1.5;
            using (Bitmap b = Renderer.Frame(still, o, .4, 96, 64, CancellationToken.None)) Assert(b.GetPixel(2, 32).G > 180, "Fill, zoom, rotation and mirror render a still");
            var captionOptions = new ProjectOptions { Width = 320, Height = 240, Fps = 30, Srt = "1\n00:00:02,200 --> 00:00:02,800\nCAPTION\n" };
            still.Start = 2;
            using (Bitmap active = Renderer.Frame(still, captionOptions, .4, 320, 240, CancellationToken.None))
            {
                still.Start = 0;
                using (Bitmap inactive = Renderer.Frame(still, captionOptions, .4, 320, 240, CancellationToken.None))
                {
                    int changed = 0;
                    for (int y = 0; y < 240; y++) for (int x = 0; x < 320; x++) if (active.GetPixel(x, y) != inactive.GetPixel(x, y)) changed++;
                    Assert(changed > 50, "Global SRT uses clip start plus scrub time rather than local time alone");
                }
            }
            still.Style.Title = "100% O'Brien : [title]"; still.Style.TitlePosition = "Center";
            using (Bitmap titled = Renderer.Frame(still, o, .4, 320, 240, CancellationToken.None)) Assert(titled.GetPixel(160, 120).G < 200 || titled.GetPixel(160, 120).R > 100, "Static title renders safely from a literal text file");
            still.Style.Title = "";
            byte[] silent = Audio(still, o, .25);
            Assert(Math.Abs(silent.Length / 176400.0 - .75) < .002, "Silent audio has exact remaining stereo duration");
            Assert(silent.All(b => b == 0), "No-audio source produces silence");
            Clip audible = Make(portrait, false, true, 1); audible.Style.AudioIn = .5;
            byte[] faded = Audio(audible, o, 0);
            Assert(Rms(faded, 0, 4000) < Rms(faded, 100000, 4000) * .25, "Source audio fade-in is applied");
            audible.Style.Volume = 0;
            Assert(Audio(audible, o, .5).All(b => b == 0), "Zero source volume mutes decoded audio");
            audible.Style.Volume = 1;
            audible.Speed = .25; audible.SourceOut = .25;
            Assert(Audio(audible, o, .25).Length > 120000, "Quarter-speed audio is rendered using chained atempo");
            audible.Speed = 4; audible.Duration = .4; audible.SourceOut = 1.6;
            Assert(Audio(audible, o, .1).Length > 50000, "Four-times-speed audio is rendered using chained atempo");
            o.MusicPath = sound; o.MusicVolume = .5; still.Start = 12.1;
            byte[] music = Audio(still, o, .25);
            Assert(Rms(music, 0, music.Length / 2) > 500, "Project music loops with global offset beyond its duration");
            Assert(Rms(music, 100000, 4000) > 500, "Music continues across loop boundaries");
            var exportClips = new List<Clip> { Make(timed, false, false, 1), Make(portrait, false, true, 1), Make(image, true, false, 1) };
            exportClips[1].Start = 1; exportClips[2].Start = 2;
            exportClips[1].Style.Title = "O'Brien: 100% [雪] \\ title";
            exportClips[1].Style.TitlePosition = "Center";
            o.Srt = "1\n00:00:01,000 --> 00:00:01,800\nGlobal caption 雪\n";
            string output = Path.Combine(root, "export O'Brien 雪.mp4");
            double last = -1;
            Renderer.Export(exportClips, o, output, 28, "ultrafast", p => { Assert(p >= last && p >= 0 && p <= 1, "Export progress is monotonic and bounded"); last = p; }, CancellationToken.None);
            string info = Probe(output, "stream=codec_name,width,height,sample_rate,channels:format=duration");
            Assert(info.Contains("codec_name=h264") && info.Contains("codec_name=aac"), "MP4 contains H264 and AAC");
            Assert(info.Contains("width=96") && info.Contains("height=64") && info.Contains("sample_rate=44100") && info.Contains("channels=2"), "Export normalizes mixed source geometry and audio");
            string durationLine = info.Split('\n').First(l => l.StartsWith("duration="));
            Assert(Math.Abs(double.Parse(durationLine.Substring(9), CultureInfo.InvariantCulture) - 3) < .1, "Concat export duration matches project");
            Assert(last == 1, "Successful export reports complete progress");
            Clip decoded = Make(output, false, true, 3);
            using (Bitmap b = Renderer.Frame(decoded, new ProjectOptions { Width = 96, Height = 64, Fps = 30 }, .3, 96, 64, CancellationToken.None)) Assert(b.GetPixel(48, 32).R > 160, "Actual exported first clip decodes red");
            using (Bitmap b = Renderer.Frame(decoded, new ProjectOptions { Width = 96, Height = 64, Fps = 30 }, 2.3, 96, 64, CancellationToken.None)) Assert(b.GetPixel(48, 32).G > 150, "Actual exported still decodes green");
            // A pre-existing output is replaced only after complete successful encoding.
            Renderer.Export(new List<Clip> { Make(image, true, false, .2) }, new ProjectOptions { Width = 96, Height = 64, Fps = 30 }, output, 28, "ultrafast", null, CancellationToken.None);
            Assert(File.Exists(output), "Existing output can be replaced atomically");
            bool rejected = false;
            try { Renderer.Export(exportClips, o, timed, 28, "ultrafast", null, CancellationToken.None); } catch (ArgumentException) { rejected = true; }
            Assert(rejected && new FileInfo(timed).Length > 0, "Original source overwrite is rejected");
            using (var cancel = new CancellationTokenSource())
            {
                int received = 0; bool cancelled = false;
                try { Renderer.PlayVideo(still, o, 0, 96, 64, 30, b => { b.Dispose(); received++; cancel.Cancel(); }, cancel.Token); } catch (OperationCanceledException) { cancelled = true; }
                Assert(cancelled && received == 1, "Cancellation stops streaming without extra frames");
            }
            using (var cancel = new CancellationTokenSource())
            {
                string cancelledOutput = Path.Combine(root, "cancelled.mp4"); bool cancelled = false;
                try { Renderer.Export(exportClips, o, cancelledOutput, 28, "ultrafast", p => { if (p > 0) cancel.Cancel(); }, cancel.Token); } catch (OperationCanceledException) { cancelled = true; }
                Assert(cancelled && !File.Exists(cancelledOutput), "Cancelled export never publishes partial output");
                Assert(Directory.GetFiles(root, ".dt-*").Length == 0, "Cancelled export removes staging files");
            }
            // Generated concat names are ASCII and independent of arbitrary source path spelling.
            var many = Enumerable.Range(0, 8).Select(i => { Clip c = Make(image, true, false, .1); c.Start = i * .1; return c; }).ToList();
            Renderer.Export(many, new ProjectOptions { Width = 64, Height = 96, Fps = 30 }, Path.Combine(root, "many.mp4"), 30, "ultrafast", null, CancellationToken.None);
            Assert(Probe(Path.Combine(root, "many.mp4"), "stream=width,height").Contains("height=96"), "Many-clip portrait export succeeds");
            VisualTests.Run(root, timed, portrait, sound, Assert);
        }
    }
}
