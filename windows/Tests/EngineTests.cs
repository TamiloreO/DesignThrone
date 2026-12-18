using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace DesignThrone
{
    // Build: mcs -langversion:7.2 -sdk:4.8 -r:System.Web.Extensions
    //   -out:/tmp/dt-engine-tests/EngineTests.exe windows/App/Models.cs
    //   windows/App/TimelineEngine.cs windows/Tests/EngineTests.cs
    // Run: LD_LIBRARY_PATH=/tmp/dt-engine-tests mono /tmp/dt-engine-tests/EngineTests.exe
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
