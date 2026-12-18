using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;

namespace DesignThrone {
    internal sealed class EffectsDialog : ToolDialog {
        readonly Clip clip;
        readonly ProjectOptions options;
        readonly ClipStyle draft;
        readonly ComboBox transition, kind;
        readonly NumericUpDown transitionTime, x, y, size, start, end, opacity;
        readonly ListBox stickers;
        readonly Panel canvas;
        readonly Label count, timing;
        readonly Button add, remove;
        readonly Dictionary<string,Bitmap> art = new Dictionary<string,Bitmap>();
        bool loading;
        int current = -1;
        public ClipStyle Result { get; private set; }
        public EffectsDialog(Clip clip, ProjectOptions options, double playhead, bool incoming) : base("Effects / Transitions & Stickers", 744, 636) {
            this.clip=clip;this.options=options;draft=clip.Style.Copy();
            foreach(string name in StickerArt.Names)art[name]=StickerArt.Load(name);
            UI.At(this,UI.Label("Transitions & stickers",UI.Mint,15,true),20,10,490,32);
            UI.At(this,UI.Label("Selected clip " + clip.Id + "  /  " + System.IO.Path.GetFileName(clip.Source.Path),UI.Text),20,43,704,25);
            UI.At(this,UI.Label("Incoming transition",UI.Text,10,true),20,79,196,27);
            transition=UI.At(this,new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList,BackColor=UI.Back,ForeColor=UI.Text,FlatStyle=FlatStyle.Flat,AccessibleName="Incoming transition"},219,80,206,28);
            transition.Items.AddRange(ClipStyle.Transitions);transition.SelectedItem=draft.Transition; if(transition.SelectedIndex<0)transition.SelectedIndex=0;
            UI.At(this,UI.Label("Duration · sec",UI.Dim),443,79,115,28);
            transitionTime=Number("Transition duration seconds",561,80,155,.1M,2,.1M,2,draft.TransitionSeconds);
            transition.Enabled=incoming;transitionTime.Enabled=incoming && transition.Text!="Cut";
            transition.SelectedIndexChanged+=(s,e)=>transitionTime.Enabled=incoming && transition.Text!="Cut";
            UI.At(this,UI.Label(incoming?"Applied at this clip's start. Cut means no transition; clip lengths stay unchanged.":"First clip has no incoming transition. Select the second or a later clip to choose one.",UI.Dim,9),20,113,704,38);
            count=UI.At(this,UI.Label("TIMED STICKERS",UI.Mint,10,true),20,158,228,28);
            stickers=UI.At(this,new ListBox {BackColor=UI.Back,ForeColor=UI.Text,BorderStyle=BorderStyle.FixedSingle,DrawMode=DrawMode.OwnerDrawFixed,ItemHeight=48,IntegralHeight=false,AccessibleName="Timed stickers on selected clip"},20,194,228,252);
            stickers.DrawItem+=DrawSticker;
            stickers.SelectedIndexChanged+=(s,e)=>{if(!loading){current=stickers.SelectedIndex;LoadSticker();}};
            add=Add("+ Add sticker",20,457,126,()=>{
                if(draft.Stickers.Count>=8)throw new InvalidOperationException("A clip can contain up to 8 stickers.");
                double local=Math.Max(0,Math.Min(clip.Duration-1.0/options.Fps,playhead-clip.Start));
                draft.Stickers.Add(new Sticker {Kind=kind.Text.Length==0?"Rocket":kind.Text,X=.5,Y=.5,Size=.22,Start=local,End=Math.Min(clip.Duration,local+2),Opacity=1});
                RefreshList(draft.Stickers.Count-1);
            });
            remove=Add("Remove",153,457,95,()=>{if(current<0)return;int ix=current;draft.Stickers.RemoveAt(ix);RefreshList(Math.Min(ix,draft.Stickers.Count-1));});
            UI.At(this,UI.Label("Visual sticker picker",UI.Text,10,true),268,158,448,28);
            kind=UI.At(this,new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList,BackColor=UI.Back,ForeColor=UI.Text,DrawMode=DrawMode.OwnerDrawFixed,ItemHeight=32,DropDownHeight=250,IntegralHeight=false,AccessibleName="Visual sticker picker"},268,194,448,36);
            kind.Items.AddRange(StickerArt.Names);kind.DrawItem+=DrawKind;kind.SelectedIndex=0;
            kind.SelectedIndexChanged+=(s,e)=>CaptureSticker();
            x=Field("Center X · %",268,239,0,100,1,1,50);
            y=Field("Center Y · %",498,239,0,100,1,1,50);
            size=Field("Size · %",268,279,5,80,1,1,22);
            opacity=Field("Opacity · %",498,279,5,100,1,1,100);
            decimal limit=(decimal)clip.Duration;
            start=Field("Start · sec",268,319,0,limit,.01M,3,0);
            end=Field("End · sec",498,319,0,limit,.01M,3,clip.Duration);
            timing=UI.At(this,UI.Label("Times are local to this clip, not project time.",UI.Dim,9),268,357,448,26);
            canvas=UI.At(this,new Panel {BackColor=UI.Back,BorderStyle=BorderStyle.FixedSingle,AccessibleName="Sticker placement canvas. Click to position selected sticker."},268,391,448,141);
            canvas.Paint+=DrawCanvas;canvas.MouseClick+=(s,e)=>{if(current<0)return;Rectangle r=CanvasBounds();x.Value=Math.Max(0,Math.Min(100,100M*(e.X-r.Left)/r.Width));y.Value=Math.Max(0,Math.Min(100,100M*(e.Y-r.Top)/r.Height));};
            foreach(var n in new[]{x,y,size,start,end,opacity})n.ValueChanged+=(s,e)=>CaptureSticker();
            UI.At(this,UI.Label("Click canvas to position. Size uses its short side.\nSelect a sticker to edit; Apply commits all effects as one undoable edit.",UI.Dim,9),20,500,228,69);
            UI.At(this,UI.Label("Placement guide (not a footage preview)",UI.Dim,9),268,536,448,25);
            CancelButton=Add("Cancel",488,584,96,()=>DialogResult=DialogResult.Cancel);
            AcceptButton=Add("Apply effects",594,584,122,()=>{
                ValidateChildren();CaptureSticker();
                draft.Transition=incoming?transition.Text:clip.Style.Transition;draft.TransitionSeconds=(double)transitionTime.Value;
                foreach(var sticker in draft.Stickers)Check.That(sticker.Start>=0 && sticker.End>sticker.Start && sticker.End<=clip.Duration+1e-8,"Each sticker needs 0 ≤ start < end ≤ clip length ("+clip.Duration.ToString("0.###")+" sec).");
                draft.Validate();Result=draft.Copy();DialogResult=DialogResult.OK;
            },true);
            RefreshList(draft.Stickers.Count>0?0:-1);
        }
        NumericUpDown Number(string label,int left,int top,int width,decimal min,decimal max,decimal increment,int decimals,double value){
            var n=UI.At(this,new NumericUpDown {Minimum=min,Maximum=max,Increment=increment,DecimalPlaces=decimals,BackColor=UI.Back,ForeColor=UI.Text,BorderStyle=BorderStyle.FixedSingle,AccessibleName=label},left,top,width,28);
            n.Value=(decimal)Math.Max((double)min,Math.Min((double)max,value));return n;
        }
        NumericUpDown Field(string label,int left,int top,decimal min,decimal max,decimal step,int decimals,double value){UI.At(this,UI.Label(label,UI.Dim,9),left,top,111,28);return Number(label,left+112,top,106,min,max,step,decimals,value);}
        void RefreshList(int index){loading=true;stickers.Items.Clear();for(int i=0;i<draft.Stickers.Count;i++)stickers.Items.Add(i);stickers.SelectedIndex=index;current=index;loading=false;count.Text="TIMED STICKERS  /  "+draft.Stickers.Count+" of 8";add.Enabled=draft.Stickers.Count<8;LoadSticker();}
        void LoadSticker(){
            loading=true;try{
                bool has=current>=0 && current<draft.Stickers.Count;remove.Enabled=has;
                foreach(var n in new[]{x,y,size,start,end,opacity})n.Enabled=has;
                if(has){var a=draft.Stickers[current];kind.SelectedItem=a.Kind;Set(x,a.X*100);Set(y,a.Y*100);Set(size,a.Size*100);Set(opacity,a.Opacity*100);Set(start,a.Start);Set(end,a.End);}
            }finally{loading=false;}canvas.Invalidate();
        }
        static void Set(NumericUpDown n,double value){n.Value=(decimal)Math.Max((double)n.Minimum,Math.Min((double)n.Maximum,value));}
        void CaptureSticker(){if(loading || current<0 || x==null || end==null)return;var a=draft.Stickers[current];a.Kind=kind.Text;a.X=(double)x.Value/100;a.Y=(double)y.Value/100;a.Size=(double)size.Value/100;a.Opacity=(double)opacity.Value/100;a.Start=(double)start.Value;a.End=(double)end.Value;stickers.Invalidate();canvas.Invalidate();timing.ForeColor=a.End>a.Start?UI.Dim:UI.Coral;timing.Text=a.End>a.Start?"Clip-local seconds · length "+clip.Duration.ToString("0.###")+" sec":"End must be later than start before applying.";}
        void DrawKind(object sender,DrawItemEventArgs e){if(e.Index<0)return;string name=(string)kind.Items[e.Index];using(var b=new SolidBrush((e.State&DrawItemState.Selected)!=0?UI.Active:UI.Back))e.Graphics.FillRectangle(b,e.Bounds);e.Graphics.DrawImage(art[name],e.Bounds.Left+5,e.Bounds.Top+2,28,28);TextRenderer.DrawText(e.Graphics,name,Font,new Rectangle(e.Bounds.Left+42,e.Bounds.Top,e.Bounds.Width-44,e.Bounds.Height),UI.Text,TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);e.DrawFocusRectangle();}
        void DrawSticker(object sender,DrawItemEventArgs e){if(e.Index<0 || e.Index>=draft.Stickers.Count)return;var a=draft.Stickers[e.Index];bool selected=(e.State&DrawItemState.Selected)!=0;using(var b=new SolidBrush(selected?UI.Active:UI.Back))e.Graphics.FillRectangle(b,e.Bounds);Bitmap image;if(art.TryGetValue(a.Kind,out image))e.Graphics.DrawImage(image,e.Bounds.Left+6,e.Bounds.Top+6,36,36);TextRenderer.DrawText(e.Graphics,(e.Index+1)+". "+a.Kind+"\n"+a.Start.ToString("0.###")+"–"+a.End.ToString("0.###")+" sec",Font,new Rectangle(e.Bounds.Left+50,e.Bounds.Top+5,e.Bounds.Width-54,40),selected?UI.Mint:UI.Text,TextFormatFlags.NoPrefix);e.DrawFocusRectangle();}
        Rectangle CanvasBounds(){double ratio=(double)options.Width/options.Height;int w=canvas.ClientSize.Width-12,h=canvas.ClientSize.Height-12;if(w/(double)h>ratio)w=(int)(h*ratio);else h=(int)(w/ratio);return new Rectangle((canvas.ClientSize.Width-w)/2,(canvas.ClientSize.Height-h)/2,Math.Max(1,w),Math.Max(1,h));}
        void DrawCanvas(object sender,PaintEventArgs e){Rectangle r=CanvasBounds();using(var b=new SolidBrush(UI.Panel))e.Graphics.FillRectangle(b,r);using(var p=new Pen(UI.Line))e.Graphics.DrawRectangle(p,r);for(int i=0;i<draft.Stickers.Count;i++){var a=draft.Stickers[i];Bitmap image;if(!art.TryGetValue(a.Kind,out image))continue;float side=(float)(Math.Min(r.Width,r.Height)*a.Size);var dest=new Rectangle((int)(r.Left+a.X*r.Width-side/2),(int)(r.Top+a.Y*r.Height-side/2),Math.Max(1,(int)side),Math.Max(1,(int)side));var state=e.Graphics.Save();e.Graphics.SetClip(r);using(var attr=new ImageAttributes()){var matrix=new ColorMatrix();matrix.Matrix33=(float)a.Opacity;attr.SetColorMatrix(matrix);e.Graphics.DrawImage(image,dest,0,0,image.Width,image.Height,GraphicsUnit.Pixel,attr);}if(i==current)using(var p=new Pen(UI.Mint,2))e.Graphics.DrawRectangle(p,dest);e.Graphics.Restore(state);}}
        protected override void Dispose(bool disposing){if(disposing)foreach(var image in art.Values)image.Dispose();base.Dispose(disposing);}
    }
}
