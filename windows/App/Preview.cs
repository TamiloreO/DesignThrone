using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DesignThrone {
    internal sealed class Preview : IDisposable {
        readonly PictureBox monitor;
        CancellationTokenSource current;
        public bool Playing {get;private set;}
        public bool Muted {get;set;}
        public event Action<double> Position;
        public event Action<string> Message;
        public event Action Ended;
        public Preview(PictureBox display){monitor=display;}
        public void Stop(){var old=current;current=null;Playing=false;if(old!=null)old.Cancel();}
        public void Clear(){Stop();Replace(null);}
        void Replace(Bitmap b){var old=monitor.Image;monitor.Image=b;if(old!=null)old.Dispose();}
        Size SizeFor(ProjectOptions o,bool playing){
            double scale=Math.Min(1,(playing?768.0:1120.0)/Math.Max(o.Width,o.Height));
            return new Size(Math.Max(2,(int)(o.Width*scale/2)*2),Math.Max(2,(int)(o.Height*scale/2)*2));
        }
        public async void Still(Clip c,ProjectOptions options,double time){
            Stop();if(c==null){Clear();return;}
            var source=current=new CancellationTokenSource();var token=source.Token;
            var clip=c.Copy();var o=options.Copy();var size=SizeFor(o,false);
            double local=Math.Min(Math.Max(0,clip.Duration-1.0/o.Fps),Math.Max(0,time-clip.Start));
            try {
                await Task.Delay(75,token);
                var image=await Task.Run(()=>Renderer.Frame(clip,o,local,size.Width,size.Height,token),token);
                if(token.IsCancellationRequested || monitor.IsDisposed)image.Dispose();else Replace(image);
            }catch(OperationCanceledException){}catch(Exception e){if(!token.IsCancellationRequested){Replace(null);Message?.Invoke(e.Message);}}
            finally {if(current==source)current=null;source.Dispose();}
        }
        public async void Play(List<Clip> sourceClips,ProjectOptions options,double from){
            Stop();if(sourceClips.Count==0)return;
            var clips=sourceClips.Select(c=>c.Copy()).ToList();var o=options.Copy();
            var source=current=new CancellationTokenSource();var token=source.Token;var size=SizeFor(o,true);
            bool mute=Muted;Playing=true;
            try {
                foreach(var clip in clips){
                    if(clip.End<=from+0.000001)continue;
                    double local=Math.Max(0,from-clip.Start);
                    int fps=Math.Min(o.Fps,24);
                    using(var both=CancellationTokenSource.CreateLinkedTokenSource(token))
                    using(var gate=new ManualResetEventSlim(false)) {
                        var ct=both.Token;
                        var clock=new Stopwatch(); int number=0;
                        var audio=Task.Run(()=>{
                            if(mute || (!clip.Source.HasAudio && String.IsNullOrEmpty(o.MusicPath)))return;
                            using(var device=new SoundOutput()){
                                if(!device.Available)return;
                                Renderer.PlayAudio(clip,o,local,bytes=>{gate.Wait(ct);device.Write(bytes,ct);},ct);
                                device.Drain(ct);
                            }
                        },ct);
                        var video=Task.Run(()=>{
                            Renderer.PlayVideo(clip,o,local,size.Width,size.Height,fps,b=>{
                                try {
                                    ct.ThrowIfCancellationRequested();
                                    if(!clock.IsRunning){clock.Start();gate.Set();}
                                    double at=number++/(double)fps;
                                    double delay=at-clock.Elapsed.TotalSeconds;
                                    if(delay<-.12 && number>1)return;
                                    if(delay>0)ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(delay));
                                    ct.ThrowIfCancellationRequested();
                                    monitor.Invoke((Action)(()=>{
                                        if(ct.IsCancellationRequested || monitor.IsDisposed)return;
                                        Replace(b);b=null;
                                        Position?.Invoke(Math.Min(clip.End,clip.Start+local+at));
                                    }));
                                } finally {if(b!=null)b.Dispose();}
                            },ct);
                            if(number==0)throw new InvalidOperationException("No frame at this point. Try seeking earlier.");
                            double rest=clip.Duration-local-clock.Elapsed.TotalSeconds;
                            if(rest>0 && rest<.5)ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(rest));
                        },ct);
                        try {await video;await audio;}
                        finally {both.Cancel();gate.Set();try{await audio;}catch{} }
                    }
                    token.ThrowIfCancellationRequested();
                }
                Position?.Invoke(clips.Last().End);
            } catch(OperationCanceledException){}catch(Exception e){if(!token.IsCancellationRequested)Message?.Invoke(e.Message);}
            finally {if(current==source){current=null;Playing=false;Ended?.Invoke();}source.Dispose();}
        }
        public void Dispose(){Clear();}
    }
}
