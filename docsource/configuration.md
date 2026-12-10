### Provider Setup

1. In the Infoblox NIOS web UI, navigate to **Administration > Administrators > Admins** and create a dedicated user account for the gateway plugin (e.g. `keyfactor-dns`).
2. Assign the user a role that grants WAPI access. The minimum permissions are:
   - Read on `zone_auth` (zone lookup)
   - Read/Write on `record:txt` for each zone used for ACME validation
3. Optionally restrict the role's permissions to a specific DNS View if your Grid uses split-horizon DNS.
4. Confirm WAPI is enabled on the Grid Master and note the WAPI version (Grid Manager > Help > About NIOS Documentation lists the supported WAPI versions).

### Example Configurations

**Standard production configuration:**

```json
{
  "Infoblox_Host": "infoblox.example.com",
  "Infoblox_Username": "keyfactor-dns",
  "Infoblox_Password": "your-wapi-password",
  "Infoblox_WapiVersion": "v2.12",
  "Infoblox_IgnoreSslErrors": "false"
}
```

**Lab Grid with self-signed certificate:**

```json
{
  "Infoblox_Host": "lab-infoblox.local",
  "Infoblox_Username": "keyfactor-dns",
  "Infoblox_Password": "your-wapi-password",
  "Infoblox_WapiVersion": "v2.12",
  "Infoblox_IgnoreSslErrors": "true"
}
```

`Infoblox_IgnoreSslErrors=true` disables TLS certificate validation against the Grid Master. Use only in non-production environments.

### DNS Views

By default the plugin operates against the Grid's default DNS view. In multi-view (split-horizon) Grids, public zones often live in a non-default view (for example an external/public view named `externo`). In that case zone lookups against the default view fail with *zone not found or not accessible*, and even if they succeeded the validation records would be written to the internal view where the public CA cannot resolve them.

Set `Infoblox_View` to the name of the view that holds the public zones. When set, the plugin threads `&view=<view>` through zone lookups, record search, and the post-create verification, and creates the TXT record in that view. Leave `Infoblox_View` blank to preserve the original single-view behavior (the Grid default view) — single-view deployments are unaffected.

**Multi-view configuration:**

```json
{
  "Infoblox_Host": "infoblox.example.com",
  "Infoblox_Username": "keyfactor-dns",
  "Infoblox_Password": "your-wapi-password",
  "Infoblox_WapiVersion": "v2.7",
  "Infoblox_View": "externo",
  "Infoblox_IgnoreSslErrors": "false"
}
```

> **WAPI version:** The configured `Infoblox_WapiVersion` must be less than or equal to the WAPI version supported by the Grid Master. The plugin defaults to `v2.12`; older NIOS releases support lower versions (for example a NIOS grid that supports WAPI `v2.7` requires `Infoblox_WapiVersion` to be set to `v2.7` or lower). Setting a version higher than the Grid supports causes WAPI calls to fail.

### Zone Discovery

The plugin uses the WAPI `zone_auth` endpoint to locate the authoritative zone for each target domain, then writes the `_acme-challenge` TXT record under that zone. If your Grid uses multiple DNS Views, set `Infoblox_View` so the lookup targets the correct view; otherwise the configured WAPI user's permissions determine which zones are visible.

### Record Ownership

The plugin only deletes TXT records it created. Other TXT records at the same name are left in place, whether they belong to another challenge in the same order (a certificate for `example.com` and `*.example.com` uses two values at `_acme-challenge.example.com`), another ACME client, or something unrelated.

- **Create:** existing records at the name are not touched. If a record with the same name and value already exists, it is reused instead of adding a duplicate.
- **Tagging:** each record the plugin creates has a WAPI `comment` of the form `keyfactor-acme:<hash>`, where the hash is derived from the challenge value. The value itself is not written to the comment.
- **Cleanup:** the plugin deletes the records it created during this enrollment. If it no longer has that list (for example the Gateway service restarted between creating and removing the record), it deletes records at that name tagged `keyfactor-acme:`. Untagged records are never deleted; if nothing matches, a record may be left behind, which is safer than deleting the wrong one.

> **Upgrading from 1.0.0:** records left behind by 1.0.0 have no tag, so this version never removes them. Delete stale `_acme-challenge` TXT records by hand if needed.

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

### Troubleshooting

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
