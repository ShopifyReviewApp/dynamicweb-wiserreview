using System;
using System.IO;
using System.Web.Hosting;

namespace WiserReview.DynamicWeb
{
    /// <summary>
    /// Daily log files in /Files/System/Log/WiserReview/yyyy-MM-dd.log (visible in Dynamicweb's Files area).
    /// Logging never throws.
    /// </summary>
    internal static class WiserReviewLog
    {
        private static readonly object Sync = new object();

        public static void Info(string message) { Write("INFO ", message); }
        public static void Error(string message, Exception ex = null) { Write("ERROR", ex == null ? message : message + " :: " + ex); }

        private static void Write(string level, string message)
        {
            try
            {
                var dir = HostingEnvironment.MapPath("~/Files/System/Log/WiserReview/") ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Files", "System", "Log", "WiserReview");
                lock (Sync)
                {
                    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    File.AppendAllText(Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd") + ".log"),
                        DateTime.Now.ToString("HH:mm:ss") + " " + level + " " + message + Environment.NewLine);
                }
            }
            catch
            {
                // never let logging break checkout or a scheduled task
            }
        }
    }
}
