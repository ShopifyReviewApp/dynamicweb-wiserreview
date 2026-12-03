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
    [AddInDescription("Sends every product to WiserReview (name, URL, image, SKU, EAN, brand). Run once a day, e.g. after the ERP import.")]
    public class WiserReviewProductSyncFullTask : BaseScheduledTaskAddIn
    {
        public override bool Run() { return ProductSync.Run(true); }
    }

    [AddInName("WiserReview - Product sync (changes only)")]
    [AddInDescription("Sends products changed since the last successful sync. Run every hour.")]
    public class WiserReviewProductSyncDeltaTask : BaseScheduledTaskAddIn
    {
        public override bool Run() { return ProductSync.Run(false); }
    }

    [AddInName("WiserReview - Order review requests (catch-up)")]
    [AddInDescription("Finds completed orders from the last days that were not sent to WiserReview yet (e.g. the real-time call failed, or OrderTrigger=state and the state was set by an import) and sends them. Run every 15-30 minutes.")]
    public class WiserReviewOrderCatchUpTask : BaseScheduledTaskAddIn
    {
        public override bool Run() { return OrderCatchUp.Run(); }
    }

    internal static class ProductSync
    {
        private const int BatchSize = 100; // WiserReview limit per request

        public static bool Run(bool full)
        {
            var s = WiserReviewSettings.Load();
            if (!s.Enabled) { WiserReviewLog.Info("Product sync skipped: add-in disabled"); return true; }
            if (string.IsNullOrWhiteSpace(s.Wsid) || (!s.DryRun && string.IsNullOrWhiteSpace(s.ApiKey)))
            { WiserReviewLog.Error("Product sync skipped: Wsid/ApiKey missing"); return false; }

            var started = DateTime.Now;
            var stampFile = WiserReviewSettings.MapPath("product-sync-last.txt");
            DateTime? since = null;
            if (!full && File.Exists(stampFile))
            {
                DateTime d;
                if (DateTime.TryParse(File.ReadAllText(stampFile).Trim(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out d))
                    since = d.AddHours(-1); // overlap so nothing is missed
            }

            try
            {
                // productIds null = all products; variantIds empty = main products only (reviews are per product, not per variant)
                var products = Dynamicweb.Ecommerce.Services.Products.GetByProductIDs(null, new[] { s.LanguageId }, new string[0]);

                var batch = new List<object>(BatchSize);
                int sent = 0, skipped = 0, failedBatches = 0;
                foreach (Dynamicweb.Ecommerce.Products.Product p in products)
                {
                    if (p == null || string.IsNullOrEmpty(p.Id)) { skipped++; continue; }
                    if (s.ActiveOnly && !p.Active) { skipped++; continue; }
                    if (s.ShopIds.Count > 0 && !string.IsNullOrEmpty(p.DefaultShopId) && !s.ShopIds.Contains(p.DefaultShopId)) { skipped++; continue; }
                    if (since.HasValue)
                    {
                        var updated = ProductMapper.ToDate((object)p.Updated) ?? ProductMapper.ToDate((object)p.Created);
                        if (updated.HasValue && updated.Value < since.Value) { skipped++; continue; }
                    }

                    batch.Add(ProductMapper.ToWiserReview(p, s));
                    if (batch.Count == BatchSize)
                    {
                        if (!Flush(s, batch)) failedBatches++;
                        sent += batch.Count;
                        batch.Clear();
                    }
                }
                if (batch.Count > 0)
                {
                    if (!Flush(s, batch)) failedBatches++;
                    sent += batch.Count;
                }

                WiserReviewLog.Info("Product sync (" + (full ? "full" : "changes") + ") done: " + sent + " sent, " + skipped + " skipped, " + failedBatches + " failed batches");
                if (failedBatches == 0 && !s.DryRun) File.WriteAllText(stampFile, started.ToString("s"));
                return failedBatches == 0;
            }
            catch (Exception ex)
            {
                WiserReviewLog.Error("Product sync failed", ex);
                return false;
            }
        }

        private static bool Flush(WiserReviewSettings s, List<object> batch)
        {
            var json = Json.Serialize(new Dictionary<string, object> { { "products", batch } });
            return WiserReviewClient.SendProductsAsync(s, json).GetAwaiter().GetResult();
        }
    }

    internal static class OrderCatchUp
    {
        public static bool Run()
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
                var cb = new CommandBuilder();
                if (s.OrderTrigger == "state")
                    cb.Add(sql + " AND OrderStateID = {1} ORDER BY OrderCompletedDate", since, s.OrderStateId);
                else
                    cb.Add(sql + " ORDER BY OrderCompletedDate", since);

                var ids = new List<string>();
                using (var reader = Database.CreateDataReader(cb))
                    while (reader.Read()) ids.Add(Convert.ToString(reader["OrderId"]));

                int sent = 0;
                foreach (var id in ids.Distinct())
                {
                    var order = Dynamicweb.Ecommerce.Services.Orders.GetById(id);
                    if (order != null && OrderDispatcher.SendNow(order, s, "catch-up")) sent++;
                }
                WiserReviewLog.Info("Order catch-up: " + ids.Count + " candidate orders since " + since.ToString("s") + ", " + sent + " sent");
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
