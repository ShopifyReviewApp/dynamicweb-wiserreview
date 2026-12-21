using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Hosting;
using System.Web.Script.Serialization;
using Dynamicweb.Data;
using Dynamicweb.Extensibility.AddIns;
using Dynamicweb.Scheduling;

namespace WiserReview.DynamicWeb
{
    [AddInName("WiserReview - Google review feeds")]
    [AddInLabel("WiserReview - Google review feeds")]
    [AddInIgnore(false)]   // required: BaseScheduledTaskAddIn has [AddInIgnore(true)], which is inherited
    [AddInDescription("Writes one Google Merchant Center product review feed (XML, schema 2.5) per market in ReviewFeeds, with the reviews from WiserReview in that market's language. Run once a day.")]
    public class WiserReviewGoogleReviewFeedTask : BaseScheduledTaskAddIn
    {
        public override bool Run() { return ReviewFeeds.Run(); }
    }

    internal static class ReviewFeeds
    {
        private const int PageSize = 100;
        private const int MaxPages = 500;   // 50,000 reviews: stops a runaway loop
        private static int _running;

        public static bool Run()
        {
            if (System.Threading.Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            { WiserReviewLog.Info("Review feeds skipped: the previous run is still busy"); return true; }
            try { return RunOnce(); }
            finally { System.Threading.Interlocked.Exchange(ref _running, 0); }
        }

        private static bool RunOnce()
        {
            var s = WiserReviewSettings.Load();
            if (!s.Enabled) { WiserReviewLog.Info("Review feeds skipped: add-in disabled"); return true; }
            if (s.ReviewFeeds == null || s.ReviewFeeds.Count == 0) { WiserReviewLog.Info("Review feeds skipped: no ReviewFeeds in the settings"); return true; }
            if (string.IsNullOrWhiteSpace(s.ApiKey)) { WiserReviewLog.Error("Review feeds skipped: ApiKey missing"); return false; }

            try
            {
                var reviews = LoadReviews(s);
                if (reviews == null) return false;   // API error, logged; the old feed files stay as they are

                var pids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var skusByPid = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in reviews)
                {
                    var pid = ReviewFeedBuilder.Str(r, "pid");
                    if (pid.Length == 0) continue;
                    pids.Add(pid);
                    var sku = ReviewFeedBuilder.Str(r, "skuid");
                    if (sku.Length == 0) continue;
                    HashSet<string> set;
                    if (!skusByPid.TryGetValue(pid, out set)) skusByPid[pid] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    set.Add(sku);
                }

                var folder = FeedFolder(s);
                var brands = LoadManufacturers();
                var publisher = s.ReviewFeedPublisher.Length > 0 ? s.ReviewFeedPublisher : Host(s.BaseUrl);
                var ok = true;
                foreach (var market in s.ReviewFeeds)
                {
                    try
                    {
                        var products = LoadProducts(s, market, pids, skusByPid, brands);
                        var file = Path.Combine(folder, "google-reviews-" + market.Code.ToLowerInvariant() + ".xml");
                        var tmp = file + ".tmp";
                        FeedStats stats;
                        using (var w = new StreamWriter(tmp, false, new UTF8Encoding(false)))
                        {
                            FeedProduct p;
                            stats = ReviewFeedBuilder.Write(w, publisher, market.ReviewLanguage, reviews,
                                id => products.TryGetValue(id, out p) ? p : null, s.ReviewFeedOfferIds);
                        }
                        if (File.Exists(file)) File.Delete(file);
                        File.Move(tmp, file);
                        WiserReviewLog.Info("Review feed " + market.Code + " (" + market.LanguageId + ", " + market.ReviewLanguage + "): " + stats +
                                            (stats.Written < 50 ? ". Google shows product ratings only from 50 reviews per feed." : ""));
                    }
                    catch (Exception ex)
                    {
                        ok = false;
                        WiserReviewLog.Error("Review feed " + market.Code + " failed, the previous file is kept", ex);
                    }
                }
                return ok;
            }
            catch (Exception ex)
            {
                WiserReviewLog.Error("Review feeds failed", ex);
                return false;
            }
        }

        /// <summary>All reviews of the workspace from the WiserReview API (/v1/authToken, then /v1/reviews page by page).</summary>
        private static List<IDictionary<string, object>> LoadReviews(WiserReviewSettings s)
        {
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var tokenBody = WiserReviewClient.GetAsync(s.ReviewApiBase + "/v1/authToken?expiresIn=1&api_key=" + Uri.EscapeDataString(s.ApiKey), null, "Review feeds auth token")
                                             .GetAwaiter().GetResult();
            if (tokenBody == null) return null;
            var tokenObj = json.DeserializeObject(tokenBody) as IDictionary<string, object>;
            var token = tokenObj != null ? ReviewFeedBuilder.Str(tokenObj, "authToken") : "";
            if (token.Length == 0) { WiserReviewLog.Error("Review feeds: no auth token (check ApiKey)"); return null; }

            var all = new List<IDictionary<string, object>>();
            for (var page = 1; page <= MaxPages; page++)
            {
                var body = WiserReviewClient.GetAsync(s.ReviewApiBase + "/v1/reviews?type=product_review&limit=" + PageSize + "&page=" + page, token, "Review feeds page " + page)
                                            .GetAwaiter().GetResult();
                if (body == null) return null;
                var obj = json.DeserializeObject(body) as IDictionary<string, object>;
                if (obj == null) { WiserReviewLog.Error("Review feeds: page " + page + " is not JSON"); return null; }
                var list = obj.ContainsKey("reviews") ? obj["reviews"] as IEnumerable : null;
                var count = 0;
                if (list != null)
                    foreach (var item in list)
                    {
                        var r = item as IDictionary<string, object>;
                        if (r != null) { all.Add(r); count++; }
                    }
                var more = obj.ContainsKey("has_more") && obj["has_more"] is bool && (bool)obj["has_more"];
                if (!more || count == 0) break;
            }
            return all;
        }

        private sealed class Row
        {
            public string Variant, Number, Ean, Gtin, Name, Manufacturer;
            public bool Active;
        }

        private static Dictionary<string, FeedProduct> LoadProducts(WiserReviewSettings s, ReviewFeedMarket market, HashSet<string> pids,
                                                                    Dictionary<string, HashSet<string>> skusByPid, Dictionary<string, string> brands)
        {
            var rows = new Dictionary<string, List<Row>>(StringComparer.OrdinalIgnoreCase);
            var gtinColumn = Regex.IsMatch(s.ReviewFeedGtinField ?? "", "^[A-Za-z][A-Za-z0-9_]{0,99}$") ? s.ReviewFeedGtinField : "";
            if (gtinColumn.Length == 0 && !string.IsNullOrEmpty(s.ReviewFeedGtinField))
                WiserReviewLog.Error("ReviewFeedGtinField '" + s.ReviewFeedGtinField + "' is not a column name: ignored");

            var ids = pids.ToList();
            for (var start = 0; start < ids.Count; start += 500)
            {
                var chunk = ids.Skip(start).Take(500).ToList();
                try { ReadRows(market.LanguageId, chunk, gtinColumn, rows); }
                catch (Exception ex)
                {
                    if (gtinColumn.Length == 0) throw;
                    WiserReviewLog.Error("Reading column " + gtinColumn + " failed, GTINs come from the EAN field only", ex);
                    gtinColumn = "";
                    ReadRows(market.LanguageId, chunk, gtinColumn, rows);
                }
            }

            var result = new Dictionary<string, FeedProduct>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in rows)
            {
                var pid = kv.Key;
                var main = kv.Value.FirstOrDefault(r => r.Variant.Length == 0);
                if (main == null || (s.ActiveOnly && !main.Active)) continue;
                var variants = kv.Value.Where(r => r.Variant.Length > 0 && (!s.ActiveOnly || r.Active)).ToList();
                // some translations keep the name on the variants only
                var name = ProductMapper.Clean(main.Name);
                if (name.Length == 0) name = variants.Select(r => ProductMapper.Clean(r.Name)).FirstOrDefault(n => n.Length > 0) ?? "";
                if (name.Length == 0) continue;

                var numbered = variants.Count > 0 ? variants : new List<Row> { main };
                var p = new FeedProduct { Name = name };
                foreach (var r in numbered)
                {
                    if (r.Number.Length > 0 && !p.Numbers.Contains(r.Number, StringComparer.OrdinalIgnoreCase)) p.Numbers.Add(r.Number);
                    foreach (var g in new[] { r.Gtin, r.Ean })
                        if (ReviewFeedBuilder.IsGtin(g) && !p.Gtins.Contains(g)) p.Gtins.Add(g);
                }
                string brand;
                p.Brand = main.Manufacturer.Length > 0 && brands.TryGetValue(main.Manufacturer, out brand) && brand.Length > 0 ? brand : s.ReviewFeedBrand;

                var linkVariant = variants.Count > 0 ? variants[0].Variant : "";
                p.Url = Link(pid, linkVariant, s, market);
                HashSet<string> skus;
                if (skusByPid.TryGetValue(pid, out skus))
                    foreach (var sku in skus)
                    {
                        var v = variants.FirstOrDefault(r => string.Equals(r.Number, sku, StringComparison.OrdinalIgnoreCase));
                        if (v != null) p.UrlByNumber[sku] = Link(pid, v.Variant, s, market);
                    }
                // no product page configured for this language: ProductUrl gives the bare site root, which is no product link
                var bare = (market.BaseUrl.Length > 0 ? market.BaseUrl : s.BaseUrlFor(market.LanguageId) ?? "").TrimEnd('/');
                if (string.IsNullOrWhiteSpace(p.Url) || p.Url.TrimEnd('/').Equals(bare, StringComparison.OrdinalIgnoreCase)) continue;
                result[pid] = p;
            }
            return result;
        }

        private static void ReadRows(string languageId, List<string> chunk, string gtinColumn, Dictionary<string, List<Row>> rows)
        {
            var args = new List<object> { languageId };
            var marks = new List<string>();
            foreach (var id in chunk) { marks.Add("{" + args.Count + "}"); args.Add(id); }
            var sql = "SELECT ProductID, ISNULL(ProductVariantID, '') AS VariantID, ProductNumber, ProductEAN, ProductName, ProductActive, ProductManufacturerID" +
                      (gtinColumn.Length > 0 ? ", [" + gtinColumn + "] AS FeedGtin" : "") +
                      " FROM EcomProducts WHERE ProductLanguageID = {0} AND ProductID IN (" + string.Join(",", marks) + ")" +
                      " ORDER BY ProductID, ProductVariantID";
            var cb = new CommandBuilder();
            cb.Add(sql, args.ToArray());
            using (var reader = Database.CreateDataReader(cb))
                while (reader.Read())
                {
                    var pid = Convert.ToString(reader["ProductID"]);
                    List<Row> list;
                    if (!rows.TryGetValue(pid, out list)) rows[pid] = list = new List<Row>();
                    list.Add(new Row
                    {
                        Variant = Convert.ToString(reader["VariantID"]).Trim(),
                        Number = (Convert.ToString(reader["ProductNumber"]) ?? "").Trim(),
                        Ean = NumberText(reader["ProductEAN"]),
                        Gtin = gtinColumn.Length > 0 ? NumberText(reader["FeedGtin"]) : "",
                        Name = Convert.ToString(reader["ProductName"]) ?? "",
                        Manufacturer = (Convert.ToString(reader["ProductManufacturerID"]) ?? "").Trim(),
                        Active = reader["ProductActive"] != DBNull.Value && Convert.ToBoolean(reader["ProductActive"])
                    });
                }
        }

        /// <summary>A GTIN column may be numeric: 3377990243616 must not become "3.37799E+12" or "3377990243616.0".</summary>
        private static string NumberText(object v)
        {
            if (v == null || v == DBNull.Value) return "";
            if (v is double || v is float || v is decimal)
                return Convert.ToDecimal(v, System.Globalization.CultureInfo.InvariantCulture).ToString("0", System.Globalization.CultureInfo.InvariantCulture);
            return (Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "").Trim();
        }

        private static Dictionary<string, string> LoadManufacturers()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var cb = new CommandBuilder();
                cb.Add("SELECT ManufacturerID, ManufacturerName FROM EcomManufacturers");
                using (var reader = Database.CreateDataReader(cb))
                    while (reader.Read()) d[Convert.ToString(reader["ManufacturerID"])] = (Convert.ToString(reader["ManufacturerName"]) ?? "").Trim();
            }
            catch (Exception ex) { WiserReviewLog.Error("Review feeds: manufacturers could not be read, ReviewFeedBrand is used", ex); }
            return d;
        }

        /// <summary>Product link for the market. With a product page address in ReviewFeeds (4th part, e.g.
        /// https://shop.dk/products) the link is that address + ?ProductID=..&amp;VariantID=.. (Dynamicweb serves these on the
        /// product page, and they are what the shop's own Google product feed uses). Without it, the add-in's usual product URL.</summary>
        private static string Link(string productId, string variantId, WiserReviewSettings s, ReviewFeedMarket market)
        {
            if (string.IsNullOrEmpty(market.BaseUrl)) return ProductMapper.ProductUrl(productId, variantId, s, market.LanguageId);
            var url = market.BaseUrl + (market.BaseUrl.Contains("?") ? "&" : "?") + "ProductID=" + Uri.EscapeDataString(productId);
            if (!string.IsNullOrEmpty(variantId)) url += "&VariantID=" + Uri.EscapeDataString(variantId);
            return url;
        }

        private static string FeedFolder(WiserReviewSettings s)
        {
            var virt = s.ReviewFeedFolder.Replace('\\', '/').Trim();
            if (!virt.StartsWith("/")) virt = "/" + virt;
            var physical = HostingEnvironment.MapPath("~" + virt) ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, virt.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(physical)) Directory.CreateDirectory(physical);
            return physical;
        }

        private static string Host(string url)
        {
            Uri u;
            return Uri.TryCreate(url ?? "", UriKind.Absolute, out u) ? u.Host.Replace("www.", "") : "Shop";
        }
    }
}
