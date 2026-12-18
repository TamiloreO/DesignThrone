using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace DesignThrone
{
    // Per invocation: no shared mutable cache or source files. Every auxiliary input
    // is finite; the main video is always the framesync master. Audio is untouched.
    internal sealed class RenderEffects
    {
        static string N(double n) { return n.ToString("0.########", CultureInfo.InvariantCulture); }
        readonly double local;
        readonly double? stillTime;
        readonly int width, height;
        readonly List<Sticker> stickers = new List<Sticker>();
        readonly List<int> inputs = new List<int>();
        readonly double transitionDuration;
        readonly string transition;
        int previousInput = -1;

        public RenderEffects(Clip c, ProjectOptions o, double seek, int w, int h, string work, List<string> args, CancellationToken token, double? requestedTime = null)
        {
            local = seek; stillTime = requestedTime; width = w; height = h;
            ClipStyle style = c.Style ?? new ClipStyle();
            transition = style.Transition;
            transitionDuration = Math.Min(c.Duration, Math.Max(.1, Math.Min(2, style.TransitionSeconds)));
            int index = args.Count(a => a == "-i");
            foreach (Sticker sticker in (style.Stickers ?? new List<Sticker>()).Take(8))
            {
                token.ThrowIfCancellationRequested();
                if (sticker == null || sticker.End <= local || sticker.Start >= c.Duration) continue;
                sticker.Validate();
                string name = "sticker" + inputs.Count + ".png";
                StickerArt.Save(sticker.Kind, Path.Combine(work, name));
                AddImage(args, name, o.Fps, c.Duration - local);
                stickers.Add(sticker); inputs.Add(index++);
            }
            if (c.Previous != null && transition != "Cut" && transitionDuration > local)
            {
                // The previous styled last frame is held, not a second moving clip.
                // Do not traverse Previous, including malformed/cyclic caller graphs.
                Clip p = c.Previous;
                var held = new Clip { Id = p.Id, Media = p.Media, Start = p.Start, Duration = p.Duration,
                    SourceIn = p.SourceIn, SourceOut = p.SourceOut, Speed = p.Speed, Source = p.Source,
                    Style = p.Style, Previous = null };
                using (Bitmap frame = Renderer.Frame(held, o, Math.Max(0, p.Duration - 1.0 / o.Fps), w, h, token))
                    frame.Save(Path.Combine(work, "previous.png"), ImageFormat.Png);
                AddImage(args, "previous.png", o.Fps, c.Duration - local);
                previousInput = index;
            }
        }

        static void AddImage(List<string> args, string file, int fps, double duration)
        {
            args.AddRange(new[] { "-loop", "1", "-framerate", fps.ToString(CultureInfo.InvariantCulture),
                "-t", N(duration + 1), "-protocol_whitelist", "file,pipe", "-i", file });
        }

        public string Graph(string picture, int fps)
        {
            // AVTB keeps sub-frame seek offsets consistent across unequal source rates.
            string graph = picture + ",settb=AVTB[styled]";
            string current = "styled";
            for (int i = 0; i < stickers.Count; i++)
            {
                Sticker s = stickers[i];
                int size = Math.Max(1, (int)Math.Round(Math.Min(width, height) * s.Size));
                graph += ";[" + inputs[i] + ":v]scale=" + size + ":" + size + ",format=rgba,colorchannelmixer=aa=" + N(s.Opacity)
                    + ",settb=AVTB,setpts=PTS-STARTPTS+round(" + N(local) + "/TB)[art" + i + "]";
                string next = "st" + i;
                graph += ";[" + current + "][art" + i + "]overlay=x=" + N(width * s.X) + "-overlay_w/2:y=" + N(height * s.Y)
                    + "-overlay_h/2:eof_action=repeat:shortest=0:enable='gte(round(" + (stillTime.HasValue ? N(stillTime.Value) : "t") + "*1000000)," + N(Math.Round(s.Start * 1000000)) + ")*lt(round(" + (stillTime.HasValue ? N(stillTime.Value) : "t") + "*1000000)," + N(Math.Round(s.End * 1000000)) + ")'[" + next + "]";
                current = next;
            }
            if (previousInput >= 0)
            {
                graph += ";[" + previousInput + ":v]format=yuv444p,settb=AVTB,setpts=PTS-STARTPTS+" + N(local) + "/TB[held]";
                string time = stillTime.HasValue ? N(stillTime.Value) : "T";
                string overlayTime = stillTime.HasValue ? N(stillTime.Value) : "t";
                string p = "min(1,max(0," + time + "/" + N(transitionDuration) + "))";
                if (transition == "Slide left")
                {
                    // Slide both full styled canvases left. Finite image inputs and
                    // overlay's first-input clock avoid xfade's equal-rate/EOF traps.
                    graph += ";[" + current + "]split[slide][clock];[clock]drawbox=color=black:t=fill[blank]";
                    graph += ";[blank][held]overlay=x='-W*min(1,max(0," + overlayTime + "/" + N(transitionDuration) + "))':y=0:eof_action=repeat[shifted]";
                    graph += ";[shifted][slide]overlay=x='W*(1-min(1,max(0," + overlayTime + "/" + N(transitionDuration) + ")))':y=0:eof_action=repeat[transitioned]";
                }
                else
                {
                    string expression;
                    switch (transition)
                    {
                        case "Wipe left": expression = "if(gte(X,W*(1-" + p + ")),A,B)"; break;
                        case "Wipe right": expression = "if(lt(X,W*" + p + "),A,B)"; break;
                        case "Dip black": expression = "if(lt(T," + N(transitionDuration / 2) + "),B*(1-2*" + p + ")+C*2*" + p + ",A*(2*" + p + "-1)+C*(2-2*" + p + "))"; break;
                        case "Flash white":
                            // In planar YUV white is 255 luma, 128 chroma.
                            expression = "if(lt(T," + N(transitionDuration / 2) + "),B*(1-2*" + p + ")+C*2*" + p + ",A*(2*" + p + "-1)+C*(2-2*" + p + "))";
                            break;
                        default: expression = "A*" + p + "+B*(1-" + p + ")"; break;
                    }
                    if (stillTime.HasValue) expression = expression.Replace("T", time);
                    graph += ";[" + current + "]format=yuv444p[incoming]";
                    if (transition == "Flash white" || transition == "Dip black")
                        graph += ";[incoming][held]blend=c0_expr='" + expression.Replace("C", transition == "Flash white" ? "255" : "16") + "':c1_expr='" + expression.Replace("C", "128") + "':c2_expr='" + expression.Replace("C", "128") + "':shortest=0:repeatlast=1[transitioned]";
                    else graph += ";[incoming][held]blend=all_expr='" + expression + "':shortest=0:repeatlast=1[transitioned]";
                }
                current = "transitioned";
            }
            graph += ";[" + current + "]setpts=PTS-STARTPTS";
            if (fps > 0) graph += ",fps=" + fps.ToString(CultureInfo.InvariantCulture);
            return graph + "[v]";
        }
    }
}
