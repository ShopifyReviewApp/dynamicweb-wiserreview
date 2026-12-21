using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace WiserReview.DynamicWeb
{
    /// <summary>A shop product as the review feed needs it: name and link in the feed's language, product numbers and GTINs.</summary>
    internal sealed class FeedProduct
    {
        public string Name;
        public string Url;
        /// <summary>Link per product number, so a review of one variant links to that variant.</summary>
        public Dictionary<string, string> UrlByNumber = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<string> Numbers = new List<string>();
        public List<string> Gtins = new List<string>();
        public string Brand;
    }

    internal sealed class FeedStats
    {
        public int Written, NotPublished, NoProduct, NoText, Translated, Original;
        public override string ToString()
        {
            return Written + " reviews written (" + Translated + " translated, " + Original + " in their own language), skipped: " +
                   NotPublished + " not published/no product id, " + NoProduct + " product not in this shop language, " + NoText + " without text";
        }
    }

    /// <summary>
    /// Writes a Google Merchant Center product review feed (schema 2.5) from WiserReview review records.
    /// No Dynamicweb types here, so it can be tested on its own.
    /// https://developers.google.com/product-review-feeds/schema
    /// </summary>
    internal static class ReviewFeedBuilder
    {
        public static FeedStats Write(TextWriter output, string publisher, string reviewLanguage,
                                      IEnumerable<IDictionary<string, object>> reviews, Func<string, FeedProduct> productById,
                                      bool includeOfferIds)
        {
            var stats = new FeedStats();
            var settings = new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false), CheckCharacters = false };
            using (var x = XmlWriter.Create(output, settings))
            {
                x.WriteStartDocument();
                x.WriteStartElement("feed");
                x.WriteAttributeString("xmlns", "vc", null, "http://www.w3.org/2007/XMLSchema-versioning");
                x.WriteAttributeString("xmlns", "xsi", null, "http://www.w3.org/2001/XMLSchema-instance");
                x.WriteAttributeString("xsi", "noNamespaceSchemaLocation", "http://www.w3.org/2001/XMLSchema-instance",
                                       "http://www.google.com/shopping/reviews/schema/product/2.5/product_reviews.xsd");
                x.WriteElementString("version", "2.5");
                x.WriteStartElement("publisher");
                x.WriteElementString("name", publisher);
                x.WriteEndElement();
                x.WriteStartElement("reviews");

                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var r in reviews)
                {
                    var id = Str(r, "_id");
                    var pid = Str(r, "pid");
                    var status = Num(r, "rvwst");
                    var rating = Num(r, "rtng");
                    if (id.Length == 0 || pid.Length == 0 || status != 1 || rating < 1 || rating > 5 || !seen.Add(id)) { stats.NotPublished++; continue; }

                    var product = productById(pid);
                    if (product == null || string.IsNullOrWhiteSpace(product.Name) || string.IsNullOrWhiteSpace(product.Url)) { stats.NoProduct++; continue; }

                    string title, text, lang;
                    bool translated = Pick(r, reviewLanguage, out title, out text, out lang);
                    if (text.Length == 0) { stats.NoText++; continue; }

                    DateTime created;
                    if (!DateTime.TryParse(Str(r, "cdt"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out created))
                        created = DateTime.UtcNow;

                    var sku = Str(r, "skuid");
                    string link;
                    if (sku.Length == 0 || !product.UrlByNumber.TryGetValue(sku, out link)) link = product.Url;

                    x.WriteStartElement("review");
                    x.WriteElementString("review_id", id);
                    x.WriteStartElement("reviewer");
                    var name = Clean(Str(r, "un"));
                    x.WriteStartElement("name");
                    if (name.Length == 0) { x.WriteAttributeString("is_anonymous", "true"); name = "Anonymous"; }
                    x.WriteString(name);
                    x.WriteEndElement();
                    x.WriteEndElement(); // reviewer
                    if (lang.Length > 0) x.WriteElementString("review_language", lang);
                    x.WriteElementString("review_timestamp", created.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
                    if (title.Length > 0) x.WriteElementString("title", title);
                    x.WriteElementString("content", text);
                    x.WriteStartElement("review_url");
                    x.WriteAttributeString("type", "group");   // the review is shown on the product page, together with the others
                    x.WriteString(link);
                    x.WriteEndElement();
                    x.WriteStartElement("ratings");
                    x.WriteStartElement("overall");
                    x.WriteAttributeString("min", "1");
                    x.WriteAttributeString("max", "5");
                    x.WriteString(rating.ToString(CultureInfo.InvariantCulture));
                    x.WriteEndElement();
                    x.WriteEndElement(); // ratings

                    x.WriteStartElement("products");
                    x.WriteStartElement("product");
                    if (product.Gtins.Count > 0 || product.Numbers.Count > 0 || !string.IsNullOrWhiteSpace(product.Brand))
                    {
                        x.WriteStartElement("product_ids");
                        List("gtins", "gtin", product.Gtins, x);
                        List("skus", "sku", product.Numbers, x);
                        if (!string.IsNullOrWhiteSpace(product.Brand)) List("brands", "brand", new List<string> { product.Brand }, x);
                        if (includeOfferIds) List("offer_ids", "offer_id", product.Numbers, x);
                        x.WriteEndElement();
                    }
                    x.WriteElementString("product_name", product.Name);
                    x.WriteElementString("product_url", link);
                    x.WriteEndElement(); // product
                    x.WriteEndElement(); // products

                    if (Bool(r, "ivrfd")) x.WriteElementString("is_verified_purchase", "true");
                    var incentives = r.ContainsKey("icntv") ? r["icntv"] as ICollection : null;
                    if (incentives != null && incentives.Count > 0) x.WriteElementString("is_incentivized_review", "true");
                    var from = Str(r, "rwfrm");
                    x.WriteElementString("collection_method", from == "on_order_fulfill" || from == "on_followup" ? "post_fulfillment" : "unsolicited");
                    x.WriteEndElement(); // review

                    stats.Written++;
                    if (translated) stats.Translated++; else stats.Original++;
                }

                x.WriteEndElement(); // reviews
                x.WriteEndElement(); // feed
                x.WriteEndDocument();
            }
            return stats;
        }

        /// <summary>Title and text in the feed's language: the review itself when it was written in that language,
        /// else WiserReview's translation, else the original. Returns true when a translation was used.</summary>
        private static bool Pick(IDictionary<string, object> r, string language, out string title, out string text, out string lang)
        {
            var original = Str(r, "orglng").ToLowerInvariant();
            var ownText = Clean(First(Str(r, "orgnlrtxt"), Str(r, "rtxt")));
            var ownTitle = Clean(Str(r, "rttl"));

            if (!string.IsNullOrEmpty(language) && language != original)
            {
                var all = r.ContainsKey("objlngrtxt") ? r["objlngrtxt"] as IDictionary<string, object> : null;
                object o;
                var t = all != null && all.TryGetValue(language, out o) ? o as IDictionary<string, object> : null;
                if (t != null)
                {
                    var tText = Clean(Str(t, "review_message"));
                    if (tText.Length > 0)
                    {
                        text = tText;
                        title = Clean(Str(t, "review_title"));
                        lang = language;
                        return true;
                    }
                }
            }
            text = ownText;
            title = ownTitle;
            lang = original;
            return false;
        }

        private static void List(string outer, string inner, List<string> values, XmlWriter x)
        {
            if (values == null || values.Count == 0) return;
            x.WriteStartElement(outer);
            foreach (var v in values) x.WriteElementString(inner, v);
            x.WriteEndElement();
        }

        /// <summary>True for a GTIN-8/12/13/14 with a correct check digit. Shops often keep item numbers or "0" in the EAN field.</summary>
        public static bool IsGtin(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            if (value.Length != 8 && value.Length != 12 && value.Length != 13 && value.Length != 14) return false;
            int sum = 0;
            for (int i = 0; i < value.Length - 1; i++)
            {
                if (!char.IsDigit(value[i])) return false;
                int d = value[i] - '0';
                // weights 3,1,3,1... counted from the digit next to the check digit
                sum += ((value.Length - 1 - i) % 2 == 1) ? d * 3 : d;
            }
            if (!char.IsDigit(value[value.Length - 1])) return false;
            if (value.Trim('0').Length == 0) return false;
            return (10 - sum % 10) % 10 == value[value.Length - 1] - '0';
        }

        internal static string Clean(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var text = Regex.Replace(value, "<br\\s*/?>", "\n", RegexOptions.IgnoreCase);
            text = System.Net.WebUtility.HtmlDecode(Regex.Replace(text, "<[^>]+>", " "));
            // characters XML 1.0 does not allow
            text = Regex.Replace(text, "[\\x00-\\x08\\x0B\\x0C\\x0E-\\x1F]", "");
            text = Regex.Replace(text, "[ \\t]+", " ");
            text = Regex.Replace(text, "\\s*\\n\\s*", "\n");
            return text.Trim();
        }

        private static string First(string a, string b) { return string.IsNullOrWhiteSpace(a) ? (b ?? "") : a; }

        internal static string Str(IDictionary<string, object> r, string key)
        {
            object v;
            if (r == null || !r.TryGetValue(key, out v) || v == null) return "";
            if (v is DateTime) return ((DateTime)v).ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
            return Convert.ToString(v, CultureInfo.InvariantCulture).Trim();
        }

        private static int Num(IDictionary<string, object> r, string key)
        {
            double d;
            return double.TryParse(Str(r, key), NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? (int)Math.Round(d) : 0;
        }

        private static bool Bool(IDictionary<string, object> r, string key)
        {
            return Str(r, key).Equals("true", StringComparison.OrdinalIgnoreCase);
        }
    }
}
