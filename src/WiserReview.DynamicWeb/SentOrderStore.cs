using System;
using System.Collections.Generic;
using System.IO;

namespace WiserReview.DynamicWeb
{
    /// <summary>
    /// Remembers which order ids were already sent, in /Files/System/WiserReview/sent-orders.txt.
    /// WiserReview's generic webhook does not drop duplicate order ids, so without this a customer
    /// could get two review emails (e.g. checkout trigger + catch-up task).
    /// </summary>
    internal static class SentOrderStore
    {
        private static readonly object Sync = new object();
        private static HashSet<string> _sent;
        private static readonly HashSet<string> InFlight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static string FilePath { get { return WiserReviewSettings.MapPath("sent-orders.txt"); } }

        private static void EnsureLoaded()
        {
            if (_sent != null) return;
            _sent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(FilePath))
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    var id = line.Split('\t')[0].Trim();
                    if (id.Length > 0) _sent.Add(id);
                }
        }

        /// <summary>True when the order was already sent (cheap in-memory check, no order load).</summary>
        public static bool IsSent(string orderId)
        {
            lock (Sync) { EnsureLoaded(); return _sent.Contains(orderId) || InFlight.Contains(orderId); }
        }

        /// <summary>Returns false when the order was already sent or is being sent right now.</summary>
        public static bool TryReserve(string orderId)
        {
            lock (Sync)
            {
                EnsureLoaded();
                if (_sent.Contains(orderId) || InFlight.Contains(orderId)) return false;
                InFlight.Add(orderId);
                return true;
            }
        }

        public static void Complete(string orderId, bool success, string source)
        {
            lock (Sync)
            {
                InFlight.Remove(orderId);
                if (!success) return; // the catch-up task retries it later
                _sent.Add(orderId);
                try { File.AppendAllText(FilePath, orderId + "\t" + DateTime.Now.ToString("s") + "\t" + source + Environment.NewLine); }
                catch (Exception ex) { WiserReviewLog.Error("Could not write sent-orders.txt", ex); }
            }
        }
    }
}
