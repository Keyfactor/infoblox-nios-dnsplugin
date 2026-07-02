# Changelog

## 1.0.0

Initial release of the Infoblox NIOS DNS Provider plugin — DNS-01 domain validation for the Keyfactor AnyCA Gateway REST via the Infoblox NIOS WAPI.

- DNS-01 domain validation: automatic creation, verification, and cleanup of `_acme-challenge` TXT records on an Infoblox Grid via the WAPI REST API
- Automatic authoritative zone discovery using the WAPI `zone_auth` endpoint
- Basic-authenticated WAPI access against the Grid Master with a configurable WAPI version (`Infoblox_WapiVersion`, default `v2.12`)
- DNS view awareness (`Infoblox_View`): target a non-default (e.g. external/public) DNS view on multi-view / split-horizon Grids. When set, the view is threaded through zone lookups, record search, record creation, and post-create verification; leave blank to use the Grid's default view (single-view deployments are unaffected).
- Optional TLS verification bypass (`Infoblox_IgnoreSslErrors`) for lab Grids using self-signed certificates.
