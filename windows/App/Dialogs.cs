using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace DesignThrone {
    internal class ToolDialog:Form {
        public ToolDialog(string title,int w,int h){Text=title;ClientSize=new Size(w,h);BackColor=UI.Panel;ForeColor=UI.Text;Font=UI.Font();ShowInTaskbar=false;ShowIcon=false;MaximizeBox=false;MinimizeBox=false;FormBorderStyle=FormBorderStyle.FixedDialog;StartPosition=FormStartPosition.CenterParent;}
        protected void Fail(Exception ex){MessageBox.Show(this,UI.ShortError(ex),Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        protected Button Add(string label,int x,int y,int width,Action action,bool primary=false){return UI.At(this,UI.Btn(label,()=>{try{action();}catch(Exception ex){Fail(ex);}},primary),x,y,width,34);}
        protected ComboBox Choice(int y,params string[] items){var c=UI.At(this,new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,BackColor=UI.Button,ForeColor=UI.Text,FlatStyle=FlatStyle.Flat},150,y,280,31);c.Items.AddRange(items);c.SelectedIndex=1;return c;}
    }
    internal sealed class ExportDialog:ToolDialog {
        readonly ComboBox quality,speed;
        public int Crf{get{return new[]{25,20,16}[quality.SelectedIndex];}}
        public string Preset{get{return new[]{"ultrafast","veryfast","medium"}[speed.SelectedIndex];}}
        public ExportDialog(ProjectOptions o,double duration):base("Export video",455,335){
            UI.At(this,UI.Label("H.264 / AAC",UI.Mint,15,true),23,14,260,36);
            UI.At(this,UI.Label(o.Width+" × "+o.Height+"     |     "+o.Fps+" fps     |     "+Media.Time(duration),UI.Text),24,55,410,30);
            UI.At(this,UI.Label("Quality",UI.Dim),24,102,120,26);quality=Choice(102,"Compact file","High quality","Very high quality");
            UI.At(this,UI.Label("Encoder",UI.Dim),24,146,120,26);speed=Choice(146,"Fastest   /   larger file","Balanced","Smaller file   /   slower");
            UI.At(this,UI.Label("Change resolution or frame rate on the Project tab. Keep enough free space on the system drive for temporary video segments.",UI.Dim,9),24,188,405,69);
            CancelButton=Add("Cancel",196,276,86,()=>DialogResult=DialogResult.Cancel);AcceptButton=Add("Choose file…",292,276,138,()=>DialogResult=DialogResult.OK,true);
        }
    }
    internal sealed class CaptionDialog:ToolDialog {
        readonly TextBox editor;
        public string Result{get;private set;}
        public CaptionDialog(string srt,double position,double duration):base("Captions   /   SubRip",642,524){
            UI.At(this,UI.Label("Timed captions",UI.Text,15,true),22,12,315,37);
            UI.At(this,UI.Label("Use blank lines between cues. Times stay fixed when you move clips. Captions will be burned into the MP4.",UI.Dim),22,52,598,52);
            editor=UI.At(this,new TextBox{BackColor=UI.Back,ForeColor=UI.Text,Multiline=true,Font=new Font(FontFamily.GenericMonospace,10),AcceptsReturn=true,ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.FixedSingle,MaxLength=300000,Text=srt},22,110,598,290);
            Add("Import SRT",22,413,114,()=>{using(var d=new OpenFileDialog{Filter="SubRip captions|*.srt|Text|*.txt"})if(d.ShowDialog(this)==DialogResult.OK){if(new FileInfo(d.FileName).Length>300000)throw new IOException("Choose an SRT file below 300 KB.");editor.Text=Media.CleanSrt(File.ReadAllText(d.FileName,new UTF8Encoding(false,true)));}});
            Add("Save SRT",145,413,100,()=>{var text=Media.CleanSrt(editor.Text);if(text.Length==0)throw new IOException("Add a caption first.");using(var d=new SaveFileDialog{Filter="SubRip captions|*.srt",DefaultExt="srt"})if(d.ShowDialog(this)==DialogResult.OK){if(!Path.GetExtension(d.FileName).Equals(".srt",StringComparison.OrdinalIgnoreCase))throw new IOException("Use a .srt filename.");File.WriteAllText(d.FileName,text,new UTF8Encoding(false));}});
            Add("Add at playhead",255,413,157,()=>{
                if(position>=duration)throw new InvalidOperationException("Seek to a point before the end of the project.");
                var text=Media.CleanSrt(editor.Text);int n=String.IsNullOrEmpty(text)?1:text.Split(new[]{"\r\n\r\n"},StringSplitOptions.RemoveEmptyEntries).Length+1;
                editor.Text=text+n+"\r\n"+Media.SrtStamp(position)+" --> "+Media.SrtStamp(Math.Min(duration,position+2))+"\r\nCaption";
                editor.Focus();editor.Select(editor.TextLength-7,7);editor.ScrollToCaret();
            });
            CancelButton=Add("Cancel",385,471,94,()=>DialogResult=DialogResult.Cancel);
            Add("Apply captions",489,471,131,()=>{Result=Media.CleanSrt(editor.Text);DialogResult=DialogResult.OK;},true);
        }
    }
    internal sealed class CutDialog:ToolDialog {
        readonly NumericUpDown from,to;
        readonly double duration,frame;
        readonly Label summary;
        public double From {get;private set;}
        public double To {get;private set;}
        public CutDialog(Clip clip,ProjectOptions options,double playhead):base("Cuts / Remove a range",536,356){
            duration=clip.Duration;frame=1.0/options.Fps;
            UI.At(this,UI.Label("Remove a range",UI.Mint,15,true),22,13,490,34);
            UI.At(this,UI.Label("Selected clip "+clip.Id+" · "+System.IO.Path.GetFileName(clip.Source.Path),UI.Text),22,50,490,27);
            UI.At(this,UI.Label("Enter clip-local seconds. Removes the middle in one action and closes the gap. Both remainders must retain at least one frame.",UI.Dim),22,83,490,55);
            UI.At(this,UI.Label("Start · sec",UI.Text),22,149,110,28);
            UI.At(this,UI.Label("End · sec",UI.Text),22,193,110,28);
            from=UI.At(this,new NumericUpDown {Minimum=0,Maximum=(decimal)duration,Increment=(decimal)frame,DecimalPlaces=6,BackColor=UI.Back,ForeColor=UI.Text,AccessibleName="Cut start in clip-local seconds"},139,149,166,28);
            to=UI.At(this,new NumericUpDown {Minimum=0,Maximum=(decimal)duration,Increment=(decimal)frame,DecimalPlaces=6,BackColor=UI.Back,ForeColor=UI.Text,AccessibleName="Cut end in clip-local seconds"},139,193,166,28);
            double head=Math.Max(frame,Math.Min(duration-2*frame,playhead-clip.Start));
            from.Value=(decimal)head;to.Value=(decimal)Math.Min(duration-frame,head+Math.Min(1,(duration-2*frame)/2));
            Add("Use playhead",322,146,190,()=>from.Value=(decimal)Math.Max(0,Math.Min(duration,playhead-clip.Start)));
            Add("Use playhead",322,190,190,()=>to.Value=(decimal)Math.Max(0,Math.Min(duration,playhead-clip.Start)));
            summary=UI.At(this,UI.Label("",UI.Dim,9),22,239,490,47);
            from.ValueChanged+=(s,e)=>Summarize();to.ValueChanged+=(s,e)=>Summarize();Summarize();
            CancelButton=Add("Cancel",282,301,95,()=>DialogResult=DialogResult.Cancel);
            AcceptButton=Add("Remove range",387,301,125,()=>{
                ValidateChildren();double a=(double)from.Value,b=(double)to.Value;
                Check.That(a>=frame-1e-7 && b>a && b<=duration-frame+1e-7,"Choose start < end and leave at least one frame ("+frame.ToString("0.######")+" sec) on each side.");
                From=clip.Start+a;To=clip.Start+b;DialogResult=DialogResult.OK;
            },true);
        }
        void Summarize(){double a=(double)from.Value,b=(double)to.Value;bool valid=a>=frame-1e-7 && b>a && b<=duration-frame+1e-7;summary.ForeColor=valid?UI.Mint:UI.Coral;summary.Text=valid?"Remove "+(b-a).ToString("0.###")+" sec · keep "+a.ToString("0.###")+" sec left / "+(duration-b).ToString("0.###")+" sec right.\nUndo restores the entire cut in one step.":"Leave one frame on both sides; end must be later than start.";}
    }
}
