using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dynamicweb.Data;
using Dynamicweb.Extensibility.AddIns;
using Dynamicweb.Scheduling;

namespace WiserReview.DynamicWeb
{
    // Dynamicweb admin: Settings > Integration > Scheduled tasks > Add > "Scheduled task add-in" > pick one of these.

    [AddInName("WiserReview - Product sync (full)")]
    [AddInLabel("WiserReview - Product sync (full)")]       // the scheduled task dropdown shows the label
    [AddInIgnore(false)]   // required: BaseScheduledTaskAddIn has [AddInIgnore(true)], which is inherited; without this Dynamicweb skips the task
    [AddInDescription("Sends every product to WiserReview again (name, URL, image, SKU, EAN, brand). Not needed on a schedule: run it by hand only to resend everything.")]
    public class WiserReviewProductSyncFullTask : BaseScheduledTaskAddIn
    {
        public override bool Run() { return ProductSync.Run(true); }
    }

    [AddInName("WiserReview - Product sync (new and changed products)")]
    [AddInLabel("WiserReview - Product sync (new and changed products)")]       // the scheduled task dropdown shows the label
    [AddInIgnore(false)]   // required: BaseScheduledTaskAddIn has [AddInIgnore(true)], which is inherited; without this Dynamicweb skips the task
    [AddInDescription("Sends only products that are new or changed since they were last sent (compares what WiserReview has, so ERP imports are caught too). The first run sends all products. Run every 15 minutes.")]
    public class WiserReviewProductSyncDeltaTask : BaseScheduledTaskAddIn
    {
        public override bool Run() { return ProductSync.Run(false); }
    }

    [AddInName("WiserReview - Order review requests (catch-up)")]
    [AddInLabel("WiserReview - Order review requests (catch-up)")]       // the scheduled task dropdown shows the label
    [AddInIgnore(false)]   // required: BaseScheduledTaskAddIn has [AddInIgnore(true)], which is inherited; without this Dynamicweb skips the task
    [AddInDescription("Finds completed orders from the last days that were not sent to WiserReview yet (e.g. the real-time call failed, or OrderTrigger=state and the state was set by an import) and sends them. Run every 15-30 minutes.")]
    public class WiserReviewOrderCatchUpTask : BaseScheduledTaskAddIn
    {
        public override bool Run() { return OrderCatchUp.Run(); }
    }

    internal static class ProductSync
    {
        private const int BatchSize = 100; // WiserReview limit per request
        private static int _running;      // 1 while a product sync runs: a slow run is never doubled by the next schedule

        public static bool Run(bool full)
        {
            if (System.Threading.Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            { WiserReviewLog.Info("Product sync skipped: the previous run is still busy"); return true; }
            try { return RunOnce(full); }
            finally { System.Threading.Interlocked.Exchange(ref _running, 0); }
        }

        private static bool RunOnce(bool full)
        {
            var s = WiserReviewSettings.Load();
            if (!s.Enabled) { WiserReviewLog.Info("Product sync skipped: add-in disabled"); return true; }
            if (string.IsNullOrWhiteSpace(s.Wsid) || (!s.DryRun && string.IsNullOrWhiteSpace(s.ApiKey)))
            { WiserReviewLog.Error("Product sync skipped: Wsid/ApiKey missing"); return false; }

            // Change detection does not trust "last updated" dates (ERP/Data Integration imports may not set them):
            // product-sync-hashes.txt keeps a fingerprint of what was last sent per product. A product is sent when it is
            // new or its fingerprint differs. With no file yet (first run) every product is sent.
            // dry run keeps its own file, so testing does not mark products as sent, and does not re-log every product every run
            var hashFile = WiserReviewSettings.StatePath(s.DryRun ? "product-sync-hashes.dryrun.txt" : "product-sync-hashes.txt");
            var known = full ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : ReadHashes(hashFile);

            try
            {
                // Product ids of the sync language straight from the product table (main products only: reviews are per
                // product, not per variant), then loaded through the product service in chunks to keep memory flat.
                var allIds = new List<string>();
                var cb = new CommandBuilder();
                cb.Add("SELECT DISTINCT ProductID FROM EcomProducts WHERE ProductLanguageID = {0} AND ISNULL(ProductVariantID, '') = ''", s.LanguageId);
                using (var reader = Database.CreateDataReader(cb))
                    while (reader.Read()) allIds.Add(Convert.ToString(reader["ProductID"]));
                if (allIds.Count == 0) WiserReviewLog.Error("Product sync: no products found for LanguageId " + s.LanguageId + " (check LanguageId in the settings)");

                var batch = new List<object>(BatchSize);
                var batchHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                int sent = 0, unchanged = 0, skipped = 0, failedBatches = 0, failedInARow = 0;
                bool stopped = false;
                for (var start = 0; start < allIds.Count && !stopped; start += 500)
                {
                var chunk = allIds.Skip(start).Take(500).ToArray();
                // public overload (productIds, doRefactoring, languageId, bulkFill, useAssortments): bulkFill loads the chunk in
                // one go; assortments off, because a scheduled task has no logged-in customer to filter by
                var products = Dynamicweb.Ecommerce.Services.Products.GetByProductIDs(chunk, false, s.LanguageId, true, false);
                foreach (Dynamicweb.Ecommerce.Products.Product p in products)
                {
                    if (p == null || string.IsNullOrEmpty(p.Id)) { skipped++; continue; }
                    if (!string.IsNullOrEmpty(p.VariantId)) continue;                              // variants: reviews are per main product
                    if (s.ActiveOnly && !p.Active) { skipped++; continue; }
                    if (s.ShopIds.Count > 0 && !string.IsNullOrEmpty(p.DefaultShopId) && !s.ShopIds.Contains(p.DefaultShopId)) { skipped++; continue; }
                    if (batchHashes.ContainsKey(p.Id)) continue; // same product twice in the result

                    Dictionary<string, object> record;
                    try { record = ProductMapper.ToWiserReview(p, s); }
                    catch (Exception ex) { WiserReviewLog.Error("Product " + p.Id + " could not be read, skipped", ex); skipped++; continue; }

                    if (string.IsNullOrWhiteSpace(record["pn"] as string)) { skipped++; continue; }   // no name in the sync language

                    var hash = Fingerprint(Json.Serialize(record));
                    string old;
                    if (known.TryGetValue(p.Id, out old) && old == hash) { unchanged++; continue; }

                    batch.Add(record);
                    batchHashes[p.Id] = hash;
                    if (batch.Count == BatchSize)
                    {
                        if (Flush(s, batch)) { foreach (var kv in batchHashes) known[kv.Key] = kv.Value; sent += batch.Count; failedInARow = 0; }
                        else { failedBatches++; failedInARow++; }   // not recorded, so these products are retried next run
                        batch.Clear(); batchHashes.Clear();
                        // WiserReview unreachable or rejecting: stop instead of hammering it; the next run continues
                        if (failedInARow >= 2) { stopped = true; WiserReviewLog.Error("Product sync stopped early: 2 batches in a row failed"); break; }
                    }
                }
                }
                if (batch.Count > 0 && !stopped)
                {
                    if (Flush(s, batch)) { foreach (var kv in batchHashes) known[kv.Key] = kv.Value; sent += batch.Count; }
                    else failedBatches++;
                }

                WriteHashes(hashFile, known);
                if (full || sent > 0 || failedBatches > 0) WiserReviewLog.Info("Product sync (" + (full ? "full" : "new and changed") + ") done: " + sent + " sent, " + unchanged + " unchanged, " + skipped + " skipped, " + failedBatches + " failed batches");
                return failedBatches == 0;
            }
            catch (Exception ex)
            {
                WiserReviewLog.Error("Product sync failed", ex);
                return false;
            }
        }

        private static string Fingerprint(string text)
        {
            using (var sha = System.Security.Cryptography.SHA1.Create())
                return Convert.ToBase64String(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text)));
        }

        private static Dictionary<string, string> ReadHashes(string file)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(file)) return d;
                foreach (var line in File.ReadAllLines(file))
                {
                    var i = line.IndexOf('\t');
                    if (i > 0) d[line.Substring(0, i)] = line.Substring(i + 1);
                }
            }
            catch (Exception ex) { WiserReviewLog.Error("Could not read " + file + ", sending all products", ex); d.Clear(); }
            return d;
        }

        private static void WriteHashes(string file, Dictionary<string, string> d)
        {
            try
            {
                var tmp = file + ".tmp";
                File.WriteAllLines(tmp, d.Select(kv => kv.Key + "\t" + kv.Value));
                if (File.Exists(file)) File.Delete(file);
                File.Move(tmp, file);
            }
            catch (Exception ex) { WiserReviewLog.Error("Could not write " + file, ex); }
        }

        private static bool Flush(WiserReviewSettings s, List<object> batch)
        {
            var json = Json.Serialize(new Dictionary<string, object> { { "products", batch } });
            return WiserReviewClient.SendProductsAsync(s, json).GetAwaiter().GetResult();
        }
    }

    internal static class OrderCatchUp
    {
        private const int MaxOrdersPerRun = 200;
        private static readonly Dictionary<string, DateTime> Ineligible = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private static int _running;

        public static bool Run()
        {
            if (System.Threading.Interlocked.CompareExchange(ref _running, 1, 0) != 0) return true;
            try { return RunOnce(); }
            finally { System.Threading.Interlocked.Exchange(ref _running, 0); }
        }

        private static bool RunOnce()
        {
            var s = WiserReviewSettings.Load();
            if (!s.Enabled) { WiserReviewLog.Info("Order catch-up skipped: add-in disabled"); return true; }
            if (s.SendOrdersCompletedAfter == DateTime.MaxValue)
            { WiserReviewLog.Error("Order catch-up skipped: set SendOrdersCompletedAfter in wiserreview.config first"); return true; }

            var since = DateTime.Now.AddDays(-Math.Max(1, s.CatchUpDays));
            if (s.SendOrdersCompletedAfter > since) since = s.SendOrdersCompletedAfter;

            try
            {
                var sql = "SELECT OrderId FROM EcomOrders WHERE OrderComplete = 1 AND ISNULL(OrderDeleted, 0) = 0 " +
                          "AND ISNULL(OrderCart, 0) = 0 AND ISNULL(OrderIsLedgerEntry, 0) = 0 AND OrderCompletedDate >= {0}";
                if (s.OrderTrigger != "checkout" && s.OrderTrigger != "state") { WiserReviewLog.Error("Order catch-up skipped: OrderTrigger must be checkout or state"); return true; }
                if (s.OrderTrigger == "state" && string.IsNullOrWhiteSpace(s.OrderStateId)) { WiserReviewLog.Error("Order catch-up skipped: OrderTrigger=state needs OrderStateId"); return true; }

                var cb = new CommandBuilder();
                var args = new List<object> { since };
                if (s.OrderTrigger == "state") { sql += " AND OrderStateID = {" + args.Count + "}"; args.Add(s.OrderStateId); }
                if (s.OrderShopIds.Count > 0)
                {
                    var marks = new List<string>();
                    foreach (var shop in s.OrderShopIds) { marks.Add("{" + args.Count + "}"); args.Add(shop); }
                    sql += " AND OrderShopID IN (" + string.Join(",", marks) + ")";
                }
                cb.Add(sql + " ORDER BY OrderCompletedDate", args.ToArray());

                var ids = new List<string>();
                using (var reader = Database.CreateDataReader(cb))
                    while (reader.Read()) ids.Add(Convert.ToString(reader["OrderId"]));

                int sent = 0, open = 0, failedInARow = 0;
                foreach (var id in ids.Distinct())
                {
                    if (SentOrderStore.IsDone(id)) continue;          // sent or given up: no order load, no database work
                    if (++open > MaxOrdersPerRun) { WiserReviewLog.Info("Order catch-up: more than " + MaxOrdersPerRun + " unsent orders, the rest follow next run"); break; }
                    DateTime until;
                    if (Ineligible.TryGetValue(id, out until) && until > DateTime.Now) { open--; continue; }   // checked recently, e.g. no e-mail
                    var order = Dynamicweb.Ecommerce.Services.Orders.GetById(id);
                    if (order == null) continue;
                    string reason;
                    if (!OrderDispatcher.IsEligible(order, s, out reason))
                    {
                        Ineligible[id] = DateTime.Now.AddHours(24);   // not an attempt; looked at again tomorrow (the order may be corrected)
                        continue;
                    }
                    if (OrderDispatcher.SendNow(order, s, "catch-up")) { sent++; failedInARow = 0; }
                    else if (++failedInARow >= 3) { WiserReviewLog.Error("Order catch-up stopped early: 3 orders in a row failed"); break; }
                }
                if (open > 0 || sent > 0)
                    WiserReviewLog.Info("Order catch-up: " + open + " unsent orders since " + since.ToString("s") + ", " + sent + " sent" +
                                        (open > sent ? " (the rest are not eligible, e.g. no email or another shop, or failed and will be retried)" : ""));
                return true;
            }
            catch (Exception ex)
            {
                WiserReviewLog.Error("Order catch-up failed", ex);
                return false;
            }
        }
    }
}
