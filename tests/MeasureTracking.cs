using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Windows.Forms;
using CharacterTracker;

// Runs on a separate STA. The ACT assembly is used only for type resolution.
// No InitPlugin, settings files, live repository, HTTP, message loop or visible windows.
internal static class MeasureTracking
{
    [STAThread]
    static int Main(string[] args)
    {
        try {
            Assembly.LoadFrom(args[1]);
            var plugin = Assembly.LoadFrom(args[0]);
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) => e.Name == plugin.FullName ? plugin : null;
            Run(int.Parse(args[2]), bool.Parse(args[3]));
            return 0;
        } catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }

    public sealed class Actor
    {
        public uint ID, CurrentHP = 9000, MaxHP = 10000, OwnerID = 13, TargetID = 17;
        public int Type, Job = 23;
        public string Name { get; set; }
        public float PosX, PosY, PosZ, Heading;
    }

    public sealed class Repository
    {
        public object[] Data;
        public object[] GetCombatantList() { return Data; }
        public uint GetCurrentPlayerID() { return 1; }
        public uint GetCurrentTerritoryID() { return 777; }
    }

    public sealed class AlternateActor
    {
        public int ObjectKind { get { return 3; } }
        public long ObjectId { get { return 0xABCD1234; } }
        public string Name { get { return "Alternate"; } }
        public float PosX { get { throw new InvalidOperationException(); } }
        public double PositionX { get { return 4.125; } }
        public float Y = -123.25f, PositionZ = 7.5f, Rotation = .875f;
        public byte ClassJob = 4;
        public int CurrentHp = -1;
    }

    const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    static FieldInfo Field(object obj, string name) { return obj.GetType().GetField(name, Private); }
    static object Create(string name, params object[] args)
    {
        return Activator.CreateInstance(typeof(ActorSnapshot).Assembly.GetType("CharacterTracker." + name, true), args);
    }
    static T Bind<T>(object target, string name) where T : class
    {
        var method = target.GetType().GetMethod(name, Private | BindingFlags.Public);
        return Delegate.CreateDelegate(typeof(T), target, method) as T;
    }
    delegate IReadOnlyList<ActorSnapshot> Read(out uint player, out uint territory);
    static Read Reader(Repository repo)
    {
        object adapter = Create("FfxivAdapter");
        Field(adapter, "repository").SetValue(adapter, repo);
        Field(adapter, "getCombatants").SetValue(adapter, typeof(Repository).GetMethod("GetCombatantList"));
        Field(adapter, "getPlayerId").SetValue(adapter, typeof(Repository).GetMethod("GetCurrentPlayerID"));
        Field(adapter, "getTerritoryId").SetValue(adapter, typeof(Repository).GetMethod("GetCurrentTerritoryID"));
        return Bind<Read>(adapter, "ReadActors");
    }

    static void Check(bool ok, string what) { if (!ok) throw new InvalidOperationException(what); }
    static void Measure(string name, int iterations, Action<int> work)
    {
        for (int i = 0; i < 6; i++) work(i);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        using (var process = Process.GetCurrentProcess()) {
            var timer = new Stopwatch();
            var cpu = process.TotalProcessorTime;
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            timer.Start();
            for (int i = 0; i < iterations; i++) work(i);
            timer.Stop();
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            double cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            Console.WriteLine("{0,-20} n={1} us/op={2:F2} B/op={3:F1} cpu_ms_total={4:F1}",
                name, iterations, timer.Elapsed.TotalMilliseconds * 1000 / iterations, (double)allocated / iterations, cpuMs);
        }
    }

    static bool Dirty(Form form, Action action)
    {
        var flag = form.GetType().BaseType.GetField("visualDirty", Private);
        flag.SetValue(form, false);
        action();
        return (bool)flag.GetValue(form);
    }

    static object MapImage()
    {
        object data = Create("MapData");
        var image = new Bitmap(2048, 2048);
        using (var g = Graphics.FromImage(image)) {
            g.Clear(Color.BurlyWood);
            for (int i = 0; i < 2048; i += 13) g.DrawLine(Pens.DimGray, 0, i, i, 2047);
        }
        data.GetType().GetProperty("Image").SetValue(data, image);
        data.GetType().GetProperty("SizeFactor").SetValue(data, 100.0);
        return data;
    }

    static string Digest(Bitmap bitmap)
    {
        using (var stream = new MemoryStream())
        using (var sha = SHA256.Create()) {
            bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
            return BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-", "");
        }
    }

    static string Render(Form form)
    {
        using (var bitmap = new Bitmap(form.Width, form.Height))
        using (var g = Graphics.FromImage(bitmap))
        using (var e = new PaintEventArgs(g, form.ClientRectangle)) {
            g.Clear(Color.Black);
            Bind<Action<PaintEventArgs>>(form, "OnPaint")(e);
            return Digest(bitmap);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run(int count, bool verify)
    {
        Check(count >= 20 && count <= 5000, "Actor count outside fixture range");
        Console.WriteLine("Version={0}, actors={1}", typeof(ActorSnapshot).Assembly.GetName().Version, count);
        Localization.SetLanguage("ja");
        var repo = new Repository { Data = new object[count] };
        for (int i = 0; i < count; i++) repo.Data[i] = new Actor {
            ID = (uint)i + 1, Type = 1 + i % 5, Name = "Actor " + i,
            PosX = i * 317 % 1537 - 768.125f, PosY = i * 191 % 1297 - 648.25f, PosZ = i * .25f, Heading = i * .01f
        };
        Read read = Reader(repo);
        uint player, zone;
        var cold = Stopwatch.StartNew();
        var a = read(out player, out zone);
        cold.Stop();
        Console.WriteLine("First read ms={0:F2}", cold.Elapsed.TotalMilliseconds);
        Check(a.Count == count && player == 1 && zone == 777, "Repository read");
        var b = read(out player, out zone);
        var c = read(out player, out zone);
        for (int i = 1; i < count; i++) c[i].X += 0.03125f;
        var far = a.OrderBy(x => TrackingMath.HorizontalDistance(a[0], x)).Last();
        var offscreen = read(out player, out zone);
        offscreen[(int)far.Id - 1].Y += .01f;
        var settings = new TrackerSettings { Language = "ja", OverlayLocked = true };
        using (var list = (Form)Create("ActorListOverlayForm", settings))
        using (var map = (Form)Create("MapOverlayForm", settings))
        using (var arrow = (Form)Create("OverlayForm", settings))
        using (var canvas = new Bitmap(map.Width, map.Height))
        using (var graphics = Graphics.FromImage(canvas))
        using (var args = new PaintEventArgs(graphics, map.ClientRectangle)) {
            var rows = Bind<Action<IReadOnlyList<ActorSnapshot>,uint,uint,uint>>(list, "SetActors");
            var dots = Bind<Action<IReadOnlyList<ActorSnapshot>,uint,uint>>(map, "SetActors");
            var track = Bind<Action<ActorSnapshot,ActorSnapshot,bool,bool>>(arrow, "SetTracking");
            var paint = Bind<Action<PaintEventArgs>>(map, "OnPaint");
            var wheel = Bind<Action<MouseEventArgs>>(map, "OnMouseWheel");
            map.GetType().GetMethod("SetMap").Invoke(map, new object[] { MapImage(), null });
            rows(a, 1, 777, 2); dots(a, 1, 2);
            int redraws = 0;
            for (int i = 0; i < 100; i++)
                if (Dirty(list, () => rows(i % 2 == 0 ? offscreen : b, 1, 777, 2))) redraws++;
            Console.WriteLine("List dirty, only farthest moved: {0}/100", redraws);
            graphics.Clear(Color.Black); paint(args);
            Console.WriteLine("Map hash: " + Digest(canvas));
            wheel(new MouseEventArgs(MouseButtons.None, 0, 281, 252, 120));
            graphics.Clear(Color.Black); paint(args);
            Console.WriteLine("Zoom hash: " + Digest(canvas));
            wheel(new MouseEventArgs(MouseButtons.None, 0, 281, 252, -120));
            track(a[0], a[1], true, false);
            Console.WriteLine("Arrow hash: " + Render(arrow));
            Console.WriteLine("List hash: " + Render(list));
            if (verify) {
                Check(redraws == 0, "No repaint for offscreen-only change");
                Verify(repo, read, list, map, arrow, settings, a, b, rows, dots, track);
                return;
            }
            Measure("ReadActors", 180, i => { if (read(out player, out zone).Count != count) throw new Exception(); });
            Measure("List unchanged", 300, i => rows(i % 2 == 0 ? a : b, 1, 777, 2));
            Measure("List moving", 300, i => rows(i % 2 == 0 ? a : c, 1, 777, 2));
            settings.SearchText = "actor 1";
            Measure("Filtered moving", 300, i => rows(i % 2 == 0 ? a : c, 1, 777, 2));
            Measure("Map unchanged", 300, i => dots(i % 2 == 0 ? a : b, 1, 2));
            Measure("Map moving", 300, i => dots(i % 2 == 0 ? a : c, 1, 2));
            Measure("Map paint", 40, i => paint(args));
            Measure("Track moving", 20000, i => track(a[0], i % 2 == 0 ? a[1] : c[1], true, false));
        }
    }

    static void Verify(Repository repo, Read read, Form list, Form map, Form arrow, TrackerSettings settings,
        IReadOnlyList<ActorSnapshot> a, IReadOnlyList<ActorSnapshot> b,
        Action<IReadOnlyList<ActorSnapshot>,uint,uint,uint> rows, Action<IReadOnlyList<ActorSnapshot>,uint,uint> dots,
        Action<ActorSnapshot,ActorSnapshot,bool,bool> track)
    {
        Check(!Dirty(list, () => rows(b, 1, 777, 2)), "Static list");
        Check(!Dirty(map, () => dots(b, 1, 2)), "Static map");
        Check(!Dirty(arrow, () => track(b[0], b[1], true, false)), "Static arrow");
        Check(a[0].IsPlayer && !a[1].IsPlayer && a[1].CurrentHp == 9000 && a[1].MaxHp == 10000 &&
            a[1].TargetId == 17 && a[1].OwnerId == 13 && a[1].Job == 23, "Combatant fields");
        uint player, zone;
        var raw = (Actor)repo.Data[1];
        raw.PosZ += 5;
        var height = read(out player, out zone);
        Check(height[1].Z == a[1].Z + 5 && Dirty(arrow, () => track(height[0], height[1], true, false)), "Z only");
        Check(!Dirty(map, () => dots(height, 1, 2)), "Height does not move dots");
        raw.PosX += .0001f;
        var moved = read(out player, out zone);
        Check(moved[1].X == raw.PosX && moved[1].X != height[1].X && Dirty(map, () => dots(moved, 1, 2)), "Subpixel XY");
        ((Actor)repo.Data[0]).Heading += .25f;
        var turned = read(out player, out zone);
        track(moved[0], moved[1], true, false);
        Check(Dirty(arrow, () => track(turned[0], turned[1], true, false)), "Heading only");
        repo.Data = new object[] { raw, null, new AlternateActor() };
        var pair = read(out player, out zone);
        var alt = pair[1];
        Check(pair.Count == 2 && alt.Id == 0xABCD1234 && alt.Name == "Alternate" && alt.Type == 3 &&
            alt.X == 4.125f && alt.Y == -123.25f && alt.Z == 7.5f && alt.Heading == .875f &&
            alt.Job == 4 && alt.CurrentHp == 0 && alt.MaxHp == 0, "Aliases, mixed types, throwing getter, invalid numeric");
        foreach (string code in new[] { "en", "ko", "zh-CN", "ja" }) {
            Localization.SetLanguage(code);
            Check(read(out player, out zone)[1].Kind == TrackingMath.KindName(3), "Localized kind");
        }
        Check(Dirty(list, () => rows(pair, 1, 777, 2)), "Disappeared rows");
        uint hit = 0;
        list.GetType().GetEvent("TrackRequested").AddEventHandler(list, new Action<uint>(id => hit = id));
        var clickRow = Bind<Action<MouseEventArgs>>(list, "OnMouseDoubleClick");
        Action<int,uint> expectRow = (index, id) => {
            hit = 0;
            clickRow(new MouseEventArgs(MouseButtons.Left, 2, 60, 58 + index * 40, 0));
            Check(hit == id, "Row hit " + index + " expected " + id + " got " + hit);
        };
        expectRow(0, raw.ID);
        settings.SearchText = " bcD12 ";
        rows(pair, 1, 777, 2);
        expectRow(0, alt.Id); expectRow(1, 0);
        settings.SearchText = "aLTernatE";
        rows(pair, 1, 777, 2); expectRow(0, alt.Id);
        settings.SearchText = "";
        var left = new ActorSnapshot { Id = 100, Type = 2, X = -2, Name = "Left" };
        var right = new ActorSnapshot { Id = 101, Type = 2, X = 2, Name = "Right" };
        var center = new ActorSnapshot { Id = 1, Type = 1, Name = "Self" };
        var tie = new[] { right, left, center };
        settings.ShowPlayers = false;
        rows(tie, 1, 777, 2); expectRow(0, right.Id); expectRow(1, left.Id);
        var shifted = new[] { right, left, new ActorSnapshot { Id = 1, Type = 1, X = -1, Name = "Self" } };
        Check(Dirty(list, () => rows(shifted, 1, 777, 2)), "Filtered player's movement");
        expectRow(0, left.Id);
        settings.PutCalibration(new MapCalibration { TerritoryId = 777, XFactor = .02, YFactor = .02, XOffset = 21, YOffset = 21 });
        Check(Dirty(list, () => rows(shifted, 1, 777, 2)), "Calibration");
        settings.ShowPlayers = true;
        rows(a, 1, 777, 2);
        var scroll = Bind<Action<MouseEventArgs>>(list, "OnMouseWheel");
        for (int i = 0; i < a.Count; i += 3) scroll(new MouseEventArgs(MouseButtons.None, 0, 0, 0, -120));
        Check((int)Field(list, "scrollOffset").GetValue(list) > 0, "Scrollable fixture");
        list.Height = 1000;
        rows(a, 1, 777, 2);
        int capacity = (int)list.GetType().GetProperty("VisibleRows", Private).GetValue(list);
        Check((int)Field(list, "scrollOffset").GetValue(list) == Math.Max(0, a.Count - capacity), "Resize clamps scroll");
        rows(tie, 1, 777, 2); expectRow(0, 1);
        rows(new ActorSnapshot[0], 1, 777, 2); expectRow(0, 0);

        var mapClick = Bind<Action<MouseEventArgs>>(map, "OnMouseClick");
        var selected = Field(map, "selectedId");
        dots(new[] { center }, 1, 0);
        mapClick(new MouseEventArgs(MouseButtons.Left, 1, 270, 308, 0));
        Check((uint)selected.GetValue(map) == 1, "Selected dot");
        var renamed = new[] { new ActorSnapshot { Id = 1, Type = 1, Name = "Renamed" } };
        Check(Dirty(map, () => dots(renamed, 1, 0)), "Selected name changes");
        Check(Dirty(map, () => dots(new ActorSnapshot[0], 1, 0)) && (uint)selected.GetValue(map) == 0, "Removed selection");
        dots(tie, 1, 0);
        settings.ShowPlayers = false;
        Check(Dirty(map, () => dots(tie, 1, 0)) && !Dirty(map, () => dots(shifted, 1, 0)), "Hidden dots");
        settings.ShowPlayers = true;
        dots(tie, 1, 0);
        string original = Render(map);
        Check(original == Render(map), "Repeated map render");
        var size = map.Size;
        map.Size = new Size(316, 344);
        Render(map);
        map.Size = size;
        Check(original == Render(map), "Resize restores map");
        map.GetType().GetMethod("SetMap").Invoke(map, new object[] { null, "Waiting" });
        Check(!Dirty(map, () => dots(a, 1, 2)), "No actor-driven redraw while waiting");
        Check(Field(map, "backdrop").GetValue(map) == null, "Backdrop released");
        map.GetType().GetMethod("SetMap").Invoke(map, new object[] { MapImage(), null });
        Render(map);
        Check(Field(map, "backdrop").GetValue(map) != null, "Backdrop rebuilt");
        map.Dispose();
        Check(Field(map, "backdrop").GetValue(map) == null, "Backdrop released on shutdown");
        using (var control = (Control)Create("PluginControl", settings)) {
            var plugin = Create("PositionTrackerPlugin");
            Field(plugin, "control").SetValue(plugin, control);
            Field(plugin, "overlay").SetValue(plugin, arrow);
            Field(plugin, "playerId").SetValue(plugin, 1u);
            Field(plugin, "trackedId").SetValue(plugin, 2u);
            var update = Bind<Action>(plugin, "UpdateArrow");
            Field(plugin, "actors").SetValue(plugin, new[] { center });
            update();
            Check((bool)Field(arrow, "lost").GetValue(arrow), "Lost target");
            Field(plugin, "actors").SetValue(plugin, a);
            update();
            Check(!(bool)Field(arrow, "lost").GetValue(arrow) && Field(arrow, "target").GetValue(arrow) == a[1], "Reacquired target");
        }
        Console.WriteLine("Tracking checks passed.");
    }
}
