<h1 align="center" style="border-bottom: none">
    Infoblox NIOS DNS Provider
</h1>

<p align="center">
  <!-- Badges -->
<img src="https://img.shields.io/badge/integration_status-pilot-3D1973?style=flat-square" alt="Integration Status: pilot" />
<a href="https://github.com/Keyfactor/Infoblox NIOS DNS Plugin/actions/workflows/keyfactor-starter-workflow.yml"><img src="https://github.com/Keyfactor/Infoblox NIOS DNS Plugin/actions/workflows/keyfactor-starter-workflow.yml/badge.svg" alt="Build" /></a>
<a href="https://github.com/Keyfactor/Infoblox NIOS DNS Plugin/releases"><img src="https://img.shields.io/github/v/release/Keyfactor/Infoblox NIOS DNS Plugin?style=flat-square" alt="Release" /></a>
<img src="https://img.shields.io/github/issues/Keyfactor/Infoblox NIOS DNS Plugin?style=flat-square" alt="Issues" />
<img src="https://img.shields.io/github/downloads/Keyfactor/Infoblox NIOS DNS Plugin/total?style=flat-square&label=downloads&color=28B905" alt="GitHub Downloads (all assets, all releases)" />
</p>

<p align="center">
  <!-- TOC -->
  <a href="#support">
    <b>Support</b>
  </a>
  ·
  <a href="#requirements">
    <b>Requirements</b>
  </a>
  ·
  <a href="#installation">
    <b>Installation</b>
  </a>
  ·
  <a href="#license">
    <b>License</b>
  </a>
  ·
  <a href="https://github.com/orgs/Keyfactor/repositories?q=dnsplugin">
    <b>Related Integrations</b>
  </a>
</p>

## Overview

The Infoblox NIOS DNS Provider plugin enables automated DNS-based domain validation for Keyfactor certificate lifecycle management through Infoblox NIOS DNS. This plugin integrates with the Infoblox WAPI to automatically create, verify, and delete DNS TXT records required for domain validation during certificate issuance and renewal.

## Features

- Automated DNS TXT record creation and deletion in Infoblox NIOS
- Configurable DNS propagation timeouts and retry behavior
- Basic-authenticated WAPI access against the Grid Master
- Configurable WAPI version (e.g. `v2.12`) to match the deployed NIOS release
- Automatic zone discovery via WAPI zone lookup
- Optional TLS verification bypass for lab Grids using self-signed certificates

## Requirements

### Keyfactor Platform
- Keyfactor AnyCA Gateway REST **26.2 or later** (DNS validation support was added in AnyCA Gateway 26.2)
- A gateway product that supports DNS-01 domain validation (ACME REST Gateway, DigiCert, Sectigo, etc.)

### Infoblox NIOS Requirements

- An Infoblox NIOS Grid with WAPI enabled on the Grid Master
- A Grid user with WAPI permissions on the target DNS view and zones, including read access to `zone_auth` and write access to `record:txt`
- Network reachability from the gateway server to the Grid Master on HTTPS/443
- A WAPI version supported by the Grid Master (NIOS 8.x and later typically support `v2.10` and above)

### Runtime Requirements
- .NET 10.0 runtime (provided by the gateway server)
- Network connectivity to the Infoblox Grid Master WAPI endpoint (HTTPS/443)

## Installation

This plugin is installed alongside any Keyfactor gateway server that supports DNS-01 domain validation (ACME REST Gateway, DigiCert, Sectigo, etc.). The same DLL works with every supported gateway.

> See the official Keyfactor AnyCA Gateway REST installation documentation for the authoritative install instructions: **<TBD link from Sarah Duncan>**. The steps below are a general guide; defer to the official docs if they diverge.

### 1. Download the Plugin

Download the latest release from the [Releases](https://github.com/Keyfactor/Infoblox NIOS DNS Plugin/releases) page.

### 2. Copy the plugin DLLs to the gateway's Extensions folder

On the server hosting your gateway, unzip the release and copy the contents of the `net10.0` directory into the gateway's `Extensions` folder.

**Windows** (example path — substitute the gateway product folder for your install):

```text
C:\Program Files\Keyfactor\<GatewayName>\AnyGatewayREST\net10.0\Extensions\
```

**Linux**:

```text
/opt/keyfactor/<gateway-name>/AnyGatewayREST/net10.0/Extensions/
```

Replace `<GatewayName>` (or `<gateway-name>` on Linux) with the gateway you are installing into (e.g. `AcmeGwDns`, `DigiCert`, `Sectigo`).

### 3. Restart the gateway service

Restart the AnyGatewayREST Windows service for the gateway you installed the plugin into so the Extensions folder is rescanned.

## Configuration

After installing the plugin DLL into the gateway's Extensions folder, configure a new DNS Provider entry in the AnyCA Gateway REST UI and select **Infoblox NIOS** as the provider type. See the official Keyfactor AnyCA Gateway REST documentation for the canonical UI walkthrough: **<TBD link from Sarah Duncan>**.

### Infoblox NIOS Setup

1. In the Infoblox NIOS web UI, navigate to **Administration > Administrators > Admins** and create a dedicated user account for the gateway plugin (e.g. `keyfactor-dns`).
2. Assign the user a role that grants WAPI access. The minimum permissions are:
   - Read on `zone_auth` (zone lookup)
   - Read/Write on `record:txt` for each zone used for ACME validation
3. Optionally restrict the role's permissions to a specific DNS View if your Grid uses split-horizon DNS.
4. Confirm WAPI is enabled on the Grid Master and note the WAPI version (Grid Manager > Help > About NIOS Documentation lists the supported WAPI versions).

### Configuration Parameters

| Parameter | Description | Required | Example |
|-----------|-------------|----------|---------|
| `Infoblox_Host` | Hostname or IP address of the Infoblox Grid Master that exposes WAPI. | Yes | `infoblox.example.com` |
| `Infoblox_Username` | Infoblox WAPI username. The user must have permission to read zones and create/delete TXT records. | Yes | `keyfactor-dns` |
| `Infoblox_Password` | Password for the WAPI user. | Yes | ` ` |
| `Infoblox_WapiVersion` | Infoblox WAPI version to target (e.g. v2.12). Must be supported by the Grid Master. | No | `v2.12` |
| `Infoblox_IgnoreSslErrors` | Set to 'true' to skip TLS certificate validation when calling WAPI. Use only against self-signed lab Grids; not recommended for production. | No | `false` |
| `Infoblox_View` | DNS view to create and validate records in (e.g. an external/public view such as 'externo'). Threaded through zone lookups, record search, and record creation. Leave blank to use the Grid's default view; single-view deployments are unaffected. | No | ` ` |
| `PropagationWaitSeconds` | Seconds to wait for DNS propagation between record creation and verification | No | `60` |
| `MaxWaitSeconds` | Maximum total seconds to wait for DNS propagation before failing | No | `300` |
| `RetryAttempts` | Number of retry attempts for transient API errors | No | `3` |

### Example Configuration

**Standard production configuration:**

```json
{
  "Infoblox_Host": "infoblox.example.com",
  "Infoblox_Username": "keyfactor-dns",
  "Infoblox_Password": "your-wapi-password",
  "Infoblox_WapiVersion": "v2.12",
  "Infoblox_IgnoreSslErrors": "false",
  "PropagationWaitSeconds": 30,
  "MaxWaitSeconds": 120,
  "RetryAttempts": 3
}
```

**Lab Grid with self-signed certificate:**

```json
{
  "Infoblox_Host": "lab-infoblox.local",
  "Infoblox_Username": "keyfactor-dns",
  "Infoblox_Password": "your-wapi-password",
  "Infoblox_WapiVersion": "v2.12",
  "Infoblox_IgnoreSslErrors": "true",
  "PropagationWaitSeconds": 30,
  "MaxWaitSeconds": 120
}
```

`Infoblox_IgnoreSslErrors=true` disables TLS certificate validation against the Grid Master. Use only in non-production environments.

## Usage

### Automatic Domain Validation

Once configured, the plugin automatically handles DNS validation during certificate enrollment and renewal:

1. **Record Creation**: Plugin creates a DNS TXT record with the validation challenge
2. **Propagation Wait**: Plugin waits for DNS propagation (configurable timeout)
3. **Verification**: Plugin verifies the record exists on Infoblox NIOS nameservers
4. **Cleanup**: Plugin deletes the validation record after successful validation

### DNS Views

By default the plugin operates against the Grid's default DNS view. In multi-view (split-horizon) Grids, public zones often live in a non-default view (for example an external/public view named `externo`). In that case zone lookups against the default view fail with *zone not found or not accessible*, and even if they succeeded the validation records would be written to the internal view where the public CA cannot resolve them.

Set `Infoblox_View` to the name of the view that holds the public zones. When set, the plugin threads `&view=<view>` through zone lookups, record search, and the post-create verification, and creates the TXT record in that view. Leave `Infoblox_View` blank to preserve the original single-view behavior (the Grid default view) — single-view deployments are unaffected.

> **WAPI version:** The configured `Infoblox_WapiVersion` must be less than or equal to the WAPI version supported by the Grid Master. The plugin defaults to `v2.12`; older NIOS releases support lower versions (for example a NIOS grid that supports WAPI `v2.7` requires `Infoblox_WapiVersion` to be set to `v2.7` or lower). Setting a version higher than the Grid supports causes WAPI calls to fail.

### Zone Discovery

The plugin uses the WAPI `zone_auth` endpoint to locate the authoritative zone for each target domain, then writes the `_acme-challenge` TXT record under that zone. If your Grid uses multiple DNS Views, set `Infoblox_View` so the lookup targets the correct view; otherwise the configured WAPI user's permissions determine which zones are visible.

### Testing Connectivity

Test WAPI access using `curl`:

```bash
# Replace HOST, USER, PASS, WAPI_VER as needed
HOST=infoblox.example.com
USER=keyfactor-dns
PASS=your-wapi-password
WAPI_VER=v2.12

# Verify the user can query zones
curl -k -u "$USER:$PASS" "https://$HOST/wapi/$WAPI_VER/zone_auth?_max_results=5"

# Create a test TXT record
curl -k -u "$USER:$PASS" -X POST \
  -H "Content-Type: application/json" \
  -d '{"name":"_acme-challenge.example.com","text":"test-value","ttl":60}' \
  "https://$HOST/wapi/$WAPI_VER/record:txt"
```

## Troubleshooting

### Common Issues

**Authentication Failures**

Symptom: `WAPI returned 401 Unauthorized`

- Verify the username and password are correct and the account is not locked
- Confirm the user role grants WAPI access — having Grid Manager UI access alone is not sufficient
- Check whether the Grid is configured to require MFA — WAPI basic auth does not support MFA flows; an exempted service account is required

**Insufficient Permissions**

Symptom: `WAPI returned 403 Forbidden` on record creation

- Confirm the user role includes write access to `record:txt` for the target zone
- If using multiple DNS Views, verify the role's DNS View scope covers the zone
- Some Grid configurations require explicit permissions per zone — set role permissions at the zone level rather than only at the global level

**Zone Not Found**

Symptom: `Authoritative zone not found for example.com`

- Confirm the zone exists in the targeted DNS View on the Grid Master
- Check that the WAPI user has read access to `zone_auth` records for that view
- If the zone is delegated, verify the gateway is targeting the correct authoritative Grid

**TLS Errors**

Symptom: `SSL/TLS certificate validation failed`

- Production Grids should present a trusted certificate. If you control the Grid, install a certificate signed by a CA the gateway server trusts
- For lab Grids, set `Infoblox_IgnoreSslErrors` to `true` — this skips certificate validation

### Logging

Enable debug logging in the gateway's logging configuration:

```json
{
  "Logging": {
    "LogLevel": {
      "Keyfactor.Extensions.DomainValidator.Infoblox": "Debug"
    }
  }
}
```

## Support

The Infoblox NIOS DNS Provider plugin is open source and there is **no SLA**. Keyfactor will address issues as resources become available. Keyfactor customers may request escalation by opening a support ticket through their Keyfactor representative.

### Resources

- [Infoblox NIOS Documentation](https://docs.infoblox.com/space/NAG8)
- [Report Issues](https://github.com/Keyfactor/Infoblox NIOS DNS Plugin/issues)
- [Discussions](https://github.com/Keyfactor/Infoblox NIOS DNS Plugin/discussions)

> To report a problem or suggest a new feature, use the **[Issues](../../issues)** tab. If you want to contribute actual bug fixes or proposed enhancements, use the **[Pull requests](../../pulls)** tab.

## License

Apache License 2.0, see [LICENSE](LICENSE).

## Related Integrations

See all [Keyfactor DNS Provider plugins](https://github.com/orgs/Keyfactor/repositories?q=dnsplugin).
