using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Breakpoint.Engine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Rhino.Geometry;

namespace Breakpoint.Collapse
{
    /// <summary>
    /// Runs collapse simulations in Blender on a background thread, so Rhino never
    /// freezes, and remembers the last result. While one runs, only the newest
    /// request is kept: dragging a slider never builds a backlog. When a
    /// simulation finishes, `finished` is called (on the background thread).
    /// </summary>
    public class SimulationCache
    {
        public enum State
        {
            Ready,
            Running,
            Failed
        }

        private readonly object _lock = new object();
        private readonly Action _finished;
        private string _key;                        // message that produced _frames
        private List<Transform[]> _frames;
        private List<double> _times;
        private bool _simulating;
        private JObject _queuedMessage;
        private string _queuedKey;
        private string _errorKey, _error;

        public SimulationCache(Action finished)
        {
            _finished = finished;
        }

        /// <summary>The finished simulation of this message, or starts it.</summary>
        public State Get(JObject message, out List<Transform[]> frames, out List<double> times, out string error)
        {
            string key = Hash(message.ToString(Formatting.None));
            frames = null;
            times = null;
            error = null;
            lock (_lock)
            {
                if (key == _key && _frames != null)
                {
                    frames = _frames;
                    times = _times;
                    return State.Ready;
                }
                if (key == _errorKey)
                {
                    error = _error;
                    return State.Failed;
                }
                Request(message, key);
                return State.Running;
            }
        }

        /// <summary>Call with _lock held.</summary>
        private void Request(JObject message, string key)
        {
            if (_simulating)
            {
                _queuedMessage = message;
                _queuedKey = key;
                return;
            }
            _simulating = true;
            Task.Run(() => Simulate(message, key));
        }

        private void Simulate(JObject message, string key)
        {
            List<Transform[]> frames = null;
            List<double> times = null;
            string error = BlenderEngine.EnsureRunning();
            if (error == null)
            {
                try
                {
                    JObject reply = BlenderEngine.Request(message, 15 * 60 * 1000);
                    if (!reply.Value<bool>("ok"))
                        error = "Blender: " + reply.Value<string>("error");
                    else
                        ParseFrames(reply, out frames, out times);
                }
                catch (Exception ex)
                {
                    error = "Lost the connection to Blender (" + ex.Message + "). Details: " + BlenderEngine.LogPath;
                }
            }

            lock (_lock)
            {
                if (error == null)
                {
                    _frames = frames;
                    _times = times;
                    _key = key;
                }
                else
                {
                    _error = error;
                    _errorKey = key;
                }
                _simulating = false;
                if (_queuedMessage != null)
                {
                    JObject next = _queuedMessage;
                    string nextKey = _queuedKey;
                    _queuedMessage = null;
                    _queuedKey = null;
                    if (nextKey != _key && nextKey != _errorKey)
                        Request(next, nextKey);
                }
            }
            if (_finished != null)
                _finished();
        }

        private static void ParseFrames(JObject reply, out List<Transform[]> frames, out List<double> times)
        {
            int count = reply.Value<int>("count");
            frames = new List<Transform[]>();
            foreach (JToken token in (JArray)reply["frames"])
            {
                JArray row = (JArray)token;
                Transform[] motion = new Transform[count];
                for (int i = 0; i < count; i++)
                {
                    Transform t = Transform.Identity;
                    for (int r = 0; r < 3; r++)
                        for (int c = 0; c < 4; c++)
                            t[r, c] = row[12 * i + r * 4 + c].Value<double>();
                    motion[i] = t;
                }
                frames.Add(motion);
            }
            times = new List<double>();
            foreach (JToken t in (JArray)reply["times"])
                times.Add(t.Value<double>());
        }

        public static string Hash(string text)
        {
            using (SHA1 sha = SHA1.Create())
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
        }
    }
}
