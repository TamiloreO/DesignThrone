using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace DesignThrone {
    internal static class ProcessTools {
        public static string PathFor(string tool) {
            if (tool!="ffmpeg" && tool!="ffprobe") throw new ArgumentException("Unknown media tool.");
            return Environment.OSVersion.Platform == PlatformID.Win32NT ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Tools",tool+".exe") : "/usr/bin/"+tool;
        }
        // Match the Windows CommandLineToArgvW backslash/quote rules. No cmd.exe.
        public static string Quote(string value) {
            if (value==null || value.IndexOf('\0')>=0) throw new ArgumentException("Invalid media argument.");
            var b=new StringBuilder("\""); int slashes=0;
            foreach (char c in value) {
                if(c=='\\'){slashes++;continue;}
                if(c=='\"') b.Append('\\',slashes*2+1); else b.Append('\\',slashes);
                b.Append(c); slashes=0;
            }
            return b.Append('\\',slashes*2).Append('"').ToString();
        }
        public static void Run(string tool,IEnumerable<string> args,string cwd,CancellationToken token,Action<Stream> readOutput,Action<string> errorLine=null) {
            token.ThrowIfCancellationRequested();
            var start=new ProcessStartInfo(PathFor(tool),String.Join(" ",args.Select(Quote))) {
                WorkingDirectory=String.IsNullOrEmpty(cwd)?Path.GetTempPath():cwd, UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true,StandardErrorEncoding=Encoding.UTF8
            };
            if(start.Arguments.Length>31500) throw new IOException("Too many long input paths. Export a shorter section or move the project to a shorter folder path.");
            using(var p=new Process { StartInfo=start }) {
                var errors=new Queue<string>();
                p.ErrorDataReceived+=(sender,e)=>{
                    if(e.Data==null)return;
                    lock(errors){errors.Enqueue(e.Data);if(errors.Count>12) errors.Dequeue();}
                    if(errorLine!=null)try{errorLine(e.Data);}catch(Exception ex){Debug.WriteLine(ex);}
                };
                if(!p.Start())throw new IOException("Could not start "+tool);
                Action stop=()=>{try{if(!p.HasExited)p.Kill();}catch(Exception ex){Debug.WriteLine(ex);}};
                using(token.Register(stop)) {
                    try {
                        p.StandardInput.Close(); p.BeginErrorReadLine();
                        var data=p.StandardOutput.BaseStream;
                        if(readOutput!=null) readOutput(data);
                        if(data.CanRead)data.CopyTo(Stream.Null);
                        p.WaitForExit(); token.ThrowIfCancellationRequested();
                        if(p.ExitCode!=0) {lock(errors)throw new IOException(tool+" could not process the file.\n"+String.Join("\n",errors));}
                    } catch { stop(); token.ThrowIfCancellationRequested(); throw; }
                }
            }
        }
    }
}
