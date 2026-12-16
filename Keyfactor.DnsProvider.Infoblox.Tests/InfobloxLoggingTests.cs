using Keyfactor.Extensions.DomainValidator.Infoblox;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Keyfactor.DnsProvider.Infoblox.Tests
{
    // The normal create and delete path used to log only at Debug, so at the Gateway's usual Info
    // level an enrollment left no Infoblox lines at all. These tests pin one Info line per DNS
    // operation, carrying what is needed to correlate it: record name, zone, view and WAPI ref.
    public class InfobloxLoggingTests
    {
        private const string Name = "_acme-challenge.example.com";
        private const string Password = "s3cret-Pa55";
        private const string Token = "abcdefghijklmnopqrstuvwxyz0123456789ABCDEFG";

        private readonly FakeWapi _wapi = new FakeWapi();
        private readonly ListLogger _log = new ListLogger();

        public InfobloxLoggingTests()
        {
            _wapi.Zones.Add("example.com");
        }

        private InfobloxDnsProvider NewProvider(string view = null) =>
            new InfobloxDnsProvider("ns1.example.com", "svc-acme", Password, "2.12", view, _wapi, _log);

        [Fact]
        public void Constructor_LogsEndpointUserAndView_AtInfo()
        {
            NewProvider("external");

            var line = Assert.Single(_log.At(LogLevel.Information));
            Assert.Contains("https://ns1.example.com/wapi/v2.12/", line);
            Assert.Contains("svc-acme", line);
            Assert.Contains("view external", line);
        }

        [Fact]
        public void Constructor_WithoutView_LogsTheDefaultView()
        {
            NewProvider();

            Assert.Contains("view default", Assert.Single(_log.At(LogLevel.Information)));
        }

        [Fact]
        public async Task Create_LogsOneInfoLine_WithNameZoneViewAndRef()
        {
            var provider = NewProvider("external");
            _log.Clear();

            await provider.CreateRecordAsync(Name, Token);

            var line = Assert.Single(_log.At(LogLevel.Information));
            var created = Assert.Single(_wapi.At(Name));
            Assert.Contains("Created TXT record " + Name, line);
            Assert.Contains("zone example.com", line);
            Assert.Contains("view external", line);
            Assert.Contains(created.Ref, line);
            Assert.Contains("WAPI read-back found it", line);
            // The challenge value is abbreviated, as everywhere else in this plugin.
            Assert.DoesNotContain(Token, line);
            Assert.Contains(Token.Substring(0, 8) + "...", line);
        }

        [Fact]
        public async Task Create_ReportsHowManyOtherRecordsWereLeftInPlace()
        {
            _wapi.Add(Name, "someone-else");
            var provider = NewProvider();
            _log.Clear();

            await provider.CreateRecordAsync(Name, Token);

            Assert.Contains("1 other TXT record(s) at the name left in place", Assert.Single(_log.At(LogLevel.Information)));
        }

        [Fact]
        public async Task Create_ReusingAnUntaggedRecord_SaysItWillBeKept()
        {
            var existing = _wapi.Add(Name, Token);
            var provider = NewProvider();
            _log.Clear();

            await provider.CreateRecordAsync(Name, Token);

            var line = Assert.Single(_log.At(LogLevel.Information));
            Assert.Contains("Reusing existing TXT record", line);
            Assert.Contains(existing.Ref, line);
            Assert.Contains("will be kept", line);
        }

        [Fact]
        public async Task Create_ReusingOurOwnRecord_SaysItWillBeDeleted()
        {
            _wapi.Add(Name, Token, InfobloxDnsProvider.OwnershipTag(Token));
            var provider = NewProvider();
            _log.Clear();

            await provider.CreateRecordAsync(Name, Token);

            Assert.Contains("will be deleted at cleanup", Assert.Single(_log.At(LogLevel.Information)));
        }

        [Fact]
        public async Task Delete_LogsEachDeletedRecordRef_AtInfo()
        {
            var provider = NewProvider();
            await provider.CreateRecordAsync(Name, "apex-token");
            await provider.CreateRecordAsync(Name, "wildcard-token");
            var refs = _wapi.At(Name).Select(r => r.Ref).ToList();
            _log.Clear();

            await provider.DeleteRecordAsync(Name);

            var lines = _log.At(LogLevel.Information).ToList();
            Assert.Equal(2, lines.Count);
            foreach (var recordRef in refs)
                Assert.Contains(lines, l => l.Contains("Deleted TXT record " + recordRef));
        }

        [Fact]
        public async Task Delete_RecordAlreadyGone_SaysSo_AtInfo()
        {
            var provider = NewProvider();
            await provider.CreateRecordAsync(Name, Token);
            var recordRef = Assert.Single(_wapi.At(Name)).Ref;
            _wapi.Records.Clear();
            _log.Clear();

            Assert.True(await provider.DeleteRecordAsync(Name));

            Assert.Contains($"TXT record {recordRef} at {Name} was already deleted", Assert.Single(_log.At(LogLevel.Information)));
        }

        [Fact]
        public async Task NoLogLine_AtAnyLevel_ContainsThePassword()
        {
            var provider = NewProvider();
            await provider.CreateRecordAsync(Name, Token);
            await provider.DeleteRecordAsync(Name);

            Assert.NotEmpty(_log.Entries);
            Assert.DoesNotContain(_log.Entries, e => e.Message.Contains(Password));
        }

        private sealed class ListLogger : ILogger
        {
            public List<(LogLevel Level, string Message)> Entries { get; } = new List<(LogLevel, string)>();

            public IEnumerable<string> At(LogLevel level) => Entries.Where(e => e.Level == level).Select(e => e.Message);

            public void Clear() => Entries.Clear();

            public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter) =>
                Entries.Add((logLevel, formatter(state, exception)));

            private sealed class NullScope : IDisposable
            {
                public static readonly NullScope Instance = new NullScope();
                public void Dispose() { }
            }
        }
    }
}
