using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Gribble.Engine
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
        // Per component (by id): the newest scene and frame not yet sent, and buildings to remove.
        // Several Gribble Building components each keep their own building in the window.
        private static readonly Dictionary<string, JObject> _scenes = new Dictionary<string, JObject>();
        private static readonly Dictionary<string, double> _frames = new Dictionary<string, double>();
        private static readonly Dictionary<string, bool> _plays = new Dictionary<string, bool>();
        private static readonly HashSet<string> _removed = new HashSet<string>();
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
            string text = Environment.GetEnvironmentVariable("GRIBBLE_LIVE_PORT");
            return !string.IsNullOrEmpty(text) && int.TryParse(text, out port) && port > 1024 && port < 65536 ? port : DefaultPort;
        }

        public static void SendScene(string id, JObject scene)
        {
            lock (Lock)
            {
                _removed.Remove(id);
                _scenes[id] = scene;
                Kick();
            }
        }

        /// <summary>Show this building at a time of its collapse, in seconds (Scrub).</summary>
        public static void SendFrame(string id, double time)
        {
            lock (Lock)
            {
                _frames[id] = time;
                Kick();
            }
        }

        /// <summary>Play on or off: while on, Blender plays the collapse itself, in real time.</summary>
        public static void SendPlay(string id, bool play)
        {
            lock (Lock)
            {
                _plays[id] = play;
                Kick();
            }
        }

        /// <summary>The component was deleted, or its Live Blender switched off: take its building away.</summary>
        public static void Remove(string id)
        {
            lock (Lock)
            {
                _scenes.Remove(id);
                _frames.Remove(id);
                _plays.Remove(id);
                _removed.Add(id);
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
                Dictionary<string, JObject> scenes;
                Dictionary<string, double> frames;
                Dictionary<string, bool> plays;
                List<string> removed;
                lock (Lock)
                {
                    scenes = new Dictionary<string, JObject>(_scenes);
                    frames = new Dictionary<string, double>(_frames);
                    plays = new Dictionary<string, bool>(_plays);
                    removed = new List<string>(_removed);
                    _scenes.Clear();
                    _frames.Clear();
                    _plays.Clear();
                    _removed.Clear();
                    if (scenes.Count == 0 && frames.Count == 0 && plays.Count == 0 && removed.Count == 0)
                    {
                        _busy = false;
                        return;
                    }
                }
                // Only removals and no window open: nothing to take away, and no reason to open one.
                if (scenes.Count == 0 && frames.Count == 0 && plays.Count == 0 && !BlenderEngine.Ping(Port))
                    continue;

                string status;
                string error = EnsureViewer();
                if (error != null)
                {
                    status = error;
                    lock (Lock)
                    {
                        // Keep the scenes for the next try (the viewer may still be starting).
                        foreach (KeyValuePair<string, JObject> s in scenes)
                            if (!_scenes.ContainsKey(s.Key) && !_removed.Contains(s.Key))
                                _scenes[s.Key] = s.Value;
                        foreach (KeyValuePair<string, bool> p in plays)
                            if (!_plays.ContainsKey(p.Key) && !_removed.Contains(p.Key))
                                _plays[p.Key] = p.Value;
                    }
                }
                else
                {
                    try
                    {
                        foreach (string id in removed)
                            BlenderEngine.Request(new JObject { { "type", "live_remove" }, { "id", id } }, 5000, Port);
                        foreach (KeyValuePair<string, JObject> s in scenes)
                        {
                            s.Value["type"] = "live_scene";
                            s.Value["id"] = s.Key;
                            BlenderEngine.Request(s.Value, 60000, Port);
                        }
                        foreach (KeyValuePair<string, double> f in frames)
                            BlenderEngine.Request(new JObject { { "type", "live_frame" }, { "id", f.Key }, { "time", f.Value } }, 5000, Port);
                        foreach (KeyValuePair<string, bool> p in plays)
                            BlenderEngine.Request(new JObject { { "type", "live_play" }, { "id", p.Key }, { "play", p.Value } }, 5000, Port);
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
                    return "Blender not found. Install Blender 4.2 or newer, or set GRIBBLE_BLENDER.";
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
