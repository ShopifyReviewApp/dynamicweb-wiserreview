using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Hosting;
using Dynamicweb.Ecommerce.Products;

namespace WiserReview.DynamicWeb
{
    /// <summary>
    /// Maps a Dynamicweb product to the WiserReview product-sync record:
    /// pid, pn, pu, piu (required) + wsid, shp, arrsku, barcode, brand, lang (optional).
    /// pid is the Dynamicweb ProductID (e.g. PROD123). The order webhook uses the same id,
    /// so reviews from review-request emails attach to the synced product.
    /// </summary>
    internal static class ProductMapper
    {
        public static Dictionary<string, object> ToWiserReview(Product p, WiserReviewSettings s)
        {
            var record = new Dictionary<string, object>
            {
                { "wsid", s.Wsid },               // WiserReview stores the product under this body field, not the query string
                { "pid", p.Id },
                { "pn", Clean(p.Name) },
                { "pu", ProductUrl(p.Id, LinkVariantId(p), s, s.LanguageId) },
                { "piu", ImageWithVariantFallback(p, s) },
                { "shp", s.BaseUrlFor(s.LanguageId) }
            };

            if (!string.IsNullOrWhiteSpace(p.Number)) record["arrsku"] = new List<object> { p.Number };
            if (!string.IsNullOrWhiteSpace(p.EAN)) record["barcode"] = p.EAN;

            string brand = null;
            try { brand = p.Manufacturer != null ? p.Manufacturer.Name : null; } catch { /* manufacturer lookup is optional */ }
            if (!string.IsNullOrWhiteSpace(brand)) record["brand"] = brand;

            if (!string.IsNullOrWhiteSpace(s.ReviewLanguage)) record["lang"] = s.ReviewLanguage;
            return record;
        }

        /// <summary>
        /// Variant to put in the product link: the product's own variant, else its default variant, else its first variant.
        /// On some shops a product with variants returns 404 when the link has no VariantID. Empty for products without variants.
        /// </summary>
        internal static string LinkVariantId(Product p)
        {
            if (!string.IsNullOrEmpty(p.VariantId)) return p.VariantId;
            try
            {
                if (!string.IsNullOrEmpty(p.DefaultVariantComboId)) return p.DefaultVariantComboId;
                var combos = p.VariantCombinations;
                if (combos != null)
                    foreach (var c in combos)
                        if (c != null && !string.IsNullOrEmpty(c.VariantId)) return c.VariantId;
            }
            catch (Exception ex) { WiserReviewLog.Error("Could not read variants of " + p.Id, ex); }
            return "";
        }

        /// <summary>
        /// The product's image; when it has none (typical for a product with variants, whose images are named after
        /// the variant number), the image of its default or first variant.
        /// </summary>
        internal static string ImageWithVariantFallback(Product p, WiserReviewSettings s)
        {
            var url = ImageUrl(p, s);
            if (url.Length > 0 || !string.IsNullOrEmpty(p.VariantId)) return url;
            var variantId = LinkVariantId(p);
            if (variantId.Length == 0) return url;
            try
            {
                var v = Dynamicweb.Ecommerce.Services.Products.GetProductById(p.Id, variantId, s.LanguageId);
                if (v != null) return ImageUrl(v, s);
            }
            catch (Exception ex) { WiserReviewLog.Error("Could not load variant " + variantId + " of " + p.Id, ex); }
            return url;
        }

        public static string ProductUrl(string productId, string variantId, WiserReviewSettings s)
        {
            return ProductUrl(productId, variantId, s, null);
        }

        /// <summary>languageId picks the product page of that language (ProductPageIds), so the URL is the translated one.</summary>
        public static string ProductUrl(string productId, string variantId, WiserReviewSettings s, string languageId)
        {
            var pageId = s.ProductPageFor(languageId);
            if (pageId <= 0 || string.IsNullOrEmpty(productId)) return s.BaseUrlFor(languageId);
            var raw = "Default.aspx?ID=" + pageId + "&ProductID=" + Uri.EscapeDataString(productId);
            if (!string.IsNullOrEmpty(variantId)) raw += "&VariantID=" + Uri.EscapeDataString(variantId);
            try
            {
                var friendly = Dynamicweb.Frontend.SearchEngineFriendlyURLs.GetFriendlyUrl(raw);
                if (!string.IsNullOrWhiteSpace(friendly)) return s.AbsoluteUrl(friendly, languageId);
            }
            catch (Exception ex)
            {
                WiserReviewLog.Error("Friendly URL failed for " + productId + ", using raw URL", ex);
            }
            // Dynamicweb redirects the raw URL to the friendly one, so this still works for customers
            return s.AbsoluteUrl("/" + raw, languageId);
        }

        public static string ImageUrl(Product p, WiserReviewSettings s)
        {
            var path = FirstNonEmpty(p.ImageLarge, p.ImageMedium, p.ImageSmall);
            if (string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(s.ImagePattern))
                path = PatternImage(p, s.ImagePattern);
            if (string.IsNullOrEmpty(path)) return "";
            return s.AbsoluteUrl(EncodePath(path));
        }

        /// <summary>
        /// ImagePattern may hold several patterns separated by '|', e.g.
        /// "/Files/Images/{number}_1.jpg|/Files/Images/{number}_1.png". The first pattern whose file exists is used.
        /// When none exists, no image is sent (better than a broken link). When the file system cannot be checked
        /// (path not mappable), the first pattern is used as before.
        /// </summary>
        private static string PatternImage(Product p, string patterns)
        {
            string first = null;
            foreach (var raw in patterns.Split('|'))
            {
                var pattern = raw.Trim();
                if (pattern.Length == 0) continue;
                var path = pattern
                    .Replace("{number}", p.Number ?? "")
                    .Replace("{id}", p.Id ?? "")
                    .Replace("{variantid}", p.VariantId ?? "");
                if (first == null) first = path;
                if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    return path;   // remote image: cannot check, use it
                var exists = FileExists(path);
                if (exists == null) return first;   // cannot check: old behaviour
                if (exists == true) return path;
            }
            return "";
        }

        /// <summary>true/false when the file could be checked, null when the path could not be mapped to disk.</summary>
        private static bool? FileExists(string virtualPath)
        {
            try
            {
                var vp = virtualPath.Replace('\\', '/');
                if (!vp.StartsWith("/")) vp = "/" + vp;
                var physical = HostingEnvironment.MapPath("~" + vp);
                if (string.IsNullOrEmpty(physical)) return null;
                return File.Exists(physical);
            }
            catch (Exception) { return null; }
        }

        /// <summary>Percent-encodes each segment of a file path ("/Files/Product assets/Æske 1.jpg" -> "/Files/Product%20assets/%C3%86ske%201.jpg").
        /// Full URLs are left alone except for spaces. Already-encoded segments are not encoded twice.</summary>
        private static string EncodePath(string path)
        {
            path = path.Trim();
            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return path.Replace(" ", "%20");
            var segments = path.Replace('\\', '/').Split('/');
            for (var i = 0; i < segments.Length; i++)
                segments[i] = Uri.EscapeDataString(Uri.UnescapeDataString(segments[i]));
            return string.Join("/", segments);
        }

        private static string FirstNonEmpty(params string[] values)
        {
            foreach (var v in values) if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
            return null;
        }

        internal static string Clean(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            // strip tags, then turn entities like &amp; / &oslash; into the real characters, and collapse whitespace
            var text = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(name, "<[^>]+>", " "));
            return System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
        }

        /// <summary>Handles both DateTime and DateTime? properties across Dynamicweb 9.x versions.</summary>
        public static DateTime? ToDate(object value)
        {
            if (value == null) return null;
            if (value is DateTime) return (DateTime)value;
            DateTime d;
            return DateTime.TryParse(value.ToString(), out d) ? d : (DateTime?)null;
        }
    }
}
