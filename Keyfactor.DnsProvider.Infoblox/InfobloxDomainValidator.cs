// Copyright 2025 Keyfactor
// Licensed under the Apache License, Version 2.0
using Keyfactor.AnyGateway.Extensions;
using Keyfactor.Logging;
using Microsoft.Extensions.Logging;

namespace Keyfactor.Extensions.DomainValidator.Infoblox
{
    /// <summary>
    /// Base class for Infoblox domain validators. Subclasses pick the validation
    /// type ("dns-01" → TXT, "cname" → CNAME) so a single plugin DLL can serve
    /// multiple validation flows (ACME DNS-01, CSC CNAME DCV, etc.).
    /// </summary>
    public abstract class InfobloxDomainValidatorBase : IDomainValidator
    {
        private static readonly ILogger _logger = LogHandler.GetClassLogger<InfobloxDomainValidatorBase>();
        private InfobloxDnsProvider _provider;
        private Dictionary<string, object> _configuration;

        /// <summary>The validation type this validator advertises (e.g. "dns-01" or "cname").</summary>
        protected abstract string ValidationType { get; }

        /// <summary>The Infoblox WAPI record-type suffix this validator publishes ("txt" or "cname").</summary>
        protected abstract string RecordType { get; }

        public Dictionary<string, PropertyConfigInfo> GetDomainValidatorAnnotations()
        {
            return new Dictionary<string, PropertyConfigInfo>()
            {
                ["Infoblox_Host"] = new PropertyConfigInfo()
                {
                    Comments = "Infoblox: Grid Master hostname or IP (Required)",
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
                }
            };
        }

        public string GetValidationType() => ValidationType;

        public void Initialize(IDomainValidatorConfigProvider configProvider)
        {
            _configuration = configProvider.DomainValidationConfiguration;

            string host = GetConfigValue("Infoblox_Host");
            string username = GetConfigValue("Infoblox_Username");
            string password = GetConfigValue("Infoblox_Password");
            string wapiVersion = GetConfigValue("Infoblox_WapiVersion", "2.12");
            bool ignoreSslErrors = bool.TryParse(GetConfigValue("Infoblox_IgnoreSslErrors", "false"), out var ignore) && ignore;

            if (string.IsNullOrWhiteSpace(host))
                throw new ArgumentException("Infoblox_Host is required");
            if (string.IsNullOrWhiteSpace(username))
                throw new ArgumentException("Infoblox_Username is required");
            if (string.IsNullOrWhiteSpace(password))
                throw new ArgumentException("Infoblox_Password is required");

            _provider = new InfobloxDnsProvider(host, username, password, wapiVersion, ignoreSslErrors, _logger);
        }

        public async Task<DomainValidationResult> StageValidation(string key, string value, CancellationToken cancellationToken)
        {
            try
            {
                var success = await _provider.CreateRecordAsync(key, value, RecordType);

                return new DomainValidationResult
                {
                    Success = success,
                    ErrorMessage = success ? null : $"Failed to create DNS {RecordType.ToUpperInvariant()} record for {key}"
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Infoblox] StageValidation exception");
                return new DomainValidationResult
                {
                    Success = false,
                    ErrorMessage = $"Failed to create {RecordType.ToUpperInvariant()} record: {ex.Message}"
                };
            }
        }

        public async Task<DomainValidationResult> CleanupValidation(string key, CancellationToken cancellationToken)
        {
            try
            {
                var success = await _provider.DeleteRecordAsync(key, RecordType);

                return new DomainValidationResult
                {
                    Success = success,
                    ErrorMessage = success ? null : $"Failed to delete DNS {RecordType.ToUpperInvariant()} record for {key}"
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Infoblox] CleanupValidation exception");
                return new DomainValidationResult
                {
                    Success = false,
                    ErrorMessage = $"Failed to delete {RecordType.ToUpperInvariant()} record: {ex.Message}"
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

            await Task.CompletedTask;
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

    /// <summary>
    /// Infoblox DNS domain validator for ACME DNS-01 challenges. Publishes TXT records.
    /// </summary>
    public class InfobloxDomainValidator : InfobloxDomainValidatorBase
    {
        protected override string ValidationType => "dns-01";
        protected override string RecordType => "txt";
    }

    /// <summary>
    /// Infoblox DNS domain validator for CNAME-based Domain Control Validation
    /// (e.g. CSC Global). Publishes CNAME records.
    /// </summary>
    public class InfobloxCnameDomainValidator : InfobloxDomainValidatorBase
    {
        protected override string ValidationType => "cname";
        protected override string RecordType => "cname";
    }
}
