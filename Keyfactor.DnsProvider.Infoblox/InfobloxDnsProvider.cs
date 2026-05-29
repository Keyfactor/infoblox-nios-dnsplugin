// Copyright 2025 Keyfactor
// Licensed under the Apache License, Version 2.0
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Keyfactor.Extensions.DomainValidator.Infoblox
{
    internal class InfobloxDnsProvider
    {
        private readonly string _host;
        private readonly string _username;
        private readonly string _password;
        private readonly string _wapiVersion;
        private readonly HttpClient _httpClient;
        private readonly JsonSerializerOptions _jsonOptions;
        private readonly ILogger _logger;

        public InfobloxDnsProvider(string host, string username, string password, string wapiVersion = "2.12", bool ignoreSslErrors = false, ILogger logger = null)
        {
            _host = host?.TrimEnd('/') ?? throw new ArgumentNullException(nameof(host));
            _username = username ?? throw new ArgumentNullException(nameof(username));
            _password = password ?? throw new ArgumentNullException(nameof(password));
            _wapiVersion = wapiVersion ?? "2.12";
            _logger = logger;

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

        /// <summary>
        /// Creates a DNS record. <paramref name="recordType"/> is the Infoblox WAPI object suffix:
        /// "txt" for TXT records (value field: "text") or "cname" for CNAME records (value field: "canonical").
        /// </summary>
        public async Task<bool> CreateRecordAsync(string recordName, string value, string recordType)
        {
            try
            {
                var cleanName = recordName.TrimEnd('.');
                var wapiType = recordType.ToLowerInvariant();
                var valueField = GetValueFieldName(wapiType);

                var zoneName = await FindAuthoritativeZoneAsync(cleanName);
                _logger?.LogDebug("[Infoblox] Found authoritative zone: {ZoneName} for record: {RecordName}", zoneName, cleanName);

                var zoneExists = await VerifyZoneExistsAsync(zoneName);
                if (!zoneExists)
                {
                    var errorMsg = $"Infoblox zone '{zoneName}' not found or not accessible. Cannot create DNS record '{cleanName}'. Please verify the zone exists in Infoblox and is configured as an authoritative zone.";
                    _logger?.LogError("[Infoblox] {ErrorMessage}", errorMsg);
                    throw new InvalidOperationException(errorMsg);
                }

                var searchUrl = $"./record:{wapiType}?name={Uri.EscapeDataString(cleanName)}";
                _logger?.LogDebug("[Infoblox] Searching for existing records at: {SearchUrl}", searchUrl);

                var searchResponse = await _httpClient.GetAsync(searchUrl);
                _logger?.LogDebug("[Infoblox] Search response status: {StatusCode}", searchResponse.StatusCode);

                if (searchResponse.IsSuccessStatusCode)
                {
                    var searchJson = await searchResponse.Content.ReadAsStringAsync();
                    using var searchDoc = JsonDocument.Parse(searchJson);
                    var records = searchDoc.RootElement;
                    var recordCount = records.GetArrayLength();
                    _logger?.LogDebug("[Infoblox] Found {RecordCount} existing records", recordCount);

                    foreach (var record in records.EnumerateArray())
                    {
                        if (!record.TryGetProperty("_ref", out var refProperty))
                        {
                            _logger?.LogWarning("[Infoblox] Record does not have _ref property");
                            continue;
                        }

                        var recordRef = "./" + refProperty.GetString();
                        if (string.IsNullOrEmpty(recordRef))
                        {
                            _logger?.LogWarning("[Infoblox] Record _ref is null or empty");
                            continue;
                        }

                        try
                        {
                            _logger?.LogDebug("[Infoblox] Attempting to delete record with ref: {RecordRef}", recordRef);
                            var deleteResponse = await _httpClient.DeleteAsync(recordRef);
                            var deleteResult = await deleteResponse.Content.ReadAsStringAsync();

                            _logger?.LogDebug("[Infoblox] Delete response: {StatusCode}, Body: {Body}",
                                deleteResponse.StatusCode, deleteResult);

                            if (!deleteResponse.IsSuccessStatusCode)
                            {
                                _logger?.LogWarning("[Infoblox] Failed to delete record {RecordRef}: {StatusCode} - {Response}",
                                    recordRef, deleteResponse.StatusCode, deleteResult);
                            }
                        }
                        catch (Exception deleteEx)
                        {
                            _logger?.LogError(deleteEx, "[Infoblox] Exception while deleting record {RecordRef}", recordRef);
                        }
                    }
                }
                else
                {
                    var searchErrorBody = await searchResponse.Content.ReadAsStringAsync();
                    _logger?.LogWarning("[Infoblox] Search for existing records failed: {StatusCode}, Response: {Response}",
                        searchResponse.StatusCode, searchErrorBody);
                }

                // Build payload as a dictionary so the value field name can vary by record type.
                var payload = new Dictionary<string, object>
                {
                    ["name"] = cleanName,
                    [valueField] = value,
                    ["ttl"] = 60,
                    ["view"] = "default"
                };

                var json = JsonSerializer.Serialize(payload, _jsonOptions);
                _logger?.LogDebug("[Infoblox] Creating new {RecordType} record. Payload: {Payload}", wapiType.ToUpperInvariant(), json);

                var request = new HttpRequestMessage(HttpMethod.Post, $"./record:{wapiType}");
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");

                _logger?.LogTrace("[Infoblox] Request URI: {RequestUri}", request.RequestUri);

                var response = await _httpClient.SendAsync(request);
                var result = await response.Content.ReadAsStringAsync();

                _logger?.LogDebug("[Infoblox] Status: {StatusCode}", response.StatusCode);
                _logger?.LogTrace("[Infoblox] Response: {Response}", result);

                if (!response.IsSuccessStatusCode)
                {
                    var errorDetails = $"Infoblox API returned {response.StatusCode}. Zone: {zoneName}, Record: {cleanName}, Response: {result}";
                    _logger?.LogError("[Infoblox] API Error: {ErrorDetails}", errorDetails);
                    throw new InvalidOperationException(errorDetails);
                }

                await Task.Delay(1000);
                var verifySuccess = await VerifyRecordExists(cleanName, value, wapiType);
                if (verifySuccess)
                {
                    _logger?.LogDebug("[Infoblox] Verified {RecordType} record exists: {RecordName}", wapiType.ToUpperInvariant(), cleanName);
                }
                else
                {
                    _logger?.LogWarning("[Infoblox] Record creation returned success, but verification failed for {RecordName}", cleanName);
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
                _logger?.LogError(ex, "[Infoblox] DNS provider error");
                throw new InvalidOperationException($"Infoblox DNS provider error: {ex.Message}", ex);
            }
        }

        public async Task<bool> DeleteRecordAsync(string recordName, string recordType)
        {
            try
            {
                var cleanName = recordName.TrimEnd('.');
                var wapiType = recordType.ToLowerInvariant();
                var searchUrl = $"./record:{wapiType}?name={Uri.EscapeDataString(cleanName)}";

                var searchResponse = await _httpClient.GetAsync(searchUrl);
                if (!searchResponse.IsSuccessStatusCode)
                {
                    _logger?.LogDebug("[Infoblox] Failed to search for record: {StatusCode}", searchResponse.StatusCode);
                    return false;
                }

                var searchJson = await searchResponse.Content.ReadAsStringAsync();
                using var searchDoc = JsonDocument.Parse(searchJson);
                var records = searchDoc.RootElement;

                if (records.GetArrayLength() == 0)
                {
                    _logger?.LogDebug("[Infoblox] No {RecordType} records found for {RecordName}", wapiType.ToUpperInvariant(), cleanName);
                    return false;
                }

                var allDeleted = true;
                foreach (var record in records.EnumerateArray())
                {
                    if (!record.TryGetProperty("_ref", out var refProperty))
                    {
                        _logger?.LogWarning("[Infoblox] Record does not have _ref property");
                        allDeleted = false;
                        continue;
                    }

                    var recordRef = "./" + refProperty.GetString();
                    if (string.IsNullOrEmpty(recordRef) || recordRef == "./")
                    {
                        _logger?.LogWarning("[Infoblox] Record _ref is null or empty");
                        allDeleted = false;
                        continue;
                    }

                    var deleteResponse = await _httpClient.DeleteAsync(recordRef);
                    var result = await deleteResponse.Content.ReadAsStringAsync();

                    _logger?.LogDebug("[Infoblox] Delete {RecordType}: {StatusCode} - {Result}", wapiType.ToUpperInvariant(), deleteResponse.StatusCode, result);

                    if (!deleteResponse.IsSuccessStatusCode)
                    {
                        allDeleted = false;
                    }
                }

                return allDeleted;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "[Infoblox] Error deleting {RecordType} record", recordType.ToUpperInvariant());
                return false;
            }
        }

        /// <summary>
        /// Returns the Infoblox WAPI value field name for a given record type.
        /// "txt" → "text", "cname" → "canonical".
        /// </summary>
        private static string GetValueFieldName(string wapiType) => wapiType switch
        {
            "txt" => "text",
            "cname" => "canonical",
            _ => throw new ArgumentException($"Unsupported Infoblox WAPI record type: {wapiType}")
        };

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
                _logger?.LogDebug("[Infoblox] Checking if zone exists: {ZoneName}", candidateZone);

                if (await VerifyZoneExistsAsync(candidateZone))
                {
                    _logger?.LogDebug("[Infoblox] Found authoritative zone: {ZoneName}", candidateZone);
                    return candidateZone;
                }
            }

            var fallbackZone = string.Join(".", parts.Skip(parts.Length - 2));
            _logger?.LogDebug("[Infoblox] No specific zone found, using fallback: {ZoneName}", fallbackZone);
            return fallbackZone;
        }

        private async Task<bool> VerifyZoneExistsAsync(string zoneName)
        {
            try
            {
                var zoneUrl = $"zone_auth?fqdn={Uri.EscapeDataString(zoneName)}";
                var response = await _httpClient.GetAsync(zoneUrl);

                if (!response.IsSuccessStatusCode)
                {
                    _logger?.LogDebug("[Infoblox] Zone lookup failed: {StatusCode}", response.StatusCode);
                    return false;
                }

                var json = await response.Content.ReadAsStringAsync();
                using var zoneDoc = JsonDocument.Parse(json);
                var zones = zoneDoc.RootElement;
                var zoneExists = zones.GetArrayLength() > 0;

                _logger?.LogDebug("[Infoblox] Zone {ZoneName} exists: {ZoneExists}", zoneName, zoneExists);
                return zoneExists;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "[Infoblox] Error verifying zone");
                return false;
            }
        }

        private async Task<bool> VerifyRecordExists(string recordName, string expectedValue, string wapiType)
        {
            try
            {
                var valueField = GetValueFieldName(wapiType);
                // Query Infoblox with _return_fields so the value field is included in the response
                // (WAPI does not include all fields by default).
                var searchUrl = $"./record:{wapiType}?name={Uri.EscapeDataString(recordName)}&_return_fields={valueField}";
                var response = await _httpClient.GetAsync(searchUrl);

                if (!response.IsSuccessStatusCode)
                {
                    return false;
                }

                var json = await response.Content.ReadAsStringAsync();
                using var recordDoc = JsonDocument.Parse(json);
                var records = recordDoc.RootElement;

                foreach (var record in records.EnumerateArray())
                {
                    if (record.TryGetProperty(valueField, out var valueProperty))
                    {
                        var actual = valueProperty.GetString();
                        if (actual == expectedValue)
                        {
                            return true;
                        }
                    }
                }

                return false;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "[Infoblox] Error verifying record");
                return false;
            }
        }
    }
}
