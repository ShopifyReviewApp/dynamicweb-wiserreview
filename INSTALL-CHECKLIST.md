# Before installing: questions to answer and confirm

Fill this in with the shop owner and the party hosting the Dynamicweb site, before the DLL is installed.
Each answer goes into a setting in `wiserreview.config`, or decides how the add-in is installed.

## A. Shop and Dynamicweb (shop owner)

| # | Question | Setting / why it matters |
|---|---|---|
| A1 | Exact Dynamicweb version on staging and live (Settings > System > About)? | Must match the version the DLL is built against (`DynamicwebEcommerceVersion`) |
| A2 | Which shop(s) should send review requests? Shop id(s)? | `OrderShopIds` |
| A3 | When should the review request start: at checkout, or when the order reaches a state (e.g. "Shipped")? State id on **live** (they can differ from staging)? | `OrderTrigger`, `OrderStateId` |
| A4 | Who sets that state: staff in the admin, an ERP import, or an automation? | The admin raises Dynamicweb's state-changed event; an import usually does not, and then the catch-up task sends within 15 minutes |
| A5 | Are there orders that never reach that state (click & collect, digital products, cancelled before shipping)? Should they get a review request? | Otherwise they are never sent |
| A6 | Longest normal time from order to shipped (back orders)? | `CatchUpDays` (must be longer) |
| A7 | Which languages does the shop use (Dynamicweb language id and culture, e.g. `LANG1` = `en-001`)? Which email template language should each one get? | `TemplateCountryByLanguage`, templates in WiserReview |
| A8 | Product detail page id per language website? | `ProductPageId`, `ProductPageIds` |
| A9 | Live shop URL (e.g. `https://www.shop.com`)? One domain per market/language? | `BaseUrl`, `BaseUrls` |
| A10 | Are product images in the product image fields, or only in a folder by naming pattern? | `ImagePattern` |
| A11 | Product ids that must never be in a review request: freight, fees, gift cards, samples, spare parts? | `ExcludeProductIds` |
| A12 | B2B orders: include them? Is there a maximum number of products per email for large orders? | `OrderShopIds` / `MaxProductsPerOrder` |
| A13 | Orders created outside the webshop (phone, ERP, B2B portal): should they get emails? Are they marked "complete" in Dynamicweb? | Only completed orders are sent |
| A14 | Go-live date: orders placed before it never get an email. | `SendOrdersCompletedAfter` (`yyyy-MM-dd`) |
| A15 | Returned or cancelled orders still get the email (no cancel in WiserReview). Is that acceptable? | Confirmation only |
| A16 | Privacy: customer name, email and order lines are sent to WiserReview. Is WiserReview covered in the privacy policy / data processing agreement? | Legal |

## B. Hosting and deployment (Dynamicweb or the hosting partner)

| # | Question | Why it matters |
|---|---|---|
| B1 | Who installs the DLL in `/Bin`, and what review does it need (security scan, conflict check)? How long does that take? | Planning |
| B2 | Can we get FTP or deployment access to **staging** `/Bin` only, so fixes can be tested without a new request each time? | Fewer rounds for your team |
| B3 | Is the application pool allowed to write to `/App_Data/WiserReview/` and `/Files/System/Log/WiserReview/`? | State and log files |
| B4 | Does the site run on more than one web server? Do scheduled tasks run on one server only? | Duplicate protection across servers |
| B5 | Is outgoing HTTPS to `api.wiserreview.com` allowed from the web server (firewall / proxy)? | All calls go there |
| B6 | Any other add-ins that subscribe to checkout complete or order state changed? | Conflict review (this add-in only reads the order) |
| B7 | Can the Dynamicweb scheduler run tasks every 15 minutes? | Product sync and catch-up |

## C. WiserReview side (WiserReview team)

| # | Item |
|---|---|
| C1 | Workspace id (`Wsid`) and API key (`ApiKey`) handed over privately, never by email in plain text |
| C2 | Plan includes the order webhook integration (Pro or higher) |
| C3 | Webhook created, **Multiple product** on, fields mapped: `email`, `first_name`, `last_name`, `country`, `order_id`, `products` |
| C4 | Review request automation: delay (e.g. 15 days), reminders, sender |
| C5 | One email template per language, each with the matching country; a default template for the rest |
| C6 | Domestic / international delay: off, or set deliberately (`country` carries the shop-language country) |

## D. Test plan (staging)

1. Install with `Enabled=true`, `DryRun=true`. Run the product sync by hand; check names, links and images in the log.
2. Set one test order (own email) to the trigger state; check the logged payload.
3. `DryRun=false`; check products in WiserReview, then send one test order and check the review request queue.
4. Set the state twice on the same order: only one request.
5. Leave it running for a few days; check the logs for errors before live.
