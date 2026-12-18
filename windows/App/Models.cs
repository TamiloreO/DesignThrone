using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace DesignThrone {
    internal static class Check {
        public static void That(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
        public static bool Range(double n, double min, double max) { return n >= min && n <= max; }
        public static void Local(string file) {
            That(!String.IsNullOrWhiteSpace(file) && Path.IsPathRooted(file) && file.IndexOfAny(Path.GetInvalidPathChars()) < 0, "Select a local file with an absolute path.");
            if (Path.DirectorySeparatorChar == '\\') That(file.Length > 3 && Char.IsLetter(file[0]) && file[1] == ':' && (file[2] == '\\' || file[2] == '/'), "Select a file on a local or mapped drive.");
        }
    }
    internal sealed class Asset {
        public string Path {get; set;} = "";
        public double Duration {get; set;}
        public bool IsImage {get; set;}
        public bool HasAudio {get; set;}
        public int Width {get; set;}
        public int Height {get; set;}
        public Asset Copy() { return (Asset)MemberwiseClone(); }
        public void Validate() {
            Check.Local(Path);
            Check.That(Width>0 && Height>0 && Width<=32768 && Height<=32768 && Check.Range(Duration,0.001,86400), "Invalid media dimensions or duration. Choose a playable file up to 24 hours long.");
        }
    }
    internal sealed class Clip {
        public ulong Id {get;set;}
        public ulong Media {get;set;}
        public double Start {get;set;}
        public double Duration {get;set;}
        public double SourceIn {get;set;}
        public double SourceOut {get;set;}
        public double Speed {get;set;} = 1;
        public double End {get { return Start+Duration; }}
        public Asset Source {get;set;}
        public ClipStyle Style {get;set;} = new ClipStyle();
        public Clip Previous {get;set;}
        public Clip Copy() { var c=(Clip)MemberwiseClone(); c.Style=Style.Copy(); c.Source=Source.Copy(); return c; }
    }
    internal sealed class Sticker {
        public string Kind {get;set;} = "Rocket";
        public double X {get;set;} = .5;
        public double Y {get;set;} = .5;
        public double Size {get;set;} = .24;
        public double Opacity {get;set;} = 1;
        public double Start {get;set;}
        public double End {get;set;} = 2;
        public Sticker Copy() { return (Sticker)MemberwiseClone(); }
        public void Validate() {
            Check.That(StickerArt.Names.Contains(Kind), "Choose a built-in sticker.");
            Check.That(Check.Range(X,0,1) && Check.Range(Y,0,1) && Check.Range(Size,.05,.8) && Check.Range(Opacity,.05,1), "Invalid sticker placement or opacity.");
            Check.That(Start >= 0 && End > Start && End <= 345600.01, "Choose a valid sticker time range.");
        }
    }
    internal sealed class ClipStyle {
        public static readonly string[] Transitions = {"Cut","Dissolve","Wipe left","Wipe right","Slide left","Dip black","Flash white"};
        public string Transition {get;set;} = "Cut";
        public double TransitionSeconds {get;set;} = .5;
        public List<Sticker> Stickers {get;set;} = new List<Sticker>();
        public string Title {get;set;} = "";
        public string TitlePosition {get;set;} = "Bottom";
        public string Filter {get;set;} = "None";
        public int Rotation {get;set;}
        public bool Mirror {get;set;}
        public bool Fill {get;set;}
        public double Zoom {get;set;} = 1;
        public double Brightness {get;set;}
        public double Contrast {get;set;} = 1;
        public double Saturation {get;set;} = 1;
        public double Volume {get;set;} = 1;
        public double FadeIn {get;set;}
        public double FadeOut {get;set;}
        public double AudioIn {get;set;}
        public double AudioOut {get;set;}
        public ClipStyle Copy() {
            var result = (ClipStyle)MemberwiseClone();
            result.Stickers = Stickers.Select(s => s.Copy()).ToList();
            return result;
        }
        public void Validate() {
            Check.That(Transitions.Contains(Transition) && Check.Range(TransitionSeconds,.1,2), "Invalid transition or duration.");
            Check.That(Stickers != null && Stickers.Count <= 8 && Stickers.All(s=>s!=null), "Use up to eight stickers per clip.");
            foreach(var sticker in Stickers) sticker.Validate();
            Check.That(Title!=null && Title.Length<=1000 && !Title.Contains("\0"), "Use up to 1,000 characters for a title.");
            Check.That(new[]{"Top","Center","Bottom"}.Contains(TitlePosition) && new[]{"None","Mono","Sepia","Vivid","Warm","Cool","Negative"}.Contains(Filter), "Invalid title position or filter.");
            Check.That(new[]{0,90,180,270}.Contains(Rotation) && Check.Range(Zoom,1,3) && Check.Range(Brightness,-.5,.5) && Check.Range(Contrast,.5,1.5) && Check.Range(Saturation,0,2) && Check.Range(Volume,0,2), "Invalid picture or volume setting.");
            Check.That(new[]{FadeIn,FadeOut,AudioIn,AudioOut}.All(v=>Check.Range(v,0,30)), "Use fade lengths of 0 to 30 seconds.");
        }
    }
    internal sealed class ProjectOptions {
        public int Width {get;set;} = 1920;
        public int Height {get;set;} = 1080;
        public int Fps {get;set;} = 30;
        public string MusicPath {get;set;} = "";
        public string Srt {get;set;} = "";
        public double MusicVolume {get;set;} = .25;
        public ProjectOptions Copy() { return (ProjectOptions)MemberwiseClone(); }
        public void Validate() {
            Check.That(Width>=64 && Width<=4096 && Height>=64 && Height<=4096 && (Width|Height)%2==0 && new[]{24,25,30,60}.Contains(Fps), "Invalid canvas or frame rate.");
            Check.That(Check.Range(MusicVolume,0,1), "Music volume must be between 0 and 100%.");
            if(!String.IsNullOrEmpty(MusicPath)) Check.Local(MusicPath);
            Check.That(Srt!=null && System.Text.Encoding.UTF8.GetByteCount(Srt)<=300000 && !Srt.Contains("\0"), "Captions must be valid text under 300 KB.");
        }
    }
}
