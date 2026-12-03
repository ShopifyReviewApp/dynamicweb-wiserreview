# WiserReview for Dynamicweb 9

A Dynamicweb 9 add-in that connects a Dynamicweb webshop to [WiserReview](https://wiserreview.com):

1. **Product sync**: scheduled tasks send the product catalogue (name, URL, image, SKU, EAN, brand) to WiserReview, so reviews attach to the right products.
2. **Review requests**: when an order is completed (or reaches an order state you choose, such as "Shipped"), the order is sent to WiserReview, and WiserReview emails the customer a review request after the delay set in your WiserReview automation.

> Status: pre-release. Built for Dynamicweb 9.20.1. Not yet compiled or tested on a live installation.

## What it adds to a site

| Item | Where |
|---|---|
| `WiserReview.DynamicWeb.dll` | `/Bin` |
| Settings file `wiserreview.config` | `/Files/System/WiserReview/` |
| Logs | `/Files/System/Log/WiserReview/<date>.log` |
| Sent-order list (prevents duplicate emails) | `/Files/System/WiserReview/sent-orders.txt` |
| Product fingerprints (what was last sent) | `/Files/System/WiserReview/product-sync-hashes.txt` |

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

## Build

Requirements: .NET SDK 6 or newer (any OS). The NuGet packages are referenced as compile-time only (`ExcludeAssets="runtime"`), so no Dynamicweb DLLs are copied to the output.

```
cd src/WiserReview.DynamicWeb
dotnet build -c Release
# output: bin/Release/net472/WiserReview.DynamicWeb.dll
```

For a Dynamicweb version other than 9.20.1, set `DynamicwebEcommerceVersion` in the `.csproj` (Dynamicweb 9.x.y = Dynamicweb.Ecommerce 1.x.y).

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

**Uninstall:** delete the DLL from `/Bin` and the WiserReview scheduled tasks. The `/Files/System/WiserReview` folder can be deleted too.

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
| `TemplateCountryByLanguage` | Optional override for the `country` sent per language, e.g. `LANG1:GB` |
| `SendOrdersCompletedAfter` | Go-live date. Older orders are never sent |
| `CatchUpDays` | How many days back the catch-up task looks (use about 30 with `OrderTrigger=state`) |

## Data sent

**Product sync**: `POST https://api.wiserreview.com/api/productWebhook?wsid=…`, header `x-wiserrw-api-key`, up to 100 products per call. See `samples/product-sync.sample.json`.

**Review request**: one `POST` per order to the webhook URL. See `samples/order-webhook.sample.json`. It contains the customer's email, name, country and phone, the order id, amount and currency, the order language, and one item per product (`pid`, `pn`, `pu`, `piu`, `sku`, `vrntid`).

### Product ids and languages
Dynamicweb keeps one ProductID for all translations of a product. `pid` is always that id, so all reviews collect on one product. The product name is taken in the order's language, and with `ProductPageIds` the product URL is too.

### Email language
WiserReview chooses the email template by the value mapped to **Country**. The add-in puts the country of the shop language in `country`, so the email follows the language the customer shopped in, not where they live. The customer's real country is sent as `customerCountry`. The value is the country of the order language's culture (`da-DK` → `DK`), or the value from `TemplateCountryByLanguage`. Give each language template in WiserReview the matching country. Languages without a country (e.g. `en-001`) get the default template.

## Support
Contact WiserReview support from the WiserReview dashboard.
