# WiserReview for Dynamicweb 9

A Dynamicweb 9 add-in that connects a Dynamicweb webshop to [WiserReview](https://wiserreview.com):

1. **Product sync**: scheduled tasks send the product catalogue (name, URL, image, SKU, EAN, brand) to WiserReview, so reviews attach to the right products.
2. **Review requests**: when an order is completed (or reaches an order state you choose, such as "Shipped"), the order is sent to WiserReview, and WiserReview emails the customer a review request after the delay set in your WiserReview automation.

> Status: **0.9.0 pre-release** for Dynamicweb 9.20.1. It compiles cleanly against the Dynamicweb 9.20.1 packages. It has not yet run on a Dynamicweb installation, so test it on staging first (see [INSTALL-CHECKLIST.md](INSTALL-CHECKLIST.md)).
>
> Before installing, answer the questions in **[INSTALL-CHECKLIST.md](INSTALL-CHECKLIST.md)**.

## What it adds to a site

| Item | Where |
|---|---|
| `WiserReview.DynamicWeb.dll` | `/Bin` |
| Settings file `wiserreview.config` | `/Files/System/WiserReview/` |
| Logs (personal data masked, kept 30 days) | `/Files/System/Log/WiserReview/<date>.log` |
| State: sent orders, failed attempts, product fingerprints | `/App_Data/WiserReview/` (never served by IIS) |

The settings file is a `.config` file, which IIS never serves, so the API key cannot be downloaded. State files are in `App_Data` because some sites serve `/Files` to the web. **Do not delete `/App_Data/WiserReview/sent-orders.txt` on a live site**: the catch-up task would send recent orders again.

It does **not** add database tables, change templates or web.config, or modify Dynamicweb data. It only reads products and orders and sends them over HTTPS to `api.wiserreview.com`.

## How it hooks into Dynamicweb

Only standard Dynamicweb 9 extension points are used:

| Extension point | Class | Purpose |
|---|---|---|
| `NotificationSubscriber` on `Ecommerce.Cart.CheckoutDoneOrderIsComplete` | `WiserReviewCheckoutDoneSubscriber` | Send the order when checkout completes (`OrderTrigger=checkout`) |
| `NotificationSubscriber` on `Ecommerce.Order.State.Changed` | `WiserReviewOrderStateChangedSubscriber` | Send the order when it reaches `OrderStateId` (`OrderTrigger=state`) |
| `BaseScheduledTaskAddIn` | `WiserReviewProductSyncDeltaTask` | New and changed products (every 15 min). The first run sends all products |
| `BaseScheduledTaskAddIn` | `WiserReviewProductSyncFullTask` | Resend all products. Run by hand only, if ever needed |
| `BaseScheduledTaskAddIn` | `WiserReviewOrderCatchUpTask` | Resends orders that were missed or failed (e.g. every 15 min) |

### Safety
- **Off by default.** `Enabled=false` and `DryRun=true`. In dry-run mode the add-in only writes the payloads it would send to the log.
- **Never breaks checkout or order handling.** Every subscriber catches all exceptions. The HTTP call runs on a background thread, never on the checkout or admin request.
- **No emails to old customers.** Orders completed before `SendOrdersCompletedAfter` are never sent. If it is empty, no order is sent at all.
- **One email per order.** Sent order ids are recorded, so the event, the catch-up task and retries cannot send an order twice.
- **Retries:** at most 3 attempts per call, with a short back-off. Client errors (4xx) are not retried.
- **Settings reload** automatically when the file changes. No restart is needed.

## Download

Every release on GitHub (Releases) has:
- `WiserReview.DynamicWeb.dll`
- `WiserReview.DynamicWeb.zip`, which contains the DLL in `bin/`, the settings template in `Files/System/WiserReview/`, and the docs
- `SHA256SUMS.txt`

Releases are built by GitHub Actions from the tagged source (`.github/workflows/build.yml`). To confirm a DLL was built from this code, compare its SHA-256 with `SHA256SUMS.txt`, or build it yourself as below.

## Build

Requirements: .NET SDK 6 or newer (Windows, macOS or Linux). The Dynamicweb NuGet packages are compile-time references only (`ExcludeAssets="runtime"`). The output is a single DLL, with no Dynamicweb or third-party DLLs.

```
dotnet build src/WiserReview.DynamicWeb/WiserReview.DynamicWeb.csproj -c Release
# output: src/WiserReview.DynamicWeb/bin/Release/net472/WiserReview.DynamicWeb.dll
```

For a Dynamicweb version other than 9.20.1, set `DynamicwebEcommerceVersion` in the `.csproj` (Dynamicweb 9.x.y = Dynamicweb.Ecommerce 1.x.y) and rebuild.

## Install

1. Back up `/Bin`.
2. Copy `WiserReview.DynamicWeb.dll` to `/Bin`. The application restarts once.
3. Copy `deploy/Files/System/WiserReview/wiserreview.config` to `/Files/System/WiserReview/` and fill it in (see below). Keep `DryRun=true`.
4. In **Settings > Integration > Scheduled tasks**, add two WiserReview tasks:
   - Product sync (new and changed products): every 15 minutes. Its first run sends all products. After that it sends only new products and products whose data changed, including changes made by ERP imports. It compares each product with what it last sent, so it does not depend on "last updated" dates.
   - Order review requests (catch-up): every 15 minutes
   - "Product sync (full)" is optional. Add it unscheduled and run it by hand only if everything must be resent.
5. Run the product sync once by hand and check the log for the product names, URLs and images.
6. In WiserReview, go to **Integrations > Webhook "Fire review requests on new order events"**, create a webhook and turn on **Multiple Product Order**. Copy the URL to `OrderWebhookUrl`.
7. Set `DryRun=false` and `Enabled=true`. Run the product sync again and confirm the products appear in WiserReview.
8. Send one test order (or run `tools/send-sample-order.sh <webhook-url>` with your own email in the sample) so WiserReview shows the fields. Map them: `email` → Email, `first_name` → First Name, `last_name` → Last Name, `country` → Country, `order_id` → Order Id, `products` → Product Array (with **Multiple product** on).
9. Set `SendOrdersCompletedAfter` to the go-live date.

**Uninstall:** delete the DLL from `/Bin` and the WiserReview scheduled tasks. The `/Files/System/WiserReview` and `/App_Data/WiserReview` folders can be deleted too.

## Settings (`wiserreview.config`)

| Key | Meaning |
|---|---|
| `Enabled` / `DryRun` | Master switch / log only, do not send |
| `Wsid`, `ApiKey` | WiserReview > Settings > Workspace settings |
| `OrderWebhookUrl` | URL of the WiserReview order webhook |
| `BaseUrl` | Public shop URL, no trailing slash |
| `LanguageId` | Dynamicweb language used for the product sync (e.g. `LANG1`) |
| `ShopIds` | Optional: only sync products whose default shop is listed |
| `ProductPageId` | Page that holds the Product Catalog app (used for product URLs) |
| `ProductPageIds` | Optional: product page per language, `LANG1:123,LANG2:456`, so emails link to the product in the customer's language |
| `ImagePattern` | Fallback image path when a product has no image field. Tokens: `{number}` `{id}` `{variantid}` |
| `OrderTrigger` | `checkout` or `state` |
| `OrderStateId` | Order state that triggers the email when `OrderTrigger=state` (e.g. your "Shipped" state id) |
| `OrderShopIds` | Optional: only orders from these shops |
| `ExcludeProductIds` | Product ids never put in a review request (freight, fees, gift cards, samples) |
| `MaxProductsPerOrder` | At most this many products per review request (large B2B orders). `0` = all |
| `TemplateCountryByLanguage` | Optional override for the `country` sent per language, e.g. `LANG1:GB` |
| `SendOrdersCompletedAfter` | Go-live date, `yyyy-MM-dd`. Older orders are never sent. Empty or another format: no order is sent |
| `CatchUpDays` | How many days back (by order date) the catch-up task looks. Keep it longer than your longest order-to-shipped time. Default 60 |

## Edge cases handled

| Situation | Behaviour |
|---|---|
| Status set to "Shipped" twice, or the event and the catch-up both see the order | Sent once (sent-order list) |
| WiserReview down or slow | 3 attempts per call. The catch-up stops after 3 failed orders in a row and the product sync after 2 failed batches. Both continue next run |
| WiserReview keeps rejecting an order (e.g. bad email) | Given up after 5 attempts and logged, not retried every 15 minutes |
| Order with no valid email, or several emails in one field | Skipped / the first valid address is used |
| B2B order with only a company name | Company name is used as the name |
| Freight, fee or gift-card product lines | Leave them out with `ExcludeProductIds` |
| Same product ordered in several variants | Listed once |
| Product deleted or renamed after the order | Name from the order line, then product number |
| Product name with HTML or `&amp;` | Cleaned |
| File names with spaces or æ/ø/å | URL-encoded |
| Settings file being saved while read | Previous settings are kept |
| Wrong date format, unknown `OrderTrigger`, `state` without `OrderStateId`, no `BaseUrl` | Orders are not sent and an error is logged, instead of guessing |
| More than one web server | State files are re-read when another server changed them |
| A task run takes longer than its interval | The next run is skipped, never doubled |
| Server restarts during a send | The send is allowed to finish; otherwise the catch-up resends it |
| Products only in another language | Skipped by the product sync (no name in the sync language); they still reach WiserReview with their first order |

Known limits:
- A returned or cancelled order still gets its review email: WiserReview's webhook has no cancel call.
- Products deleted in Dynamicweb stay in WiserReview.
- If an order's "Shipped" state is set more than `CatchUpDays` after the order date *and* the state-changed event did not fire, it is not sent.

## Data sent

**Product sync**: `POST https://api.wiserreview.com/api/productWebhook?wsid=…`, header `x-wiserrw-api-key`, up to 100 products per call. See `samples/product-sync.sample.json`.

**Review request**: one `POST` per order to the webhook URL. See `samples/order-webhook.sample.json`. It contains the customer's email, name, country and phone, the order id, amount and currency, the order language, and one item per product (`pid`, `pn`, `pu`, `piu`, `sku`, `vrntid`).

### Product ids and languages
Dynamicweb keeps one ProductID for all translations of a product. `pid` is always that id, so all reviews collect on one product. The product name is taken in the order's language, and with `ProductPageIds` the product URL is too.

### Email language
WiserReview chooses the email template by the value mapped to **Country**. The add-in puts the country of the shop language in `country`, so the email follows the language the customer shopped in, not where they live. The customer's real country is sent as `customerCountry`. The value is the country of the order language's culture (`da-DK` → `DK`), or the value from `TemplateCountryByLanguage`. Give each language template in WiserReview the matching country. Languages without a country (e.g. `en-001`) get the default template.

## Support
Contact WiserReview support from the WiserReview dashboard.
