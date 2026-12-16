// Copyright 2025 Keyfactor
// Licensed under the Apache License, Version 2.0
using Keyfactor.AnyGateway.Extensions;
using Keyfactor.Logging;
using Microsoft.Extensions.Logging;

namespace Keyfactor.Extensions.DomainValidator.Infoblox
{
    /// <summary>
    /// Infoblox DNS domain validator for ACME DNS-01 challenges
    /// </summary>
    public class InfobloxDomainValidator : IDomainValidator
    {
        private static readonly ILogger _logger = LogHandler.GetClassLogger<InfobloxDomainValidator>();
        private InfobloxDnsProvider _provider;
        private Dictionary<string, object> _configuration;

        public Dictionary<string, PropertyConfigInfo> GetDomainValidatorAnnotations()
        {
            return new Dictionary<string, PropertyConfigInfo>()
            {
                ["Infoblox_Host"] = new PropertyConfigInfo()
                {
                    Comments = "Infoblox: Grid Master hostname, IP, or https:// URL; https:// is assumed when no scheme is given (Required)",
                    Hidden = false,
                    DefaultValue = "",
                    Type = "String"
                },
                ["Infoblox_Username"] = new PropertyConfigInfo()
                {
                    Comments = "Infoblox: API username (Required)",
                    Hidden = false,
                    DefaultValue = "",
                    Type = "String"
                },
                ["Infoblox_Password"] = new PropertyConfigInfo()
                {
                    Comments = "Infoblox: API password (Required)",
                    Hidden = true,
                    DefaultValue = "",
                    Type = "Secret"
                },
                ["Infoblox_WapiVersion"] = new PropertyConfigInfo()
                {
                    Comments = "Infoblox: WAPI version (Optional, default: 2.12)",
                    Hidden = false,
                    DefaultValue = "2.12",
                    Type = "String"
                },
                ["Infoblox_IgnoreSslErrors"] = new PropertyConfigInfo()
                {
                    Comments = "Infoblox: Ignore SSL certificate errors (Optional, default: false)",
                    Hidden = false,
                    DefaultValue = "false",
                    Type = "String"
                },
                ["Infoblox_View"] = new PropertyConfigInfo()
                {
                    Comments = "Infoblox: DNS view to create and validate records in (Optional). Leave blank to use the Grid's default view.",
                    Hidden = false,
                    DefaultValue = "",
                    Type = "String"
                }
            };
        }

        public string GetValidationType()
        {
            return "dns-01";
        }

        public void Initialize(IDomainValidatorConfigProvider configProvider)
        {
            _configuration = configProvider.DomainValidationConfiguration;

            string host = GetConfigValue("Infoblox_Host");
            string username = GetConfigValue("Infoblox_Username");
            string password = GetConfigValue("Infoblox_Password");
            string wapiVersion = GetConfigValue("Infoblox_WapiVersion", "2.12");
            bool ignoreSslErrors = bool.TryParse(GetConfigValue("Infoblox_IgnoreSslErrors", "false"), out var ignore) && ignore;
            string view = GetConfigValue("Infoblox_View");

            if (string.IsNullOrWhiteSpace(host))
                throw new ArgumentException("Infoblox_Host is required");
            if (string.IsNullOrWhiteSpace(username))
                throw new ArgumentException("Infoblox_Username is required");
            if (string.IsNullOrWhiteSpace(password))
                throw new ArgumentException("Infoblox_Password is required");

            WarnIfPlainHttp(host);
            _provider = new InfobloxDnsProvider(host, username, password, wapiVersion, ignoreSslErrors, view);
        }

        public async Task<DomainValidationResult> StageValidation(string key, string value, CancellationToken cancellationToken)
        {
            try
            {
                var success = await _provider.CreateRecordAsync(key, value);

                return new DomainValidationResult
                {
                    Success = success,
                    ErrorMessage = success ? null : $"Failed to create DNS TXT record for {key}"
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Infoblox] StageValidation exception for {Key}", key);
                return new DomainValidationResult
                {
                    Success = false,
                    ErrorMessage = $"Failed to create TXT record for {key}: {ex.Message}"
                };
            }
        }

        public async Task<DomainValidationResult> CleanupValidation(string key, CancellationToken cancellationToken)
        {
            try
            {
                var success = await _provider.DeleteRecordAsync(key);

                return new DomainValidationResult
                {
                    Success = success,
                    ErrorMessage = success ? null : $"Failed to delete DNS TXT record for {key}"
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Infoblox] CleanupValidation exception for {Key}", key);
                return new DomainValidationResult
                {
                    Success = false,
                    ErrorMessage = $"Failed to delete TXT record for {key}: {ex.Message}"
                };
            }
        }

        public async Task ValidateConfiguration(Dictionary<string, object> configuration)
        {
            _configuration = configuration;

            string host = GetConfigValue("Infoblox_Host");
            string username = GetConfigValue("Infoblox_Username");
            string password = GetConfigValue("Infoblox_Password");

            if (string.IsNullOrWhiteSpace(host))
                throw new ArgumentException("Infoblox_Host is required");
            if (string.IsNullOrWhiteSpace(username))
                throw new ArgumentException("Infoblox_Username is required");
            if (string.IsNullOrWhiteSpace(password))
                throw new ArgumentException("Infoblox_Password is required");

            // Reject an unusable host when the configuration is saved, not at the first enrollment.
            InfobloxDnsProvider.NormalizeHost(host);
            WarnIfPlainHttp(host);

            await Task.CompletedTask;
        }

        // WAPI uses Basic authentication, so http:// sends the password in clear text.
        private void WarnIfPlainHttp(string host)
        {
            if (InfobloxDnsProvider.NormalizeHost(host).StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("[Infoblox] Infoblox_Host uses http://; the WAPI password is sent unencrypted. Use https://.");
            }
        }

        private string GetConfigValue(string key, string defaultValue = "")
        {
            if (_configuration != null && _configuration.TryGetValue(key, out var value))
            {
                return value?.ToString() ?? defaultValue;
            }
            return defaultValue;
        }
    }
}
