# Changelog

## 0.9.0 (pre-release, for staging tests)

First build for Dynamicweb 9.20.1.

- Product sync: new and changed products every run (fingerprint per product, so ERP imports are caught). The first run sends everything. A full resend task is available for manual use.
- Review requests: sent when checkout completes or when the order reaches a chosen state (e.g. "Shipped"). A catch-up task covers missed events and failed sends.
- Email language follows the shop language (`country` = country of the order language).
- Safety: off and dry-run by default; nothing is sent for orders before the go-live date; one request per order; give-up after 5 failed attempts; circuit breakers when WiserReview is unreachable; no overlapping task runs.
- Privacy: state in `App_Data`; personal data masked in logs; logs kept 30 days.
- No third-party dependencies; compiled against Dynamicweb's NuGet packages only.

Not yet verified on a live Dynamicweb installation.
