using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
[assembly:AssemblyTitle("DesignThrone")]
[assembly:AssemblyProduct("DesignThrone")]
[assembly:AssemblyDescription("Offline video editor for Windows")]
[assembly:AssemblyVersion("1.1.0.0")]
[assembly:AssemblyFileVersion("1.1.0.0")]
namespace DesignThrone {
    internal static class Program {
        [STAThread] static void Main(string[] args){
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException+=(s,e)=>Report(e.Exception);
            try {
                if(!Environment.Is64BitProcess)throw new PlatformNotSupportedException("DesignThrone requires 64-bit Windows.");
                foreach(string tool in new[]{"ffmpeg","ffprobe"}) if(!File.Exists(ProcessTools.PathFor(tool)))throw new FileNotFoundException("Missing "+tool+". Extract the entire portable folder or reinstall DesignThrone.");
                using(var main=new MainForm(args)) Application.Run(main);
            }catch(Exception ex){Report(ex);}
        }
        static void Report(Exception ex){Console.Error.WriteLine(ex);MessageBox.Show(UI.ShortError(ex),"DesignThrone",MessageBoxButtons.OK,MessageBoxIcon.Error);}
    }
}
