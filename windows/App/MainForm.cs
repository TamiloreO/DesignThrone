using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DesignThrone {
    internal static partial class UI {
        public static Font Font(float size=9.5f,bool bold=false){return new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Point);}
        public static Button Btn(string text,Action click,bool main=false){
            var b=new SurfaceButton {Text=text,AccessibleName=text,BackColor=main?Mint:Button,ForeColor=main?On:Text,FlatStyle=FlatStyle.Flat,Font=Font(main?8.75f:9.25f,main),Cursor=Cursors.Hand,Height=32,TabStop=true,UseVisualStyleBackColor=false};
            b.FlatAppearance.BorderSize=0;b.FlatAppearance.MouseOverBackColor=Hover;
            b.Click+=(s,e)=>click();return b;
        }
        public static Label Label(string text,Color color,float size=9.5f,bool bold=false){return new Label{Text=text,ForeColor=color,Font=Font(size,bold),TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,UseMnemonic=false,BackColor=Color.Transparent};}
        public static T At<T>(Control parent,T c,int x,int y,int w,int h) where T:Control {parent.Controls.Add(c);c.SetBounds(x,y,w,h);return c;}
        public static string ShortError(Exception e){var msg=e.GetBaseException().Message;return msg.Length>1400?msg.Substring(0,1400):msg;}
    }

    internal sealed partial class MainForm:Form {
        readonly Panel header=new Panel(),bin=new Panel(),screen=new Panel(),toolbar=new Panel(),foot=new Panel(),transport=new Panel();
        readonly Label name=UI.Label("",UI.Text,10,true),status=UI.Label("",UI.Dim,9),clock=UI.Label("",UI.Mint,10,true),format=UI.Label("",UI.Dim,9),listTitle=UI.Label("CLIPS",UI.Dim,9,true);
        readonly PictureBox monitor=new PictureBox{SizeMode=PictureBoxSizeMode.Zoom,BackColor=Color.FromArgb(9,11,14)};
        readonly ListBox list=new ListBox{DrawMode=DrawMode.OwnerDrawFixed,ItemHeight=74,BorderStyle=BorderStyle.None,IntegralHeight=false,BackColor=UI.Panel,ForeColor=UI.Text,AccessibleName="Clips in sequence"};
        readonly TimelineControl timeline=new TimelineControl();readonly Inspector inspector=new Inspector();
        readonly Dictionary<string,Bitmap> thumbs=new Dictionary<string,Bitmap>(StringComparer.OrdinalIgnoreCase);
        readonly ToolTip hints=new ToolTip{InitialDelay=400,ReshowDelay=100};
        readonly Dictionary<string,Button> controls=new Dictionary<string,Button>();
        readonly Panel empty=new Panel{BackColor=Color.FromArgb(9,11,14)};
        readonly ProgressBar progress=new ProgressBar{Visible=false,Maximum=1000};
        readonly System.Windows.Forms.Timer auto=new System.Windows.Forms.Timer{Interval=900};
        readonly Preview player;
        TimelineEngine engine=new TimelineEngine();
        List<Clip> clips=new List<Clip>();ProjectOptions options=new ProjectOptions();
        string projectPath;ulong selected;double position;bool dirty,binding,shutting;
        CancellationTokenSource work; CancellationTokenSource thumbnails=new CancellationTokenSource();
        readonly string localRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DesignThrone","Sessions");
        readonly string recovery;
        bool Busy {get{return work!=null;}}
        Clip Current {get{return clips.FirstOrDefault(c=>c.Id==selected);}}
        Clip UnderHead {get{return clips.FirstOrDefault(c=>position>=c.Start && position<c.End)??clips.LastOrDefault();}}
        public MainForm(string[] args){
            AutoScaleMode=AutoScaleMode.None;Font=UI.Font();BackColor=UI.Back;ForeColor=UI.Text;
            MinimumSize=new Size(1000,660);StartPosition=FormStartPosition.CenterScreen;
            var available=Screen.PrimaryScreen.WorkingArea;Size=new Size(Math.Min(1440,available.Width-20),Math.Min(900,available.Height-24));
            if(available.Width<1500 || available.Height<950)WindowState=FormWindowState.Maximized;
            try{Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);}catch{}
            recovery=Path.Combine(localRoot,Guid.NewGuid().ToString("N")+".dtproj");
            player=new Preview(monitor); player.Position+=t=>SetPosition(t,true);player.Message+=s=>SetStatus(s,true);player.Ended+=UpdateButtons;
            BuildLayout();Resize+=(s,e)=>Arrange();Arrange();
            auto.Tick+=(s,e)=>{auto.Stop();if(dirty)try{Directory.CreateDirectory(localRoot);engine.Save(recovery);}catch(Exception ex){SetStatus("Recovery save failed: "+ex.Message,true);}};
            AllowDrop=true;
            DragEnter+=(s,e)=>{if(!Busy && e.Data.GetDataPresent(DataFormats.FileDrop))e.Effect=DragDropEffects.Copy;};
            DragDrop+=(s,e)=>{if(!Busy)Receive((string[])e.Data.GetData(DataFormats.FileDrop));};
            FormClosing+=ClosingEditor;
            Shown+=(s,e)=>{
                RefreshEdit(false);SetStatus("Drop videos or photos here to begin.   F1 for shortcuts");
                if(args.Length>0)Receive(args);else RecoveryOffer();
            };
        }
        Button Command(Control host,string id,string title,int x,int y,int width,Action action,string tip="",bool main=false){
            var b=UI.At(host,UI.Btn(title,()=>{if(id=="cancel")action();else Guard(action);},main),x,y,width,32);b.Name=id;controls[id]=b;
            if(tip!="")hints.SetToolTip(b,tip);return b;
        }
        void BuildLayout(){
            foreach(Panel p in new[]{header,bin,screen,toolbar,foot}){p.BackColor=UI.Panel;Controls.Add(p);}
            Controls.Add(inspector);Controls.Add(timeline);
            UI.At(header,new Masthead(),15,5,184,44);
            Command(header,"theme",UI.Names[UI.Index],0,12,164,ChooseTheme,"Change workspace theme");
            header.Paint+=(sender,e)=>{using(var p=new Pen(UI.Line)){e.Graphics.DrawLine(p,0,55,header.Width,55);if(UI.Index==2)e.Graphics.DrawLine(p,0,52,header.Width,52);}};
            Command(header,"new","New",202,12,56,NewProject,"New project   Ctrl+N");
            Command(header,"open","Open",264,12,62,OpenProject,"Open project   Ctrl+O");
            Command(header,"save","Save",332,12,60,()=>Save(false),"Save project   Ctrl+S");
            Command(header,"saveAs","Save as",398,12,76,()=>Save(true),"Save a project copy   Ctrl+Shift+S");
            header.Controls.Add(name);name.TextAlign=ContentAlignment.MiddleCenter;
            Command(header,"help","Help",0,12,58,HelpDialog,"Shortcuts and editing tips   F1");
            Command(header,"export","Export MP4",0,12,125,Export,"Export video   Ctrl+E",true);
            listTitle.Font=UI.LabelFace();listTitle.Name="section";UI.At(bin,listTitle,14,6,100,36);
            Command(bin,"add","+ Import",0,9,92,ChooseMedia,"Import videos and photos   Ctrl+I",true);
            bin.Controls.Add(list);list.DrawItem+=DrawClip;list.SelectedIndexChanged+=(s,e)=>{if(!binding && !Busy && list.SelectedIndex>=0 && list.SelectedIndex<clips.Count)SelectId(clips[list.SelectedIndex].Id);};
            list.DoubleClick+=(s,e)=>Guard(()=>{if(!CanLeaveDraft())return;if(Current!=null && File.Exists(Current.Source.Path))Duplicate();else Relink();});
            hints.SetToolTip(list,"Select to inspect. Double-click to duplicate or restore a missing source.");
            Command(bin,"link","Relink file",0,0,95,Relink,"Replace the source for all cuts of this media");
            Command(bin,"addMusic","Music",0,0,70,ChooseMusic,"Add or replace background music");
            Command(bin,"captions","Captions",0,0,90,Captions,"Add or edit SubRip captions");
            screen.BackColor=monitor.BackColor;screen.Controls.Add(monitor);screen.Controls.Add(empty);empty.BringToFront();
            var h=UI.At(empty,UI.Label("Start a new edit",Color.White,18,true),0,2,350,45);h.TextAlign=ContentAlignment.MiddleCenter;
            var sub=UI.At(empty,UI.Label("Drop your videos and photos here",Color.LightGray,10),0,52,350,24);sub.TextAlign=ContentAlignment.MiddleCenter;
            Command(empty,"choose","Import media",99,93,152,ChooseMedia,"Select one or more files",true);
            monitor.Click+=(s,e)=>Guard(TogglePlay);
            transport.BackColor=UI.Panel;screen.Controls.Add(transport);transport.Controls.Add(clock);
            Command(transport,"prev","<",0,7,38,()=>Seek(position-1.0/options.Fps),"Previous frame   Left arrow");
            Command(transport,"play","Play",0,7,72,TogglePlay,"Play / pause   Space",true);
            Command(transport,"next",">",0,7,38,()=>Seek(position+1.0/options.Fps),"Next frame   Right arrow");
            Command(transport,"mute","Mute",0,7,63,()=>{Pause();player.Muted=!player.Muted;UpdateButtons();},"Mute preview only");
            int x=12;
            Action<string,string,int,Action,string> edit=(id,title,w,handler,tip)=>{Command(toolbar,id,title,x,7,w,()=>{if(CanLeaveDraft())handler();},tip);x+=w+5;};
            edit("undo","Undo",60,()=>{engine.Undo();RefreshEdit();},"Undo   Ctrl+Z");
            edit("redo","Redo",60,()=>{engine.Redo();RefreshEdit();},"Redo   Ctrl+Y");x+=9;
            edit("split","Split",60,Split,"Split under the playhead   S");
            edit("in","Trim in",72,()=>TrimAt(true),"Trim selected start to playhead   I");
            edit("out","Trim out",79,()=>TrimAt(false),"Trim selected end to playhead   O");
            edit("copy","Duplicate",92,Duplicate,"Duplicate selected clip   Ctrl+D");
            edit("earlier","Earlier",70,()=>MoveClip(-1),"Move selected clip left   Alt+Left");
            edit("later","Later",60,()=>MoveClip(1),"Move selected clip right   Alt+Right");
            edit("delete","Delete",68,RemoveClip,"Ripple delete   Delete");controls["delete"].ForeColor=UI.Coral;
            edit("effects","Effects…",87,Effects,"Transitions and timed stickers   Ctrl+T");
            edit("cuts","Cuts…",75,CutRange,"Remove a range in selected clip   Ctrl+K");
            Command(toolbar,"minus","-",0,7,36,()=>timeline.Zoom(-1),"Zoom out");Command(toolbar,"fit","Fit",0,7,48,()=>timeline.Zoom(0),"Fit timeline");Command(toolbar,"plus","+",0,7,36,()=>timeline.Zoom(1),"Zoom in");
            timeline.Seek+=t=>Guard(()=>Seek(t));timeline.SelectClip+=id=>Guard(()=>SelectId(id));timeline.Trim+=(id,start,d)=>Guard(()=>{if(CanLeaveDraft())Trim(id,start,d);});
            inspector.ApplyClip+=(id,style,speed)=>Guard(()=>{engine.Configure(id,style,speed);selected=id;RefreshEdit(true,true);});
            inspector.EditEffects+=()=>Guard(()=>{if(CanLeaveDraft())Effects();});
            inspector.ApplyProject+=o=>Guard(()=>ConfigureProject(o));inspector.PickMusic+=()=>Guard(ChooseMusic);inspector.EditCaptions+=()=>Guard(Captions);
            foot.Controls.Add(status);foot.Controls.Add(format);foot.Controls.Add(progress);format.TextAlign=ContentAlignment.MiddleRight;
            var cancel=Command(foot,"cancel","Cancel",0,2,76,()=>work?.Cancel(),"Cancel active operation");cancel.Height=26;cancel.Visible=false;
        }
        void Arrange(){
            int w=ClientSize.Width,h=ClientSize.Height,left=Math.Max(212,Math.Min(294,w/5)),right=Math.Min(340,Math.Max(295,w/4));
            int toolbarHeight=w<1140?84:46;
            int th=Math.Max(155,Math.Min(228,h/4)),bar=h-th-31-toolbarHeight,top=60,mid=bar-top-4;
            header.SetBounds(0,0,w,56);name.SetBounds(480,6,w-870,44);controls["theme"].Left=w-378;controls["help"].Left=w-207;controls["export"].Left=w-141;
            bin.SetBounds(0,top,left,mid);controls["add"].Left=left-104;list.SetBounds(0,50,left,mid-144);
            controls["link"].SetBounds(10,mid-83,left-20,31);controls["addMusic"].SetBounds(10,mid-44,(left-26)/2,32);controls["captions"].SetBounds(16+(left-26)/2,mid-44,(left-26)/2,32);
            int center=w-left-right-8;screen.SetBounds(left+4,top,center,mid);monitor.SetBounds(0,0,center,mid-46);empty.SetBounds((center-350)/2,(mid-46-135)/2,350,135);
            transport.SetBounds(0,mid-46,center,46);clock.SetBounds(12,0,125,46);int start=Math.Max(137,center/2-79);
            controls["prev"].Left=start;controls["play"].Left=start+43;controls["next"].Left=start+120;controls["mute"].Left=center-75;
            inspector.SetBounds(w-right,top,right,mid);toolbar.SetBounds(0,bar,w,toolbarHeight);controls["minus"].Left=w-145;controls["fit"].Left=w-104;controls["plus"].Left=w-51;
            foreach(var id in new[]{"minus","fit","plus"})controls[id].Top=toolbarHeight==84?45:7;
            timeline.SetBounds(0,bar+toolbarHeight,w,th);foot.SetBounds(0,h-31,w,31);status.SetBounds(14,0,w-347,31);format.SetBounds(w-323,0,309,31);progress.SetBounds(w-325,9,222,13);controls["cancel"].Left=w-90;
        }
        void DrawClip(object sender,DrawItemEventArgs e){
            if(e.Index<0 || e.Index>=clips.Count)return;var c=clips[e.Index];bool active=c.Id==selected;
            int y=e.Bounds.Y,w=e.Bounds.Width;
            using(var b=new SolidBrush(active?UI.Active:UI.Panel))e.Graphics.FillRectangle(b,e.Bounds);
            if(active)using(var b=new SolidBrush(UI.Mint))e.Graphics.FillRectangle(b,0,y,3,e.Bounds.Height);
            Bitmap thumb;var box=new Rectangle(11,y+14,78,45);
            if(thumbs.TryGetValue(c.Source.Path,out thumb))e.Graphics.DrawImage(thumb,box);else e.Graphics.FillRectangle(Brushes.Black,box);
            var flags=TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter;
            TextRenderer.DrawText(e.Graphics,Path.GetFileName(c.Source.Path),Font,new Rectangle(98,y+9,w-102,24),UI.Text,flags);
            var detail=File.Exists(c.Source.Path)?String.Format("{0:0.00}s   {1:0.##}x",c.Duration,c.Speed):"Missing source";
            TextRenderer.DrawText(e.Graphics,detail,status.Font,new Rectangle(98,y+34,w-102,23),File.Exists(c.Source.Path)?UI.Dim:UI.Coral,flags);
        }
        void Guard(Action f){if(Busy)return;try{f();}catch(Exception e){Problem(e);}}
        void Problem(Exception e){if(shutting)return;SetStatus(e.Message,true);MessageBox.Show(this,UI.ShortError(e),"DesignThrone",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        void SetStatus(string s,bool error=false){status.ForeColor=error?UI.Coral:UI.Dim;status.Text=s.Replace('\n',' ').Replace('\r',' ');hints.SetToolTip(status,s);}
        protected override bool ProcessCmdKey(ref Message msg,Keys key){
            if(Busy){if(key==Keys.Escape)work.Cancel();return base.ProcessCmdKey(ref msg,key);}
            Control active=ActiveControl;while(active is ContainerControl && ((ContainerControl)active).ActiveControl!=null)active=((ContainerControl)active).ActiveControl;
            string global=key==(Keys.Control|Keys.T)?"effects":key==(Keys.Control|Keys.K)?"cuts":key==Keys.F1?"help":null;
            if(global!=null){if(controls[global].Enabled)controls[global].PerformClick();return true;}
            if(active is TextBoxBase || active is UpDownBase || active is ComboBox)return base.ProcessCmdKey(ref msg,key);
            string id=null;
            switch(key){
                case Keys.Control|Keys.N:id="new";break;case Keys.Control|Keys.O:id="open";break;case Keys.Control|Keys.S:id="save";break;case Keys.Control|Keys.Shift|Keys.S:id="saveAs";break;
                case Keys.Control|Keys.I:id="add";break;case Keys.Control|Keys.E:id="export";break;case Keys.Control|Keys.Z:id="undo";break;case Keys.Control|Keys.Y:case Keys.Control|Keys.Shift|Keys.Z:id="redo";break;
                case Keys.Space:id="play";break;case Keys.S:id="split";break;case Keys.Delete:id="delete";break;case Keys.Control|Keys.D:id="copy";break;case Keys.I:id="in";break;case Keys.O:id="out";break;
                case Keys.Control|Keys.T:id="effects";break;case Keys.Control|Keys.K:id="cuts";break;
                case Keys.Alt|Keys.Left:id="earlier";break;case Keys.Alt|Keys.Right:id="later";break;case Keys.Left:id="prev";break;case Keys.Right:id="next";break;
                case Keys.Control|Keys.D1:SetTheme(0);return true;case Keys.Control|Keys.D2:SetTheme(1);return true;case Keys.Control|Keys.D3:SetTheme(2);return true;case Keys.Home:Seek(0);return true;case Keys.End:Seek(engine.Duration);return true;case Keys.F1:id="help";break;
            }
            if(id==null)return base.ProcessCmdKey(ref msg,key);if(controls[id].Enabled)controls[id].PerformClick();return true;
        }
    }
}
