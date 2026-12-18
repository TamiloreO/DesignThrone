using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DesignThrone
{
    internal static class Renderer
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static string N(double value) { return value.ToString("0.########", Inv); }

        // All methods are synchronous. Invoke on a worker thread; callbacks run on that thread.
        // Export concatenates clips in supplied order. Start is the global caption/music offset.
        public static void Export(List<Clip> clips, ProjectOptions options, string output, int crf, string preset, Action<double> progress, CancellationToken token)
        {
            if (clips == null || clips.Count == 0) throw new ArgumentException("The project has no clips.");
            if (options == null) throw new ArgumentNullException("options");
            CheckOptions(options, options.Width, options.Height);
            if ((options.Width & 1) != 0 || (options.Height & 1) != 0) throw new ArgumentException("MP4 dimensions must be even.");
            if (crf < 0 || crf > 51) throw new ArgumentOutOfRangeException("crf");
            string[] presets = { "ultrafast", "superfast", "veryfast", "faster", "fast", "medium", "slow", "slower", "veryslow", "placebo" };
            if (!presets.Contains(preset)) throw new ArgumentException("Invalid encoder preset.");
            string target = Path.GetFullPath(output);
            foreach (Clip c in clips)
            {
                CheckClip(c);
                if (SamePath(target, c.Source.Path)) throw new ArgumentException("Export cannot overwrite a source asset.");
            }
            if (!string.IsNullOrWhiteSpace(options.MusicPath) && SamePath(target, options.MusicPath)) throw new ArgumentException("Export cannot overwrite project music.");
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            string staging = Path.Combine(Path.GetDirectoryName(target), ".dt-" + Guid.NewGuid().ToString("N") + ".mp4");
            string work = Workspace();
            try
            {
                double total = clips.Sum(c => c.Duration), done = 0;
                if (progress != null) progress(0);
                var entries = new List<string>();
                for (int i = 0; i < clips.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    Clip c = clips[i];
                    PrepareText(work, c, options);
                    var args = Inputs(c, options, 0, true, true, token);
                    var effects = new RenderEffects(c, options, 0, options.Width, options.Height, work, args, token);
                    string graph = VideoGraph(c, options, 0, options.Width, options.Height, options.Fps, effects) + ";" + AudioGraph(c, options, 0);
                    args.AddRange(new[] { "-filter_complex", graph, "-map", "[v]", "-map", "[a]", "-t", N(c.Duration), "-c:v", "libx264", "-crf", crf.ToString(Inv), "-preset", preset, "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k", "-ar", "44100", "-ac", "2", "-threads", "2", "-progress", "pipe:1", "-nostats" });
                    string name = "part" + i.ToString("D6", Inv) + ".mp4";
                    args.Add(name);
                    double baseDone = done;
                    ProcessTools.Run("ffmpeg", args, work, token, s => ReadProgress(s, t => { if (progress != null) progress(Math.Min(.9, .9 * (baseDone + Math.Min(t, c.Duration)) / total)); }));
                    entries.Add("file '" + name + "'");
                    // AAC priming packets have negative timestamps. The concat
                    // demuxer's default start_time would shift every visual boundary.
                    entries.Add("inpoint 0");
                    entries.Add("duration " + N(c.Duration));
                    done += c.Duration;
                }
                File.WriteAllLines(Path.Combine(work, "concat.txt"), entries, new UTF8Encoding(false));
                ProcessTools.Run("ffmpeg", new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-f", "concat", "-safe", "1", "-i", "concat.txt", "-map", "0:v:0", "-map", "0:a:0", "-c", "copy", "-movflags", "+faststart", "-progress", "pipe:1", staging }, work, token,
                    s => ReadProgress(s, t => { if (progress != null) progress(.9 + .099 * Math.Min(1, t / total)); }));
                token.ThrowIfCancellationRequested();
                if (File.Exists(target)) File.Replace(staging, target, null); else File.Move(staging, target);
                if (progress != null) progress(1);
            }
            finally { DeleteFile(staging); DeleteDirectory(work); }
        }

        public static Bitmap Frame(Clip clip, ProjectOptions options, double localSeconds, int width, int height, CancellationToken token)
        {
            CheckClip(clip); CheckOptions(options, width, height);
            double local = Local(clip, localSeconds);
            if (localSeconds >= clip.Duration) local = Math.Max(0, clip.Duration - 1.0 / options.Fps);
            string work = Workspace();
            Bitmap result = null;
            try
            {
                PrepareText(work, clip, options);
                // Input -ss is accurate and fast. A bounded preroll (not the whole clip)
                // also permits returning a preceding frame when the request lies after
                // the last frame timestamp but still inside the clip's source range.
                double decodeStart = clip.Source.IsImage ? local : Math.Max(0, local - .25 / clip.Speed);
                var args = Inputs(clip, options, decodeStart, false, false, token);
                var effects = new RenderEffects(clip, options, decodeStart, width, height, work, args, token, local);
                args.AddRange(new[] { "-filter_complex", VideoGraph(clip, options, decodeStart, width, height, 0, effects), "-map", "[v]" });
                if (clip.Source.IsImage) args.AddRange(new[] { "-frames:v", "1" });
                else args.AddRange(new[] { "-t", N(Math.Max(.000001, local - decodeStart + .000001)) });
                args.AddRange(new[] { "-an", "-pix_fmt", "bgr24", "-threads", "1", "-f", "rawvideo", "pipe:1" });
                ProcessTools.Run("ffmpeg", args, work, token, s =>
                {
                    byte[] data = new byte[checked(width * height * 3)];
                    while (ReadFrame(s, data, token)) { Bitmap next = BitmapFrom(data, width, height); if (result != null) result.Dispose(); result = next; }
                });
                if (result == null) throw new InvalidOperationException("No video frame could be decoded at this time.");
                return result;
            }
            catch { if (result != null) result.Dispose(); throw; }
            finally { DeleteDirectory(work); }
        }

        // Ownership of each bitmap transfers to the callback. The receiver must dispose it.
        // No -re: the caller owns pacing and may block in either streaming callback.
        public static void PlayVideo(Clip clip, ProjectOptions options, double localSeconds, int width, int height, int fps, Action<Bitmap> frame, CancellationToken token)
        {
            CheckClip(clip); CheckOptions(options, width, height);
            if (fps < 1 || fps > 240) throw new ArgumentOutOfRangeException("fps");
            if (frame == null) throw new ArgumentNullException("frame");
            double local = Local(clip, localSeconds);
            token.ThrowIfCancellationRequested();
            if (localSeconds >= clip.Duration) return;
            string work = Workspace();
            try
            {
                PrepareText(work, clip, options);
                var args = Inputs(clip, options, local, false, false, token);
                var effects = new RenderEffects(clip, options, local, width, height, work, args, token);
                args.AddRange(new[] { "-filter_complex", VideoGraph(clip, options, local, width, height, fps, effects), "-map", "[v]", "-t", N(clip.Duration - local), "-an", "-pix_fmt", "bgr24", "-threads", "1", "-f", "rawvideo", "pipe:1" });
                ProcessTools.Run("ffmpeg", args, work, token, s => { byte[] data = new byte[checked(width * height * 3)]; while (ReadFrame(s, data, token)) { token.ThrowIfCancellationRequested(); frame(BitmapFrom(data, width, height)); } });
            }
            finally { DeleteDirectory(work); }
        }

        // Chunks are independent owned arrays of little-endian 44100 Hz stereo signed 16 PCM.
        public static void PlayAudio(Clip clip, ProjectOptions options, double localSeconds, Action<byte[]> pcm, CancellationToken token)
        {
            CheckClip(clip); if (options == null) throw new ArgumentNullException("options");
            if (pcm == null) throw new ArgumentNullException("pcm");
            double local = Local(clip, localSeconds);
            token.ThrowIfCancellationRequested();
            if (localSeconds >= clip.Duration) return;
            string work = Workspace();
            try
            {
                var args = Inputs(clip, options, local, true, false, token);
                args.AddRange(new[] { "-filter_complex", AudioGraph(clip, options, local), "-map", "[a]", "-t", N(clip.Duration - local), "-vn", "-ar", "44100", "-ac", "2", "-c:a", "pcm_s16le", "-f", "s16le", "pipe:1" });
                ProcessTools.Run("ffmpeg", args, work, token, s =>
                {
                    byte[] buffer = new byte[4096];
                    while (true)
                    {
                        int count = 0;
                        while (count < buffer.Length) { token.ThrowIfCancellationRequested(); int n = s.Read(buffer, count, buffer.Length - count); if (n == 0) break; count += n; }
                        if (count == 0) break;
                        if (count % 4 != 0) throw new InvalidDataException("Incomplete stereo PCM sample.");
                        byte[] chunk = new byte[count]; Buffer.BlockCopy(buffer, 0, chunk, 0, count); pcm(chunk);
                    }
                });
            }
            finally { DeleteDirectory(work); }
        }

        static List<string> Inputs(Clip c, ProjectOptions o, double local, bool audio, bool video, CancellationToken token)
        {
            var a = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-filter_complex_threads", "1" };
            if (c.Source.IsImage) a.AddRange(new[] { "-loop", "1", "-framerate", Math.Max(1, o.Fps).ToString(Inv) });
            else
            {
                double seek = c.SourceIn + local * c.Speed;
                a.AddRange(new[] { "-ss", N(seek) });
                if (c.SourceOut > c.SourceIn) a.AddRange(new[] { "-t", N(Math.Max(.000001, c.SourceOut - seek)) });
            }
            a.AddRange(new[] { "-protocol_whitelist", "file,pipe", "-i", Path.GetFullPath(c.Source.Path) });
            if (audio && (!c.Source.HasAudio || c.Source.IsImage)) a.AddRange(new[] { "-f", "lavfi", "-i", "anullsrc=r=44100:cl=stereo" });
            if (audio && !string.IsNullOrWhiteSpace(o.MusicPath))
            {
                string music = Path.GetFullPath(o.MusicPath);
                if (!File.Exists(music)) throw new FileNotFoundException("Project music was not found.", music);
                double duration = ProbeDuration(music, token);
                double offset = Math.Max(0, c.Start + local);
                if (duration > 0) offset %= duration;
                a.AddRange(new[] { "-stream_loop", "-1", "-ss", N(offset), "-protocol_whitelist", "file,pipe", "-i", music });
            }
            return a;
        }

        static string VideoGraph(Clip c, ProjectOptions o, double local, int w, int h, int fps, RenderEffects effects)
        {
            ClipStyle s = c.Style ?? new ClipStyle();
            var f = new List<string> { "[0:v]settb=AVTB", "setpts=(PTS-STARTPTS)/" + N(c.Source.IsImage ? 1 : c.Speed) + "+round(" + N(local) + "/TB)" };
            if (s.Rotation == 90) f.Add("transpose=1");
            else if (s.Rotation == 180) { f.Add("hflip"); f.Add("vflip"); }
            else if (s.Rotation == 270) f.Add("transpose=2");
            if (s.Mirror) f.Add("hflip");
            f.Add("format=rgb24");
            f.Add("scale=" + w + ":" + h + ":force_original_aspect_ratio=" + (s.Fill ? "increase" : "decrease"));
            double zoom = Math.Max(1, Math.Min(3, s.Zoom));
            f.Add("scale=trunc(iw*" + N(zoom) + "/2)*2:trunc(ih*" + N(zoom) + "/2)*2");
            f.Add("crop=min(iw\\," + w + "):min(ih\\," + h + ")");
            f.Add("pad=" + w + ":" + h + ":(ow-iw)/2:(oh-ih)/2:black");
            f.Add("setsar=1");
            switch (s.Filter)
            {
                case "Mono": f.Add("hue=s=0"); break;
                case "Sepia": f.Add("colorchannelmixer=.393:.769:.189:0:.349:.686:.168:0:.272:.534:.131"); break;
                case "Vivid": f.Add("eq=contrast=1.12:saturation=1.35"); break;
                case "Warm": f.Add("colorbalance=rs=.08:bs=-.06"); break;
                case "Cool": f.Add("colorbalance=rs=-.06:bs=.08"); break;
                case "Negative": f.Add("negate"); break;
            }
            f.Add("eq=brightness=" + N(s.Brightness) + ":contrast=" + N(s.Contrast) + ":saturation=" + N(s.Saturation));
            if (!string.IsNullOrEmpty(s.Title))
            {
                string y = s.TitlePosition == "Top" ? "h*0.08" : s.TitlePosition == "Center" ? "(h-text_h)/2" : "h-text_h-h*0.08";
                string font = Font();
                f.Add("drawtext=" + font + "textfile=title.txt:expansion=none:fontcolor=white:fontsize=" + Math.Max(12, h / 22) + ":x=(w-text_w)/2:y=" + y + ":box=1:boxcolor=black@0.5:boxborderw=8");
            }
            if (!string.IsNullOrWhiteSpace(o.Srt)) { f.Add("setpts=PTS+" + N(c.Start) + "/TB"); f.Add("subtitles=captions.srt"); f.Add("setpts=PTS-" + N(c.Start) + "/TB"); }
            if (s.FadeIn > 0) f.Add("fade=t=in:st=0:d=" + N(s.FadeIn));
            if (s.FadeOut > 0) f.Add("fade=t=out:st=" + N(Math.Max(0, c.Duration - s.FadeOut)) + ":d=" + N(s.FadeOut));
            // Keep clip-relative timestamps through effects, including seeks. Only
            // reset for the output clock after stickers and transitions have evaluated.
            return effects.Graph(string.Join(",", f), fps);
        }

        static string AudioGraph(Clip c, ProjectOptions o, double local)
        {
            ClipStyle s = c.Style ?? new ClipStyle();
            bool sourceAudio = c.Source.HasAudio && !c.Source.IsImage;
            var f = new List<string> { sourceAudio ? "[0:a]aresample=44100" : "[1:a]aresample=44100" };
            if (sourceAudio)
            {
                double speed = c.Speed;
                while (speed > 2) { f.Add("atempo=2"); speed /= 2; }
                while (speed < .5) { f.Add("atempo=0.5"); speed /= .5; }
                f.Add("atempo=" + N(speed));
            }
            f.Add("aformat=sample_fmts=fltp:sample_rates=44100:channel_layouts=stereo");
            f.Add("volume=" + N(s.Volume));
            f.Add("asetpts=PTS-STARTPTS+" + N(local) + "/TB");
            if (s.AudioIn > 0) f.Add("afade=t=in:st=0:d=" + N(s.AudioIn));
            if (s.AudioOut > 0) f.Add("afade=t=out:st=" + N(Math.Max(0, c.Duration - s.AudioOut)) + ":d=" + N(s.AudioOut));
            f.Add("asetpts=PTS-STARTPTS");
            f.Add("apad"); f.Add("atrim=duration=" + N(c.Duration - local));
            string graph = string.Join(",", f);
            if (string.IsNullOrWhiteSpace(o.MusicPath)) return graph + "[a]";
            int musicIndex = sourceAudio ? 1 : 2;
            return graph + "[base];[" + musicIndex + ":a]aresample=44100,aformat=sample_fmts=fltp:sample_rates=44100:channel_layouts=stereo,asetpts=PTS-STARTPTS,volume=" + N(o.MusicVolume) + ",atrim=duration=" + N(c.Duration - local) + "[music];[base][music]amix=inputs=2:duration=first:dropout_transition=0:normalize=0,alimiter=limit=0.95:level=0:latency=1[a]";
        }

        static string Font()
        {
            string win = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf");
            string linux = "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf";
            string path = File.Exists(win) ? win : File.Exists(linux) ? linux : null;
            if (path == null) return "";
            // The font is copied into the safe working directory by PrepareText.
            return "fontfile=font.ttf:";
        }
        static void PrepareText(string work, Clip c, ProjectOptions o)
        {
            File.WriteAllText(Path.Combine(work, "title.txt"), c.Style == null ? "" : c.Style.Title ?? "", new UTF8Encoding(false));
            if (!string.IsNullOrWhiteSpace(o.Srt)) File.WriteAllText(Path.Combine(work, "captions.srt"), o.Srt, new UTF8Encoding(false));
            string win = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf");
            string linux = "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf";
            string font = File.Exists(win) ? win : File.Exists(linux) ? linux : null;
            if (font != null) File.Copy(font, Path.Combine(work, "font.ttf"), true);
        }
        static double ProbeDuration(string path, CancellationToken token)
        {
            string text = "";
            ProcessTools.Run("ffprobe", new[] { "-v", "error", "-show_entries", "format=duration", "-of", "default=noprint_wrappers=1:nokey=1", "-protocol_whitelist", "file,pipe", path }, null, token, s => { using (var r = new StreamReader(s)) text = r.ReadToEnd(); });
            double value;
            if (!double.TryParse(text.Trim(), NumberStyles.Float, Inv, out value) || value <= 0) throw new InvalidDataException("Music duration could not be determined.");
            return value;
        }
        static void ReadProgress(Stream stream, Action<double> update)
        {
            using (var reader = new StreamReader(stream))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.StartsWith("out_time_us=", StringComparison.Ordinal)) { double us; if (double.TryParse(line.Substring(12), NumberStyles.Float, Inv, out us)) update(Math.Max(0, us / 1000000)); }
                }
            }
        }
        static bool ReadFrame(Stream stream, byte[] data, CancellationToken token)
        {
            int position = 0;
            while (position < data.Length) { token.ThrowIfCancellationRequested(); int n = stream.Read(data, position, data.Length - position); if (n == 0) { if (position != 0) throw new InvalidDataException("Incomplete BGR frame."); return false; } position += n; }
            return true;
        }
        static Bitmap BitmapFrom(byte[] data, int w, int h)
        {
            var bitmap = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            BitmapData bits = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try { for (int y = 0; y < h; y++) Marshal.Copy(data, y * w * 3, IntPtr.Add(bits.Scan0, y * bits.Stride), w * 3); }
            finally { bitmap.UnlockBits(bits); }
            return bitmap;
        }
        static void CheckClip(Clip c)
        {
            if (c == null || c.Source == null) throw new ArgumentException("Clip has no source.");
            if (!File.Exists(c.Source.Path)) throw new FileNotFoundException("Source was not found.", c.Source.Path);
            if (!Finite(c.Duration) || c.Duration <= 0 || !Finite(c.Speed) || c.Speed < .25 || c.Speed > 4 || !Finite(c.SourceIn) || c.SourceIn < 0 || !Finite(c.Start) || c.Start < 0) throw new ArgumentException("Invalid clip duration, source range, speed, or timeline start.");
        }
        static bool Finite(double n) { return !double.IsNaN(n) && !double.IsInfinity(n); }
        static void CheckOptions(ProjectOptions o, int w, int h)
        {
            if (o == null) throw new ArgumentNullException("options");
            if (w < 2 || h < 2 || w > 16384 || h > 16384 || o.Fps < 1 || o.Fps > 240) throw new ArgumentException("Invalid dimensions or frame rate.");
        }
        static double Local(Clip c, double seconds)
        {
            if (!Finite(seconds)) throw new ArgumentOutOfRangeException("localSeconds");
            return Math.Max(0, Math.Min(seconds, Math.Max(0, c.Duration - Math.Min(.001, c.Duration / 2))));
        }
        static bool SamePath(string a, string b) { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        static string Workspace() { string p = Path.Combine(Path.GetTempPath(), "dt-render-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(p); return p; }
        static void DeleteFile(string p) { try { if (File.Exists(p)) File.Delete(p); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        static void DeleteDirectory(string p) { try { if (Directory.Exists(p)) Directory.Delete(p, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
