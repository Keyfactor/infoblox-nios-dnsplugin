# Changelog

## 1.1.0

- Creating a challenge record no longer deletes the other TXT records at the same name. Previously, every TXT record at `_acme-challenge.<domain>` was deleted first, which removed other challenges in the same order (apex plus wildcard), other ACME clients' records, and unrelated records.
- An existing record with the same name and value is reused instead of duplicated.
- Records the plugin creates are tagged with a WAPI comment (`keyfactor-acme:<hash>`), and cleanup deletes only records this plugin created. Untagged records are never deleted.
- Cleanup of a record that has already been removed now succeeds instead of reporting a failure.
- Removed the fixed 1-second wait after creating a record; DNS visibility is checked by the ACME plugin. 
- Added unit tests.

## 1.0.0

Initial release of the Infoblox NIOS DNS Provider plugin — DNS-01 domain validation for the Keyfactor AnyCA Gateway REST via the Infoblox NIOS WAPI.

- DNS-01 domain validation: automatic creation, verification, and cleanup of `_acme-challenge` TXT records on an Infoblox Grid via the WAPI REST API
- Automatic authoritative zone discovery using the WAPI `zone_auth` endpoint
- Basic-authenticated WAPI access against the Grid Master with a configurable WAPI version (`Infoblox_WapiVersion`, default `v2.12`)
- DNS view awareness (`Infoblox_View`): target a non-default (e.g. external/public) DNS view on multi-view / split-horizon Grids. When set, the view is threaded through zone lookups, record search, record creation, and post-create verification; leave blank to use the Grid's default view (single-view deployments are unaffected).
- Optional TLS verification bypass (`Infoblox_IgnoreSslErrors`) for lab Grids using self-signed certificates.
