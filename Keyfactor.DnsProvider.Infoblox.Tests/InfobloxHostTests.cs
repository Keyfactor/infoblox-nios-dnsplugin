using Keyfactor.AnyGateway.Extensions;
using Keyfactor.Extensions.DomainValidator.Infoblox;
using Xunit;

namespace Keyfactor.DnsProvider.Infoblox.Tests
{
    // Infoblox_Host was used verbatim in new Uri($"{host}/wapi/v..."), so the documented
    // "hostname or IP" form threw UriFormatException ("Invalid URI: The format of the URI
    // could not be determined") at the gateway's ResolveValidator step.
    public class InfobloxHostTests
    {
        private const string Name = "_acme-challenge.example.com";

        [Theory]
        [InlineData("ns1.example.com", "https://ns1.example.com")]
        [InlineData("10.0.0.5", "https://10.0.0.5")]
        [InlineData("grid.example.com:8443", "https://grid.example.com:8443")]
        [InlineData("https://grid.example.com", "https://grid.example.com")]
        [InlineData("https://grid.example.com/", "https://grid.example.com")]
        [InlineData("  https://grid.example.com//  ", "https://grid.example.com")]
        [InlineData("HTTPS://grid.example.com", "HTTPS://grid.example.com")]
        [InlineData("http://grid.example.com", "http://grid.example.com")]
        [InlineData("[fe80::1]", "https://[fe80::1]")]
        public void NormalizeHost_AcceptsHostnamesIpsAndUrls(string input, string expected)
        {
            Assert.Equal(expected, InfobloxDnsProvider.NormalizeHost(input));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("/")]
        [InlineData("ftp://grid.example.com")]
        [InlineData("https://")]
        [InlineData("https://grid.example.com?x=1")]
        [InlineData("https://grid.example.com#frag")]
        [InlineData("fe80::1")]
        [InlineData("grid example.com")]
        public void NormalizeHost_RejectsUnusableValues_WithArgumentException(string input)
        {
            var ex = Assert.Throws<ArgumentException>(() => InfobloxDnsProvider.NormalizeHost(input));
            Assert.Contains("Infoblox_Host", ex.Message);
        }

        [Theory]
        [InlineData("2.12", "2.12")]
        [InlineData("v2.12", "2.12")]
        [InlineData("V2.13", "2.13")]
        [InlineData(" v2.12 ", "2.12")]
        [InlineData(null, "2.12")]
        [InlineData("", "2.12")]
        [InlineData("v", "2.12")]
        public void NormalizeWapiVersion_AcceptsWithOrWithoutV(string input, string expected)
        {
            Assert.Equal(expected, InfobloxDnsProvider.NormalizeWapiVersion(input));
        }

        [Fact]
        public async Task Provider_WithBareHostname_CallsHttpsWapi()
        {
            var wapi = new FakeWapi();
            wapi.Zones.Add("example.com");
            var provider = new InfobloxDnsProvider("ns1.example.com", "user", "pass", "2.12", null, wapi);

            Assert.True(await provider.CreateRecordAsync(Name, "token-1"));

            Assert.NotEmpty(wapi.RequestUris);
            Assert.All(wapi.RequestUris, u =>
            {
                Assert.Equal("https", u.Scheme);
                Assert.Equal("ns1.example.com", u.Host);
                Assert.StartsWith("/wapi/v2.12/", u.AbsolutePath);
            });
        }

        [Fact]
        public async Task Provider_WithVPrefixedVersion_DoesNotDoubleTheV()
        {
            var wapi = new FakeWapi();
            wapi.Zones.Add("example.com");
            var provider = new InfobloxDnsProvider("https://grid.test", "user", "pass", "v2.12", null, wapi);

            await provider.CreateRecordAsync(Name, "token-1");

            Assert.All(wapi.RequestUris, u => Assert.StartsWith("/wapi/v2.12/", u.AbsolutePath));
        }

        [Fact]
        public void Provider_WithUnusableHost_ThrowsArgumentException_NotUriFormatException()
        {
            var ex = Assert.Throws<ArgumentException>(() =>
                new InfobloxDnsProvider("grid example.com", "user", "pass", "2.12", null, new FakeWapi()));
            Assert.Contains("Infoblox_Host", ex.Message);
        }

        [Fact]
        public void Initialize_WithBareHostname_Succeeds()
        {
            var validator = new InfobloxDomainValidator();

            var ex = Record.Exception(() => validator.Initialize(new ConfigProvider(Config("ns1.example.com"))));

            Assert.Null(ex);
        }

        [Fact]
        public async Task ValidateConfiguration_WithBareHostname_Succeeds()
        {
            await new InfobloxDomainValidator().ValidateConfiguration(Config("ns1.example.com"));
        }

        [Fact]
        public async Task ValidateConfiguration_WithUnusableHost_FailsAtSaveTime()
        {
            var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
                new InfobloxDomainValidator().ValidateConfiguration(Config("ftp://grid.example.com")));
            Assert.Contains("Infoblox_Host", ex.Message);
        }

        private static Dictionary<string, object> Config(string host) => new Dictionary<string, object>
        {
            ["Infoblox_Host"] = host,
            ["Infoblox_Username"] = "user",
            ["Infoblox_Password"] = "pass",
        };

        private sealed class ConfigProvider : IDomainValidatorConfigProvider
        {
            public ConfigProvider(Dictionary<string, object> configuration) => DomainValidationConfiguration = configuration;
            public Dictionary<string, object> DomainValidationConfiguration { get; }
        }
    }
}
