using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Termite.Engine
{
    /// <summary>
    /// Starts the hidden Blender engine on first use and talks to it over
    /// localhost: 4-byte big-endian length + UTF-8 JSON, both ways.
    /// One engine is shared by every Termite component in the Rhino session.
    /// </summary>
    public static class BlenderEngine
    {
        public const int DefaultPort = 28770;
        private static Process _process;

        /// <summary>28770, or TERMITE_PORT: the tests use their own engine, never the one Rhino is using.</summary>
        public static readonly int Port = ReadPort();

        private static int ReadPort()
        {
            int port;
            string text = Environment.GetEnvironmentVariable("TERMITE_PORT");
            return !string.IsNullOrEmpty(text) && int.TryParse(text, out port) && port > 1024 && port < 65536 ? port : DefaultPort;
        }

        public static string LogPath
        {
            get
            {
                string name = Port == DefaultPort ? "engine.log" : "engine_" + Port + ".log";
                return Path.Combine(Path.GetTempPath(), "termite", name);
            }
        }

        /// <summary>Newest blender.exe under Program Files, or TERMITE_BLENDER.</summary>
        public static string FindBlender()
        {
            string custom = Environment.GetEnvironmentVariable("TERMITE_BLENDER");
            if (!string.IsNullOrEmpty(custom) && File.Exists(custom))
                return custom;

            string root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Blender Foundation");
            if (!Directory.Exists(root))
                return null;

            string best = null;
            Version bestVersion = new Version(0, 0);
            foreach (string dir in Directory.GetDirectories(root))
            {
                string exe = Path.Combine(dir, "blender.exe");
                if (!File.Exists(exe))
                    continue;
                Match m = Regex.Match(Path.GetFileName(dir), @"(\d+)\.(\d+)");
                Version v = m.Success
                    ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value))
                    : new Version(0, 0);
                if (best == null || v > bestVersion)
                {
                    best = exe;
                    bestVersion = v;
                }
            }
            return best;
        }

        /// <summary>blender/engine.py, shipped next to Termite.gha.</summary>
        public static string EngineScript()
        {
            string dir = Path.GetDirectoryName(typeof(BlenderEngine).Assembly.Location);
            return Path.Combine(dir, "blender", "engine.py");
        }

        public static bool Ping()
        {
            return Ping(Port);
        }

        public static bool Ping(int port)
        {
            try
            {
                return Request(new JObject { { "type", "ping" } }, 2000, port).Value<bool>("ok");
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>True when something accepts connections on the port (answering or not).</summary>
        private static bool PortTaken(int port)
        {
            try
            {
                using (TcpClient client = new TcpClient())
                {
                    IAsyncResult connecting = client.BeginConnect("127.0.0.1", port, null, null);
                    if (!connecting.AsyncWaitHandle.WaitOne(500))
                        return false;
                    client.EndConnect(connecting);
                    return true;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static readonly object StartLock = new object();

        /// <summary>
        /// Returns null when the engine is ready, otherwise a message for the user.
        /// Called from background threads; the lock stops two components starting two Blenders.
        /// </summary>
        public static string EnsureRunning()
        {
            lock (StartLock)
                return StartIfNeeded();
        }

        private static string StartIfNeeded()
        {
            if (Ping())
                return null;
            if (PortTaken(Port))
            {
                // Something holds the port but does not answer: usually our engine, still busy
                // with a long simulation. Starting a second Blender would only fail on the port.
                if (_process != null && !_process.HasExited)
                    return "Blender is still busy with the previous simulation. " +
                           "Wait a moment, or lower Detail for faster simulations.";
                return string.Format("Port {0} is held by another program, possibly a Blender engine left over " +
                                     "from an earlier Rhino session. It closes by itself within a few seconds after " +
                                     "its simulation; otherwise end the background blender.exe in Task Manager.", Port);
            }

            string blender = FindBlender();
            if (blender == null)
                return "Blender not found. Install Blender 4.2 or newer from blender.org, " +
                       "or set the TERMITE_BLENDER environment variable to blender.exe.";
            string script = EngineScript();
            if (!File.Exists(script))
                return "Engine files are missing: " + script +
                       ". Copy the whole Termite folder into Grasshopper's Libraries folder.";

            Directory.CreateDirectory(Path.GetDirectoryName(LogPath));
            ProcessStartInfo info = new ProcessStartInfo(blender, string.Format(
                "-b --factory-startup --python \"{0}\" -- --port {1} --parent-pid {2} --log \"{3}\"",
                script, Port, Process.GetCurrentProcess().Id, LogPath));
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.WindowStyle = ProcessWindowStyle.Hidden;
            _process = Process.Start(info);

            Stopwatch clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < 60)
            {
                if (_process.HasExited)
                    return "Blender stopped while starting. Details: " + LogPath;
                if (Ping())
                    return null;
                Thread.Sleep(250);
            }
            return "Blender did not answer within 60 s. Details: " + LogPath;
        }

        public static JObject Request(JObject message, int timeoutMs)
        {
            return Request(message, timeoutMs, Port);
        }

        public static JObject Request(JObject message, int timeoutMs, int port)
        {
            byte[] body = Encoding.UTF8.GetBytes(message.ToString(Formatting.None));
            using (TcpClient client = new TcpClient())
            {
                IAsyncResult connecting = client.BeginConnect("127.0.0.1", port, null, null);
                if (!connecting.AsyncWaitHandle.WaitOne(2000))
                    throw new IOException("Could not connect to the Blender engine");
                client.EndConnect(connecting);
                client.ReceiveTimeout = timeoutMs;
                client.SendTimeout = timeoutMs;

                NetworkStream stream = client.GetStream();
                byte[] header =
                {
                    (byte)(body.Length >> 24), (byte)(body.Length >> 16),
                    (byte)(body.Length >> 8), (byte)body.Length
                };
                stream.Write(header, 0, 4);
                stream.Write(body, 0, body.Length);

                byte[] h = ReadExact(stream, 4);
                int length = (h[0] << 24) | (h[1] << 16) | (h[2] << 8) | h[3];
                return JObject.Parse(Encoding.UTF8.GetString(ReadExact(stream, length)));
            }
        }

        private static byte[] ReadExact(NetworkStream stream, int count)
        {
            byte[] buffer = new byte[count];
            int read = 0;
            while (read < count)
            {
                int n = stream.Read(buffer, read, count - read);
                if (n <= 0)
                    throw new IOException("The Blender engine closed the connection");
                read += n;
            }
            return buffer;
        }
    }
}
