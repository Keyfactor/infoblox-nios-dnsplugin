// Copyright 2025 Keyfactor
// Licensed under the Apache License, Version 2.0
using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Keyfactor.Logging;
using Microsoft.Extensions.Logging;

namespace Keyfactor.Extensions.DomainValidator.Infoblox
{
    internal class InfobloxDnsProvider
    {
        private static readonly ILogger DefaultLogger = LogHandler.GetClassLogger<InfobloxDnsProvider>();
        private readonly ILogger _logger;

        private readonly string _host;
        private readonly string _username;
        private readonly string _password;
        private readonly string _wapiVersion;
        private readonly string _view;
        private readonly HttpClient _httpClient;
        private readonly JsonSerializerOptions _jsonOptions;

        public InfobloxDnsProvider(string host, string username, string password, string wapiVersion = "2.12", bool ignoreSslErrors = false, string view = null)
            : this(host, username, password, wapiVersion, view, CreateHandler(ignoreSslErrors))
        {
        }

        private static HttpMessageHandler CreateHandler(bool ignoreSslErrors)
        {
            var handler = new HttpClientHandler();
            if (ignoreSslErrors)
            {
                handler.ServerCertificateCustomValidationCallback = (sender, cert, chain, sslPolicyErrors) => true;
            }
            return handler;
        }

        // Test seam: lets unit tests substitute the WAPI with a fake handler.
        internal InfobloxDnsProvider(string host, string username, string password, string wapiVersion, string view, HttpMessageHandler handler, ILogger logger = null)
        {
            _logger = logger ?? DefaultLogger;
            _host = NormalizeHost(host ?? throw new ArgumentNullException(nameof(host)));
            _username = username ?? throw new ArgumentNullException(nameof(username));
            _password = password ?? throw new ArgumentNullException(nameof(password));
            _wapiVersion = NormalizeWapiVersion(wapiVersion);
            _view = string.IsNullOrWhiteSpace(view) ? null : view.Trim();

            _httpClient = new HttpClient(handler)
            {
                BaseAddress = new Uri($"{_host}/wapi/v{_wapiVersion}/")
            };

            _logger.LogInformation("[Infoblox] Using WAPI {BaseAddress} as {Username}, DNS view {View}",
                _httpClient.BaseAddress, _username, ViewForLog);

            var authValue = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{_username}:{_password}"));
            _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", authValue);

            _jsonOptions = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            };
        }

        internal const string DefaultWapiVersion = "2.12";

        /// <summary>
        /// Turns the Infoblox_Host setting into the base URL of the Grid Master.
        /// Accepts a hostname or IP ("grid.example.com", "10.0.0.5", "grid:8443"), which gets https://,
        /// or an http(s) URL. Trailing slashes are removed. Anything else throws an ArgumentException
        /// that names the setting, instead of the UriFormatException a bare hostname used to cause.
        /// </summary>
        internal static string NormalizeHost(string host)
        {
            var raw = host?.Trim() ?? "";
            // Decide on the scheme before removing slashes: "https://" alone must not become "https:".
            var hasScheme = raw.Contains("://", StringComparison.Ordinal);
            var trimmed = raw.TrimEnd('/');
            if (string.IsNullOrEmpty(trimmed))
                throw new ArgumentException("Infoblox_Host is required");

            var candidate = hasScheme ? trimmed : "https://" + trimmed;

            if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
                throw new ArgumentException($"Infoblox_Host '{trimmed}' is not a valid hostname, IP address, or URL");

            if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
                throw new ArgumentException($"Infoblox_Host '{trimmed}' must use https:// (or http://), not {uri.Scheme}://");

            if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                throw new ArgumentException($"Infoblox_Host '{trimmed}' must not contain a query or fragment");

            return candidate;
        }

        /// <summary>
        /// Accepts "2.12" or "v2.12" (the form the WAPI URL shows) and returns "2.12".
        /// Blank means the default.
        /// </summary>
        internal static string NormalizeWapiVersion(string wapiVersion)
        {
            var trimmed = wapiVersion?.Trim().TrimStart('v', 'V');
            return string.IsNullOrEmpty(trimmed) ? DefaultWapiVersion : trimmed;
        }

        // Appends &view=<view> (or ?view=<view>) to a WAPI query when a non-default
        // view is configured. When no view is configured, the URL is returned unchanged
        // so behavior matches single-view deployments that rely on the default view.
        private string WithView(string url)
        {
            if (string.IsNullOrWhiteSpace(_view))
                return url;

            var separator = url.Contains('?') ? "&" : "?";
            return $"{url}{separator}view={Uri.EscapeDataString(_view)}";
        }

        // Comment written on every TXT record this plugin creates. The suffix is a short
        // hash of the value, so cleanup can tell our records apart from records other
        // tools (or other ACME clients) keep at the same name.
        internal const string OwnershipTagPrefix = "keyfactor-acme:";

        // _refs of the records this instance created, keyed by record name. Cleanup
        // deletes these first; the ownership tag is only a fallback for when this map
        // was lost (for example the validator was rebuilt between stage and cleanup).
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _createdRefs =
            new ConcurrentDictionary<string, ConcurrentDictionary<string, byte>>(StringComparer.OrdinalIgnoreCase);

        internal static string OwnershipTag(string txtValue)
        {
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(txtValue ?? string.Empty));
            return OwnershipTagPrefix + Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
        }

        // The view the record lands in: WAPI uses the Grid's default view when none is given.
        private string ViewForLog => string.IsNullOrWhiteSpace(_view) ? "default" : _view;

        private static string Abbreviate(string value) =>
            string.IsNullOrEmpty(value) || value.Length <= 8 ? value : value.Substring(0, 8) + "...";

        public async Task<bool> CreateRecordAsync(string recordName, string txtValue)
        {
            try
            {
                var cleanName = recordName.TrimEnd('.');

                var zoneName = await FindAuthoritativeZoneAsync(cleanName);
                _logger.LogDebug("[Infoblox] Found authoritative zone: {ZoneName} for record: {RecordName}", zoneName, cleanName);

                var zoneExists = await VerifyZoneExistsAsync(zoneName);
                if (!zoneExists)
                {
                    var errorMsg = $"Infoblox zone '{zoneName}' not found or not accessible. Cannot create DNS record '{cleanName}'. Please verify the zone exists in Infoblox and is configured as an authoritative zone.";
                    _logger.LogError("[Infoblox] {ErrorMessage}", errorMsg);
                    throw new InvalidOperationException(errorMsg);
                }

                // Existing TXT records at this name are left alone: other values may belong to
                // another challenge in the same order (apex + wildcard share a name), another
                // ACME client, or a non-ACME use of the name.
                var existing = await SearchTxtRecordsAsync(cleanName);
                var sameValue = existing.FirstOrDefault(r => r.Text == txtValue);
                if (sameValue != null)
                {
                    _logger.LogInformation(
                        "[Infoblox] Reusing existing TXT record {RecordName} = {Value} in zone {ZoneName}, view {View} (ref {RecordRef}, {Ownership})",
                        cleanName, Abbreviate(txtValue), zoneName, ViewForLog, sameValue.Ref,
                        sameValue.Comment == OwnershipTag(txtValue) ? "created by this plugin; will be deleted at cleanup" : "not created by this plugin; will be kept");
                    // Only take ownership of a reused record if it carries our tag; an untagged
                    // record was created by something else and must not be deleted on cleanup.
                    if (sameValue.Comment == OwnershipTag(txtValue))
                        TrackCreated(cleanName, sameValue.Ref);
                    return true;
                }
                _logger.LogDebug("[Infoblox] {Count} other TXT record(s) at {RecordName} left in place", existing.Count, cleanName);

                var payload = new
                {
                    name = cleanName,
                    text = txtValue,
                    ttl = 60,
                    view = string.IsNullOrWhiteSpace(_view) ? "default" : _view,
                    comment = OwnershipTag(txtValue)
                };

                var json = JsonSerializer.Serialize(payload, _jsonOptions);
                _logger.LogDebug("[Infoblox] Creating TXT record {RecordName} with value {Value}", cleanName, Abbreviate(txtValue));

                var request = new HttpRequestMessage(HttpMethod.Post, "./record:txt");
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");

                var response = await _httpClient.SendAsync(request);
                var result = await response.Content.ReadAsStringAsync();

                _logger.LogDebug("[Infoblox] Status: {StatusCode}", response.StatusCode);
                _logger.LogTrace("[Infoblox] Response: {Response}", result);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogError(
                        "[Infoblox] WAPI rejected creation of TXT record '{RecordName}' in zone '{ZoneName}'. Status: {StatusCode}. Response: {Response}",
                        cleanName, zoneName, (int)response.StatusCode, result);
                    throw new InvalidOperationException(
                        $"Infoblox WAPI returned {(int)response.StatusCode} ({response.StatusCode}) creating TXT record '{cleanName}' in zone '{zoneName}': {result}. " +
                        "Verify the credentials, WAPI version, and SSL configuration.");
                }

                var createdRef = ParseCreatedRef(result);
                if (createdRef != null)
                    TrackCreated(cleanName, createdRef);
                else
                    _logger.LogWarning("[Infoblox] WAPI did not return a reference for the new TXT record at {RecordName}; cleanup will rely on the ownership tag", cleanName);

                // Quick sanity check that Infoblox stored the record. Whether DNS serves it is
                // checked by the ACME plugin before the challenge is submitted.
                var verifySuccess = await VerifyRecordExists(cleanName, txtValue);
                if (verifySuccess)
                {
                    _logger.LogInformation(
                        "[Infoblox] Created TXT record {RecordName} = {Value} in zone {ZoneName}, view {View}, TTL {Ttl}s (ref {RecordRef}); WAPI read-back found it. {OtherCount} other TXT record(s) at the name left in place. DNS visibility is checked separately by the ACME plugin",
                        cleanName, Abbreviate(txtValue), zoneName, ViewForLog, payload.ttl, createdRef ?? "(none returned)", existing.Count);
                }
                else
                {
                    _logger.LogError("[Infoblox] Record creation returned success, but verification failed for {RecordName}", cleanName);
                    throw new InvalidOperationException($"Infoblox record verification failed for {cleanName}. Record was created but could not be found when querying back.");
                }

                return true;
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Infoblox] DNS provider error");
                throw new InvalidOperationException($"Infoblox DNS provider error: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Deletes the TXT records at <paramref name="recordName"/> that this plugin created.
        /// Records created by anything else are never deleted. Returns true when nothing of
        /// ours is left at the name (including when there was nothing to delete).
        /// </summary>
        public async Task<bool> DeleteRecordAsync(string recordName)
        {
            try
            {
                var cleanName = recordName.TrimEnd('.');

                List<string> refs;
                if (_createdRefs.TryRemove(cleanName, out var tracked) && !tracked.IsEmpty)
                {
                    refs = tracked.Keys.ToList();
                    _logger.LogDebug("[Infoblox] Deleting {Count} TXT record(s) created for {RecordName}", refs.Count, cleanName);
                }
                else
                {
                    // Nothing tracked by this instance: fall back to records carrying our tag.
                    var tagged = (await SearchTxtRecordsAsync(cleanName))
                        .Where(r => r.Comment != null && r.Comment.StartsWith(OwnershipTagPrefix, StringComparison.Ordinal))
                        .ToList();
                    if (tagged.Count == 0)
                    {
                        _logger.LogWarning(
                            "[Infoblox] No TXT records created by this plugin were found at {RecordName}; nothing deleted",
                            cleanName);
                        return true;
                    }
                    _logger.LogInformation(
                        "[Infoblox] Deleting {Count} TXT record(s) at {RecordName} tagged '{Tag}*'",
                        tagged.Count, cleanName, OwnershipTagPrefix);
                    refs = tagged.Select(r => r.Ref).ToList();
                }

                foreach (var recordRef in refs)
                {
                    var deleteResponse = await _httpClient.DeleteAsync("./" + recordRef);
                    var result = await deleteResponse.Content.ReadAsStringAsync();

                    _logger.LogDebug("[Infoblox] Delete TXT: {StatusCode} - {Result}", deleteResponse.StatusCode, result);

                    // Already gone (deleted by hand, or by an earlier cleanup) is fine.
                    if (deleteResponse.StatusCode == System.Net.HttpStatusCode.NotFound)
                    {
                        _logger.LogInformation("[Infoblox] TXT record {RecordRef} at {RecordName} was already deleted", recordRef, cleanName);
                        continue;
                    }

                    if (!deleteResponse.IsSuccessStatusCode)
                    {
                        _logger.LogError(
                            "[Infoblox] WAPI failed to delete TXT record '{RecordRef}' for '{RecordName}'. Status: {StatusCode}. Response: {Response}",
                            recordRef, cleanName, (int)deleteResponse.StatusCode, result);
                        throw new InvalidOperationException(
                            $"Infoblox WAPI returned {(int)deleteResponse.StatusCode} ({deleteResponse.StatusCode}) deleting TXT record '{recordRef}' for '{cleanName}': {result}. " +
                            "Verify the credentials, WAPI version, and SSL configuration.");
                    }

                    _logger.LogInformation("[Infoblox] Deleted TXT record {RecordRef} at {RecordName}", recordRef, cleanName);
                }

                return true;
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Infoblox] Error deleting TXT record for {RecordName}", recordName);
                throw new InvalidOperationException($"Infoblox DNS provider error deleting TXT record for {recordName}: {ex.Message}", ex);
            }
        }

        private void TrackCreated(string recordName, string recordRef)
        {
            if (string.IsNullOrEmpty(recordRef))
                return;
            _createdRefs.GetOrAdd(recordName, _ => new ConcurrentDictionary<string, byte>())[recordRef] = 0;
        }

        // WAPI answers a successful POST with the new object's reference as a JSON string.
        private static string ParseCreatedRef(string body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                return doc.RootElement.ValueKind == JsonValueKind.String ? doc.RootElement.GetString() : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        internal sealed class TxtRecord
        {
            public string Ref { get; set; }
            public string Text { get; set; }
            public string Comment { get; set; }
        }

        private async Task<List<TxtRecord>> SearchTxtRecordsAsync(string recordName)
        {
            var searchUrl = WithView($"./record:txt?name={Uri.EscapeDataString(recordName)}&_return_fields%2B=comment");
            var response = await _httpClient.GetAsync(searchUrl);
            var body = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError(
                    "[Infoblox] WAPI search for TXT records at '{RecordName}' failed. Status: {StatusCode}. Response: {Response}",
                    recordName, (int)response.StatusCode, body);
                throw new InvalidOperationException(
                    $"Infoblox WAPI returned {(int)response.StatusCode} ({response.StatusCode}) searching for TXT records at '{recordName}': {body}. " +
                    "Verify the credentials, WAPI version, and SSL configuration.");
            }

            var records = new List<TxtRecord>();
            using var doc = JsonDocument.Parse(body);
            foreach (var record in doc.RootElement.EnumerateArray())
            {
                if (!record.TryGetProperty("_ref", out var refProperty) || string.IsNullOrEmpty(refProperty.GetString()))
                {
                    _logger.LogWarning("[Infoblox] TXT record at {RecordName} has no _ref; ignoring it", recordName);
                    continue;
                }
                records.Add(new TxtRecord
                {
                    Ref = refProperty.GetString(),
                    Text = record.TryGetProperty("text", out var t) ? t.GetString() : null,
                    Comment = record.TryGetProperty("comment", out var c) ? c.GetString() : null
                });
            }
            return records;
        }

        private async Task<string> FindAuthoritativeZoneAsync(string recordName)
        {
            if (string.IsNullOrWhiteSpace(recordName))
                return string.Empty;

            var parts = recordName.TrimEnd('.').Split('.');
            if (parts.Length < 2)
                return recordName;

            for (int i = 1; i < parts.Length - 1; i++)
            {
                var candidateZone = string.Join(".", parts.Skip(i));
                _logger.LogDebug("[Infoblox] Checking if zone exists: {ZoneName}", candidateZone);

                if (await VerifyZoneExistsAsync(candidateZone))
                {
                    _logger.LogDebug("[Infoblox] Found authoritative zone: {ZoneName}", candidateZone);
                    return candidateZone;
                }
            }

            var fallbackZone = string.Join(".", parts.Skip(parts.Length - 2));
            _logger.LogDebug("[Infoblox] No specific zone found, using fallback: {ZoneName}", fallbackZone);
            return fallbackZone;
        }

        private async Task<bool> VerifyZoneExistsAsync(string zoneName)
        {
            try
            {
                var zoneUrl = WithView($"zone_auth?fqdn={Uri.EscapeDataString(zoneName)}");
                var response = await _httpClient.GetAsync(zoneUrl);

                if (!response.IsSuccessStatusCode)
                {
                    // A non-2xx here is a real WAPI error (auth, WAPI version, SSL), NOT a
                    // "zone doesn't exist" — WAPI returns 200 with an empty array for an
                    // absent zone. Surfacing it prevents the failure from masquerading as
                    // "zone not found" further up the call.
                    var body = await response.Content.ReadAsStringAsync();
                    _logger.LogError(
                        "[Infoblox] WAPI zone lookup for '{ZoneName}' failed. Status: {StatusCode}. Response: {Response}",
                        zoneName, (int)response.StatusCode, body);
                    throw new InvalidOperationException(
                        $"Infoblox WAPI returned {(int)response.StatusCode} ({response.StatusCode}) looking up zone '{zoneName}': {body}. " +
                        "Verify the credentials, WAPI version, and SSL configuration.");
                }

                var json = await response.Content.ReadAsStringAsync();
                using var zoneDoc = JsonDocument.Parse(json);
                var zones = zoneDoc.RootElement;
                var zoneExists = zones.GetArrayLength() > 0;

                _logger.LogDebug("[Infoblox] Zone {ZoneName} exists: {ZoneExists}", zoneName, zoneExists);
                return zoneExists;
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Infoblox] Error verifying zone '{ZoneName}'", zoneName);
                throw new InvalidOperationException(
                    $"Infoblox WAPI error verifying zone '{zoneName}': {ex.Message}. " +
                    "Verify the host, credentials, WAPI version, and SSL configuration.", ex);
            }
        }

        private async Task<bool> VerifyRecordExists(string recordName, string expectedValue)
        {
            try
            {
                var searchUrl = WithView($"./record:txt?name={Uri.EscapeDataString(recordName)}");
                var response = await _httpClient.GetAsync(searchUrl);

                if (!response.IsSuccessStatusCode)
                {
                    var body = await response.Content.ReadAsStringAsync();
                    _logger.LogError(
                        "[Infoblox] WAPI verification query for TXT record '{RecordName}' failed. Status: {StatusCode}. Response: {Response}",
                        recordName, (int)response.StatusCode, body);
                    throw new InvalidOperationException(
                        $"Infoblox WAPI returned {(int)response.StatusCode} ({response.StatusCode}) verifying TXT record '{recordName}': {body}. " +
                        "Verify the credentials, WAPI version, and SSL configuration.");
                }

                var json = await response.Content.ReadAsStringAsync();
                using var recordDoc = JsonDocument.Parse(json);
                var records = recordDoc.RootElement;

                foreach (var record in records.EnumerateArray())
                {
                    if (record.TryGetProperty("text", out var textProperty))
                    {
                        var text = textProperty.GetString();
                        if (text == expectedValue)
                        {
                            return true;
                        }
                    }
                }

                return false;
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Infoblox] Error verifying record '{RecordName}'", recordName);
                throw new InvalidOperationException(
                    $"Infoblox WAPI error verifying TXT record '{recordName}': {ex.Message}. " +
                    "Verify the credentials, WAPI version, and SSL configuration.", ex);
            }
        }
    }
}
