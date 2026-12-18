using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace DesignThrone {
    internal static class Media {
        public const string InputFilter="Video and photos|*.mp4;*.mov;*.m4v;*.mkv;*.webm;*.avi;*.mts;*.m2ts;*.wmv;*.mpg;*.mpeg;*.gif;*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.tiff|All files|*.*";
        public const string MusicFilter="Audio files|*.mp3;*.wav;*.m4a;*.flac;*.aac;*.ogg;*.opus;*.wma|All files|*.*";
        static readonly string[] Images={".jpg",".jpeg",".png",".webp",".bmp",".tif",".tiff"};
        public static string Time(double s){ var t=TimeSpan.FromSeconds(Math.Max(0,s)); return String.Format(CultureInfo.InvariantCulture,"{0:00}:{1:00}:{2:00}.{3:00}",(int)t.TotalHours,t.Minutes,t.Seconds,t.Milliseconds/10); }
        static double Number(Dictionary<string,object> d,string k) {
            double n; return d!=null && d.ContainsKey(k) && Double.TryParse(Convert.ToString(d[k],CultureInfo.InvariantCulture),NumberStyles.Float,CultureInfo.InvariantCulture,out n) ? n : 0;
        }
        public static Asset Probe(string input,CancellationToken token,bool music=false) {
            string path=Path.GetFullPath(input); Check.Local(path);
            if(!File.Exists(path))throw new FileNotFoundException("Missing media: "+path);
            string json=null;
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(token)) {
                timeout.CancelAfter(TimeSpan.FromSeconds(40));
                try { ProcessTools.Run("ffprobe",new[]{"-v","error","-protocol_whitelist","file,pipe","-show_entries","stream=codec_type,width,height,duration:stream_disposition=attached_pic:stream_side_data=rotation:format=duration","-of","json",path},null,timeout.Token,s=>json=new StreamReader(s,Encoding.UTF8).ReadToEnd()); }
                catch(OperationCanceledException) {token.ThrowIfCancellationRequested();throw new IOException("Reading this media timed out.");}
            }
            var info=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(json);
            var streams=((System.Collections.IEnumerable)info["streams"]).Cast<Dictionary<string,object>>().ToList();
            bool audio=streams.Any(v=>Convert.ToString(v["codec_type"])=="audio");
            if(music) { Check.That(audio,"No audio track was found.");return new Asset{Path=path,HasAudio=true}; }
            var video=streams.FirstOrDefault(v=>Convert.ToString(v["codec_type"])=="video" && (!v.ContainsKey("disposition") || Number(v["disposition"] as Dictionary<string,object>,"attached_pic")==0));
            Check.That(video!=null,"No video stream. Add audio through the Music button.");
            bool image=Images.Contains(Path.GetExtension(path).ToLowerInvariant());
            double duration=Number(video,"duration");
            if(duration<=0 && info.ContainsKey("format")) duration=Number(info["format"] as Dictionary<string,object>,"duration");
            int width=(int)Number(video,"width"), height=(int)Number(video,"height");
            if(video.ContainsKey("side_data_list")) foreach(Dictionary<string,object> side in (System.Collections.IEnumerable)video["side_data_list"]) {
                if(Math.Abs(Number(side,"rotation"))%180==90){int w=width;width=height;height=w;break;}
            }
            var asset=new Asset{Path=path,Width=width,Height=height,IsImage=image,Duration=image?5:duration,HasAudio=audio && !image};
            asset.Validate();return asset;
        }
        public static Bitmap Thumbnail(Asset source,CancellationToken token) {
            Bitmap result=null;
            var args=new List<string>{"-nostdin","-loglevel","error","-protocol_whitelist","file,pipe"};
            if(!source.IsImage)args.AddRange(new[]{"-ss",Math.Min(.3,source.Duration/4).ToString("0.######",CultureInfo.InvariantCulture)});
            args.AddRange(new[]{"-i",source.Path,"-frames:v","1","-vf","scale=176:100:force_original_aspect_ratio=decrease,pad=176:100:(ow-iw)/2:(oh-ih)/2","-an","-c:v","bmp","-f","image2pipe","pipe:1"});
            ProcessTools.Run("ffmpeg",args,null,token,s=>{using(var m=new MemoryStream()){s.CopyTo(m);m.Position=0;using(var image=Image.FromStream(m))result=new Bitmap(image);}});
            return result;
        }
        public static string SrtStamp(double time){var t=TimeSpan.FromSeconds(time);return String.Format("{0:00}:{1:00}:{2:00},{3:000}",(int)t.TotalHours,t.Minutes,t.Seconds,t.Milliseconds);}
        public static string CleanSrt(string text) {
            if(String.IsNullOrWhiteSpace(text))return "";
            Check.That(Encoding.UTF8.GetByteCount(text)<=300000,"Captions must be under 300 KB.");
            string[] parts=Regex.Split(text.Trim().Replace("\r\n","\n").Replace('\r','\n'),"\\n[ \\t]*\\n+");
            var lines=new StringBuilder();var last=TimeSpan.Zero;int count=0;
            foreach(var part in parts){
                var rows=part.Trim().Split('\n');int n;int pos=Int32.TryParse(rows[0],out n)?1:0;
                var error="Check caption "+(count+1)+". Use HH:MM:SS,mmm --> HH:MM:SS,mmm, then text, then a blank line.";
                Check.That(rows.Length>=pos+2,error);
                var times=rows[pos].Split(new[]{"-->"},StringSplitOptions.None);Check.That(times.Length==2,error);
                TimeSpan a,b;
                if(!TimeSpan.TryParseExact(times[0].Trim().Replace(',','.'),@"hh\:mm\:ss\.fff",CultureInfo.InvariantCulture,out a) || !TimeSpan.TryParseExact(times[1].Trim().Replace(',','.'),@"hh\:mm\:ss\.fff",CultureInfo.InvariantCulture,out b) || b<=a)throw new InvalidDataException(error);
                Check.That(a>=last,"Caption "+(count+1)+" overlaps the previous one.");last=b;
                string value=String.Join("\r\n",rows.Skip(pos+1)).Trim();Check.That(value.Length>0 && !value.Contains("-->") && !value.Contains("\0"),error);
                lines.Append(++count).Append("\r\n").Append(SrtStamp(a.TotalSeconds)).Append(" --> ").Append(SrtStamp(b.TotalSeconds)).Append("\r\n").Append(value).Append("\r\n\r\n");
            }
            return lines.ToString();
        }
    }
}
