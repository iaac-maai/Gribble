using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Breakpoint.Engine
{
    /// <summary>
    /// Link to the live viewer: a normal Blender window (blender/live.py) that mirrors
    /// what Grasshopper shows. Updates are sent on a background thread and only the
    /// newest one waits, so dragging Scrub or playing never builds a backlog and
    /// Rhino never waits for Blender.
    /// </summary>
    public static class LiveLink
    {
        public const int DefaultPort = 28780;
        public static readonly int Port = ReadPort();

        private static readonly object Lock = new object();
        private static JObject _scene;          // newest scene not yet sent
        private static int _frame = -1;         // newest frame not yet sent
        private static bool _busy, _starting;
        private static string _status = "";

        /// <summary>Called on the background thread after the viewer received something.</summary>
        public static event Action Changed;

        public static string Status
        {
            get { lock (Lock) return _status; }
        }

        private static int ReadPort()
        {
            int port;
            string text = Environment.GetEnvironmentVariable("BREAKPOINT_LIVE_PORT");
            return !string.IsNullOrEmpty(text) && int.TryParse(text, out port) && port > 1024 && port < 65536 ? port : DefaultPort;
        }

        public static void SendScene(JObject scene)
        {
            lock (Lock)
            {
                _scene = scene;
                Kick();
            }
        }

        public static void SendFrame(int index)
        {
            lock (Lock)
            {
                _frame = index;
                Kick();
            }
        }

        /// <summary>Call with Lock held.</summary>
        private static void Kick()
        {
            if (_busy)
                return;
            _busy = true;
            Task.Run(new Action(Work));
        }

        private static void Work()
        {
            while (true)
            {
                JObject scene;
                int frame;
                lock (Lock)
                {
                    scene = _scene;
                    frame = _frame;
                    _scene = null;
                    _frame = -1;
                    if (scene == null && frame < 0)
                    {
                        _busy = false;
                        return;
                    }
                }

                string status;
                string error = EnsureViewer();
                if (error != null)
                {
                    status = error;
                    lock (Lock)
                    {
                        // Keep the scene for the next try (the viewer may still be starting).
                        if (_scene == null)
                            _scene = scene;
                    }
                }
                else
                {
                    try
                    {
                        if (scene != null)
                        {
                            scene["type"] = "live_scene";
                            BlenderEngine.Request(scene, 60000, Port);
                        }
                        if (frame >= 0)
                            BlenderEngine.Request(new JObject { { "type", "live_frame" }, { "index", frame } }, 5000, Port);
                        status = "Live in Blender";
                    }
                    catch (Exception ex)
                    {
                        status = "Live Blender: lost the connection (" + ex.Message + "). Close that Blender window to restart it.";
                    }
                }
                bool changed;
                lock (Lock)
                {
                    changed = status != _status;
                    _status = status;
                }
                if (changed && Changed != null)
                    Changed();
                if (error != null)
                {
                    lock (Lock)
                        _busy = false;
                    return;
                }
            }
        }

        /// <summary>Opens the viewer window if it is not answering yet. Returns null when it is ready.</summary>
        private static string EnsureViewer()
        {
            if (BlenderEngine.Ping(Port))
                return null;
            lock (Lock)
            {
                if (_starting)
                    return "Opening the live Blender window...";
                _starting = true;
                _status = "Opening the live Blender window...";
            }
            try
            {
                string blender = BlenderEngine.FindBlender();
                if (blender == null)
                    return "Blender not found. Install Blender 4.2 or newer, or set BREAKPOINT_BLENDER.";
                string script = Path.Combine(Path.GetDirectoryName(BlenderEngine.EngineScript()), "live.py");
                if (!File.Exists(script))
                    return "Live viewer files are missing: " + script;
                ProcessStartInfo info = new ProcessStartInfo(blender, string.Format(
                    "--factory-startup --python \"{0}\" -- --port {1}", script, Port));
                info.UseShellExecute = false;
                Process process = Process.Start(info);
                Stopwatch clock = Stopwatch.StartNew();
                while (clock.Elapsed.TotalSeconds < 90)
                {
                    if (process.HasExited)
                        return "The live Blender window closed while starting.";
                    if (BlenderEngine.Ping(Port))
                        return null;
                    Thread.Sleep(300);
                }
                return "The live Blender window did not answer within 90 s.";
            }
            finally
            {
                lock (Lock)
                    _starting = false;
            }
        }
    }
}
