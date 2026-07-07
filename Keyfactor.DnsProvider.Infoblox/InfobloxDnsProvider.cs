// Copyright 2025 Keyfactor
// Licensed under the Apache License, Version 2.0
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Keyfactor.Logging;
using Microsoft.Extensions.Logging;

namespace Keyfactor.Extensions.DomainValidator.Infoblox
{
    internal class InfobloxDnsProvider
    {
        private static readonly ILogger _logger = LogHandler.GetClassLogger<InfobloxDnsProvider>();

        private readonly string _host;
        private readonly string _username;
        private readonly string _password;
        private readonly string _wapiVersion;
        private readonly string _view;
        private readonly HttpClient _httpClient;
        private readonly JsonSerializerOptions _jsonOptions;

        public InfobloxDnsProvider(string host, string username, string password, string wapiVersion = "2.12", bool ignoreSslErrors = false, string view = null)
        {
            _host = host?.TrimEnd('/') ?? throw new ArgumentNullException(nameof(host));
            _username = username ?? throw new ArgumentNullException(nameof(username));
            _password = password ?? throw new ArgumentNullException(nameof(password));
            _wapiVersion = wapiVersion ?? "2.12";
            _view = string.IsNullOrWhiteSpace(view) ? null : view.Trim();

            var handler = new HttpClientHandler();
            if (ignoreSslErrors)
            {
                handler.ServerCertificateCustomValidationCallback = (sender, cert, chain, sslPolicyErrors) => true;
            }

            _httpClient = new HttpClient(handler)
            {
                BaseAddress = new Uri($"{_host}/wapi/v{_wapiVersion}/")
            };

            var authValue = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{_username}:{_password}"));
            _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", authValue);

            _jsonOptions = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            };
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

                var searchUrl = WithView($"./record:txt?name={Uri.EscapeDataString(cleanName)}");
                _logger.LogDebug("[Infoblox] Searching for existing records at: {SearchUrl}", searchUrl);

                var searchResponse = await _httpClient.GetAsync(searchUrl);
                _logger.LogDebug("[Infoblox] Search response status: {StatusCode}", searchResponse.StatusCode);

                if (searchResponse.IsSuccessStatusCode)
                {
                    var searchJson = await searchResponse.Content.ReadAsStringAsync();
                    using var searchDoc = JsonDocument.Parse(searchJson);
                    var records = searchDoc.RootElement;
                    var recordCount = records.GetArrayLength();
                    _logger.LogDebug("[Infoblox] Found {RecordCount} existing records", recordCount);

                    foreach (var record in records.EnumerateArray())
                    {
                        if (!record.TryGetProperty("_ref", out var refProperty))
                        {
                            _logger.LogWarning("[Infoblox] Record does not have _ref property");
                            continue;
                        }

                        var recordRef = "./" + refProperty.GetString();
                        if (string.IsNullOrEmpty(recordRef))
                        {
                            _logger.LogWarning("[Infoblox] Record _ref is null or empty");
                            continue;
                        }

                        try
                        {
                            _logger.LogDebug("[Infoblox] Attempting to delete record with ref: {RecordRef}", recordRef);
                            var deleteResponse = await _httpClient.DeleteAsync(recordRef);
                            var deleteResult = await deleteResponse.Content.ReadAsStringAsync();

                            _logger.LogDebug("[Infoblox] Delete response: {StatusCode}, Body: {Body}",
                                deleteResponse.StatusCode, deleteResult);

                            if (!deleteResponse.IsSuccessStatusCode)
                            {
                                _logger.LogWarning("[Infoblox] Failed to delete record {RecordRef}: {StatusCode} - {Response}",
                                    recordRef, deleteResponse.StatusCode, deleteResult);
                            }
                        }
                        catch (Exception deleteEx)
                        {
                            _logger.LogError(deleteEx, "[Infoblox] Exception while deleting record {RecordRef}", recordRef);
                        }
                    }
                }
                else
                {
                    var searchErrorBody = await searchResponse.Content.ReadAsStringAsync();
                    _logger.LogWarning("[Infoblox] Search for existing records failed: {StatusCode}, Response: {Response}",
                        searchResponse.StatusCode, searchErrorBody);
                }

                var payload = new
                {
                    name = cleanName,
                    text = txtValue,
                    ttl = 60,
                    view = string.IsNullOrWhiteSpace(_view) ? "default" : _view
                };

                var json = JsonSerializer.Serialize(payload, _jsonOptions);
                _logger.LogDebug("[Infoblox] Creating new TXT record. Payload: {Payload}", json);

                var request = new HttpRequestMessage(HttpMethod.Post, "./record:txt");
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");

                _logger.LogTrace("[Infoblox] Request URI: {RequestUri}", request.RequestUri);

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

                await Task.Delay(1000);
                var verifySuccess = await VerifyRecordExists(cleanName, txtValue);
                if (verifySuccess)
                {
                    _logger.LogDebug("[Infoblox] Verified TXT record exists: {RecordName}", cleanName);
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

        public async Task<bool> DeleteRecordAsync(string recordName)
        {
            try
            {
                var cleanName = recordName.TrimEnd('.');
                var searchUrl = WithView($"./record:txt?name={Uri.EscapeDataString(cleanName)}");

                var searchResponse = await _httpClient.GetAsync(searchUrl);
                if (!searchResponse.IsSuccessStatusCode)
                {
                    var searchErrorBody = await searchResponse.Content.ReadAsStringAsync();
                    _logger.LogError(
                        "[Infoblox] WAPI search for TXT record '{RecordName}' failed. Status: {StatusCode}. Response: {Response}",
                        cleanName, (int)searchResponse.StatusCode, searchErrorBody);
                    throw new InvalidOperationException(
                        $"Infoblox WAPI returned {(int)searchResponse.StatusCode} ({searchResponse.StatusCode}) searching for TXT record '{cleanName}': {searchErrorBody}. " +
                        "Verify the credentials, WAPI version, and SSL configuration.");
                }

                var searchJson = await searchResponse.Content.ReadAsStringAsync();
                using var searchDoc = JsonDocument.Parse(searchJson);
                var records = searchDoc.RootElement;

                if (records.GetArrayLength() == 0)
                {
                    _logger.LogDebug("[Infoblox] No TXT records found for {RecordName}", cleanName);
                    return false;
                }

                var allDeleted = true;
                foreach (var record in records.EnumerateArray())
                {
                    if (!record.TryGetProperty("_ref", out var refProperty))
                    {
                        _logger.LogWarning("[Infoblox] Record does not have _ref property");
                        allDeleted = false;
                        continue;
                    }

                    var recordRef = "./" + refProperty.GetString();
                    if (string.IsNullOrEmpty(recordRef) || recordRef == "./")
                    {
                        _logger.LogWarning("[Infoblox] Record _ref is null or empty");
                        allDeleted = false;
                        continue;
                    }

                    var deleteResponse = await _httpClient.DeleteAsync(recordRef);
                    var result = await deleteResponse.Content.ReadAsStringAsync();

                    _logger.LogDebug("[Infoblox] Delete TXT: {StatusCode} - {Result}", deleteResponse.StatusCode, result);

                    if (!deleteResponse.IsSuccessStatusCode)
                    {
                        _logger.LogError(
                            "[Infoblox] WAPI failed to delete TXT record '{RecordRef}' for '{RecordName}'. Status: {StatusCode}. Response: {Response}",
                            recordRef, cleanName, (int)deleteResponse.StatusCode, result);
                        throw new InvalidOperationException(
                            $"Infoblox WAPI returned {(int)deleteResponse.StatusCode} ({deleteResponse.StatusCode}) deleting TXT record '{recordRef}' for '{cleanName}': {result}. " +
                            "Verify the credentials, WAPI version, and SSL configuration.");
                    }
                }

                return allDeleted;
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
