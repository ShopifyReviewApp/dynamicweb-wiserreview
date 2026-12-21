# Changelog

## 0.10.0 (pre-release)

- New scheduled task **WiserReview - Google review feeds**: writes one Google Merchant Center product review feed (XML, schema 2.5) per market in the new `ReviewFeeds` setting. Each feed has every published product review from WiserReview in the market's language (WiserReview's translation, or the original text when there is none), the product name in the market's Dynamicweb language, and the market's product link.
- Products are matched by GTIN (the standard EAN field, or a custom field named in `ReviewFeedGtinField`; only valid GTINs with a correct check digit), by product number (as SKU and, unless `ReviewFeedOfferIds=false`, as offer id), and by brand (manufacturer, or `ReviewFeedBrand`). Products with variants list all variant numbers and GTINs. A review of one variant links to that variant.
- Reviews are read through the WiserReview API (`/v1/authToken` + `/v1/reviews`) with the existing `ApiKey`. Unpublished reviews, reviews without text and reviews of products that do not exist (or are inactive) in the market's language are left out. The run logs the counts per market and warns under 50 reviews (Google's minimum for showing ratings).
- Files are written next to each other in `ReviewFeedFolder` (default `/Files/WiserReviewFeeds`) and replaced only when complete; on an API error the previous files stay.

## 0.9.6 (pre-release)

- `ImagePattern` accepts several patterns separated by `|`, e.g. `/Files/Images/{number}_1.jpg|/Files/Images/{number}_1.png`. The add-in uses the first pattern whose file exists on disk. When none exists, no image is sent instead of a broken link. A single pattern still works as before, now with the same existence check.
- Products with variants: when the main product has no image, the product sync uses the image of its default variant (or first variant), and the product link includes that variant. On some shops a product with variants has no image of its own and its page returns 404 without a VariantID.
- Changed links and images are re-sent automatically on the next product sync (the per-product fingerprint covers them).

## 0.9.5 (pre-release)

(0.9.4 added `[AddInActive(true)]`, which turned out to be already inherited and did not fix the dropdown; do not use 0.9.4.)

- Fix: the three scheduled task add-ins now carry `[AddInIgnore(false)]` and `[AddInLabel]`, like Dynamicweb's own tasks. `BaseScheduledTaskAddIn` is marked `[AddInIgnore(true)]` and that attribute is inherited, so without the override Dynamicweb skipped the tasks: they were missing from Settings > Integration > Scheduled tasks > Add. No other change.
- Checked against Dynamicweb's own `AddInManager`: the tasks now report ignore=False like Dynamicweb's built-in "Cleanup logs" task (0.9.3 reported ignore=True).

## 0.9.3 (pre-release)

- Product links in review requests include the ordered variant (`VariantID`): on some shops a product with variants returns 404 without it.

## 0.9.2 (pre-release)

- New optional setting `BaseUrls`: site root per language, for shops that run each market on its own domain (shop.dk, shop.de ...). Product links in review requests now open on the domain of the language the customer shopped in. Without it, behaviour is unchanged (`BaseUrl` for every language).
- Product sync links use the product page and domain of `LanguageId`.
- Settings template: lines to fill in are marked `>>>`, with the Dynamicweb admin path for each value.

## 0.9.1 (pre-release)

- Other order state changes (Packing, On hold …) are ignored silently instead of logging a skip line each time.
- README: requirements, who does what, settings reference, data sent, day-to-day, troubleshooting by log line, security and privacy, FAQ, build and verify.
- Release DLL checked: the 2 subscribers and 3 scheduled tasks are public with the right Dynamicweb base classes and attributes; references only Dynamicweb's stable assembly versions (Dynamicweb 9.0.0.0, Ecommerce 1.0.0.0).

## 0.9.0 (pre-release, for staging tests)

First build for Dynamicweb 9.20.1.

- Product sync: new and changed products every run (fingerprint per product, so ERP imports are caught). The first run sends everything. A full resend task is available for manual use.
- Review requests: sent when checkout completes or when the order reaches a chosen state (e.g. "Shipped"). A catch-up task covers missed events and failed sends.
- Email language follows the shop language (`country` = country of the order language).
- Safety: off and dry-run by default; nothing is sent for orders before the go-live date; one request per order; give-up after 5 failed attempts; circuit breakers when WiserReview is unreachable; no overlapping task runs.
- Privacy: state in `App_Data`; personal data masked in logs; logs kept 30 days.
- No third-party dependencies; compiled against Dynamicweb's NuGet packages only.

Not yet verified on a live Dynamicweb installation.
