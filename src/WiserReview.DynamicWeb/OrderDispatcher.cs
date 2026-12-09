using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Dynamicweb.Ecommerce.Orders;

namespace WiserReview.DynamicWeb
{
    /// <summary>
    /// Builds the review-request webhook payload ("Multiple Product Order" format: one call per order,
    /// products in an "order" array) and sends it once per order.
    ///
    /// Payload keys (as mapped in the WiserReview webhook "Field mapping setup"):
    ///   email -> Email, first_name -> First Name, last_name -> Last Name, country -> Country,
    ///   order_id -> Order Id, products -> Product Array (turn on "Multiple product").
    /// "country" is the country of the shop language (da-DK -> DK) so WiserReview picks the email template by the
    /// language the customer shopped in; the customer's real country is in "customerCountry".
    /// Each product item: pid, pn, pu, piu, sku, vrntid (WiserReview reads these exact names; pid + pn + pu required).
    /// </summary>
    internal static class OrderDispatcher
    {
        /// <summary>Used by the notification subscribers: builds the payload now (needs the request context for URLs), sends in the background.</summary>
        public static void SendInBackground(Order order, WiserReviewSettings s, string source)
        {
            string json;
            if (!Prepare(order, s, source, out json)) return;
            var orderId = order.Id;
            Func<Task> send = async () =>
            {
                var ok = false;
                try { ok = await WiserReviewClient.SendOrderAsync(s, json).ConfigureAwait(false); }
                catch (Exception ex) { WiserReviewLog.Error("Order " + orderId + " send failed", ex); }
                finally { SentOrderStore.Complete(orderId, ok, source); }
            };
            // ASP.NET's background queue: IIS lets the send finish (up to 30 s) during an app pool recycle instead of killing it.
            // Outside IIS (no hosting environment) fall back to the thread pool. Either way the catch-up task covers a lost send.
            if (System.Web.Hosting.HostingEnvironment.IsHosted)
                System.Web.Hosting.HostingEnvironment.QueueBackgroundWorkItem(ct => send());
            else
                Task.Run(send);
        }

        /// <summary>Used by the scheduled catch-up task.</summary>
        public static bool SendNow(Order order, WiserReviewSettings s, string source)
        {
            string json;
            // quiet: the catch-up task sees the same ineligible orders every run; it logs a count instead of one line each
            if (!Prepare(order, s, source, out json, false)) return false;
            var ok = false;
            try { ok = WiserReviewClient.SendOrderAsync(s, json).GetAwaiter().GetResult(); }
            catch (Exception ex) { WiserReviewLog.Error("Order " + order.Id + " send failed", ex); }
            finally { SentOrderStore.Complete(order.Id, ok, source); }
            return ok;
        }

        private static bool Prepare(Order order, WiserReviewSettings s, string source, out string json, bool logSkips = true)
        {
            json = null;
            string reason;
            if (!IsEligible(order, s, out reason))
            {
                if (order != null && logSkips) WiserReviewLog.Info("Order " + order.Id + " skipped (" + source + "): " + reason);
                return false;
            }
            if (!SentOrderStore.TryReserve(order.Id)) return false;

            try
            {
                var payload = Build(order, s);
                var items = (List<object>)payload["products"];
                if (items.Count == 0)
                {
                    WiserReviewLog.Info("Order " + order.Id + " skipped (" + source + "): no product lines");
                    SentOrderStore.Complete(order.Id, false, source);
                    return false;
                }
                json = Json.Serialize(payload);
                return true;
            }
            catch (Exception ex)
            {
                WiserReviewLog.Error("Order " + order.Id + " payload failed", ex);
                SentOrderStore.Complete(order.Id, false, source);
                return false;
            }
        }

        public static bool IsEligible(Order o, WiserReviewSettings s, out string reason)
        {
            reason = null;
            if (o == null) { reason = "no order"; return false; }
            if (!s.Enabled) { reason = "add-in disabled"; return false; }
            if (!s.DryRun && string.IsNullOrWhiteSpace(s.OrderWebhookUrl)) { reason = "OrderWebhookUrl not set"; return false; }
            if (string.IsNullOrWhiteSpace(s.BaseUrl)) { reason = "BaseUrl not set (product links would be empty)"; return false; }
            if (s.OrderTrigger != "checkout" && s.OrderTrigger != "state") { reason = "OrderTrigger is not checkout or state"; return false; }
            if (s.OrderTrigger == "state" && string.IsNullOrWhiteSpace(s.OrderStateId)) { reason = "OrderTrigger=state but OrderStateId is empty"; return false; }
            if (o.IsCart) { reason = "is a cart"; return false; }
            if (!o.Complete) { reason = "not complete"; return false; }
            if (o.IsLedgerEntry) { reason = "ledger entry"; return false; }
            if (s.OrderShopIds.Count > 0 && !s.OrderShopIds.Contains(o.ShopId ?? "")) { reason = "shop " + o.ShopId + " not enabled"; return false; }
            if (string.IsNullOrWhiteSpace(Email(o))) { reason = "no valid customer email"; return false; }
            var completed = ProductMapper.ToDate((object)o.CompletedDate) ?? ProductMapper.ToDate((object)o.Date);
            if (completed.HasValue && completed.Value < s.SendOrdersCompletedAfter) { reason = "completed before SendOrdersCompletedAfter"; return false; }
            if (s.OrderTrigger == "state" && !string.Equals(o.StateId, s.OrderStateId, StringComparison.OrdinalIgnoreCase))
            { reason = "state " + o.StateId + " is not " + s.OrderStateId; return false; }
            return true;
        }

        private static readonly System.Text.RegularExpressions.Regex EmailRx =
            new System.Text.RegularExpressions.Regex(@"^[^@\s;,<>]+@[^@\s;,<>]+\.[^@\s;,<>]{2,}$");

        /// <summary>Customer e-mail, else delivery e-mail. "a@x.dk; b@x.dk" -> the first one. Empty when none looks valid.</summary>
        private static string Email(Order o)
        {
            foreach (var field in new[] { o.CustomerEmail, o.DeliveryEmail })
            {
                if (string.IsNullOrWhiteSpace(field)) continue;
                foreach (var part in field.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var e = part.Trim().Trim('<', '>');
                    if (EmailRx.IsMatch(e)) return e;
                }
            }
            return "";
        }

        /// <summary>(ISO code "da", culture "da-DK", country "DK") of a Dynamicweb language id; empty strings when unknown.
        /// Country is only returned when it is a 2-letter code (a culture like en-001 has none). Never throws.</summary>
        private static Tuple<string, string, string> OrderLanguage(string languageId)
        {
            if (string.IsNullOrEmpty(languageId)) return Tuple.Create("", "", "");
            try
            {
                var l = Dynamicweb.Ecommerce.Services.Languages.GetLanguage(languageId);
                if (l != null)
                {
                    var cc = (l.CountryCode ?? "").Trim().ToUpperInvariant();
                    if (cc.Length != 2 || !char.IsLetter(cc[0]) || !char.IsLetter(cc[1])) cc = "";
                    return Tuple.Create((l.Code ?? "").ToLowerInvariant(), l.Culture ?? "", cc);
                }
            }
            catch (Exception ex) { WiserReviewLog.Error("Language lookup failed for " + languageId, ex); }
            return Tuple.Create("", "", "");
        }

        public static Dictionary<string, object> Build(Order o, WiserReviewSettings s)
        {
            var first = (o.CustomerFirstName ?? "").Trim();
            var last = (o.CustomerSurname ?? "").Trim();
            var full = (o.CustomerName ?? "").Trim();
            if (full.Length == 0) full = (first + " " + last).Trim();
            if (full.Length == 0) full = (o.DeliveryName ?? "").Trim();
            if (full.Length == 0) full = (o.CustomerCompany ?? o.DeliveryCompany ?? "").Trim();   // B2B orders may only have a company
            if (first.Length == 0 && full.Length > 0) first = full.Split(' ')[0];

            var country = (!string.IsNullOrWhiteSpace(o.CustomerCountryCode) ? o.CustomerCountryCode : (o.DeliveryCountryCode ?? "")).Trim().ToUpperInvariant();
            var phone = !string.IsNullOrWhiteSpace(o.CustomerCell) ? o.CustomerCell : (o.CustomerPhone ?? "");

            var items = new List<object>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (OrderLine line in o.ProductOrderLines)
            {
                if (string.IsNullOrEmpty(line.ProductId) || !seen.Add(line.ProductId)) continue;
                if (s.ExcludeProductIds.Contains(line.ProductId)) continue;                       // freight, fees, gift cards ...
                if (s.MaxProductsPerOrder > 0 && items.Count >= s.MaxProductsPerOrder) break;      // very large B2B orders

                // one email lists each product once, even if ordered in several variants.
                // pid is the same in every language (Dynamicweb keys translations by ProductID + LanguageID); the name is read in the order's language.
                Dynamicweb.Ecommerce.Products.Product product = null;
                try { product = Dynamicweb.Ecommerce.Services.Products.GetProductById(line.ProductId, line.ProductVariantId ?? "", o.LanguageId ?? s.LanguageId); }
                catch (Exception ex) { WiserReviewLog.Error("Product lookup failed for " + line.ProductId, ex); }

                // WiserReview drops an item without pid, pn or pu, so always send a name
                var name = ProductMapper.Clean(product != null && !string.IsNullOrWhiteSpace(product.Name) ? product.Name : line.ProductName);
                if (name.Length == 0) name = ProductMapper.Clean(line.ProductName);
                if (name.Length == 0) name = !string.IsNullOrEmpty(line.ProductNumber) ? line.ProductNumber : line.ProductId;

                items.Add(new Dictionary<string, object>
                {
                    { "pid", line.ProductId },
                    { "pn", name },
                    { "pu", ProductMapper.ProductUrl(line.ProductId, line.ProductVariantId, s, o.LanguageId) },   // some products only open with their variant (404 without)
                    { "piu", product != null ? ProductMapper.ImageUrl(product, s) : "" },
                    { "sku", line.ProductNumber ?? "" },
                    { "vrntid", line.ProductVariantId ?? "" }
                });
            }

            var lang = OrderLanguage(o.LanguageId);
            // "languageCountry" is mapped to Country in WiserReview, so the email template is picked by the language the
            // customer shopped in (one country can have two languages, e.g. BE). WiserReview templates hold upper-case
            // ISO-2 country codes, so send one: TemplateCountryByLanguage if set, else the language's own country (da-DK -> DK).
            string languageCountry;
            if (s.TemplateCountryByLanguage == null || string.IsNullOrEmpty(o.LanguageId) || !s.TemplateCountryByLanguage.TryGetValue(o.LanguageId, out languageCountry))
                languageCountry = lang.Item3;

            double amount = 0;
            try { amount = o.Price != null ? o.Price.PriceWithVAT : 0; } catch { /* optional */ }

            return new Dictionary<string, object>
            {
                { "email", Email(o) },
                { "name", full },
                { "first_name", first },
                { "last_name", last },
                { "country", languageCountry ?? "" },   // mapped to Country: picks the email template by shop language; empty = default template
                { "customerCountry", country },
                { "phone", phone ?? "" },
                { "order_id", o.Id },
                { "orderAmount", Math.Round(amount, 2) },
                { "currency", o.CurrencyCode ?? "" },
                { "language", lang.Item1 },          // ISO language code of the shop the customer ordered in, e.g. "da"
                { "languageCulture", lang.Item2 },   // e.g. "da-DK"
                { "languageId", o.LanguageId ?? "" },
                { "languageCountry", languageCountry ?? "" },
                { "products", items }
            };
        }
    }
}
