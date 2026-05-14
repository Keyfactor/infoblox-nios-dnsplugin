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

### Zone Discovery

The plugin uses the WAPI `zone_auth` endpoint to locate the authoritative zone for each target domain, then writes the `_acme-challenge` TXT record under that zone. If your Grid uses multiple DNS Views, the configured WAPI user's permissions determine which zones are visible.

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
