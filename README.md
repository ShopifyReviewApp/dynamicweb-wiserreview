# WiserReview for Dynamicweb 9

A Dynamicweb 9 add-in (one DLL plus one settings file) that connects a Dynamicweb webshop to [WiserReview](https://wiserreview.com):

1. **Product sync**: new and changed products are sent to WiserReview (name, link, image, SKU, EAN, brand), so reviews attach to the right products.
2. **Review requests**: when an order completes, or reaches an order state you choose such as "Shipped", the order is sent to WiserReview. WiserReview then emails the customer a review request after the delay set in your WiserReview automation (e.g. 15 days).

> **Status: 0.9.1 pre-release.** Compiles cleanly against Dynamicweb 9.20.1 and is built by GitHub Actions. It has not yet run on a Dynamicweb installation: install it on **staging** first and follow the test plan in [INSTALL-CHECKLIST.md](INSTALL-CHECKLIST.md).

**Contents:** [Quick facts](#quick-facts) · [Requirements](#requirements) · [Who does what](#who-does-what) · [How it works](#how-it-works) · [Install](#install) · [Settings](#settings-wiserreviewconfig) · [Day to day](#day-to-day) · [Troubleshooting](#troubleshooting) · [Security and privacy](#security-and-privacy) · [Edge cases](#edge-cases-handled) · [FAQ](#faq) · [Build and verify](#build-and-verify)

## Quick facts

| | |
|---|---|
| What is installed | `WiserReview.DynamicWeb.dll` in `/Bin` (44 KB, no other DLLs) and `wiserreview.config` in `/Files/System/WiserReview/` |
| Dynamicweb changes | None: no database tables, templates, web.config or data changes. It only **reads** products and orders |
| Extension points used | Standard Dynamicweb 9 ones only: 2 notification subscribers, 3 scheduled task add-ins |
| Network | Outgoing HTTPS to `api.wiserreview.com` only. Nothing comes in |
| Default state | Off (`Enabled=false`) and test mode (`DryRun=true`): nothing is sent until you switch it on |
| Load | Light: one small request per order, plus a product check every 15 minutes that sends only changed products |
| Turn off instantly | Set `Enabled=false` in the settings file (no restart) |
| Remove | Delete the DLL and the WiserReview scheduled tasks |

## Requirements

- **Dynamicweb 9.x** with Ecommerce. Built against **9.20.1**. The DLL references Dynamicweb by its fixed assembly versions (Dynamicweb 9.0.0.0, Ecommerce 1.0.0.0), so it loads on other 9.x versions. Still, rebuild for the site's exact version (see [Build and verify](#build-and-verify)) and test on staging.
- .NET Framework 4.7.2 or newer on the server (standard for Dynamicweb 9.x).
- Someone who can copy a DLL to `/Bin`: the hosting partner, Dynamicweb, or FTP access.
- The application pool can write to `/App_Data/WiserReview/` and `/Files/System/Log/WiserReview/`. The folders are created automatically.
- Outgoing HTTPS (TLS 1.2) to `api.wiserreview.com`.
- A WiserReview workspace on a plan that includes the order webhook integration (**Pro** or higher).

## Who does what

| Who | What |
|---|---|
| **Shop owner** | Answers [INSTALL-CHECKLIST.md](INSTALL-CHECKLIST.md) section A (shop, trigger state, languages, go-live date). Approves the go-live |
| **Host / Dynamicweb** | Reviews and installs the DLL in `/Bin` (section B). Ideally gives staging `/Bin` access for test rounds |
| **Admin user** | Puts the settings file in place and adds 2 scheduled tasks (no developer needed) |
| **WiserReview** | Provides the workspace id, API key and webhook URL. Sets up the review email automation, delay and language templates (section C) |

## How it works

```
                Dynamicweb                                       WiserReview
 ┌───────────────────────────────────────────┐
 │ Products (incl. ERP imports)              │
 │   └─ [Task] Product sync, every 15 min ───┼── changed products ──►  products
 │       compares a fingerprint per product  │   (100 per call)
 │                                           │
 │ Order set to "Shipped" (or checkout done) │
 │   └─ [Event] state changed ───────────────┼── order + products ──►  review request queue
 │ [Task] Catch-up, every 15 min ────────────┤   (one call/order)      └─ email after N days
 │   sends anything the event missed/failed  │
 └───────────────────────────────────────────┘
```

| Extension point | Class | When |
|---|---|---|
| `NotificationSubscriber` on `Ecommerce.Order.State.Changed` | `WiserReviewOrderStateChangedSubscriber` | Order reaches `OrderStateId` (`OrderTrigger=state`) |
| `NotificationSubscriber` on `Ecommerce.Cart.CheckoutDoneOrderIsComplete` | `WiserReviewCheckoutDoneSubscriber` | Checkout completes (`OrderTrigger=checkout`) |
| `BaseScheduledTaskAddIn`: "WiserReview - Product sync (new and changed products)" | `WiserReviewProductSyncDeltaTask` | Every 15 min. The first run sends all products |
| `BaseScheduledTaskAddIn`: "WiserReview - Order review requests (catch-up)" | `WiserReviewOrderCatchUpTask` | Every 15 min |
| `BaseScheduledTaskAddIn`: "WiserReview - Product sync (full)" | `WiserReviewProductSyncFullTask` | Optional, by hand only: resends every product |

**Why the catch-up task:** the state-changed event fires when staff change the state in the admin. States written by an import, a send that fails, or a server restart are picked up by the catch-up within 15 minutes. Orders are never sent twice: sent order ids are recorded.

**Why fingerprints for products:** ERP / Data Integration imports often write products straight to the database without updating "last changed" dates. The sync compares what it would send now with what it last sent, so every change is caught, however it was made.

**What the add-in reads:** products (id, number, name, EAN, images, manufacturer, active, default shop) and completed orders (id, state, shop, language, dates, customer name/company/email/country/phone, amount, currency, product lines). It never writes to Dynamicweb.

## Install

Get `WiserReview.DynamicWeb.zip` from the [latest release](../../releases). It holds the DLL in `bin/` and the settings template in `Files/System/WiserReview/`.

**On staging first:**

1. Back up `/Bin`.
2. Copy `WiserReview.DynamicWeb.dll` to `/Bin`. The application restarts once (a few seconds), as with any DLL.
3. Download the settings template ([direct link](https://raw.githubusercontent.com/ShopifyReviewApp/dynamicweb-wiserreview/main/deploy/Files/System/WiserReview/wiserreview.config); also in the release zip) and copy it to `/Files/System/WiserReview/`. Lines marked `>>>` need your values. Fill in `Wsid`, `ApiKey`, `BaseUrl`, `LanguageId`, `ProductPageId`, the order trigger settings, and **`Enabled=true` with `DryRun=true`**.
4. In **Settings > Integration > Scheduled tasks**, add two tasks of type *Scheduled task add-in*:
   - **WiserReview - Product sync (new and changed products)**: every 15 minutes
   - **WiserReview - Order review requests (catch-up)**: every 15 minutes
5. Run the product sync once by hand. Open today's log in `/Files/System/Log/WiserReview/` and check the product names, links and images in the `DRY RUN` lines.
6. In WiserReview: **Integrations > Webhook "Fire review requests on new order events"** > create, and turn on **Multiple product**. Put the URL in `OrderWebhookUrl`.
7. Set `DryRun=false`. Run the product sync again and check that the products appear in WiserReview.
8. Send one order so WiserReview can "listen" and show the fields: set a test order with **your own email** to the trigger state, or run `tools/send-sample-order.sh <webhook-url>`. Map `email` → Email, `first_name` → First Name, `last_name` → Last Name, `country` → Country, `order_id` → Order Id, `products` → Product Array.
9. Set `SendOrdersCompletedAfter` to today, set a test order to the trigger state, and check the WiserReview review request queue. Set the same order's state again and check that only one request appears.

**On live:** same DLL, steps 1–5 and 7. Reuse the webhook (or create one for live), and set `SendOrdersCompletedAfter` to the go-live date.

**Update to a new version:** replace the DLL in `/Bin`. Settings, sent-order list and fingerprints are kept, so nothing is sent twice.

**Uninstall:** delete the DLL from `/Bin` and the WiserReview scheduled tasks. Optionally delete `/Files/System/WiserReview/`, `/Files/System/Log/WiserReview/` and `/App_Data/WiserReview/`.

## Settings (`wiserreview.config`)

Plain `key=value` lines. Edit them in Dynamicweb's file manager (**Files > System > WiserReview**). Changes apply on the next event or task run, with no restart.

| Key | Required | Meaning |
|---|---|---|
| `Enabled` | yes | `true` to run. `false` stops everything immediately |
| `DryRun` | yes | `true` = only log what would be sent. Use it on staging first |
| `Wsid` | yes | WiserReview workspace id (WiserReview > Settings > Workspace settings) |
| `ApiKey` | yes | WiserReview API key (same place). Needed for the product sync |
| `OrderWebhookUrl` | yes | The webhook URL from WiserReview (it carries the workspace and integration ids) |
| `BaseUrl` | yes | Public shop URL, no trailing slash, e.g. `https://www.shop.com` |
| `BaseUrls` | no | One domain per market: site root per language, e.g. `LANG1:https://shop.dk,LANG2:https://shop.de`. Product links in review emails then use the domain of the language the customer shopped in. Missing languages use `BaseUrl` |
| `LanguageId` | yes | Dynamicweb language for the product sync, e.g. `LANG1` |
| `ProductPageId` | yes | Page id with the Product Catalog app (product detail page), used for product links |
| `ProductPageIds` | | Product page per language website, `LANG1:123,LANG2:456`, so email links open in the customer's language |
| `ShopIds` | | Only sync products whose default shop is listed. Empty = all (recommended) |
| `ImagePattern` | | Image path when a product has no image field. Tokens `{number}` `{id}` `{variantid}`, e.g. `/Files/Images/Products/{number}_1.jpg`. Several patterns separated by `\|` are tried in order (e.g. `.jpg` then `.png`); the first file that exists is used, none = no image |
| `ReviewLanguage`, `ActiveOnly` | | Language code sent with products / sync active products only (default `true`) |
| `OrderTrigger` | yes | `state` (send when the order reaches `OrderStateId`) or `checkout` (send when checkout completes) |
| `OrderStateId` | with `state` | State id, e.g. the id of your "Shipped" state (see the order flow in the Ecommerce settings, ids like `OS1`) |
| `OrderShopIds` | | Only orders from these shops, e.g. `SHOP1`. Empty = all |
| `ExcludeProductIds` | | Product ids never put in a review request: freight, fees, gift cards, samples |
| `MaxProductsPerOrder` | | At most this many products per request (large B2B orders). `0` = all |
| `TemplateCountryByLanguage` | | Override the `country` sent per language, e.g. `LANG1:GB` (see [Email language](#email-language)) |
| `SendOrdersCompletedAfter` | yes | Go-live date, `yyyy-MM-dd`. Older orders are never sent. Empty or another format = **no order is sent** |
| `CatchUpDays` | | How many days back (by order date) the catch-up looks. Longer than your longest order-to-shipped time. Default `60` |
| `ReviewFeeds` | for feeds | Google review feeds, one per market: `MARKET\|LANGx\|lang\|https://shop.dk/products`, comma separated. See [Google review feeds](#google-review-feeds) |
| `ReviewFeedGtinField` | | Product field (EcomProducts column) with the real GTIN, checked before the standard EAN field |
| `ReviewFeedPublisher`, `ReviewFeedBrand` | | Publisher name in the feeds (default: `BaseUrl` host) / brand for products without a manufacturer |
| `ReviewFeedOfferIds` | | `true` (default) = product numbers are also sent as offer ids; set `false` if Merchant Center uses other ids |
| `ReviewFeedFolder` | | Public folder for the feed files. Default `/Files/WiserReviewFeeds` |

### Email language
WiserReview picks the review email template by the value mapped to **Country**. The add-in sends the **country of the shop language** the customer used (`da-DK` → `DK`) in `country`, so a Belgian customer shopping in French gets the French template. The customer's real country is sent as `customerCountry`. In WiserReview, give each language template the matching country, and keep a default template. Languages without a country (e.g. `en-001`) get the default, unless you set one with `TemplateCountryByLanguage`.

### Products, languages and variants
- Dynamicweb keeps one product id for all translations, so all reviews of a product collect in one place in WiserReview, whatever language it was bought in.
- In the review email, the product name is taken in the order's language, and with `ProductPageIds` the link is too.
- Variants are not synced separately: reviews are per main product. A product ordered in several variants appears once in the email.

### Google review feeds
The scheduled task **WiserReview - Google review feeds** (run once a day) writes one Google Merchant Center product review feed per market: `/Files/WiserReviewFeeds/google-reviews-<market>.xml`, XML schema 2.5.

- Each entry of `ReviewFeeds` is `MARKET|LANGx|lang|address`: a market code (used in the file name), the Dynamicweb language for product names, the review language, and the market's product page (links become `address?ProductID=…&VariantID=…`). The address's domain must be the domain of that market's Merchant Center account.
- Reviews come from the WiserReview API with the same `ApiKey`: all published product reviews, in the feed's language (WiserReview's translation, or the original text when there is none).
- Products are matched by GTIN (valid GTINs only), product number (SKU and offer id) and brand. Products with variants list every variant.
- In Merchant Center: **Products > Product reviews**, add a data source with a scheduled fetch of the feed URL. Google needs at least 50 reviews per feed before ratings show, and usually 2 to 4 weeks for the first review.
- Google's product ratings policy asks for reviews in their original language and each review in only one feed. Sending the same reviews translated to several markets is the shop's choice; check it against Google's current policy.

## Data sent

**Product sync**: `POST https://api.wiserreview.com/api/productWebhook?wsid=…`, header `x-wiserrw-api-key`, up to 100 products per call. Example: [`samples/product-sync.sample.json`](samples/product-sync.sample.json).

| Field | Content |
|---|---|
| `wsid`, `pid` | Workspace id, Dynamicweb product id |
| `pn`, `pu`, `piu` | Name, product link, image link |
| `arrsku`, `barcode`, `brand` | Product number, EAN, manufacturer |
| `shp`, `lang` | Shop URL, `ReviewLanguage` |

**Review request**: one `POST` per order to `OrderWebhookUrl`. Example: [`samples/order-webhook.sample.json`](samples/order-webhook.sample.json).

| Field | Content |
|---|---|
| `email` | Customer email (else delivery email), first valid address |
| `first_name`, `last_name`, `name` | Customer name. For B2B, falls back to the company name |
| `country` | Country of the shop language (template choice). `customerCountry` = real country |
| `phone` | Mobile, else phone |
| `order_id`, `orderAmount`, `currency` | Dynamicweb order id, total incl. VAT, currency |
| `language`, `languageCulture`, `languageId` | Shop language of the order, e.g. `da`, `da-DK`, `LANG2` |
| `products[]` | `pid`, `pn`, `pu`, `piu`, `sku`, `vrntid`, one per product |

## Day to day

- **Nothing to do.** The tasks run by themselves. New products appear in WiserReview within 15 minutes. Each order is sent when it reaches the trigger state, and the customer gets the email after the WiserReview delay.
- **Check health:** Settings > Integration > Scheduled tasks shows each task's last run and result. The log `/Files/System/Log/WiserReview/<date>.log` lists every send and WiserReview's answer. Runs with nothing to do write nothing.
- **Pause:** `Enabled=false`. Orders reaching the state while paused are sent by the catch-up after you switch it back on, as long as they are within `CatchUpDays`.
- **Resend all products:** run "WiserReview - Product sync (full)" by hand.

## Troubleshooting

| Log line | Meaning / fix |
|---|---|
| `Product sync skipped: add-in disabled` / `Order catch-up skipped: add-in disabled` | `Enabled` is not `true` |
| `Product sync skipped: Wsid/ApiKey missing` | Fill in `Wsid` and `ApiKey` |
| `Product sync: no products found for LanguageId …` | Wrong `LanguageId`: use one of the shop's language ids |
| `Order catch-up skipped: set SendOrdersCompletedAfter …` | Set the go-live date (`yyyy-MM-dd`) |
| `SendOrdersCompletedAfter '…' is not yyyy-MM-dd` | Wrong date format: no orders are sent until fixed |
| `OrderTrigger '…' is not checkout or state` / `… needs OrderStateId` | Fix the trigger settings |
| `Order … skipped (…): no valid customer email` | The order has no usable email. Nothing to do |
| `Order … skipped (…): completed before SendOrdersCompletedAfter` | An older order: intended |
| `Order … skipped (…): shop … not enabled` | The order is from a shop not in `OrderShopIds` |
| `order -> HTTP 200 {"status":"fail"…}` | WiserReview refused it: check that the webhook is mapped and **Multiple product** is on, and the plan |
| `products -> HTTP 401/403` | Wrong `ApiKey` or `Wsid` |
| `Order … given up after 5 failed attempts` | WiserReview refused it 5 times; see the lines above it |
| `… stopped early: … in a row failed` | WiserReview unreachable: check outgoing HTTPS. The next run continues |
| `Friendly URL failed …, using raw URL` | The link uses `Default.aspx?ID=…&ProductID=…`, which Dynamicweb redirects. It still works |
| Product links show the shop home page | `ProductPageId` not set |
| Images missing in WiserReview | Products have no image field and no `ImagePattern` matches an existing file. Add the missing extension or folder as another pattern, separated by `\|` |

## Security and privacy

- **API key:** stored only in `wiserreview.config`. IIS never serves `.config` files, so it cannot be downloaded. Hand it over privately, never in the repository or a plain email.
- **State files** (sent orders, failed attempts, product fingerprints) are kept in `/App_Data/WiserReview/`, which IIS never serves. Many Dynamicweb sites serve files under `/Files` to the web.
- **Logs** are under `/Files/System/Log/WiserReview/` so they can be read in the admin. Email addresses are masked (`j***@shop.com`), and name and phone values are replaced with `***`. Logs older than 30 days are deleted automatically.
- **Personal data sent to WiserReview:** customer name, email, country, phone, order id and lines, for the review request. The shop's privacy policy / data processing agreement should cover WiserReview.
- **Do not delete** `/App_Data/WiserReview/sent-orders.txt` on a live site: the catch-up would send recent orders again.
- No inbound endpoints, no admin pages, no database access except two read-only queries (product ids of a language; completed orders in a date window).

## Edge cases handled

| Situation | Behaviour |
|---|---|
| State set to "Shipped" twice, or both the event and the catch-up see the order | Sent once |
| Other state changes (Packing, On hold …) | Ignored silently |
| WiserReview down or slow | 3 attempts per call. The catch-up stops after 3 failed orders in a row and the product sync after 2 failed batches. Both continue on the next run |
| WiserReview keeps refusing an order (e.g. bad email) | Given up after 5 attempts and logged |
| No valid email, or several addresses in one field | Skipped / the first valid address is used |
| B2B order with only a company name | Company name is used |
| Freight, fee or gift-card lines | Leave them out with `ExcludeProductIds` |
| Same product in several variants | Listed once |
| Product deleted or renamed after the order | Name from the order line, then the product number |
| HTML or `&amp;` in product names | Cleaned |
| Spaces or æ/ø/å in image file names | URL-encoded |
| Settings file being saved while read | Previous settings are kept |
| Wrong date format, unknown trigger, `state` without `OrderStateId`, no `BaseUrl` | Nothing is sent and an error is logged, instead of guessing |
| More than one web server | State files are re-read when another server changed them |
| A task run takes longer than its interval | The next run is skipped, never doubled |
| Server restarts during a send | The send is allowed to finish; otherwise the catch-up sends it |
| Products only in another language | Not in the product sync (no name in the sync language); they reach WiserReview with their first order |

**Known limits**
- A returned or cancelled order still gets its review email: the WiserReview webhook has no cancel call.
- Products deleted in Dynamicweb stay in WiserReview.
- An order whose trigger state is set more than `CatchUpDays` after the order date is only sent if the state-changed event fires.

## FAQ

**Can it break checkout or the warehouse's status change?** No. Every event handler catches all errors. The order data is prepared in milliseconds, and the call to WiserReview runs in the background. If WiserReview is down, nothing in Dynamicweb notices; the catch-up sends later.

**Does it change orders or products?** No. It only reads.

**Will old customers get emails at go-live?** No. Orders before `SendOrdersCompletedAfter` are never sent, and with no date set, no order is sent at all.

**How fast do new products reach WiserReview?** Within 15 minutes (the task interval).

**When is the review email sent?** WiserReview sends it after the delay set in its automation, counted from when the order reached the trigger state.

**Do we need a developer for changes?** Only to install a new DLL. Everything else is in the settings file and the scheduled task list.

**Will it conflict with other add-ins?** It has no third-party dependencies (its own small JSON writer, no Newtonsoft), adds no web.config entries, and only subscribes to two events in read-only mode. Other subscribers on the same events run as before.

## Build and verify

Every [release](../../releases) is built by GitHub Actions ([`.github/workflows/build.yml`](.github/workflows/build.yml)) from the tagged source. It contains `WiserReview.DynamicWeb.dll`, `WiserReview.DynamicWeb.zip` and `SHA256SUMS.txt`. To check that a DLL was built from this code, compare `shasum -a 256 WiserReview.DynamicWeb.dll` (macOS/Linux) or `Get-FileHash WiserReview.DynamicWeb.dll` (Windows) with `SHA256SUMS.txt`.

Build it yourself with the .NET SDK 6 or newer, on Windows, macOS or Linux:

```
dotnet build src/WiserReview.DynamicWeb/WiserReview.DynamicWeb.csproj -c Release
# -> src/WiserReview.DynamicWeb/bin/Release/net472/WiserReview.DynamicWeb.dll
```

For another Dynamicweb 9 version, set `DynamicwebEcommerceVersion` in the `.csproj` (Dynamicweb 9.x.y = Dynamicweb.Ecommerce 1.x.y) and rebuild. The Dynamicweb NuGet packages are compile-time references only. The output is the single DLL.

**Source layout:** `src/WiserReview.DynamicWeb/`:
- `OrderSubscribers.cs`: events
- `ScheduledTasks.cs`: tasks
- `OrderDispatcher.cs`: order payload and rules
- `ProductMapper.cs`: product payload
- `WiserReviewClient.cs`: HTTP
- `SentOrderStore.cs`: duplicate protection
- `WiserReviewSettings.cs`: settings
- `WiserReviewLog.cs`: logging
- `Json.cs`: JSON writer

## Support

WiserReview support, from the WiserReview dashboard. See [CHANGELOG.md](CHANGELOG.md) for what changed in each version.
