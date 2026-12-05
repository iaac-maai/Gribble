using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Breakpoint.Engine;
using Newtonsoft.Json.Linq;

namespace Breakpoint.Collapse
{
    /// <summary>
    /// Saves a collapse as a .blend file (motion as keyframes, heatmap colours, camera)
    /// and opens it in Blender with its normal window, to watch, orbit and render it.
    /// </summary>
    public static class BlenderExport
    {
        public static string Folder
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Breakpoint");
            }
        }

        /// <summary>Runs in the background; `done` gets a message for the user (on the background thread).</summary>
        public static void Open(JObject collapseMessage, Action<string, bool> done)
        {
            JObject message = (JObject)collapseMessage.DeepClone();
            Task.Run(() =>
            {
                string path = Path.Combine(Folder, "collapse_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".blend");
                string error = BlenderEngine.EnsureRunning();
                if (error == null)
                {
                    try
                    {
                        message["export"] = path;
                        JObject reply = BlenderEngine.Request(message, 15 * 60 * 1000);
                        if (!reply.Value<bool>("ok"))
                            error = "Blender: " + reply.Value<string>("error");
                        else
                        {
                            ProcessStartInfo info = new ProcessStartInfo(BlenderEngine.FindBlender(), "\"" + path + "\"");
                            info.UseShellExecute = false;
                            Process.Start(info);
                        }
                    }
                    catch (Exception ex)
                    {
                        error = "Could not open the collapse in Blender (" + ex.Message + "). Details: " + BlenderEngine.LogPath;
                    }
                }
                if (error == null)
                    done("Opened in Blender: " + path + "  (press Space to play)", true);
                else
                    done(error, false);
            });
        }
    }
}
