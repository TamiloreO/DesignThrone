using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
namespace DesignThrone {
    internal static partial class UI {
        static readonly string Pref=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DesignThrone","workspace.theme");
        internal static readonly string[] Names={"Mission Control","Rams / Braun","Dark Deco"};
        static readonly string[] sets={
            "111512 202621 2b342c e9b65b e9eadc a1b09d 465044 f38865 9bc584 393728 24362a 171b15 343f34",
            "e5e3dd f5f3eb dedfd7 315b43 262925 565b51 b9bdb3 b34c1d 75441d d0dfd2 f0decd ffffff d4d7ca",
            "0d0d10 19181c 282328 c6a76c ede4d2 c4b9a8 685637 e29488 cf8b81 3c3024 40232b 141013 392c31"};
        static int ReadIndex(){try{return Math.Max(0,Array.IndexOf(Names,File.ReadAllText(Pref).Trim()));}catch{return 0;}}
        static Color[] Palette(int i){return Array.ConvertAll(sets[i].Split(' '),s=>ColorTranslator.FromHtml("#"+s));}
        internal static int Index=ReadIndex();
        static Color[] colors=Palette(Index);
        public static Color Back=>colors[0];public static Color Panel=>colors[1];public static Color Button=>colors[2];public static Color Mint=>colors[3];public static Color Text=>colors[4];public static Color Dim=>colors[5];public static Color Line=>colors[6];public static Color Coral=>colors[7];public static Color Alt=>colors[8];public static Color Active=>colors[9];public static Color Track=>colors[10];public static Color On=>colors[11];public static Color Hover=>colors[12];
        public static string Caption(string s){return Index==1?s.ToLowerInvariant():s.ToUpperInvariant();}
        public static Font LabelFace(float size=9){return new Font(Index==0?"Consolas":Index==1?"Arial":"Arial Narrow",size,FontStyle.Bold);}
        public static void Switch(Form root,int i){
            if(i==Index)return;var before=colors;Index=i;colors=Palette(i);root.SuspendLayout();Recolor(root,before);root.ResumeLayout(true);root.Invalidate(true);
            try{Directory.CreateDirectory(Path.GetDirectoryName(Pref));File.WriteAllText(Pref,Names[i]);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        static Color ConvertColor(Color c,Color[] before){int k=Array.FindIndex(before,b=>b.ToArgb()==c.ToArgb());return k<0?c:colors[k];}
        static void Recolor(Control c,Color[] before){
            if(!(c is TabControl)){c.BackColor=ConvertColor(c.BackColor,before);c.ForeColor=ConvertColor(c.ForeColor,before);}
            if(c is Label && (string)c.Name=="section"){c.Font=LabelFace(9);c.Text=Caption(c.Text);}
            if(c is Button){var b=(Button)c;b.FlatAppearance.BorderColor=Line;b.FlatAppearance.MouseOverBackColor=Hover;b.FlatAppearance.MouseDownBackColor=Active;}
            if(c is UpDownBase || c is ComboBox || c is TextBoxBase)return;
            foreach(Control child in c.Controls)Recolor(child,before);
        }
    }
    internal sealed class SurfaceButton:Button {
        bool over,down;
        public SurfaceButton(){SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);}
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);over=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);over=down=false;Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);down=true;Invalidate();}
        protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);down=false;Invalidate();}
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;int w=Width,h=Height;if(w<5||h<5)return;
            bool primary=BackColor==UI.Mint,light=UI.Index==1,deco=UI.Index==2;
            bool plain=Name=="new"||Name=="open"||Name=="save"||Name=="saveAs"||Name=="help";
            Color face=!Enabled?UI.Panel:primary?UI.Mint:down?UI.Active:over?UI.Hover:plain?UI.Panel:BackColor;
            Color ink=!Enabled?UI.Dim:primary?UI.On:over?UI.Mint:ForeColor;
            g.Clear(Parent==null?UI.Panel:Parent.BackColor);g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var path=new GraphicsPath()){
                if(light){int d=9;path.AddArc(1,1,d,d,180,90);path.AddArc(w-d-2,1,d,d,270,90);path.AddArc(w-d-2,h-d-3,d,d,0,90);path.AddArc(1,h-d-3,d,d,90,90);path.CloseFigure();}
                else path.AddRectangle(new Rectangle(1,1,w-4,h-4));
                if(Enabled && !plain && !down){g.TranslateTransform(deco?2:0,2);using(var b=new SolidBrush(deco?Color.FromArgb(92,32,40):light?UI.Line:UI.Back))g.FillPath(b,path);g.ResetTransform();}
                using(var b=new SolidBrush(face))g.FillPath(b,path);
                if((!plain&&Enabled)||Focused||over)using(var p=new Pen((Focused||over)&&Enabled?UI.Alt:primary?UI.Mint:UI.Line))g.DrawPath(p,path);
                if(!deco&&!plain&&Enabled)using(var p=new Pen(Color.FromArgb(light?130:45,Color.White)))g.DrawLine(p,5,2,w-6,2);
            }
            var area=new Rectangle(2,down?2:0,w-5,h-2);
            if(Name=="theme"){using(var b=new SolidBrush(UI.Mint))g.FillEllipse(b,11,h/2-4,7,7);using(var b=new SolidBrush(UI.Dim))g.FillPolygon(b,new[]{new Point(w-19,h/2-2),new Point(w-10,h/2-2),new Point(w-15,h/2+3)});area.Inflate(-16,0);}
            if(Name=="play"||Name=="prev"||Name=="next"){
                int x=w/2,y=h/2-1,sign=Name=="prev"?-1:1;
                using(var b=new SolidBrush(ink)){
                    if(Text=="Pause"){g.FillRectangle(b,x-6,y-7,4,14);g.FillRectangle(b,x+2,y-7,4,14);}
                    else{g.FillPolygon(b,new[]{new Point(x-5*sign,y-7),new Point(x+6*sign,y),new Point(x-5*sign,y+7)});if(Name!="play")g.FillRectangle(b,x+6*sign-1,y-7,2,14);}
                }return;
            }
            string label=light?Text.ToLowerInvariant():Text;
            if(primary&&!light)label=Text.ToUpperInvariant();
            TextRenderer.DrawText(g,label,Font,area,ink,TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
        }
    }
    internal class Masthead:Control {
        protected override void OnPaint(PaintEventArgs e){var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;int y=Height/2;
            using(var a=new SolidBrush(UI.Mint))using(var b=new SolidBrush(UI.Alt))using(var p=new Pen(UI.Mint,1)){
                if(UI.Index==0){for(int i=0;i<3;i++)g.FillRectangle(i==1?b:a,3+i*7,y-10+i*3,5,20-i*3);}
                else if(UI.Index==1){for(int i=0;i<4;i++)for(int j=0;j<4;j++)g.FillEllipse(i==3&&j==3?b:a,1+6*i,y-10+6*j,4,4);}
                else{for(int i=0;i<5;i++){int d=Math.Abs(i-2);g.FillRectangle(a,2+i*5,y-12+d*4,3,24-4*d);}g.DrawLine(p,1,y+15,26,y+15);}
            }
            using(var f=new Font(UI.Index==1?"Arial":"Arial Narrow",UI.Index==1?14:12,FontStyle.Bold))TextRenderer.DrawText(g,UI.Caption("DesignThrone"),f,new Rectangle(32,0,Width-32,Height),UI.Text,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding);
        }
    }
    internal sealed partial class MainForm {
        void ChooseTheme(){var menu=new ContextMenuStrip{BackColor=UI.Panel,ForeColor=UI.Text,ShowImageMargin=false,Font=UI.Font(10),RenderMode=ToolStripRenderMode.System};
            for(int i=0;i<UI.Names.Length;i++){int k=i;var item=menu.Items.Add(UI.Names[i]);item.BackColor=UI.Panel;item.ForeColor=UI.Text;item.Click+=(s,e)=>SetTheme(k);}
            menu.Closed+=(s,e)=>BeginInvoke((Action)(()=>menu.Dispose()));var anchor=controls["theme"];menu.Show(anchor,0,anchor.Height+3);
        }
        void SetTheme(int index){UI.Switch(this,index);controls["theme"].Text=UI.Names[index];listTitle.Text=UI.Caption("Clips  /  "+clips.Count);timeline.RefreshFonts();list.Invalidate();SetStatus("Workspace: "+UI.Names[index]);}
    }
}
