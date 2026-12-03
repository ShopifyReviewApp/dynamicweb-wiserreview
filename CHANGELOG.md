# Changelog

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
