#if DRIVEIT_DEBUG
// ============================================================================
//  StateProbe - lightweight, build-flag gated in-game state dumper.
//
//  When DriveIt is compiled with the DRIVEIT_DEBUG symbol this MonoBehaviour
//  watches <GameDir>/DriveItDebug/scripts for C# "dump scripts". Each script is
//  a class deriving from DumpScriptBase. The probe periodically (re)compiles the
//  folder using the game's own PluginManager.CompileSourceInFolder, loads the
//  resulting assembly, instantiates every dump script it finds and runs it:
//
//      OnLoad(ctx)  - once, right after the script is (re)loaded
//      OnTick(ctx)  - every TICK_INTERVAL seconds
//
//  Anything the script writes through ctx lands in <GameDir>/DriveItDebug/out so
//  it can be read from outside the game. Compile / load / runtime problems are
//  recorded in out/_status.txt.
//
//  Enable the symbol by building with -p:EnableDebugHelper=true (any config) or
//  with a plain Debug build; see DriveIt.csproj.
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using ColossalFramework.Plugins;
using UnityEngine;

namespace DriveIt.Utils
{
    /// <summary>
    /// Output sink handed to dump scripts. Write / WriteLine accumulate into a
    /// buffer that StateProbe persists to the script's output file after the call.
    /// </summary>
    public sealed class DumpContext
    {
        private readonly StringBuilder m_buffer = new StringBuilder(4096);

        /// <summary>Name of the script class that owns this context.</summary>
        public string ScriptName { get; internal set; }

        /// <summary>Root of the probe folder (contains scripts/ and out/).</summary>
        public string BasePath { get; internal set; }

        /// <summary>File this context's buffer will be written to.</summary>
        public string OutputPath { get; internal set; }

        public void Write(string text)
        {
            if (text != null) m_buffer.Append(text);
        }

        public void WriteLine(string line)
        {
            m_buffer.Append(line).Append('\n');
        }

        public void WriteLine()
        {
            m_buffer.Append('\n');
        }

        internal void Clear()
        {
            m_buffer.Length = 0;
        }

        internal string GetText()
        {
            return m_buffer.ToString();
        }
    }

    /// <summary>
    /// Contract implemented by dump scripts. Prefer deriving from DumpScriptBase
    /// and overriding only the hooks you need.
    /// </summary>
    public interface IDumpScript
    {
        void OnLoad(DumpContext ctx);
        void OnTick(DumpContext ctx);
    }

    /// <summary>
    /// Convenience base class with no-op hooks so a script only implements what
    /// it actually uses.
    /// </summary>
    public abstract class DumpScriptBase : IDumpScript
    {
        public virtual void OnLoad(DumpContext ctx) { }
        public virtual void OnTick(DumpContext ctx) { }
    }

    /// <summary>
    /// Watches the scripts folder, (re)compiles dump scripts on change and runs
    /// them, persisting their output next to the game so it can be inspected from
    /// outside. Entirely compiled out unless DRIVEIT_DEBUG is defined.
    /// </summary>
    public sealed class StateProbe : MonoBehaviour
    {
        private const float SCAN_INTERVAL = 1.0f;
        private const float TICK_INTERVAL = 1.0f;
        private const string FOLDER_NAME = "DriveItDebug";
        private const string STATUS_FILE = "_status.txt";
        private const float FLUSH_INTERVAL = 0.5f;
        private const long MAX_CONSOLE_LOG_BYTES = 16L * 1024L * 1024L;

        private sealed class LoadedScript
        {
            public string TypeName;
            public IDumpScript Instance;
            public string LoadOutputPath;
            public string TickOutputPath;
        }

        private readonly Dictionary<string, LoadedScript> m_scripts = new Dictionary<string, LoadedScript>();

        private string m_basePath;
        private string m_scriptDir;
        private string m_outDir;
        private string m_buildDir;
        private string m_lastSignature;
        private float m_scanTimer;
        private float m_tickTimer;
        private int m_generation;

        private string m_consolePath;
        private float m_flushTimer;
        private string m_driveItAssemblyPath;
        private readonly object m_logQueueLock = new object();
        private readonly Queue<string> m_logQueue = new Queue<string>();

        private void Start()
        {
            try
            {
                m_basePath = Path.GetFullPath(Path.Combine(Path.Combine(Application.dataPath, ".."), FOLDER_NAME));
                m_scriptDir = Path.Combine(m_basePath, "scripts");
                m_outDir = Path.Combine(m_basePath, "out");
                m_buildDir = Path.Combine(m_basePath, "build");

                Directory.CreateDirectory(m_scriptDir);
                Directory.CreateDirectory(m_outDir);
                if (Directory.Exists(m_buildDir)) Directory.Delete(m_buildDir, true);
                Directory.CreateDirectory(m_buildDir);

                m_consolePath = Path.Combine(m_basePath, "console_log.txt");
                Application.logMessageReceivedThreaded += OnLogMessage;

                Log("StateProbe active.");
                Log("Scripts : " + m_scriptDir);
                Log("Output  : " + m_outDir);
                Log("Console : " + m_consolePath);
                WriteConsoleBanner();

                SeedExampleScript();
            }
            catch (Exception ex)
            {
                Log("Start failed: " + ex);
            }
        }

        private void Update()
        {
            m_scanTimer += Time.unscaledDeltaTime;
            if (m_scanTimer >= SCAN_INTERVAL)
            {
                m_scanTimer = 0f;
                try
                {
                    ScanScripts();
                }
                catch (Exception ex)
                {
                    Log("Scan failed: " + ex.Message);
                }
            }

            m_tickTimer += Time.unscaledDeltaTime;
            if (m_tickTimer >= TICK_INTERVAL)
            {
                m_tickTimer = 0f;
                TickScripts();
            }

            m_flushTimer += Time.unscaledDeltaTime;
            if (m_flushTimer >= FLUSH_INTERVAL)
            {
                m_flushTimer = 0f;
                FlushConsoleLog();
            }
        }

        // ---- scanning / compiling ------------------------------------------

        private void ScanScripts()
        {
            if (!Directory.Exists(m_scriptDir)) Directory.CreateDirectory(m_scriptDir);

            string[] files = Directory.GetFiles(m_scriptDir, "*.cs");
            Array.Sort(files);

            StringBuilder sig = new StringBuilder();
            foreach (string f in files)
            {
                sig.Append(Path.GetFileName(f))
                   .Append('=')
                   .Append(new FileInfo(f).LastWriteTimeUtc.Ticks)
                   .Append(';');
            }

            string signature = sig.ToString();
            if (signature == m_lastSignature) return;   // nothing changed
            m_lastSignature = signature;

            CompileAndLoad(files);
        }

        private void CompileAndLoad(string[] sourceFiles)
        {
            int gen = ++m_generation;
            string srcDir = Path.Combine(m_buildDir, "src" + gen);
            string outDir = Path.Combine(m_buildDir, "out" + gen);
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(outDir);

            foreach (string f in sourceFiles)
            {
                try
                {
                    File.Copy(f, Path.Combine(srcDir, Path.GetFileName(f)), true);
                }
                catch (Exception ex)
                {
                    Log("Copy failed (" + Path.GetFileName(f) + "): " + ex.Message);
                }
            }

            Log("Compiling generation " + gen + " (" + sourceFiles.Length + " file(s)) ...");

            try
            {
                PluginManager.CompileSourceInFolder(srcDir, outDir, BuildReferences());
            }
            catch (Exception ex)
            {
                Log("CompileSourceInFolder threw: " + ex.Message);
                return;
            }

            string[] dlls = Directory.GetFiles(outDir, "*.dll");
            if (dlls.Length == 0)
            {
                Log("Generation " + gen + " produced no DLL - a script likely failed to compile (see Unity console / OutputLog).");
                return;
            }

            // newest dll wins (defensive: don't assume the file name)
            Array.Sort(dlls, delegate (string a, string b)
            {
                return new FileInfo(b).LastWriteTimeUtc.CompareTo(new FileInfo(a).LastWriteTimeUtc);
            });
            string dllPath = dlls[0];

            Assembly asm;
            try
            {
                asm = Assembly.LoadFile(dllPath);
            }
            catch (Exception ex)
            {
                Log("Assembly.LoadFile failed: " + ex.Message);
                return;
            }

            Type[] types;
            try
            {
                types = asm.GetTypes();
            }
            catch (ReflectionTypeLoadException rtle)
            {
                types = rtle.Types;   // may contain nulls
            }
            catch (Exception ex)
            {
                Log("asm.GetTypes failed: " + ex.Message);
                return;
            }

            Dictionary<string, LoadedScript> fresh = new Dictionary<string, LoadedScript>();
            foreach (Type t in types)
            {
                if (t == null || t.IsAbstract || !typeof(IDumpScript).IsAssignableFrom(t)) continue;

                IDumpScript instance;
                try
                {
                    instance = Activator.CreateInstance(t) as IDumpScript;
                }
                catch (Exception ex)
                {
                    Log("Instantiating " + t.Name + " failed: " + ex.Message);
                    continue;
                }
                if (instance == null)
                {
                    Log("Type " + t.Name + " implements IDumpScript but has no usable public parameterless ctor.");
                    continue;
                }

                LoadedScript ls = new LoadedScript();
                ls.TypeName = t.Name;
                ls.Instance = instance;
                ls.LoadOutputPath = Path.Combine(m_outDir, t.Name + ".load.txt");
                ls.TickOutputPath = Path.Combine(m_outDir, t.Name + ".txt");
                fresh[t.Name] = ls;

                DumpContext ctx = NewContext(ls, true);
                try
                {
                    instance.OnLoad(ctx);
                    File.WriteAllText(ls.LoadOutputPath, ctx.GetText());
                    Log("Loaded script " + t.Name + " (OnLoad ok).");
                }
                catch (Exception ex)
                {
                    Log("Script " + t.Name + " OnLoad threw: " + ex.Message);
                    try { File.WriteAllText(ls.LoadOutputPath, ctx.GetText()); } catch { }
                }
            }

            m_scripts.Clear();
            foreach (KeyValuePair<string, LoadedScript> kv in fresh)
            {
                m_scripts[kv.Key] = kv.Value;
            }

            if (fresh.Count == 0)
            {
                Log("Generation " + gen + " loaded but no IDumpScript implementations were found.");
            }
        }

        private DumpContext NewContext(LoadedScript ls, bool isLoad)
        {
            DumpContext ctx = new DumpContext();
            ctx.ScriptName = ls.TypeName;
            ctx.BasePath = m_basePath;
            ctx.OutputPath = isLoad ? ls.LoadOutputPath : ls.TickOutputPath;
            ctx.WriteLine("// " + ls.TypeName + (isLoad ? " OnLoad" : " OnTick")
                + "  @  " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss") + " UTC");
            return ctx;
        }

        private string[] BuildReferences()
        {
            List<string> refs = new List<string>();

            // every game assembly (minus mscorlib, which the compiler supplies, and
            // minus DriveIt.dll, which is resolved separately below)
            string managed = Path.Combine(Application.dataPath, "Managed");
            if (Directory.Exists(managed))
            {
                string[] dlls = Directory.GetFiles(managed, "*.dll");
                Array.Sort(dlls);
                foreach (string dll in dlls)
                {
                    string name = Path.GetFileName(dll);
                    if (name.Equals("mscorlib.dll", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.Equals("DriveIt.dll", StringComparison.OrdinalIgnoreCase)) continue;
                    refs.Add(dll);
                }
            }

            // DriveIt itself, so scripts can see IDumpScript / DumpScriptBase. The game
            // loads mods in-memory (Assembly.Location is empty), so fall back to locating
            // a DriveIt.dll on disk that matches the loaded build.
            string self = ResolveDriveItAssemblyPath();
            if (!string.IsNullOrEmpty(self) && File.Exists(self))
            {
                refs.Add(self);
            }
            else
            {
                Log("WARNING: could not resolve DriveIt.dll path; scripts may fail to resolve IDumpScript.");
            }

            return refs.ToArray();
        }

        /// <summary>
        /// Resolves a DriveIt.dll file path to hand to the runtime compiler. The game
        /// loads mods in-memory so Assembly.Location is empty; in that case search the
        /// usual mod folders for a DriveIt.dll whose module id matches the loaded build.
        /// </summary>
        private string ResolveDriveItAssemblyPath()
        {
            if (!string.IsNullOrEmpty(m_driveItAssemblyPath) && File.Exists(m_driveItAssemblyPath))
            {
                return m_driveItAssemblyPath;
            }

            // 1. direct location (assembly loaded from disk)
            string loc = Assembly.GetExecutingAssembly().Location;
            if (!string.IsNullOrEmpty(loc) && File.Exists(loc))
            {
                m_driveItAssemblyPath = loc;
                return loc;
            }

            // 2. in-memory load: locate a DriveIt.dll on disk matching the loaded build
            Guid selfMvid = Guid.Empty;
            try { selfMvid = Assembly.GetExecutingAssembly().ManifestModule.ModuleVersionId; } catch { }

            List<string> candidates = new List<string>();
            string gameRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            CollectDriveItDlls(Path.Combine(gameRoot, "Files"), candidates);
            CollectDriveItDlls(Path.Combine(gameRoot, "Addons"), candidates);
            string colossal = Path.Combine(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Colossal Order"),
                "Cities_Skylines");
            CollectDriveItDlls(colossal, candidates);

            // prefer an exact module-id match (the very build that is loaded)
            foreach (string c in candidates)
            {
                try
                {
                    if (Assembly.ReflectionOnlyLoadFrom(c).ManifestModule.ModuleVersionId == selfMvid)
                    {
                        m_driveItAssemblyPath = c;
                        return c;
                    }
                }
                catch { }
            }

            // fallback: newest candidate
            string best = null;
            DateTime bestTime = DateTime.MinValue;
            foreach (string c in candidates)
            {
                try
                {
                    DateTime t = File.GetLastWriteTimeUtc(c);
                    if (t > bestTime) { bestTime = t; best = c; }
                }
                catch { }
            }

            // last resort: scan the whole game root
            if (best == null)
            {
                CollectDriveItDlls(gameRoot, candidates);
                foreach (string c in candidates)
                {
                    try
                    {
                        DateTime t = File.GetLastWriteTimeUtc(c);
                        if (t > bestTime) { bestTime = t; best = c; }
                    }
                    catch { }
                }
            }

            m_driveItAssemblyPath = best;
            return best;
        }

        private static void CollectDriveItDlls(string root, List<string> into)
        {
            try
            {
                if (Directory.Exists(root))
                {
                    foreach (string f in Directory.GetFiles(root, "DriveIt.dll", SearchOption.AllDirectories))
                    {
                        if (!into.Contains(f)) into.Add(f);
                    }
                }
            }
            catch { }
        }

        // ---- ticking --------------------------------------------------------

        private void TickScripts()
        {
            foreach (KeyValuePair<string, LoadedScript> kv in m_scripts)
            {
                LoadedScript ls = kv.Value;
                DumpContext ctx = NewContext(ls, false);
                try
                {
                    ls.Instance.OnTick(ctx);
                }
                catch (Exception ex)
                {
                    ctx.WriteLine("// EXCEPTION: " + ex.Message);
                    Log("Script " + ls.TypeName + " OnTick threw: " + ex.Message);
                }
                try
                {
                    File.WriteAllText(ls.TickOutputPath, ctx.GetText());
                }
                catch (Exception ex)
                {
                    Log("Output write failed (" + ls.TickOutputPath + "): " + ex.Message);
                }
            }
        }

        // ---- console log capture -------------------------------------------

        private void OnDestroy()
        {
            Application.logMessageReceivedThreaded -= OnLogMessage;
            FlushConsoleLog();
        }

        private void OnApplicationQuit()
        {
            Application.logMessageReceivedThreaded -= OnLogMessage;
            FlushConsoleLog();
        }

        private void OnLogMessage(string condition, string stackTrace, LogType type)
        {
            // May run on any thread; only enqueue here, write on the main thread.
            lock (m_logQueueLock)
            {
                m_logQueue.Enqueue(FormatLogEntry(type, condition, stackTrace));
            }
        }

        private static string FormatLogEntry(LogType type, string condition, string stackTrace)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append('[').Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append("] [").Append(type).Append("] ").Append(condition).Append('\n');
            if (!string.IsNullOrEmpty(stackTrace))
            {
                sb.Append(stackTrace).Append('\n');
            }
            return sb.ToString();
        }

        private void WriteConsoleBanner()
        {
            AppendToConsoleLog("==== StateProbe console capture started "
                + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ====\n");
        }

        private void FlushConsoleLog()
        {
            List<string> batch = null;
            lock (m_logQueueLock)
            {
                if (m_logQueue.Count > 0)
                {
                    batch = new List<string>(m_logQueue.Count);
                    while (m_logQueue.Count > 0)
                    {
                        batch.Add(m_logQueue.Dequeue());
                    }
                }
            }
            if (batch == null) return;

            StringBuilder sb = new StringBuilder();
            foreach (string entry in batch)
            {
                sb.Append(entry);
            }
            AppendToConsoleLog(sb.ToString());
        }

        private void AppendToConsoleLog(string text)
        {
            if (string.IsNullOrEmpty(text) || m_consolePath == null) return;
            try
            {
                RotateConsoleLogIfNeeded();
                using (FileStream fs = new FileStream(m_consolePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                using (StreamWriter w = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    w.Write(text);
                }
            }
            catch (Exception ex)
            {
                Log("Console log write failed: " + ex.Message);
            }
        }

        private void RotateConsoleLogIfNeeded()
        {
            try
            {
                if (File.Exists(m_consolePath) && new FileInfo(m_consolePath).Length >= MAX_CONSOLE_LOG_BYTES)
                {
                    string oldPath = m_consolePath + ".old";
                    if (File.Exists(oldPath)) File.Delete(oldPath);
                    File.Move(m_consolePath, oldPath);
                }
            }
            catch
            {
                // best effort; keep writing to the current file if rotation fails
            }
        }

        // ---- helpers --------------------------------------------------------

        private void SeedExampleScript()
        {
            try
            {
                if (Directory.GetFiles(m_scriptDir, "*.cs").Length > 0) return;
                File.WriteAllText(Path.Combine(m_scriptDir, "ExampleProbe.cs"), EXAMPLE_SCRIPT);
                Log("Seeded example script ExampleProbe.cs");
            }
            catch (Exception ex)
            {
                Log("Seed failed: " + ex.Message);
            }
        }

        private void Log(string message)
        {
            try
            {
                if (m_outDir != null)
                {
                    Directory.CreateDirectory(m_outDir);
                    File.AppendAllText(Path.Combine(m_outDir, STATUS_FILE),
                        DateTime.UtcNow.ToString("HH:mm:ss.fff") + "  " + message + "\n");
                }
            }
            catch
            {
                // logging must never break the probe
            }
            try
            {
                UnityEngine.Debug.Log("[StateProbe] " + message);
            }
            catch
            {
            }
        }

        private const string EXAMPLE_SCRIPT =
@"using DriveIt.Utils;
using UnityEngine;

// Dump scripts live in <GameDir>/DriveItDebug/scripts.
// Derive from DumpScriptBase, override OnLoad (runs once on load) and/or
// OnTick (runs every second). This class writes to
// DriveItDebug/out/ExampleProbe.txt   (OnLoad -> ExampleProbe.load.txt).
// Use ctx.WriteLine for the main output; if you write extra files, give them a
// different path under ctx.BasePath (do not reuse ctx.OutputPath).
public class ExampleProbe : DumpScriptBase
{
    public override void OnTick(DumpContext ctx)
    {
        ctx.WriteLine(""frame: "" + Time.frameCount);
        ctx.WriteLine(""time: "" + Time.time.ToString(""F2""));

        Camera cam = Camera.main;
        if (cam != null)
        {
            Vector3 p = cam.transform.position;
            ctx.WriteLine(""camera: "" + p.x.ToString(""F1"") + "", "" + p.y.ToString(""F1"") + "", "" + p.z.ToString(""F1""));
        }

        // Query live game state here, for example:
        //   NetManager.instance.m_segments.m_buffer[i]
        //   NetManager.instance.m_nodes.m_buffer[i]
        //   TerrainManager.instance.SampleFinalHeight(x, z)
        //   Singleton<VehicleManager>.instance.m_vehicles.m_buffer[i]
    }
}";
    }
}
#endif