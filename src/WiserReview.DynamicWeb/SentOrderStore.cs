using System;
using System.Collections.Generic;
using System.IO;

namespace WiserReview.DynamicWeb
{
    /// <summary>
    /// Remembers which order ids were already sent, in /App_Data/WiserReview/sent-orders.txt (never served by IIS).
    /// WiserReview's webhook does not drop duplicate order ids, so without this a customer could get two review emails
    /// (e.g. state-changed event + catch-up task, or the warehouse setting "Shipped" twice).
    ///
    /// Also counts failed attempts per order in failed-orders.txt: after MaxAttempts the order is given up
    /// (e.g. an e-mail address WiserReview rejects), so it is not retried every 15 minutes for weeks.
    ///
    /// The files are re-read when another process changed them (sites running on more than one server).
    /// DO NOT delete sent-orders.txt on a live site: the catch-up task would send the last CatchUpDays of orders again.
    /// </summary>
    internal static class SentOrderStore
    {
        public const int MaxAttempts = 5;

        private static readonly object Sync = new object();
        private static HashSet<string> _sent;
        private static Dictionary<string, int> _failed;
        private static DateTime _sentStamp, _failedStamp;
        private static readonly HashSet<string> InFlight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static string SentPath { get { return WiserReviewSettings.StatePath("sent-orders.txt"); } }
        private static string FailedPath { get { return WiserReviewSettings.StatePath("failed-orders.txt"); } }

        private static DateTime Stamp(string path) { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; }

        /// <summary>(Re)loads both files when they are new or were changed on disk. Caller holds Sync.</summary>
        private static void Refresh()
        {
            var sentPath = SentPath;
            var st = Stamp(sentPath);
            if (_sent == null || st != _sentStamp)
            {
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (File.Exists(sentPath))
                    foreach (var line in ReadLines(sentPath))
                    {
                        var id = line.Split('\t')[0].Trim();
                        if (id.Length > 0) set.Add(id);
                    }
                _sent = set;
                _sentStamp = st;
            }

            var failedPath = FailedPath;
            var ft = Stamp(failedPath);
            if (_failed == null || ft != _failedStamp)
            {
                var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                if (File.Exists(failedPath))
                    foreach (var line in ReadLines(failedPath))
                    {
                        var id = line.Split('\t')[0].Trim();
                        if (id.Length == 0) continue;
                        int n; d.TryGetValue(id, out n); d[id] = n + 1;   // one line per failed attempt
                    }
                _failed = d;
                _failedStamp = ft;
            }
        }

        private static IEnumerable<string> ReadLines(string path)
        {
            try { return File.ReadAllLines(path); }
            catch (IOException ex) { WiserReviewLog.Error("Could not read " + Path.GetFileName(path), ex); return new string[0]; }
        }

        /// <summary>True when the order was sent, is being sent right now, or was given up. Cheap: no order load.</summary>
        public static bool IsDone(string orderId)
        {
            lock (Sync)
            {
                Refresh();
                int n;
                return _sent.Contains(orderId) || InFlight.Contains(orderId) || (_failed.TryGetValue(orderId, out n) && n >= MaxAttempts);
            }
        }

        /// <summary>Returns false when the order was already sent, is being sent right now, or was given up.</summary>
        public static bool TryReserve(string orderId)
        {
            lock (Sync)
            {
                Refresh();
                int n;
                if (_sent.Contains(orderId) || InFlight.Contains(orderId) || (_failed.TryGetValue(orderId, out n) && n >= MaxAttempts)) return false;
                InFlight.Add(orderId);
                return true;
            }
        }

        public static void Complete(string orderId, bool success, string source)
        {
            lock (Sync)
            {
                InFlight.Remove(orderId);
                try
                {
                    if (success)
                    {
                        _sent.Add(orderId);
                        File.AppendAllText(SentPath, orderId + "\t" + DateTime.Now.ToString("s") + "\t" + source + Environment.NewLine);
                        _sentStamp = Stamp(SentPath);
                    }
                    else
                    {
                        int n; _failed.TryGetValue(orderId, out n); _failed[orderId] = ++n;
                        File.AppendAllText(FailedPath, orderId + "\t" + DateTime.Now.ToString("s") + "\t" + source + Environment.NewLine);
                        _failedStamp = Stamp(FailedPath);
                        if (n >= MaxAttempts) WiserReviewLog.Error("Order " + orderId + " given up after " + n + " failed attempts (see the log lines above for WiserReview's answer)");
                    }
                }
                catch (Exception ex) { WiserReviewLog.Error("Could not write the WiserReview order state file", ex); }
            }
        }
    }
}
