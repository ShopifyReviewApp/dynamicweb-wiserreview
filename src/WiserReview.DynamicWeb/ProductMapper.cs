using System;
using System.Collections.Generic;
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
                { "pu", ProductUrl(p.Id, p.VariantId, s, s.LanguageId) },
                { "piu", ImageUrl(p, s) },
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
            {
                path = s.ImagePattern
                    .Replace("{number}", p.Number ?? "")
                    .Replace("{id}", p.Id ?? "")
                    .Replace("{variantid}", p.VariantId ?? "");
            }
            if (string.IsNullOrEmpty(path)) return "";
            return s.AbsoluteUrl(EncodePath(path));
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
