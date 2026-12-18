using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace DesignThrone
{
    // Build native: g++ -std=c++20 -O2 -fPIC -shared -Icore/include
    //   windows/Native/bridge.cpp core/src/{arith,model,project_io,time,timeline}.cpp
    //   -o /tmp/engine11/libvxcore.so
    // Build tests: mcs -langversion:7.2 -sdk:4.8 -r:System.Web.Extensions -r:System.Drawing
    //   -out:/tmp/engine11/EngineTests.exe windows/App/Models.cs windows/App/StickerArt.cs
    //   windows/App/TimelineEngine.cs windows/Tests/EngineTests.cs
    // Run: LD_LIBRARY_PATH=/tmp/engine11 mono /tmp/engine11/EngineTests.exe
    internal static class EngineTests
    {
        private static int assertions;
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
        private static void Assert(bool value, string message)
        { assertions++; if (!value) throw new Exception("Assertion failed: " + message); }
        private static void Near(double actual, double expected, string message)
        { Assert(Math.Abs(actual - expected) < 0.00000001, message + ": " + actual + " != " + expected); }
        private static void Reject(Action action, string message)
        { bool rejected = false; try { action(); } catch (Exception ex) { rejected = ex is ArgumentException || ex is InvalidOperationException || ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException; } Assert(rejected, message); }
        private static Asset AssetAt(string path, double duration = 12)
        { return new Asset { Path = path, Duration = duration, Width = 640, Height = 360, HasAudio = true }; }
        private static Dictionary<string, object> Read(string path)
        { return (Dictionary<string, object>)Json.DeserializeObject(File.ReadAllText(path)); }
        private static Dictionary<string, object> FirstNativeClip(Dictionary<string, object> root)
        {
            var native = (Dictionary<string, object>)root["engine"];
            var sequence = (Dictionary<string, object>)((object[])native["sequences"])[0];
            var track = (Dictionary<string, object>)((object[])sequence["tracks"])[0];
            return (Dictionary<string, object>)((object[])track["clips"])[0];
        }
        private static void BadManifest(string good, string bad, Action<Dictionary<string, object>> change)
        { var root = Read(good); change(root); File.WriteAllText(bad, Json.Serialize(root), new UTF8Encoding(false)); Reject(() => { using (var unused = TimelineEngine.Load(bad)) { } }, "reject altered project"); }

        private static Sticker StickerAt(double start, double end, double x = .5)
        { return new Sticker { Kind = "Rocket", Start = start, End = end, X = x, Y = .4, Size = .2, Opacity = .75 }; }
        private static void Timing(Sticker sticker, double start, double end, string label)
        { Near(sticker.Start, start, label + " start"); Near(sticker.End, end, label + " end"); }

        private static void V11(string media, string directory)
        {
            string saved = Path.Combine(directory, "v11.dtproj"), bad = Path.Combine(directory, "v11-bad.dtproj");
            using (var engine = new TimelineEngine())
            {
                ulong prefix = engine.Append(AssetAt(media, 3));
                ulong target = engine.Append(AssetAt(media, 12));
                ulong following = engine.Append(AssetAt(media, 4));
                var style = new ClipStyle { Transition = "Dissolve", TransitionSeconds = .7,
                    Stickers = new List<Sticker> { StickerAt(1, 10, .1), StickerAt(0, 2, .2),
                        StickerAt(3, 5, .3), StickerAt(8, 12, .4) } };
                engine.Configure(target, style, 2);
                Timing(engine.Clips[1].Style.Stickers[0], .5, 5, "speed rescale");
                style.Stickers[0].Start = 99;
                Assert(engine.Clips[1].Style.Stickers[0].Start == .5, "configure deep-copies stickers");
                var clips = engine.Clips;
                Assert(clips[0].Previous == null && clips[1].Previous.Id == prefix &&
                    clips[2].Previous.Id == target && clips[2].Previous.Previous == null, "immediate Previous only");
                clips[2].Previous.Style.Stickers[0].Start = 99;
                Assert(clips[1].Style.Stickers[0].Start == .5 && engine.Clips[1].Style.Stickers[0].Start == .5,
                    "Previous is independent of snapshot and native document");
                Near(engine.Duration, 13, "v11 initial duration");
                ulong right = engine.CutRange(target, 5, 7); // local [2,4], source [4,8]
                clips = engine.Clips;
                Assert(clips.Count == 4 && clips[1].Id == target && clips[2].Id == right &&
                    clips[2].Media == clips[1].Media, "range preserves left ID and right media");
                Near(clips[1].Start, 3, "cut left anchored"); Near(clips[1].Duration, 2, "cut left duration");
                Near(clips[1].SourceOut, 4, "cut left source"); Near(clips[2].SourceIn, 8, "cut right source");
                Near(clips[2].Start, 5, "cut closes middle gap"); Near(clips[2].Duration, 2, "right duration");
                Near(clips[3].Start, 7, "range ripples following clip"); Near(engine.Duration, 11, "range total duration");
                Assert(clips[1].Style.Transition == "Dissolve" && clips[2].Style.Transition == "Cut" &&
                    clips[1].Style.TransitionSeconds == .7, "incoming transition only on left");
                Assert(clips[1].Style.Stickers.Count == 3 && clips[2].Style.Stickers.Count == 2,
                    "range distributes and discards stickers");
                Timing(clips[1].Style.Stickers[0], .5, 2, "cut spanning left sticker");
                Timing(clips[2].Style.Stickers[0], 0, 1, "cut spanning right sticker");
                Timing(clips[2].Style.Stickers[1], 0, 2, "right-only sticker shifted");
                Assert(clips[2].Style.Stickers[0].X == .1 && clips[2].Style.Stickers[0].Opacity == .75,
                    "sticker appearance preserved");
                engine.Undo();
                Assert(engine.Clips.Count == 3 && engine.Clips[1].Style.Stickers.Count == 4,
                    "one undo restores entire cut and styles"); Near(engine.Duration, 13, "one undo cut geometry");
                Reject(() => engine.CutRange(target, 3, 4), "range at start rejected");
                Reject(() => engine.CutRange(target, 4, 9), "range at end rejected");
                Reject(() => engine.CutRange(target, 5, 5), "empty range rejected");
                Reject(() => engine.CutRange(target, 6, 5), "reverse range rejected");
                Reject(() => engine.CutRange(target, 3.01, 5), "sub-frame left rejected");
                Reject(() => engine.CutRange(target, 5, 8.99), "sub-frame right rejected");
                Reject(() => engine.CutRange(target, 2, 5), "range crossing previous rejected");
                Reject(() => engine.CutRange(target, 5, 10), "range crossing next rejected");
                Reject(() => engine.CutRange(target, double.NaN, 7), "NaN range rejected");
                Reject(() => engine.CutRange(target, 5, double.PositiveInfinity), "infinite range rejected");
                Assert(engine.CanRedo && engine.Clips.Count == 3, "failed cuts retain redo and geometry");
                engine.Redo(); Assert(engine.Clips[2].Id == right, "redo restores same right ID");
                engine.Save(saved);
                using (var loaded = TimelineEngine.Load(saved))
                {
                    Assert(!loaded.CanUndo && loaded.Clips.Count == 4 && loaded.Clips[2].Id == right, "range reopen IDs/history");
                    Timing(loaded.Clips[2].Style.Stickers[0], 0, 1, "range reopen sticker");
                    Assert(loaded.Clips[1].Style.Transition == "Dissolve" && loaded.Clips[2].Style.Transition == "Cut" &&
                        loaded.Clips[3].Previous.Id == right && loaded.Clips[3].Previous.Previous == null, "reopen transitions and Previous");
                    loaded.TrimEnd(right, -.5); loaded.Undo(); Near(loaded.Clips[2].Duration, 2, "reopened edit undo");
                }
                BadManifest(saved, bad, root => {
                    var c = FirstNativeClip(root);
                    var settings = (Dictionary<string, object>)Json.DeserializeObject(Json.Serialize(new ClipStyle()));
                    settings["Stickers"] = new object[] { new Dictionary<string, object> { { "Kind", "Rocket" } } };
                    c["settings"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(Json.Serialize(settings)));
                });
                BadManifest(saved, bad, root => {
                    var c = FirstNativeClip(root);
                    var settings = (Dictionary<string, object>)Json.DeserializeObject(Json.Serialize(new ClipStyle()));
                    var sticker = (Dictionary<string, object>)Json.DeserializeObject(Json.Serialize(StickerAt(0, 1)));
                    sticker["Start"] = "0"; settings["Stickers"] = new object[] { sticker };
                    c["settings"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(Json.Serialize(settings)));
                });
                BadManifest(saved, bad, root => {
                    var c = FirstNativeClip(root);
                    var settings = (Dictionary<string, object>)Json.DeserializeObject(Json.Serialize(new ClipStyle()));
                    settings["Stickers"] = null;
                    c["settings"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(Json.Serialize(settings)));
                });
                engine.Undo();
                ulong split = engine.Split(target, 5);
                Assert(engine.Clips[1].Style.Transition == "Dissolve" && engine.Clips[2].Style.Transition == "Cut", "split incoming transition");
                Timing(engine.Clips[2].Style.Stickers[0], 0, 3, "split right crop");
                Assert(engine.Clips[2].Id == split, "split ID"); engine.Undo();
                engine.TrimStart(target, 1);
                Timing(engine.Clips[1].Style.Stickers[0], 0, 4, "trim start crops and shifts");
                Assert(engine.Clips[1].Style.Stickers.Count == 3, "trim start removes invisible sticker");
                engine.Undo(); Timing(engine.Clips[1].Style.Stickers[0], .5, 5, "trim start one undo styles");
                engine.Redo(); engine.TrimStart(target, -2); // clamps extension to original source head
                Timing(engine.Clips[1].Style.Stickers[0], 1, 5, "clamped extension shifts by effective delta");
                engine.Undo(); engine.Undo();
                engine.TrimEnd(target, -2);
                Timing(engine.Clips[1].Style.Stickers[0], .5, 4, "trim end crops");
                Assert(engine.Clips[1].Style.Stickers.Count == 3, "trim end removes boundary sticker");
                engine.Undo(); Assert(engine.Clips[1].Style.Stickers.Count == 4, "trim end undo restores stickers");
                engine.Configure(target, engine.Clips[1].Style, .5);
                Timing(engine.Clips[1].Style.Stickers[0], 2, 20, "slow speed rescale");
                engine.Undo(); Timing(engine.Clips[1].Style.Stickers[0], .5, 5, "speed one undo styles");
                engine.Redo(); engine.Undo();
                foreach (string transition in ClipStyle.Transitions)
                { var s = engine.Clips[1].Style; s.Transition = transition; engine.Configure(target, s, 2); Assert(engine.Clips[1].Style.Transition == transition, "transition " + transition); engine.Undo(); }
                Reject(() => engine.Configure(target, new ClipStyle { Transition = "fake" }, 2), "unknown transition");
                Reject(() => engine.Configure(target, new ClipStyle { TransitionSeconds = double.NaN }, 2), "invalid transition duration");
                Reject(() => engine.Configure(target, new ClipStyle { Stickers = new List<Sticker> { StickerAt(2, 1) } }, 2), "invalid sticker time");
                Reject(() => engine.Configure(target, new ClipStyle { Stickers = new List<Sticker> { StickerAt(0, double.PositiveInfinity) } }, 2), "infinite sticker time");
                Reject(() => engine.Configure(target, new ClipStyle { Stickers = Enumerable.Range(0, 9).Select(x => StickerAt(0, 1)).ToList() }, 2), "sticker count limit");
                // Old nonempty style payloads gain defaults, but old required fields stay strict.
                engine.Configure(prefix, new ClipStyle { Title = "legacy" }, 1); engine.Save(saved);
                var legacy = Read(saved); var nativeClip = FirstNativeClip(legacy);
                var legacyStyle = (Dictionary<string, object>)Json.DeserializeObject(Encoding.UTF8.GetString(Convert.FromBase64String((string)nativeClip["settings"])));
                legacyStyle.Remove("Transition"); legacyStyle.Remove("TransitionSeconds"); legacyStyle.Remove("Stickers");
                nativeClip["settings"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(Json.Serialize(legacyStyle)));
                File.WriteAllText(saved, Json.Serialize(legacy));
                using (var loaded = TimelineEngine.Load(saved)) Assert(loaded.Clips[0].Style.Title == "legacy" &&
                    loaded.Clips[0].Style.Transition == "Cut" && loaded.Clips[0].Style.Stickers.Count == 0, "v1.0 settings upgrade defaults");
                Assert(engine.Clips.Last().Id == following, "following ID retained throughout edits");
            }
            foreach (double speed in new[] { .25, .75, 1.25, 1.5, 3.0, 4.0 })
            using (var engine = new TimelineEngine())
            {
                ulong id = engine.Append(AssetAt(media));
                engine.Configure(id, new ClipStyle { Stickers = new List<Sticker> { StickerAt(0, 12) } }, speed);
                double duration = engine.Duration;
                ulong tail = engine.CutRange(id, .5, duration - .5);
                Near(engine.Duration, 1, "fractional-speed range duration " + speed);
                Near(engine.Clips[1].SourceIn, 12 - .5 * speed, "fractional-speed source " + speed);
                Timing(engine.Clips[1].Style.Stickers[0], 0, .5, "fractional-speed sticker " + speed);
                engine.Undo(); Near(engine.Duration, duration, "fractional-speed undo " + speed);
                engine.Redo(); Assert(engine.Clips[1].Id == tail, "fractional-speed redo ID " + speed);
            }
            foreach (int fps in new[] { 24, 25, 30, 60 })
            using (var engine = new TimelineEngine())
            {
                ulong id = engine.Append(AssetAt(media, 2));
                engine.ConfigureProject(new ProjectOptions { Fps = fps });
                double frame = 1.0 / fps;
                engine.CutRange(id, frame, 2 - frame);
                Near(engine.Clips[0].Duration, frame, "exact left frame " + fps);
                Near(engine.Clips[1].Duration, frame, "exact right frame " + fps);
                engine.Undo(); Assert(engine.Clips.Count == 1 && engine.Options.Fps == fps, "frame cut is one undo " + fps);
            }
        }

        public static int Main()
        {
            string directory = Path.Combine(Path.GetTempPath(), "dt-engine-" + Guid.NewGuid().ToString("N") + "-日本語-Ω");
            Directory.CreateDirectory(directory);
            try
            {
                string media = Path.Combine(directory, "映像-😀.mp4");
                string replacement = Path.Combine(directory, "移動-新.mp4");
                string music = Path.Combine(directory, "音楽.wav");
                string project = Path.Combine(directory, "作品.dtproj");
                string bad = Path.Combine(directory, "bad.dtproj");
                File.WriteAllBytes(media, new byte[] { 1, 2, 3 });
                File.WriteAllBytes(replacement, new byte[] { 4, 5, 6 });
                File.WriteAllBytes(music, new byte[] { 7, 8, 9 });
                V11(media, directory);
                using (var engine = new TimelineEngine())
                {
                    Assert(engine.Clips.Count == 0 && !engine.CanUndo && !engine.CanRedo, "new document");
                    Near(engine.Duration, 0, "empty duration");
                    Reject(() => engine.Undo(), "empty undo"); Reject(() => engine.Redo(), "empty redo");
                    Reject(() => engine.Append(null), "null source");
                    Reject(() => engine.Append(AssetAt("relative.mp4")), "relative media path");
                    Reject(() => engine.Append(AssetAt(Path.Combine(directory, "missing.mp4"))), "missing append");
                    Reject(() => engine.Append(AssetAt(media, double.NaN)), "NaN duration");
                    Reject(() => engine.Append(AssetAt(media, 86401)), "overlong media");
                    var source = AssetAt(media);
                    ulong first = engine.Append(source); ulong firstMedia = engine.Clips[0].Media;
                    source.Path = "mutation";
                    Assert(engine.Clips[0].Source.Path == media, "append takes source copy");
                    var snapshot = engine.Clips; snapshot[0].Source.Path = "mutation"; snapshot[0].Style.Title = "mutation"; snapshot.Clear();
                    Assert(engine.Clips.Count == 1 && engine.Clips[0].Style.Title == "" && engine.Clips[0].Source.Path == media, "defensive snapshots");
                    ulong second = engine.Append(AssetAt(media, 8));
                    Near(engine.Duration, 20, "append durations");
                    var style = new ClipStyle { Title = "日本語 😀 café", Filter = "Sepia", Rotation = 90, Mirror = true, Zoom = 1.25, FadeIn = .5 };
                    engine.Configure(first, style, 2); style.Title = "external mutation";
                    Near(engine.Clips[0].Duration, 6, "2x duration"); Near(engine.Clips[1].Start, 6, "speed ripples following clip");
                    Assert(engine.Clips[0].Style.Title == "日本語 😀 café", "UTF8 settings and copied style");
                    engine.Undo(); Near(engine.Clips[0].Speed, 1, "undo speed"); Assert(engine.Clips[0].Style.Title == "", "style/speed one undo");
                    engine.Redo(); Near(engine.Clips[0].Speed, 2, "redo speed");
                    foreach (double speed in new[] { .25, .5, .75, 1, 1.25, 1.5, 2, 3, 4 })
                    { engine.Configure(first, engine.Clips[0].Style, speed); Near(engine.Clips[0].Duration, 12 / speed, "supported speed " + speed); engine.Undo(); }
                    double before = engine.Duration;
                    Reject(() => engine.Configure(first, new ClipStyle(), .8), "unsupported speed");
                    Reject(() => engine.Configure(first, new ClipStyle(), double.NaN), "NaN speed");
                    Reject(() => engine.Configure(0, new ClipStyle(), 1), "zero ID");
                    Reject(() => engine.Delete(999999), "unknown ID");
                    Reject(() => engine.Configure(first, new ClipStyle { Zoom = double.NaN }, 1), "invalid style");
                    Reject(() => engine.Configure(first, new ClipStyle { Filter = "fake" }, 1), "unknown filter");
                    Reject(() => engine.TrimEnd(first, 1), "source boundary");
                    Near(engine.Duration, before, "failed edits are transactional");
                    engine.TrimStart(first, 1); Near(engine.Clips[0].SourceIn, 2, "speed-aware start trim"); Near(engine.Clips[0].Start, 0, "ripple trim anchored");
                    engine.TrimEnd(first, -1); Near(engine.Clips[0].SourceOut, 10, "speed-aware end trim");
                    engine.Undo(); engine.Undo(); Near(engine.Clips[0].Duration, 6, "trim undo");
                    Reject(() => engine.Split(first, 0), "split endpoint");
                    ulong split = engine.Split(first, 2); Assert(engine.Clips[1].Id == split && engine.Clips[1].Media == firstMedia, "split media reference");
                    Near(engine.Clips[1].SourceIn, 4, "split source mapping");
                    Assert(engine.Clips[1].Style.Title == engine.Clips[0].Style.Title, "split style"); engine.Undo();
                    ulong duplicate = engine.Duplicate(first); Assert(engine.Clips[1].Id == duplicate && engine.Clips[1].Media == firstMedia, "duplicate preserves media");
                    engine.Reorder(duplicate, -1); Assert(engine.Clips[0].Id == duplicate, "reorder");
                    Reject(() => engine.Reorder(duplicate, -1), "boundary reorder"); Reject(() => engine.Reorder(duplicate, 0), "bad direction");
                    engine.Delete(duplicate); Assert(engine.Clips.Count == 2, "delete"); engine.Undo(); Assert(engine.Clips.Count == 3, "undo deleted asset link"); engine.Redo();
                    var options = new ProjectOptions { Width = 1280, Height = 720, Fps = 60, MusicPath = music, MusicVolume = .4, Srt = "1\n00:00:00,000 --> 00:00:01,000\n字幕 😀\n" };
                    engine.ConfigureProject(options); options.Width = 42;
                    Assert(engine.Options.Width == 1280 && engine.Options.Srt.Contains("字幕"), "project settings copied and Unicode");
                    engine.Undo(); Assert(engine.Options.Width == 1920, "project settings undo"); engine.Redo();
                    Reject(() => engine.ConfigureProject(new ProjectOptions { Fps = 29 }), "bad fps");
                    Reject(() => engine.ConfigureProject(new ProjectOptions { MusicPath = "relative.wav" }), "relative music");
                    engine.Save(project); byte[] original = File.ReadAllBytes(project);
                    engine.Save(project); Assert(original.SequenceEqual(File.ReadAllBytes(project)), "repeated atomic save");
                    Reject(() => engine.Save("relative.dtproj"), "relative save");
                    Reject(() => engine.Save(Path.Combine(directory, "absent", "x.dtproj")), "missing save directory");
                    Reject(() => engine.Save(directory), "cannot replace directory");
                    Assert(original.SequenceEqual(File.ReadAllBytes(project)), "save failures preserve existing project");
                    Assert(Directory.GetFiles(directory, "*.tmp").Length == 0, "temporary save cleanup");
                    using (var loaded = TimelineEngine.Load(project))
                    {
                        Assert(loaded.Clips.Count == 2 && !loaded.CanUndo && !loaded.CanRedo, "load resets history");
                        Near(loaded.Clips[0].Speed, 2, "speed roundtrip");
                        Assert(loaded.Clips[0].Style.Title == "日本語 😀 café" && loaded.Options.MusicPath == music, "settings roundtrip");
                        Near(loaded.Duration, engine.Duration, "duration roundtrip");
                        ulong newClip = loaded.Append(AssetAt(media)); Assert(newClip != first && newClip != second, "clip ID allocation after load");
                        Assert(loaded.Clips.Last().Media != firstMedia, "media ID allocation after load"); loaded.Undo();
                    }
                    BadManifest(project, bad, root => root["version"] = 2);
                    BadManifest(project, bad, root => root["nextMediaId"] = 1);
                    BadManifest(project, bad, root => root["assets"] = new object[0]);
                    BadManifest(project, bad, root => FirstNativeClip(root)["settings"] = "not-base64");
                    BadManifest(project, bad, root => FirstNativeClip(root)["settings"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"Zoom\":1}")));
                    BadManifest(project, bad, root => FirstNativeClip(root)["speedNumerator"] = 7);
                    BadManifest(project, bad, root => {
                        var settings = (Dictionary<string, object>)Json.DeserializeObject(Encoding.UTF8.GetString(Convert.FromBase64String((string)FirstNativeClip(root)["settings"])));
                        settings["Mirror"] = "true";
                        FirstNativeClip(root)["settings"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(Json.Serialize(settings)));
                    });
                    BadManifest(project, bad, root => ((Dictionary<string, object>)((object[])root["assets"])[0])["Media"] = "1");
                    BadManifest(project, bad, root => {
                        var link = (Dictionary<string, object>)((object[])root["assets"])[0];
                        ((Dictionary<string, object>)link["Source"])["Duration"] = 90000;
                    });
                    BadManifest(project, bad, root => {
                        var link = (Dictionary<string, object>)((object[])root["assets"])[0];
                        ((Dictionary<string, object>)link["Source"])["Path"] = "relative.mp4";
                    });
                    BadManifest(project, bad, root => FirstNativeClip(root)["media"] = 0);
                    BadManifest(project, bad, root => FirstNativeClip(root)["enabled"] = false);
                    BadManifest(project, bad, root => ((Dictionary<string, object>)((object[])root["assets"])[0])["Media"] = 0);
                    File.WriteAllText(bad, "{invalid"); Reject(() => { using (var ignored = TimelineEngine.Load(bad)) { } }, "malformed JSON");
                    File.WriteAllBytes(bad, new byte[] { 0xff }); Reject(() => { using (var ignored = TimelineEngine.Load(bad)) { } }, "invalid UTF8");
                    Assert(original.SequenceEqual(File.ReadAllBytes(project)), "bad loads never modify source project");
                    Near(engine.Duration, before, "bad loads never touch live engine");
                    File.Delete(media); File.Delete(music);
                    using (var offline = TimelineEngine.Load(project))
                    {
                        Assert(!File.Exists(offline.Clips[0].Source.Path), "offline media remains linked");
                        Assert(offline.Options.MusicPath == music, "offline music path retained");
                        offline.Save(project); Assert(File.Exists(project), "save offline project");
                        Reject(() => offline.Relink(firstMedia, AssetAt(replacement, 11)), "short relink");
                        Reject(() => offline.Relink(firstMedia, new Asset { Path = replacement, Duration = 12, Width = 640, Height = 360, IsImage = true }), "incompatible relink");
                        Reject(() => offline.Relink(0, AssetAt(replacement)), "unknown media relink");
                        Reject(() => offline.Relink(firstMedia, AssetAt(media)), "missing replacement");
                        ulong copy = offline.Duplicate(first); offline.Delete(first);
                        offline.Relink(firstMedia, AssetAt(replacement)); offline.Undo();
                        Assert(offline.Clips.Where(c => c.Media == firstMedia).All(c => c.Source.Path == replacement), "relink safety with undo and duplicate");
                        Assert(offline.Clips.Any(c => c.Id == copy), "duplicate after offline load");
                        offline.Save(project);
                    }
                    using (var relinked = TimelineEngine.Load(project)) Assert(relinked.Clips[0].Source.Path == replacement, "relink roundtrip");
                }
                var disposed = new TimelineEngine(); disposed.Dispose(); disposed.Dispose();
                bool disposalRejected = false; try { var unused = disposed.Clips; } catch (ObjectDisposedException) { disposalRejected = true; }
                Assert(disposalRejected, "disposed engine protected");
                Console.WriteLine("PASS: " + assertions + " assertions (real native core via vxcore P/Invoke).");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { Directory.Delete(directory, true); }
        }
    }
}
