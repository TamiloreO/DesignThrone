using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace DesignThrone
{
    // The native document owns editing/history; asset links are independent and
    // retained after deletion so undo can always resolve an old media reference.
    // Snapshots are copies: mutating a returned model never edits the document.
    internal sealed class TimelineEngine : IDisposable
    {
        private const int MaxProjectBytes = 32 * 1024 * 1024;
        private const int MaxSettingsBytes = 1024 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly Dictionary<ulong, Asset> assets = new Dictionary<ulong, Asset>();
        private readonly ProjectHandle handle;
        private ulong nextMediaId = 1;
        private bool disposed;

        public TimelineEngine()
        {
            handle = Native.vxe_project_create();
            if (handle == null || handle.IsInvalid) throw new InvalidOperationException("Could not create the timeline engine.");
        }

        public List<Clip> Clips
        {
            get
            {
                EnsureAlive();
                int count = Native.vxe_clip_count(handle);
                if (count < 0) throw new InvalidOperationException("The native video track is unavailable.");
                var result = new List<Clip>(count);
                if (count == 0) return result;
                var values = new NativeClip[count];
                if (Native.vxe_copy_clips(handle, values, count) != count)
                    throw new InvalidOperationException("Could not read the timeline snapshot.");
                foreach (var c in values)
                {
                    Asset source;
                    if (!assets.TryGetValue(c.Media, out source))
                        throw new InvalidDataException("Clip " + c.Id + " has no asset link.");
                    var style = Decode<ClipStyle>(Native.vxe_clip_settings(handle, c.Id));
                    ValidateStyle(style);
                    result.Add(new Clip { Id = c.Id, Media = c.Media, Start = c.Start,
                        Duration = c.Duration, SourceIn = c.SourceIn, SourceOut = c.SourceOut,
                        Speed = c.Speed, Source = source.Copy(), Style = style });
                }
                // Each incoming transition needs only its immediate neighbor.
                // Independent copies avoid an O(n) recursive Previous chain.
                for (int i = 1; i < result.Count; i++)
                {
                    var previous = result[i - 1].Copy(); previous.Previous = null;
                    result[i].Previous = previous;
                }
                return result;
            }
        }

        public ProjectOptions Options
        {
            get { EnsureAlive(); var value = Decode<ProjectOptions>(Native.vxe_project_settings(handle)); ValidateOptions(value, false); return value; }
        }
        public bool CanUndo { get { EnsureAlive(); return Native.vxe_can_undo(handle) != 0; } }
        public bool CanRedo { get { EnsureAlive(); return Native.vxe_can_redo(handle) != 0; } }
        public double Duration { get { EnsureAlive(); return Native.vxe_duration(handle); } }

        public ulong Append(Asset source)
        {
            EnsureAlive();
            var copy = ValidateAsset(source, true);
            if (nextMediaId >= (ulong)long.MaxValue) throw new InvalidOperationException("Media ID space is exhausted.");
            GuardAllocation();
            ulong media = nextMediaId, id;
            Check(Native.vxe_append(handle, media, 0, copy.Duration, out id), "Append clip");
            assets.Add(media, copy);
            nextMediaId++;
            return id;
        }

        public void Configure(ulong id, ClipStyle style, double speed)
        {
            var clip = Find(id); ValidateStyle(style);
            int numerator, denominator; SpeedFraction(speed, out numerator, out denominator);
            // Sticker times address the old local timeline, not source seconds.
            // Retiming keeps them attached to the same source content.
            double ratio = clip.Speed / speed;
            var adjusted = CropStyle(style, 0, clip.Duration, ratio);
            string payload = Encode(adjusted);
            Check(Native.vxe_configure_clip(handle, id, numerator, denominator, Bytes(payload)), "Configure clip");
        }

        public void ConfigureProject(ProjectOptions options)
        {
            EnsureAlive(); ValidateOptions(options, true);
            Check(Native.vxe_configure_project(handle, Bytes(Encode(options.Copy()))), "Configure project");
        }

        public void TrimStart(ulong id, double delta)
        {
            var clip = Find(id); Seconds(delta, "delta");
            double effective = Math.Max(delta, -clip.SourceIn / clip.Speed);
            var style = CropStyle(clip.Style, effective, clip.Duration);
            Check(Native.vxe_trim_styled(handle, id, delta, 1, Bytes(Encode(style))), "Trim clip start");
        }

        public void TrimEnd(ulong id, double delta)
        {
            var clip = Find(id); Seconds(delta, "delta");
            if (!clip.Source.IsImage && clip.SourceOut + delta * clip.Speed > clip.Source.Duration + 0.000000001)
                throw new ArgumentOutOfRangeException("delta", "The trim would extend beyond the source media.");
            var style = CropStyle(clip.Style, 0, clip.Duration + delta);
            Check(Native.vxe_trim_styled(handle, id, delta, 0, Bytes(Encode(style))), "Trim clip end");
        }

        public ulong Split(ulong id, double globalTime)
        {
            var clip = Find(id); Seconds(globalTime, "globalTime"); GuardAllocation();
            double local = globalTime - clip.Start;
            var left = CropStyle(clip.Style, 0, local);
            var right = CropStyle(clip.Style, local, clip.Duration); right.Transition = "Cut";
            ulong result;
            Check(Native.vxe_split_styled(handle, id, globalTime, Bytes(Encode(left)),
                Bytes(Encode(right)), out result), "Split clip"); return result;
        }

        // Absolute timeline seconds; this v1.1 operation requires at least one
        // project frame on BOTH retained sides, and never crosses another clip.
        // Left retains id/incoming transition; returned id selects the right.
        public ulong CutRange(ulong id, double from, double to)
        {
            var clip = Find(id); Seconds(from, "from"); Seconds(to, "to");
            double frame = 1.0 / Options.Fps;
            if (to <= from || from < clip.Start + frame - 0.000000001 ||
                to > clip.End - frame + 0.000000001)
                throw new ArgumentOutOfRangeException("from", "Cut a range inside one clip, leaving at least one frame on each side.");
            GuardAllocation();
            var left = CropStyle(clip.Style, 0, from - clip.Start);
            var right = CropStyle(clip.Style, to - clip.Start, clip.Duration); right.Transition = "Cut";
            ulong result;
            Check(Native.vxe_cut_range(handle, id, from, to, frame, Bytes(Encode(left)),
                Bytes(Encode(right)), out result), "Cut range");
            return result;
        }
        public ulong Duplicate(ulong id)
        {
            Find(id); GuardAllocation(); ulong result;
            Check(Native.vxe_duplicate(handle, id, out result), "Duplicate clip"); return result;
        }
        public void Reorder(ulong id, int direction)
        {
            Find(id);
            if (direction != -1 && direction != 1) throw new ArgumentOutOfRangeException("direction", "Direction must be -1 or +1.");
            Check(Native.vxe_reorder(handle, id, direction), "Reorder clip");
        }
        public void Delete(ulong id) { Find(id); Check(Native.vxe_remove(handle, id, 1), "Delete clip"); }
        public void Undo() { EnsureAlive(); if (!CanUndo) throw new InvalidOperationException("There is nothing to undo."); Check(Native.vxe_undo(handle), "Undo"); }
        public void Redo() { EnsureAlive(); if (!CanRedo) throw new InvalidOperationException("There is nothing to redo."); Check(Native.vxe_redo(handle), "Redo"); }

        // Relinking changes the media registry, not native timeline history. It
        // affects all clips (including clips subsequently restored by undo).
        public void Relink(ulong mediaId, Asset source)
        {
            EnsureAlive(); Asset old;
            if (mediaId == 0 || !assets.TryGetValue(mediaId, out old))
                throw new ArgumentException("Unknown media ID: " + mediaId, "mediaId");
            var copy = ValidateAsset(source, true);
            if (old.IsImage != copy.IsImage || old.HasAudio != copy.HasAudio)
                throw new ArgumentException("Replacement media must have the same image/video and audio capabilities.", "source");
            // Check against the original full source, not just visible clips: a
            // deleted or trimmed clip may still be restored by native undo.
            if (!copy.IsImage && copy.Duration + 0.000000001 < old.Duration)
                throw new ArgumentException("Replacement media is shorter than the original source; undo could read beyond it.", "source");
            assets[mediaId] = copy;
        }

        public void Save(string path)
        {
            EnsureAlive(); path = AbsolutePath(path, "path");
            // Fully validate and serialize BEFORE touching any destination file.
            ValidateSnapshot();
            var links = assets.OrderBy(p => p.Key).Select(p => new AssetLink { Media = p.Key, Source = p.Value.Copy() }).ToList();
            var manifest = new Dictionary<string, object> {
                { "format", "DesignThrone.project" }, { "version", 1 },
                { "engine", Json().DeserializeObject(NativeJson()) },
                { "assets", links }, { "nextMediaId", nextMediaId }
            };
            byte[] contents = Utf8.GetBytes(Json().Serialize(manifest) + "\n");
            if (contents.Length > MaxProjectBytes) throw new InvalidDataException("The project exceeds the 32 MiB limit.");
            string directory = Path.GetDirectoryName(path);
            if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("Project directory does not exist: " + directory);
            string temporary = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { stream.Write(contents, 0, contents.Length); stream.Flush(true); }
                // Never delete the original first, or fall back to truncate/copy.
                // Atomic replacement failures leave the original untouched.
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        public static TimelineEngine Load(string path)
        {
            path = AbsolutePath(path, "path");
            byte[] bytes;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > MaxProjectBytes) throw new InvalidDataException("The project exceeds the 32 MiB limit.");
                bytes = new byte[(int)stream.Length]; int offset = 0, n;
                while (offset < bytes.Length && (n = stream.Read(bytes, offset, bytes.Length - offset)) > 0) offset += n;
                if (offset != bytes.Length) throw new IOException("The project could not be read completely.");
            }
            TimelineEngine engine = null;
            try
            {
                string text = Utf8.GetString(bytes); if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
                var root = Json().DeserializeObject(text) as Dictionary<string, object>;
                object value;
                if (root == null || !root.TryGetValue("format", out value) || !(value is string) || (string)value != "DesignThrone.project")
                    throw new InvalidDataException("This is not a DesignThrone project.");
                if (!root.TryGetValue("version", out value) || !(value is int) || (int)value != 1)
                    throw new InvalidDataException("Unsupported DesignThrone project version.");
                object native, linkData, counter;
                if (!root.TryGetValue("engine", out native) || !(native is Dictionary<string, object>) ||
                    !root.TryGetValue("assets", out linkData) || !(linkData is object[]) ||
                    !root.TryGetValue("nextMediaId", out counter))
                    throw new InvalidDataException("The project manifest is missing required fields.");
                engine = new TimelineEngine();
                foreach (object entry in (object[])linkData)
                {
                    var fields = entry as Dictionary<string, object>;
                    if (fields == null || !fields.ContainsKey("Media") || !fields.ContainsKey("Source"))
                        throw new InvalidDataException("Invalid asset link.");
                    RequireProperties<AssetLink>(entry);
                    var link = Json().ConvertToType<AssetLink>(entry);
                    if (link.Media == 0 || link.Media >= (ulong)long.MaxValue || engine.assets.ContainsKey(link.Media))
                        throw new InvalidDataException("Invalid or duplicate media ID.");
                    RequireProperties<Asset>(fields["Source"]);
                    engine.assets.Add(link.Media, ValidateAsset(link.Source, false));
                }
                // JSON counters must be integers, not strings or rounded doubles.
                if (!(counter is int) && !(counter is long) && !(counter is decimal)) throw new InvalidDataException("Invalid media ID counter.");
                decimal count = Convert.ToDecimal(counter);
                if (count < 1 || count >= long.MaxValue || decimal.Truncate(count) != count) throw new InvalidDataException("Invalid media ID counter.");
                engine.nextMediaId = (ulong)count;
                if (engine.assets.Count != 0 && engine.nextMediaId <= engine.assets.Keys.Max())
                    throw new InvalidDataException("Media ID counter would reuse an existing link.");
                engine.Check(Native.vxe_load_json(engine.handle, Bytes(Json().Serialize(native))), "Open project");
                engine.ValidateSnapshot();
                return engine;
            }
            catch (Exception ex)
            {
                if (engine != null) engine.Dispose();
                if (ex is IOException || ex is UnauthorizedAccessException) throw;
                throw new InvalidDataException("Could not open project: " + ex.Message, ex);
            }
        }

        private void ValidateSnapshot()
        {
            var options = Options;
            foreach (var pair in assets) ValidateAsset(pair.Value, false);
            var ids = new HashSet<ulong>();
            foreach (var clip in Clips)
            {
                int n, d; SpeedFraction(clip.Speed, out n, out d);
                if (clip.Id <= 11 || clip.Id >= (ulong)long.MaxValue || !ids.Add(clip.Id)) throw new InvalidDataException("Invalid clip ID.");
                if (!clip.Source.IsImage && clip.SourceOut > clip.Source.Duration + 0.000000001)
                    throw new InvalidDataException("Clip reads beyond its linked media duration.");
            }
        }

        private void GuardAllocation()
        {
            var root = (Dictionary<string, object>)Json().DeserializeObject(NativeJson());
            if (Convert.ToDecimal(root["nextId"]) >= long.MaxValue - 1)
                throw new InvalidOperationException("Clip ID space is exhausted.");
        }
        private string NativeJson()
        {
            IntPtr p = Native.vxe_save_json(handle);
            if (p == IntPtr.Zero) throw new InvalidOperationException("Could not serialize timeline: " + Text(Native.vxe_last_error()));
            return Text(p);
        }
        private Clip Find(ulong id)
        {
            EnsureAlive();
            if (id == 0 || id >= (ulong)long.MaxValue) throw new ArgumentOutOfRangeException("id", "Clip ID must be positive and within the supported range.");
            var clip = Clips.FirstOrDefault(c => c.Id == id);
            if (clip == null) throw new ArgumentException("Unknown clip ID: " + id, "id");
            return clip;
        }
        private static void Seconds(double value, string name)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= -9223372036.0 || value >= 9223372036.0)
                throw new ArgumentOutOfRangeException(name, "Time must be finite and within the engine range.");
        }
        private static void SpeedFraction(double speed, out int numerator, out int denominator)
        {
            double[] choices = { .25, .5, .75, 1, 1.25, 1.5, 2, 3, 4 };
            int[] nums = { 1, 1, 3, 1, 5, 3, 2, 3, 4 };
            int[] dens = { 4, 2, 4, 1, 4, 2, 1, 1, 1 };
            int index = Array.IndexOf(choices, speed);
            if (index < 0) throw new ArgumentOutOfRangeException("speed", "Supported speeds: 0.25, 0.5, 0.75, 1, 1.25, 1.5, 2, 3, 4.");
            numerator = nums[index]; denominator = dens[index];
        }
        private static ClipStyle CropStyle(ClipStyle source, double from, double to, double ratio = 1)
        {
            var copy = source.Copy(); copy.Stickers.Clear();
            foreach (var sticker in source.Stickers)
            {
                double start = Math.Max(sticker.Start, from), end = Math.Min(sticker.End, to);
                if (end <= start) continue;
                var retained = sticker.Copy();
                retained.Start = Math.Max(0, (start - from) * ratio);
                retained.End = Math.Max(retained.Start, (end - from) * ratio);
                copy.Stickers.Add(retained);
            }
            ValidateStyle(copy);
            return copy;
        }
        private static Asset ValidateAsset(Asset source, bool requireFile)
        {
            if (source == null) throw new ArgumentNullException("source");
            var copy = source.Copy();
            copy.Path = AbsolutePath(copy.Path, "source.Path");
            // Validate metadata independently of file existence: missing media
            // is a valid project state, and must remain available for relinking.
            Seconds(copy.Duration, "source.Duration");
            if (copy.Duration <= 0 || copy.Width <= 0 || copy.Height <= 0)
                throw new ArgumentException("Source duration and dimensions must be positive.", "source");
            copy.Validate();
            if (requireFile)
            {
                RequireFile(copy.Path, "Source media");
            }
            return copy;
        }
        private static void ValidateStyle(ClipStyle style)
        {
            if (style == null) throw new ArgumentNullException("style");
            style.Validate();
            if (style.Title == null || style.Title.IndexOf('\0') >= 0 ||
                !new[] { "Top", "Center", "Bottom" }.Contains(style.TitlePosition) ||
                !new[] { "None", "Mono", "Sepia", "Vivid", "Warm", "Cool", "Negative" }.Contains(style.Filter) ||
                !new[] { 0, 90, 180, 270 }.Contains(style.Rotation))
                throw new ArgumentException("Invalid title, title position, filter, or rotation.", "style");
            Range(style.Zoom, 1, 3, "Zoom"); Range(style.Brightness, -.5, .5, "Brightness");
            Range(style.Contrast, .5, 1.5, "Contrast"); Range(style.Saturation, 0, 2, "Saturation"); Range(style.Volume, 0, 2, "Volume");
            Range(style.FadeIn, 0, 9223372035, "FadeIn"); Range(style.FadeOut, 0, 9223372035, "FadeOut");
            Range(style.AudioIn, 0, 9223372035, "AudioIn"); Range(style.AudioOut, 0, 9223372035, "AudioOut");
        }
        private static void ValidateOptions(ProjectOptions options, bool requireFile)
        {
            if (options == null) throw new ArgumentNullException("options");
            // Model validation checks metadata/path syntax, not existence.
            // Only an explicit editing operation requires an online music file.
            options.Validate();
            if (options.Width <= 0 || options.Height <= 0 || options.Fps <= 0 || options.Fps > 240)
                throw new ArgumentException("Invalid project dimensions or frame rate.", "options");
            Range(options.MusicVolume, 0, 2, "MusicVolume");
            if (options.Srt == null || options.Srt.IndexOf('\0') >= 0) throw new ArgumentException("Subtitle text cannot be null or contain NUL.", "options");
            if (!string.IsNullOrEmpty(options.MusicPath))
            {
                AbsolutePath(options.MusicPath, "MusicPath");
                if (requireFile) RequireFile(options.MusicPath, "Music");
            }
        }
        private static void Range(double value, double min, double max, string name)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < min || value > max)
                throw new ArgumentOutOfRangeException(name, "Value must be finite and between " + min + " and " + max + ".");
        }
        private static string AbsolutePath(string path, string name)
        {
            if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0 || !Path.IsPathRooted(path))
                throw new ArgumentException("An absolute file path is required.", name);
            // Reject drive-relative paths (C:foo) on Windows as well.
            string full = Path.GetFullPath(path);
            if (Path.DirectorySeparatorChar == '\\' && (path.Length < 3 || (path[1] == ':' && path[2] != '\\' && path[2] != '/')))
                throw new ArgumentException("A fully qualified file path is required.", name);
            return full;
        }
        private static void RequireFile(string path, string label)
        {
            if (!File.Exists(path)) throw new FileNotFoundException(label + " file does not exist: " + path, path);
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { }
        }
        private static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = MaxProjectBytes, RecursionLimit = 64 }; }
        private static string Encode<T>(T value)
        {
            string encoded = Convert.ToBase64String(Utf8.GetBytes(Json().Serialize(value)));
            if (encoded.Length > MaxSettingsBytes) throw new ArgumentException("Settings exceed the engine's 1 MiB limit.");
            return encoded;
        }
        private static T Decode<T>(IntPtr pointer) where T : new()
        {
            if (pointer == IntPtr.Zero) throw new InvalidDataException("Native settings are unavailable.");
            string encoded = Text(pointer);
            if (encoded.Length == 0) return new T();
            if (encoded.Length > MaxSettingsBytes) throw new InvalidDataException("Settings exceed the engine limit.");
            try
            {
                string json = Utf8.GetString(Convert.FromBase64String(encoded));
                object data = Json().DeserializeObject(json); RequireProperties<T>(data);
                if (typeof(T) == typeof(ClipStyle))
                {
                    object stickers;
                    var fields = (Dictionary<string, object>)data;
                    var list = new List<Sticker>();
                    if (fields.TryGetValue("Stickers", out stickers))
                    {
                        var items = stickers as object[];
                        if (items == null || items.Length > 8) throw new InvalidDataException("Invalid sticker list.");
                        foreach (var item in items)
                        {
                            RequireProperties<Sticker>(item);
                            list.Add(Json().ConvertToType<Sticker>(item));
                        }
                    }
                    // Mono's ConvertToType cannot assign object[] to List<T>.
                    // Decode each validated sticker independently on all runtimes.
                    var scalarFields = new Dictionary<string, object>(fields); scalarFields.Remove("Stickers");
                    var style = Json().ConvertToType<ClipStyle>(scalarFields); style.Stickers = list;
                    return (T)(object)style;
                }
                return Json().ConvertToType<T>(data);
            }
            catch (Exception ex) { throw new InvalidDataException("Invalid " + typeof(T).Name + " settings: " + ex.Message, ex); }
        }
        private static void RequireProperties<T>(object data)
        {
            var fields = data as Dictionary<string, object>;
            if (fields == null) throw new InvalidDataException("Settings must be a JSON object.");
            foreach (var property in typeof(T).GetProperties())
            {
                if (!property.CanWrite) continue;
                // v1.0 projects predate these fields. Missing means model
                // defaults; explicitly null or malformed values still fail.
                if (typeof(T) == typeof(ClipStyle) && !fields.ContainsKey(property.Name) &&
                    (property.Name == "Transition" || property.Name == "TransitionSeconds" || property.Name == "Stickers")) continue;
                if (!fields.ContainsKey(property.Name) || fields[property.Name] == null)
                    throw new InvalidDataException("Missing setting: " + property.Name);
                object value = fields[property.Name]; Type type = property.PropertyType;
                bool numeric = value is int || value is long || value is decimal || value is double;
                if ((type == typeof(string) && !(value is string)) ||
                    (type == typeof(bool) && !(value is bool)) ||
                    ((type == typeof(double) || type == typeof(int) || type == typeof(ulong)) && !numeric))
                    throw new InvalidDataException("Invalid JSON type for setting: " + property.Name);
                if ((type == typeof(int) || type == typeof(ulong)) && numeric)
                {
                    decimal number = Convert.ToDecimal(value);
                    if (decimal.Truncate(number) != number)
                        throw new InvalidDataException("Setting must be an integer: " + property.Name);
                }
            }
        }
        private static byte[] Bytes(string value)
        {
            if (value.IndexOf('\0') >= 0) throw new ArgumentException("UTF-8 payload contains NUL.");
            return Utf8.GetBytes(value + "\0");
        }
        private static string Text(IntPtr pointer)
        {
            if (pointer == IntPtr.Zero) return "";
            int length = 0; while (Marshal.ReadByte(pointer, length) != 0) length++;
            var bytes = new byte[length]; Marshal.Copy(pointer, bytes, 0, length); return Utf8.GetString(bytes);
        }
        private void Check(int status, string operation)
        {
            if (status == 0) return;
            string message = Text(Native.vxe_status_string(status));
            if (operation == "Open project") message += ": " + Text(Native.vxe_last_error());
            throw new InvalidOperationException(operation + " failed: " + message + ".");
        }
        private void EnsureAlive() { if (disposed) throw new ObjectDisposedException("TimelineEngine"); }
        public void Dispose() { if (!disposed) { disposed = true; handle.Dispose(); } }

        public sealed class AssetLink { public ulong Media { get; set; } public Asset Source { get; set; } }
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeClip { public ulong Id, Media; public double Start, Duration, SourceIn, SourceOut, Speed; }
        private sealed class ProjectHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public ProjectHandle() : base(true) { }
            protected override bool ReleaseHandle() { Native.vxe_project_destroy(handle); return true; }
        }
        private static class Native
        {
            private const string Library = "vxcore";
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern ProjectHandle vxe_project_create();
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern void vxe_project_destroy(IntPtr project);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_clip_count(ProjectHandle project);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_copy_clips(ProjectHandle project, [Out] NativeClip[] clips, int capacity);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern double vxe_duration(ProjectHandle project);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_append(ProjectHandle project, ulong media, double sourceIn, double sourceOut, out ulong id);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_trim_start(ProjectHandle project, ulong id, double delta, int ripple);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_trim_end(ProjectHandle project, ulong id, double delta, int ripple);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_split(ProjectHandle project, ulong id, double at, out ulong result);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_trim_styled(ProjectHandle project, ulong id, double delta, int start, byte[] settings);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_split_styled(ProjectHandle project, ulong id, double at, byte[] left, byte[] right, out ulong result);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_cut_range(ProjectHandle project, ulong id, double from, double to, double frameSeconds, byte[] left, byte[] right, out ulong result);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_remove(ProjectHandle project, ulong id, int ripple);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_configure_clip(ProjectHandle project, ulong id, int numerator, int denominator, byte[] settings);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr vxe_clip_settings(ProjectHandle project, ulong id);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_configure_project(ProjectHandle project, byte[] settings);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr vxe_project_settings(ProjectHandle project);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_duplicate(ProjectHandle project, ulong id, out ulong result);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_reorder(ProjectHandle project, ulong id, int direction);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_can_undo(ProjectHandle project);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_can_redo(ProjectHandle project);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_undo(ProjectHandle project);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_redo(ProjectHandle project);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr vxe_status_string(int status);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr vxe_last_error();
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr vxe_save_json(ProjectHandle project);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] internal static extern int vxe_load_json(ProjectHandle project, byte[] json);
        }
    }
}
