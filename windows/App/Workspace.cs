using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DesignThrone {
    internal sealed partial class MainForm {
        const string ProjectFilter="DesignThrone project|*.dtproj";
        void RefreshEdit(bool changed=true,bool focus=false){
            Pause();clips=engine.Clips;options=engine.Options;
            if(Current==null)selected=(clips.FirstOrDefault(c=>c.End>position)??clips.LastOrDefault())?.Id??0;
            if(focus && Current!=null)position=Current.Start;
            if(changed){dirty=true;auto.Stop();auto.Start();}
            binding=true;
            try{list.BeginUpdate();list.Items.Clear();foreach(var c in clips)list.Items.Add(Path.GetFileName(c.Source.Path));list.SelectedIndex=clips.FindIndex(c=>c.Id==selected);}
            finally{list.EndUpdate();binding=false;}
            empty.Visible=clips.Count==0;
            listTitle.Text=UI.Caption("Clips  /  "+clips.Count);
            inspector.Bind(Current,options);timeline.UpdateData(clips,selected,position,options,thumbs);
            SetPosition(position,true);UpdateButtons();UpdateName();ShowFrame();
            if(changed)SetStatus("Edit applied.   Ctrl+S saves the project.");
            if(clips.Any(c=>!File.Exists(c.Source.Path)))SetStatus("Media missing. Select the affected clip and choose Relink file.",true);
            else if(!String.IsNullOrEmpty(options.MusicPath)&&!File.Exists(options.MusicPath))SetStatus("Music missing. Replace it with Music or clear the soundtrack in Project.",true);
        }
        void UpdateName(){string value=projectPath==null?"Untitled":Path.GetFileNameWithoutExtension(projectPath);name.Text=value+(dirty?"  *":"");Text=name.Text+"  |  DesignThrone";}
        void UpdateButtons(){
            if(Busy)return;
            bool has=Current!=null;int ix=clips.FindIndex(c=>c.Id==selected);
            foreach(string id in new[]{"delete","copy","prev","next","play","export","link"})controls[id].Enabled=has;
            controls["effects"].Enabled=has;
            controls["cuts"].Enabled=has && Current.Duration>2.0/options.Fps+1e-7;
            controls["earlier"].Enabled=ix>0;controls["later"].Enabled=has && ix<clips.Count-1;
            controls["undo"].Enabled=engine.CanUndo;controls["redo"].Enabled=engine.CanRedo;
            controls["play"].Text=player.Playing?"Pause":"Play";controls["mute"].Text=player.Muted?"Sound":"Mute";
            UpdateTrimButtons();
        }
        void UpdateTrimButtons(){
            var c=UnderHead;double step=1.0/options.Fps-1e-7;
            controls["split"].Enabled=c!=null&&position-c.Start>=step&&c.End-position>=step;
            controls["in"].Enabled=controls["out"].Enabled=Current!=null&&position-Current.Start>=step&&Current.End-position>=step;
        }
        void SetPosition(double t,bool follow){
            position=Math.Max(0,Math.Min(t,engine.Duration));clock.Text=Media.Time(position);timeline.SetTime(position,follow);UpdateTrimButtons();
            format.Text=Media.Time(engine.Duration)+"    /    "+options.Width+" × "+options.Height+"    /    "+options.Fps+" fps";
        }
        void ShowFrame(){var c=UnderHead;if(c==null || !File.Exists(c.Source.Path))player.Clear();else player.Still(c,options,position);}
        void Pause(){player.Stop();controls["play"].Text="Play";}
        void Seek(double t){if(Busy)return;Pause();SetPosition(t,true);ShowFrame();}
        void SelectId(ulong id){
            var c=clips.FirstOrDefault(k=>k.Id==id);if(c==null)return;
            if(selected!=id){
                if(!CanLeaveDraft()){binding=true;list.SelectedIndex=clips.FindIndex(k=>k.Id==selected);binding=false;return;}
                selected=id;inspector.Bind(c,options);
            }
            binding=true;list.SelectedIndex=clips.IndexOf(c);binding=false;list.Invalidate();
            timeline.UpdateData(clips,selected,c.Start,options,thumbs);Seek(c.Start);UpdateButtons();
        }
        void TogglePlay(){
            if(Busy||clips.Count==0)return;
            if(player.Playing){Pause();return;}
            if(position>=engine.Duration-.001)SetPosition(0,true);
            player.Play(clips,options,position);UpdateButtons();
        }
        void Trim(ulong id,bool start,double d){
            var c=clips.FirstOrDefault(k=>k.Id==id);if(c==null||Math.Abs(d)<1e-8)return;
            if(c.Duration+(start?-d:d)<1.0/options.Fps-1e-7)return;
            if(start)engine.TrimStart(id,d);else engine.TrimEnd(id,d);
            selected=id;position=start?c.Start:Math.Max(c.Start,c.End+d-1.0/options.Fps);RefreshEdit();
        }
        void TrimAt(bool start){if(Current!=null)Trim(selected,start,position-(start?Current.Start:Current.End));}
        void Split(){if(UnderHead!=null){selected=engine.Split(UnderHead.Id,position);RefreshEdit();}}
        void Duplicate(){if(Current!=null){selected=engine.Duplicate(selected);RefreshEdit(true,true);}}
        void MoveClip(int dir){if(Current!=null){engine.Reorder(selected,dir);RefreshEdit(true,true);}}
        void Effects(){
            if(Current==null)return;Pause();var clip=Current;
            using(var dialog=new EffectsDialog(clip,options,position,clips.FindIndex(c=>c.Id==clip.Id)>0))
                if(dialog.ShowDialog(this)==DialogResult.OK){engine.Configure(clip.Id,dialog.Result,clip.Speed);RefreshEdit();SetStatus("Transitions and stickers applied to clip "+clip.Id+".   Ctrl+Z to undo.");}
        }
        void CutRange(){
            if(Current==null)return;Pause();var clip=Current;
            if(clip.Duration<=2.0/options.Fps+1e-7)throw new InvalidOperationException("This clip is too short to retain a frame on both sides of a cut.");
            using(var dialog=new CutDialog(clip,options,position))
                if(dialog.ShowDialog(this)==DialogResult.OK){selected=engine.CutRange(clip.Id,dialog.From,dialog.To);position=dialog.From;RefreshEdit();SetStatus("Range removed; gap closed. Right remainder selected.   Ctrl+Z restores the entire cut.");}
        }
        void RemoveClip(){if(Current!=null){position=Current.Start;engine.Delete(selected);RefreshEdit();}}
        void ConfigureProject(ProjectOptions config){engine.ConfigureProject(config);RefreshEdit();}
        bool CanLeaveDraft(){
            if(!inspector.Pending)return true;
            if(MessageBox.Show(this,"The inspector has unapplied changes. Discard them? Choose No to go back and apply them.","Pending changes",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return false;
            inspector.Bind(Current,options);return true;
        }
        void SetBusy(bool value){
            foreach(Control c in new Control[]{header,screen,bin,toolbar,timeline,inspector})c.Enabled=!value;
            controls["cancel"].Visible=progress.Visible=value;format.Visible=!value;progress.Value=0;
            if(!value)UpdateButtons();
        }
        async Task Job(string title,Func<CancellationToken,Task> task){
            if(Busy)return;Pause();work=new CancellationTokenSource();SetBusy(true);SetStatus(title);
            try{await task(work.Token);}catch(OperationCanceledException){SetStatus("Cancelled.");}catch(Exception e){Problem(e);}
            finally{work.Dispose();work=null;SetBusy(false);}
        }
        void Receive(string[] paths){
            if(paths==null||paths.Length==0||Busy)return;
            Guard(()=>{
                if(paths.Length==1 && Path.GetExtension(paths[0]).Equals(".dtproj",StringComparison.OrdinalIgnoreCase)){if(ConfirmClose())LoadProject(paths[0]);return;}
                if(paths.Length==1 && new[]{".mp3",".wav",".aac",".flac",".m4a",".ogg",".opus"}.Contains(Path.GetExtension(paths[0]).ToLowerInvariant())){Music(paths[0]);return;}
                if(CanLeaveDraft())Import(paths);
            });
        }
        void ChooseMedia(){Pause();using(var dlg=new OpenFileDialog{Title="Add video or photos",Filter=Media.InputFilter,Multiselect=true})if(dlg.ShowDialog(this)==DialogResult.OK)Receive(dlg.FileNames);}
        async void Import(string[] paths){
            await Job("Importing media…",async token=>{
                var errors=new List<string>();ulong first=0;int completed=0;
                try{
                    foreach(string path in paths){
                        token.ThrowIfCancellationRequested();SetStatus("Importing "+Path.GetFileName(path));
                        try{var asset=await Task.Run(()=>Media.Probe(path,token),token);token.ThrowIfCancellationRequested();
                            ulong id=engine.Append(asset);if(first==0)first=id;
                            dirty=true;auto.Stop();auto.Start();
                            await EnsureThumbnail(asset,token);
                        }catch(OperationCanceledException){throw;}catch(Exception ex){errors.Add(Path.GetFileName(path)+": "+ex.Message);}
                        progress.Value=1000*(++completed)/paths.Length;
                    }
                } finally {if(first!=0){selected=first;RefreshEdit(true,true);timeline.Zoom(0);}}
                SetStatus((completed-errors.Count)+" imported. Double-click a clip to duplicate it.");
                if(errors.Count>0)throw new InvalidDataException(String.Join("\n",errors.Take(4)));
            });
        }
        async Task EnsureThumbnail(Asset asset,CancellationToken token){
            if(thumbs.ContainsKey(asset.Path)||!File.Exists(asset.Path))return;
            try {
                var thumb=await Task.Run(()=>Media.Thumbnail(asset,token),token);
                if(shutting || token.IsCancellationRequested || thumbs.ContainsKey(asset.Path)){thumb.Dispose();return;}
                thumbs[asset.Path]=thumb;list.Invalidate();timeline.Invalidate();
            }catch(OperationCanceledException){throw;}catch(Exception){/* The full preview reports a decode error if the source itself is bad. */}
        }
        async void FillThumbnails(){var t=thumbnails.Token;try{foreach(var c in clips){t.ThrowIfCancellationRequested();await EnsureThumbnail(c.Source,t);}}catch(OperationCanceledException){} }
        void ClearThumbs(){thumbnails.Cancel();thumbnails.Dispose();thumbnails=new CancellationTokenSource();foreach(var image in thumbs.Values)image.Dispose();thumbs.Clear();}
        async void Relink(){
            if(Current==null || !CanLeaveDraft())return;Pause();var c=Current;
            using(var dlg=new OpenFileDialog{Filter=Media.InputFilter,Title="Relink all cuts of "+Path.GetFileName(c.Source.Path)}){
                if(dlg.ShowDialog(this)!=DialogResult.OK)return;
                string path=dlg.FileName;
                if(MessageBox.Show(this,"Use this file for all cuts of the selected source? This relink is not part of Undo.","Relink media",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
                await Job("Checking replacement…",async t=>{var asset=await Task.Run(()=>Media.Probe(path,t));t.ThrowIfCancellationRequested();engine.Relink(c.Media,asset);ClearThumbs();RefreshEdit();FillThumbnails();});
            }
        }
        void ChooseMusic(){Pause();using(var dlg=new OpenFileDialog{Filter=Media.MusicFilter,Title="Choose a looping soundtrack"})if(dlg.ShowDialog(this)==DialogResult.OK)Music(dlg.FileName);}
        async void Music(string path){if(!CanLeaveDraft())return;await Job("Checking music…",async t=>{var song=await Task.Run(()=>Media.Probe(path,t,true));t.ThrowIfCancellationRequested();var o=options.Copy();o.MusicPath=song.Path;ConfigureProject(o);SetStatus("Music added. Adjust the mix on the Project tab.");});}
        void Captions(){Pause();if(!CanLeaveDraft())return;using(var dialog=new CaptionDialog(options.Srt,position,engine.Duration))if(dialog.ShowDialog(this)==DialogResult.OK){var o=options.Copy();o.Srt=dialog.Result;ConfigureProject(o);}}
        bool Save(bool saveAs){
            if(!CanLeaveDraft())return false;Pause();string path=projectPath;
            if(saveAs||path==null)using(var dlg=new SaveFileDialog{Filter=ProjectFilter,DefaultExt="dtproj",AddExtension=true,FileName=path==null?"My edit.dtproj":Path.GetFileName(path)}){
                if(dlg.ShowDialog(this)!=DialogResult.OK)return false;path=dlg.FileName;
            }
            if(!String.Equals(Path.GetExtension(path),".dtproj",StringComparison.OrdinalIgnoreCase))throw new IOException("Use the .dtproj extension for projects.");
            engine.Save(path);projectPath=path;dirty=false;RemoveRecovery();UpdateName();SetStatus("Saved to "+path);return true;
        }
        bool ConfirmClose(){
            Pause();if(!CanLeaveDraft())return false;if(!dirty)return true;
            var choice=MessageBox.Show(this,"Save changes to this project?", "DesignThrone",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question);
            return choice==DialogResult.No || (choice==DialogResult.Yes&&Save(false));
        }
        void RemoveRecovery(){auto.Stop();try{File.Delete(recovery);}catch(IOException){}catch(UnauthorizedAccessException){} }
        void NewProject(){if(ConfirmClose())Switch(new TimelineEngine(),null,false);}
        void OpenProject(){Pause();using(var dlg=new OpenFileDialog{Filter=ProjectFilter})if(dlg.ShowDialog(this)==DialogResult.OK && ConfirmClose())LoadProject(dlg.FileName);}
        void LoadProject(string path,bool recovering=false){var next=TimelineEngine.Load(Path.GetFullPath(path));Switch(next,recovering?null:Path.GetFullPath(path),recovering);}
        void Switch(TimelineEngine next,string path,bool recovering){
            RemoveRecovery();player.Clear();ClearThumbs();engine.Dispose();engine=next;projectPath=path;dirty=false;selected=0;position=0;
            SetStatus(recovering?"Recovered an unsaved edit. Use Save as to keep it.":path==null?"New project":"Opened "+path);
            RefreshEdit(recovering);timeline.Zoom(0);FillThumbnails();
        }
        void RecoveryOffer(){
            try {
                if(!Directory.Exists(localRoot))return;
                string file=Directory.GetFiles(localRoot,"*.dtproj").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                if(file==null)return;
                if(MessageBox.Show(this,"Open the latest unsaved edit from "+File.GetLastWriteTime(file)+"? You can save it as a new project.","Recover session",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes){
                    LoadProject(file,true);engine.Save(recovery);if(recovery!=file)File.Delete(file);
                }
            }catch(Exception ex){SetStatus("Could not recover: "+ex.Message,true);}
        }
        async void Export(){
            try{
                if(clips.Count==0||Busy||!CanLeaveDraft())return;Pause();
                using(var dlg=new ExportDialog(options,engine.Duration)){
                    if(dlg.ShowDialog(this)!=DialogResult.OK)return;
                    int crf=dlg.Crf;string preset=dlg.Preset;
                    using(var picker=new SaveFileDialog{Title="Export H.264 video",Filter="MP4 video|*.mp4",DefaultExt="mp4",FileName=(projectPath==null?"My edit":Path.GetFileNameWithoutExtension(projectPath))+".mp4"}){
                        if(picker.ShowDialog(this)!=DialogResult.OK)return;
                        string destination=picker.FileName;
                        Check.That(Path.GetExtension(destination).Equals(".mp4",StringComparison.OrdinalIgnoreCase),"Choose an MP4 filename.");
                        await Job("Preparing export…",async token=>{
                            var items=clips.Select(c=>c.Copy()).ToList();var settings=options.Copy();
                            var reporter=(IProgress<double>)new Progress<double>(v=>{if(!Busy||token.IsCancellationRequested)return;progress.Value=Math.Min(1000,Math.Max(0,(int)(1000*v)));SetStatus("Exporting MP4   "+v.ToString("P0"));});
                            await Task.Run(()=>Renderer.Export(items,settings,destination,crf,preset,reporter.Report,token),token);
                            SetStatus("Video saved: "+destination);
                            if(MessageBox.Show(this,"Video exported successfully.\n\n"+destination+"\n\nOpen the output folder?","Export complete",MessageBoxButtons.YesNo,MessageBoxIcon.Information)==DialogResult.Yes)
                                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.GetDirectoryName(destination)){UseShellExecute=true});
                        });
                    }
                }
            }catch(Exception e){Problem(e);}
        }
        void ClosingEditor(object sender,FormClosingEventArgs args){
            if(Busy){args.Cancel=true;SetStatus("Cancel the current operation before closing.");return;}
            try{if(!ConfirmClose()){args.Cancel=true;return;}}catch(Exception e){args.Cancel=true;Problem(e);return;}
            shutting=true;RemoveRecovery();auto.Dispose();player.Dispose();ClearThumbs();thumbnails.Dispose();engine.Dispose();hints.Dispose();
        }
        void HelpDialog(){Pause();MessageBox.Show(this,"DesignThrone   /   Windows 1.1\n\nImport footage or drop files onto this window. Select a clip in the list or timeline; drag its highlighted edges to trim. Scroll to pan or Ctrl+wheel to zoom.\n\nEffects / Ctrl+T: choose an incoming transition on the second or later clip, with duration. Add up to 8 timed stickers with the visual picker. Edit center position, size, opacity and clip-local start/end seconds; click the placement guide to position. Apply effects commits one undoable edit.\n\nCuts / Ctrl+K: remove a range from the selected clip and close the gap in one action. Start/end are clip-local seconds; Use playhead fills either value. Keep at least one frame on both sides. Split and Trim remain available.\n\nInspector changes wait for Apply changes. Apply or discard drafts before opening effects/cuts. Project controls canvas, music and frame rate. Captions use project time.\n\nCtrl+1 / 2 / 3: themes    F1: help\nSpace: play/pause    Left / Right: one frame\nS: split    I / O: trim start/end    Delete: remove\nAlt+Left / Right: move    Ctrl+D: duplicate\nCtrl+Z / Ctrl+Y: undo/redo    Ctrl+E: export MP4\nCtrl+I: import    Ctrl+O: open    Ctrl+S: save\nCtrl+Shift+S: save as    Ctrl+N: new project\n\nProjects reference originals. Keep sources in place or use Relink file. Processing is local.","Editing guide",MessageBoxButtons.OK,MessageBoxIcon.Information);}
    }
}
