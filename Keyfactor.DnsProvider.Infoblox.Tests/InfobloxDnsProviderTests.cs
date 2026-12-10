using Keyfactor.Extensions.DomainValidator.Infoblox;
using Xunit;

namespace Keyfactor.DnsProvider.Infoblox.Tests
{
    public class InfobloxDnsProviderTests
    {
        private const string Name = "_acme-challenge.example.com";
        private readonly FakeWapi _wapi = new FakeWapi();

        public InfobloxDnsProviderTests()
        {
            _wapi.Zones.Add("example.com");
        }

        private InfobloxDnsProvider NewProvider(string view = null) =>
            new InfobloxDnsProvider("https://grid.test", "user", "pass", "2.12", view, _wapi);

        [Fact]
        public async Task Create_DoesNotDeleteOtherRecordsAtTheName()
        {
            var unrelated = _wapi.Add(Name, "some-other-tool");

            Assert.True(await NewProvider().CreateRecordAsync(Name, "token-1"));

            Assert.Contains(unrelated, _wapi.Records);
            Assert.Empty(_wapi.Deleted);
            Assert.Equal(new[] { "some-other-tool", "token-1" }, _wapi.At(Name).Select(r => r.Text).OrderBy(t => t));
        }

        [Fact]
        public async Task Create_TagsTheRecordWithAValueHash()
        {
            await NewProvider().CreateRecordAsync(Name, "token-1");

            var created = Assert.Single(_wapi.At(Name));
            Assert.Equal(InfobloxDnsProvider.OwnershipTag("token-1"), created.Comment);
            Assert.StartsWith(InfobloxDnsProvider.OwnershipTagPrefix, created.Comment);
            Assert.DoesNotContain("token-1", created.Comment);
        }

        [Fact]
        public async Task Create_SameNameAndValue_ReusesTheRecord()
        {
            _wapi.Add(Name, "token-1", InfobloxDnsProvider.OwnershipTag("token-1"));

            Assert.True(await NewProvider().CreateRecordAsync(Name, "token-1"));

            Assert.Single(_wapi.At(Name));
            Assert.DoesNotContain(_wapi.Requests, r => r.StartsWith("POST"));
        }

        [Fact]
        public async Task Create_ApexAndWildcardValuesCoexist_AndCleanupRemovesBoth()
        {
            var provider = NewProvider();
            await provider.CreateRecordAsync(Name, "apex-token");
            await provider.CreateRecordAsync(Name, "wildcard-token");

            Assert.Equal(2, _wapi.At(Name).Count());

            Assert.True(await provider.DeleteRecordAsync(Name));
            Assert.Empty(_wapi.At(Name));
        }

        [Fact]
        public async Task Cleanup_DeletesOnlyRecordsThisInstanceCreated()
        {
            var unrelated = _wapi.Add(Name, "some-other-tool");
            var taggedByAnotherRun = _wapi.Add(Name, "other-run", InfobloxDnsProvider.OwnershipTag("other-run"));
            var provider = NewProvider();
            await provider.CreateRecordAsync(Name, "token-1");

            Assert.True(await provider.DeleteRecordAsync(Name));

            Assert.Contains(unrelated, _wapi.Records);
            Assert.Contains(taggedByAnotherRun, _wapi.Records);
            Assert.DoesNotContain(_wapi.At(Name), r => r.Text == "token-1");
        }

        [Fact]
        public async Task Cleanup_WithoutTrackedRefs_FallsBackToTaggedRecordsOnly()
        {
            // A new instance: as if the validator was rebuilt between stage and cleanup.
            var unrelated = _wapi.Add(Name, "some-other-tool");
            _wapi.Add(Name, "token-1", InfobloxDnsProvider.OwnershipTag("token-1"));

            Assert.True(await NewProvider().DeleteRecordAsync(Name));

            Assert.Equal(new[] { unrelated }, _wapi.At(Name));
        }

        [Fact]
        public async Task Cleanup_NothingOfOursAtTheName_DeletesNothingAndSucceeds()
        {
            var unrelated = _wapi.Add(Name, "some-other-tool");

            Assert.True(await NewProvider().DeleteRecordAsync(Name));

            Assert.Equal(new[] { unrelated }, _wapi.At(Name));
            Assert.DoesNotContain(_wapi.Requests, r => r.StartsWith("DELETE"));
        }

        [Fact]
        public async Task Cleanup_ReusedUntaggedRecord_IsNotDeleted()
        {
            // Same value, but not created by this plugin: reuse it, never delete it.
            var foreign = _wapi.Add(Name, "token-1");
            var provider = NewProvider();
            await provider.CreateRecordAsync(Name, "token-1");

            Assert.True(await provider.DeleteRecordAsync(Name));

            Assert.Contains(foreign, _wapi.Records);
        }

        [Fact]
        public async Task Cleanup_RecordAlreadyGone_Succeeds()
        {
            var provider = NewProvider();
            await provider.CreateRecordAsync(Name, "token-1");
            _wapi.Records.Clear();

            Assert.True(await provider.DeleteRecordAsync(Name));
        }

        [Fact]
        public async Task Cleanup_RunTwice_SecondCallIsANoOp()
        {
            var provider = NewProvider();
            await provider.CreateRecordAsync(Name, "token-1");

            Assert.True(await provider.DeleteRecordAsync(Name));
            Assert.True(await provider.DeleteRecordAsync(Name));
            Assert.Single(_wapi.Deleted);
        }

        [Fact]
        public async Task Create_NoRefInResponse_CleanupUsesTag()
        {
            _wapi.OmitRefOnCreate = true;
            var provider = NewProvider();
            await provider.CreateRecordAsync(Name, "token-1");

            Assert.True(await provider.DeleteRecordAsync(Name));
            Assert.Empty(_wapi.At(Name));
        }

        [Fact]
        public async Task Cleanup_NameIsCaseInsensitiveAndIgnoresTrailingDot()
        {
            var provider = NewProvider();
            await provider.CreateRecordAsync(Name, "token-1");

            Assert.True(await provider.DeleteRecordAsync("_ACME-Challenge.Example.com."));
            Assert.Empty(_wapi.At(Name));
        }

        [Fact]
        public async Task Searches_AreScopedToTheConfiguredView()
        {
            var inOtherView = _wapi.Add(Name, "other-view", InfobloxDnsProvider.OwnershipTag("other-view"), view: "external");
            var provider = NewProvider(view: "internal");
            await provider.CreateRecordAsync(Name, "token-1");

            Assert.Equal("internal", _wapi.At(Name).Single(r => r.Text == "token-1").View);
            Assert.True(await NewProvider(view: "internal").DeleteRecordAsync(Name));
            Assert.Contains(inOtherView, _wapi.Records);
            Assert.DoesNotContain(_wapi.At(Name), r => r.Text == "token-1");
        }

        [Fact]
        public async Task Create_ZoneMissing_Throws()
        {
            _wapi.Zones.Clear();

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => NewProvider().CreateRecordAsync(Name, "token-1"));
            Assert.Contains("not found", ex.Message);
            Assert.Empty(_wapi.Records);
        }
    }
}
