## Overview

The Infoblox NIOS DNS Provider plugin enables automated DNS-based domain validation for Keyfactor certificate lifecycle management through Infoblox NIOS DNS. This plugin integrates with the Infoblox WAPI to automatically create, verify, and delete DNS TXT records required for domain validation during certificate issuance and renewal.

## Features

- Basic-authenticated WAPI access against the Grid Master
- Configurable WAPI version (e.g. `v2.12`) to match the deployed NIOS release
- Automatic zone discovery via WAPI zone lookup
- Optional DNS view targeting for multi-view Grids, so validation records can be created in and validated against a non-default (e.g. external/public) view
- Deletes only the TXT records it created; other records at the same name are left in place
- Optional TLS verification bypass for lab Grids using self-signed certificates

## Requirements

- An Infoblox NIOS Grid with WAPI enabled on the Grid Master
- A Grid user with WAPI permissions on the target DNS view and zones, including read access to `zone_auth` and write access to `record:txt`
- Network reachability from the gateway server to the Grid Master on HTTPS/443
- A WAPI version supported by the Grid Master (NIOS 8.x and later typically support `v2.10` and above)
