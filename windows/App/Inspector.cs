using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace DesignThrone
{
    /// <summary>Native inspector. Bind is authoritative; Apply sends independent model copies.</summary>
    internal sealed class Inspector : UserControl
    {
        public event Action<ulong, ClipStyle, double> ApplyClip;
        public event Action<ProjectOptions> ApplyProject;
        public event Action PickMusic;
        public event Action EditCaptions;
        public event Action EditEffects;

        private static Color Background=>UI.Back;
        private static Color Surface=>UI.Panel;
        private static Color Mint=>UI.Mint;
        private static Color Ink=>UI.Text;
        private static Color Slate=>UI.Dim;
        private readonly TabControl tabs;
        private readonly TableLayoutPanel[] bodies = new TableLayoutPanel[4];
        private readonly Panel[] scrolls = new Panel[4];
        private readonly Label selection, status, sourceInfo, musicInfo, captionInfo;
        private readonly Button apply, discard;
        private readonly Label effectsInfo;
        private readonly TextBox title;
        private readonly ComboBox titlePosition, speed, filter, rotation, aspect, resolution, fps;
        private readonly CheckBox mirror, fill;
        private readonly NumericUpDown zoom, brightness, contrast, saturation, volume;
        private readonly NumericUpDown fadeIn, fadeOut, audioIn, audioOut, width, height, musicVolume;
        private Clip selected;
        private ClipStyle clipDraft;
        private ProjectOptions projectDraft;
        private double draftSpeed;
        private int bindGeneration;
        private bool loading, clipDirty, projectDirty;
        public bool Pending { get { return clipDirty || projectDirty; } }
        private readonly ToolTip tips = new ToolTip();

        public Inspector()
        {
            BackColor = Background;
            ForeColor = Ink;
            Font = new Font("Segoe UI", 9F);
            MinimumSize = new Size(290, 300);
            Size = new Size(320, 620);
            Padding = new Padding(8);

            var shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Background, Margin = Padding.Empty };
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
            shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
            Controls.Add(shell);
            var heading = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            heading.Controls.Add(new Label { Name="section", Text = UI.Caption("Inspector"), ForeColor = Mint, Font = UI.LabelFace(10), Location = new Point(4, 0), AutoSize = true });
            selection = new Label { Text = "No clip selected · Project is editable", ForeColor = Slate, AutoEllipsis = true, Location = new Point(4, 25), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Size = new Size(280, 22) };
            heading.Controls.Add(selection);
            heading.Resize += delegate { selection.Width = Math.Max(1, heading.ClientSize.Width - 8); };
            shell.Controls.Add(heading, 0, 0);

            tabs = new TabControl { Dock = DockStyle.Fill, DrawMode = TabDrawMode.OwnerDrawFixed, SizeMode = TabSizeMode.Fixed, ItemSize = new Size(66, 30), Padding = new Point(4, 4), Margin = Padding.Empty };
            tabs.DrawItem += DrawTab;
            shell.Controls.Add(tabs, 0, 1);
            string[] names = { "Clip", "Picture", "Sound", "Project" };
            for (int i = 0; i < names.Length; i++)
            {
                var page = new TabPage(names[i]) { BackColor = Surface, Padding = new Padding(0) };
                var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Surface, Padding = Padding.Empty };
                var body = new TableLayoutPanel { ColumnCount = 2, RowCount = 0, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Location = new Point(8, 6), BackColor = Surface, Margin = Padding.Empty, Padding = Padding.Empty };
                body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
                body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56));
                scroll.Controls.Add(body);
                int index = i;
                scroll.Resize += delegate { SizeBody(index); };
                page.Controls.Add(scroll);
                tabs.TabPages.Add(page);
                bodies[i] = body;
                scrolls[i] = scroll;
            }

            Group(0, "Source / Playback");
            sourceInfo = Note(0, "Select a clip on the timeline to edit it.");
            Group(0, "TRANSITIONS / STICKERS");
            effectsInfo = Note(0, "Select a clip to edit effects.");
            var effects = Button("Transitions & stickers…");
            effects.Click += delegate { ExternalProjectAction(EditEffects); };
            Full(0, effects);
            tips.SetToolTip(effects, "Open the visual effects editor · Ctrl+T. Apply or discard drafts first.");
            speed = Choice(0, "Playback speed", new[] { "0.25×", "0.5×", "0.75×", "1×", "1.25×", "1.5×", "2×", "3×", "4×" }, false);
            tips.SetToolTip(speed, "Speed changes the length of the clip.");
            Group(0, "TITLE OVERLAY");
            title = new TextBox { Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, Height = 60, MaxLength = 1000 };
            FullLabel(0, "Title text");
            Full(0, title);
            title.TextChanged += delegate { Changed(false); };
            titlePosition = Choice(0, "Title position", new[] { "Top", "Center", "Bottom" }, false);
            ResetButton(0, "Reset clip settings", ResetClip);

            Group(1, "FRAMING");
            rotation = Choice(1, "Rotation", new[] { "0°", "90°", "180°", "270°" }, false);
            mirror = Toggle(1, "Mirror horizontally");
            fill = Toggle(1, "Fill canvas (crop edges)");
            zoom = Number(1, "Zoom", 1, 3, .05M, 2, false);
            Group(1, "COLOR");
            filter = Choice(1, "Filter", new[] { "None", "Mono", "Sepia", "Vivid", "Warm", "Cool", "Negative" }, false);
            brightness = Number(1, "Brightness", -.5M, .5M, .05M, 2, false);
            contrast = Number(1, "Contrast", .5M, 1.5M, .05M, 2, false);
            saturation = Number(1, "Saturation", 0, 2, .05M, 2, false);
            Group(1, "VISUAL FADES");
            fadeIn = Number(1, "Fade in · sec", 0, 30, .1M, 1, false);
            fadeOut = Number(1, "Fade out · sec", 0, 30, .1M, 1, false);
            ResetButton(1, "Reset clip settings", ResetClip);

            Group(2, "CLIP AUDIO");
            Note(2, "Volume: 0 mutes, 1 is original, 2 is 200%. These settings remain editable for silent clips.");
            volume = Number(2, "Volume", 0, 2, .05M, 2, false);
            audioIn = Number(2, "Audio fade in · sec", 0, 30, .1M, 1, false);
            audioOut = Number(2, "Audio fade out · sec", 0, 30, .1M, 1, false);
            ResetButton(2, "Reset clip settings", ResetClip);
            Note(2, "Background music is managed in Project.");

            Group(3, "Canvas / Export");
            aspect = Choice(3, "Canvas shape", new[] { "Landscape 16:9", "Portrait 9:16", "Square 1:1", "Portrait 4:5", "Custom" }, true);
            resolution = Choice(3, "Short edge", new[] { "720", "1080", "2160", "Custom" }, true);
            width = Number(3, "Width · px", 64, 4096, 2, 0, true);
            height = Number(3, "Height · px", 64, 4096, 2, 0, true);
            Note(3, "Custom sizes: 64–4096 px on each side, using even dimensions.");
            fps = Choice(3, "Frame rate", new[] { "24 fps", "25 fps", "30 fps", "60 fps" }, true);
            aspect.SelectedIndexChanged += PresetChanged;
            resolution.SelectedIndexChanged += PresetChanged;
            width.ValueChanged += DimensionsChanged;
            height.ValueChanged += DimensionsChanged;
            Group(3, "BACKGROUND MUSIC");
            musicInfo = Note(3, "No background music");
            musicVolume = Number(3, "Music volume", 0, 1, .05M, 2, true);
            var pick = Button("Pick music…");
            pick.Click += delegate { ExternalProjectAction(PickMusic); };
            Full(3, pick);
            tips.SetToolTip(pick, "Apply or discard pending Project edits before opening the music picker.");
            var clear = Button("Clear music");
            clear.Click += delegate { if (projectDraft == null) return; projectDraft.MusicPath = ""; RefreshProjectNotes(); Changed(true); };
            Full(3, clear);
            Group(3, "CAPTIONS");
            captionInfo = Note(3, "No captions");
            var captions = Button("Edit captions…");
            captions.Click += delegate { ExternalProjectAction(EditCaptions); };
            Full(3, captions);
            tips.SetToolTip(captions, "The parent window edits actual SRT text; apply or discard Project edits first.");
            var clearCaptions = Button("Clear captions");
            clearCaptions.Click += delegate { if (projectDraft == null) return; projectDraft.Srt = ""; RefreshProjectNotes(); Changed(true); };
            Full(3, clearCaptions);
            ResetButton(3, "Reset all project settings", ResetProject);

            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty, Padding = new Padding(0, 5, 0, 0) };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
            footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
            footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            status = new Label { Dock = DockStyle.Fill, ForeColor = Slate, Text = "Changes apply only when you click Apply.", Margin = new Padding(4, 0, 4, 0) };
            footer.Controls.Add(status, 0, 0);
            footer.SetColumnSpan(status, 2);
            apply = Button("Apply changes");
            apply.BackColor = Mint; apply.ForeColor = UI.On;
            apply.Font = new Font(Font, FontStyle.Bold);
            apply.Click += delegate { ApplyPending(); };
            discard = Button("Discard");
            discard.Click += delegate { Bind(selected, boundProject); };
            footer.Controls.Add(apply, 0, 1); footer.Controls.Add(discard, 1, 1);
            shell.Controls.Add(footer, 0, 2);
            Bind(null, new ProjectOptions());
        }

        private ProjectOptions boundProject;
        public void Bind(Clip clip, ProjectOptions options)
        {
            bindGeneration++;
            bool lost = clipDirty || projectDirty;
            Point[] positions = new Point[4];
            for (int i = 0; i < 4; i++) positions[i] = scrolls[i].AutoScrollPosition;
            loading = true;
            try
            {
                selected = clip;
                boundProject = (options ?? new ProjectOptions()).Copy();
                projectDraft = boundProject.Copy();
                clipDraft = clip == null ? new ClipStyle() : clip.Style.Copy();
                draftSpeed = clip == null ? 1 : clip.Speed;
                selection.Text = clip == null ? "No clip selected · Project is editable" : "Clip " + clip.Id + " · " + SafeFile(clip.Source == null ? "" : clip.Source.Path);
                effectsInfo.Text = clip == null ? "Select a clip to edit effects." :
                    "Incoming transition: " + (clip.Previous == null ? "None (first clip)" : clip.Style.Transition + (clip.Style.Transition == "Cut" ? "" : " · " + Seconds(clip.Style.TransitionSeconds))) +
                    "\nTimed stickers: " + clip.Style.Stickers.Count + " / 8 · clip-local seconds";
                sourceInfo.Text = clip == null ? "Select a clip on the timeline to edit it." :
                    SafeFile(clip.Source == null ? "" : clip.Source.Path) + "\n" +
                    (clip.Source == null ? "Source unavailable" : clip.Source.Width + " × " + clip.Source.Height + " · " + (clip.Source.IsImage ? "Picture" : "Video") + " · " + (clip.Source.HasAudio ? "Audio" : "Silent")) +
                    "\nStart " + Seconds(clip.Start) + " · Length " + Seconds(clip.Duration) +
                    "\nSource " + Seconds(clip.SourceIn) + " → " + Seconds(clip.SourceOut);
                LoadClip(); LoadProject();
                for (int i = 0; i < 3; i++) bodies[i].Enabled = clip != null;
                clipDirty = projectDirty = false;
            }
            finally { loading = false; }
            for (int i = 0; i < 4; i++)
            {
                SizeBody(i);
                scrolls[i].AutoScrollPosition = new Point(-positions[i].X, -positions[i].Y);
            }
            UpdateStatus(lost ? "Rebound to current state; pending edits discarded." : null);
        }

        private void LoadClip()
        {
            title.Text = clipDraft.Title ?? "";
            Select(titlePosition, clipDraft.TitlePosition, "Bottom");
            double[] rates = { .25, .5, .75, 1, 1.25, 1.5, 2, 3, 4 };
            int rate = Array.IndexOf(rates, draftSpeed); speed.SelectedIndex = rate < 0 ? 3 : rate;
            rotation.SelectedIndex = Math.Max(0, Math.Min(3, clipDraft.Rotation / 90));
            mirror.Checked = clipDraft.Mirror; fill.Checked = clipDraft.Fill;
            Set(zoom, clipDraft.Zoom); Select(filter, clipDraft.Filter, "None");
            Set(brightness, clipDraft.Brightness); Set(contrast, clipDraft.Contrast); Set(saturation, clipDraft.Saturation);
            Set(fadeIn, clipDraft.FadeIn); Set(fadeOut, clipDraft.FadeOut);
            Set(volume, clipDraft.Volume); Set(audioIn, clipDraft.AudioIn); Set(audioOut, clipDraft.AudioOut);
        }

        private void LoadProject()
        {
            Set(width, projectDraft.Width); Set(height, projectDraft.Height);
            DetectPreset();
            int[] rates = { 24, 25, 30, 60 };
            fps.SelectedIndex = Array.IndexOf(rates, projectDraft.Fps);
            Set(musicVolume, projectDraft.MusicVolume); RefreshProjectNotes();
        }

        private void CaptureClip()
        {
            clipDraft.Title = title.Text;
            clipDraft.TitlePosition = Convert.ToString(titlePosition.SelectedItem);
            clipDraft.Rotation = Math.Max(0, rotation.SelectedIndex) * 90;
            clipDraft.Mirror = mirror.Checked; clipDraft.Fill = fill.Checked;
            clipDraft.Zoom = (double)zoom.Value; clipDraft.Filter = Convert.ToString(filter.SelectedItem);
            clipDraft.Brightness = (double)brightness.Value; clipDraft.Contrast = (double)contrast.Value; clipDraft.Saturation = (double)saturation.Value;
            clipDraft.FadeIn = (double)fadeIn.Value; clipDraft.FadeOut = (double)fadeOut.Value;
            clipDraft.Volume = (double)volume.Value; clipDraft.AudioIn = (double)audioIn.Value; clipDraft.AudioOut = (double)audioOut.Value;
            double[] rates = { .25, .5, .75, 1, 1.25, 1.5, 2, 3, 4 };
            draftSpeed = rates[Math.Max(0, speed.SelectedIndex)];
        }

        private void CaptureProject()
        {
            projectDraft.Width = (int)width.Value; projectDraft.Height = (int)height.Value;
            int[] rates = { 24, 25, 30, 60 };
            if (fps.SelectedIndex < 0) throw new InvalidOperationException("Choose a supported frame rate.");
            projectDraft.Fps = rates[fps.SelectedIndex];
            projectDraft.MusicVolume = (double)musicVolume.Value;
        }

        private void ApplyPending()
        {
            // Snapshot both drafts before callbacks: the parent may synchronously call Bind.
            try
            {
                bool sendClip = clipDirty && selected != null, sendProject = projectDirty;
                ulong id = selected == null ? 0 : selected.Id;
                ClipStyle style = null; ProjectOptions project = null; double rate = 1;
                if (sendClip) { CaptureClip(); clipDraft.Validate(); style = clipDraft.Copy(); rate = draftSpeed; }
                if (sendProject) { CaptureProject(); projectDraft.Validate(); project = projectDraft.Copy(); }
                if (sendClip && ApplyClip == null) throw new InvalidOperationException("Clip apply handler is not connected.");
                if (sendProject && ApplyProject == null) throw new InvalidOperationException("Project apply handler is not connected.");
                int generation = bindGeneration;
                if (sendClip) ApplyClip(id, style, rate);
                if (sendProject) ApplyProject(project);
                // Do not replace authoritative state supplied by an event handler's Bind.
                if (sendClip) clipDirty = false;
                if (sendProject) { projectDirty = false; if (generation == bindGeneration) boundProject = project.Copy(); }
                UpdateStatus("Applied. Changes are up to date.");
            }
            catch (Exception ex) { UpdateStatus("Not applied: " + ex.Message, true); }
        }

        private void ResetClip()
        {
            if (selected == null) return;
            loading = true;
            try { clipDraft = new ClipStyle(); draftSpeed = 1; LoadClip(); }
            finally { loading = false; }
            Changed(false);
        }

        private void ResetProject()
        {
            loading = true;
            try { projectDraft = new ProjectOptions(); LoadProject(); }
            finally { loading = false; }
            Changed(true);
        }

        private void ExternalProjectAction(Action action)
        {
            if (projectDirty) { UpdateStatus("Apply or discard Project edits before opening a dialog.", true); return; }
            // A dialog-triggered rebind could otherwise silently discard clip edits too.
            if (clipDirty) { UpdateStatus("Apply or discard Clip edits before opening a dialog.", true); return; }
            if (action == null) { UpdateStatus("Dialog handler is not connected.", true); return; }
            action();
        }

        private void RefreshProjectNotes()
        {
            musicInfo.Text = String.IsNullOrWhiteSpace(projectDraft.MusicPath) ? "No background music" : SafeFile(projectDraft.MusicPath);
            tips.SetToolTip(musicInfo, projectDraft.MusicPath ?? "");
            captionInfo.Text = String.IsNullOrWhiteSpace(projectDraft.Srt) ? "No captions" : "SRT captions attached · " + projectDraft.Srt.Length + " characters";
        }

        private void PresetChanged(object sender, EventArgs e)
        {
            if (loading || aspect.SelectedIndex < 0 || aspect.SelectedIndex > 3 || resolution.SelectedIndex < 0 || resolution.SelectedIndex > 2) return;
            int[] edges = { 720, 1080, 2160 };
            int edge = edges[resolution.SelectedIndex], w = edge, h = edge;
            if (aspect.SelectedIndex == 0) w = edge * 16 / 9;
            if (aspect.SelectedIndex == 1) h = edge * 16 / 9;
            if (aspect.SelectedIndex == 3) h = edge * 5 / 4;
            loading = true;
            try { width.Value = w; height.Value = h; }
            finally { loading = false; }
            Changed(true);
        }

        private void DimensionsChanged(object sender, EventArgs e)
        {
            if (loading) return;
            loading = true;
            try { DetectPreset(); }
            finally { loading = false; }
        }

        private void DetectPreset()
        {
            int w = (int)width.Value, h = (int)height.Value;
            aspect.SelectedIndex = w == h ? 2 : w * 9 == h * 16 ? 0 : w * 16 == h * 9 ? 1 : w * 5 == h * 4 ? 3 : 4;
            int edge = Math.Min(w, h);
            resolution.SelectedIndex = edge == 720 ? 0 : edge == 1080 ? 1 : edge == 2160 ? 2 : 3;
        }

        private void Changed(bool project)
        {
            if (loading) return;
            if (project) projectDirty = true;
            else if (selected != null) clipDirty = true;
            UpdateStatus(null);
        }

        private void UpdateStatus(string message, bool error = false)
        {
            bool dirty = clipDirty || projectDirty;
            apply.Enabled = discard.Enabled = dirty;
            apply.Text = dirty ? "Apply changes •" : "Apply changes";
            status.ForeColor = error ? UI.Coral : dirty ? Mint : Slate;
            status.Text = message ?? (dirty ? "Pending " + (clipDirty && projectDirty ? "Clip + Project" : clipDirty ? "Clip" : "Project") + " edits · click Apply to commit." : "Up to date · edits wait for Apply.");
            tips.SetToolTip(status, status.Text);
        }

        private void SizeBody(int index)
        {
            if (scrolls[index] == null || bodies[index] == null) return;
            // Always reserve a scrollbar gutter to avoid resize / wrapping oscillation.
            int available = Math.Max(1, scrolls[index].ClientSize.Width - 16 - SystemInformation.VerticalScrollBarWidth);
            var body = bodies[index];
            if (body.MaximumSize.Width == available) return;
            body.SuspendLayout();
            body.MinimumSize = Size.Empty;
            body.MaximumSize = new Size(available, 0);
            body.MinimumSize = new Size(available, 0);
            body.Width = available;
            body.ResumeLayout(true);
        }

        private void Group(int index, string text)
        {
            Full(index, new Label { Name="section", UseMnemonic=false, Text = UI.Caption(text), ForeColor = Mint, Font = UI.LabelFace(), AutoSize = true, Margin = new Padding(0, 13, 0, 7) });
        }

        private Label Note(int index, string text)
        {
            var label = new Label { Text = text, ForeColor = Slate, AutoSize = true, Margin = new Padding(0, 2, 0, 9), Dock = DockStyle.Fill };
            Full(index, label);
            return label;
        }

        private void FullLabel(int index, string text)
        {
            Full(index, new Label { Text = text, AutoSize = true, Margin = new Padding(0, 5, 0, 4) });
        }

        private void Full(int index, Control control)
        {
            var body = bodies[index]; int row = body.RowCount++;
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            control.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            body.Controls.Add(control, 0, row); body.SetColumnSpan(control, 2);
            Style(control);
        }

        private void Row(int index, string caption, Control control)
        {
            var body = bodies[index]; int row = body.RowCount++;
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var label = new Label { Text = caption, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 6, 5, 6) };
            body.Controls.Add(label, 0, row);
            control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            control.Margin = new Padding(0, 4, 0, 4);
            body.Controls.Add(control, 1, row); Style(control);
        }

        private ComboBox Choice(int index, string caption, string[] items, bool project)
        {
            var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, IntegralHeight = false, DropDownHeight = 220 };
            box.Items.AddRange(items); Row(index, caption, box);
            box.SelectedIndexChanged += delegate { Changed(project); };
            return box;
        }

        private NumericUpDown Number(int index, string caption, decimal min, decimal max, decimal step, int decimals, bool project)
        {
            var box = new NumericUpDown { Minimum = min, Maximum = max, Increment = step, DecimalPlaces = decimals, BorderStyle = BorderStyle.FixedSingle, TextAlign = HorizontalAlignment.Left, ThousandsSeparator = decimals == 0 };
            Row(index, caption, box);
            box.ValueChanged += delegate { Changed(project); };
            // Text can be pending before a numeric editor validates on focus loss.
            box.TextChanged += delegate { Changed(project); };
            return box;
        }

        private CheckBox Toggle(int index, string caption)
        {
            var box = new CheckBox { Text = caption, AutoSize = true, Margin = new Padding(0, 6, 0, 6) };
            Full(index, box); box.CheckedChanged += delegate { Changed(false); };
            return box;
        }

        private Button Button(string text)
        {
            var button = new SurfaceButton { Text = text, FlatStyle = FlatStyle.Flat, Height = 32, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 4, 4), BackColor = UI.Button, ForeColor = Ink, UseVisualStyleBackColor = false, Cursor = Cursors.Hand };
            button.FlatAppearance.BorderColor = UI.Line;
            button.FlatAppearance.MouseOverBackColor = UI.Hover;
            button.FlatAppearance.MouseDownBackColor = UI.Active;
            return button;
        }

        private void ResetButton(int index, string text, Action action)
        {
            var button = Button(text); button.Click += delegate { action(); };
            Full(index, button); tips.SetToolTip(button, "Loads defaults into the draft. Click Apply to commit, or Discard to undo.");
        }

        private static void Style(Control control)
        {
            control.ForeColor = control is Label && control.ForeColor != SystemColors.ControlText ? control.ForeColor : Ink;
            if (control is TextBox || control is ComboBox || control is NumericUpDown) control.BackColor = Background;
            else if (!(control is Button)) control.BackColor = Surface;
        }

        private void DrawTab(object sender, DrawItemEventArgs e)
        {
            bool active = e.Index == tabs.SelectedIndex;
            using (var brush = new SolidBrush(active ? Surface : Background)) e.Graphics.FillRectangle(brush, e.Bounds);
            TextRenderer.DrawText(e.Graphics, tabs.TabPages[e.Index].Text, Font, e.Bounds, active ? Mint : Slate, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if (active) using (var pen = new Pen(Mint, 2)) e.Graphics.DrawLine(pen, e.Bounds.Left + 8, e.Bounds.Bottom - 2, e.Bounds.Right - 8, e.Bounds.Bottom - 2);
            if ((e.State & DrawItemState.Focus) != 0) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(e.Bounds, -4, -4), Mint, Surface);
        }

        private static void Select(ComboBox box, string value, string fallback)
        {
            int index = box.Items.IndexOf(value ?? fallback);
            box.SelectedIndex = index < 0 ? box.Items.IndexOf(fallback) : index;
        }

        private static void Set(NumericUpDown box, double value)
        {
            if (Double.IsNaN(value) || Double.IsInfinity(value)) value = (double)box.Minimum;
            decimal result = (decimal)Math.Max((double)box.Minimum, Math.Min((double)box.Maximum, value));
            box.Value = result;
        }

        private static string SafeFile(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return "Untitled source";
            try { return Path.GetFileName(path); } catch { return path; }
        }

        private static string Seconds(double value) { return value.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture) + "s"; }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }
    }
}
