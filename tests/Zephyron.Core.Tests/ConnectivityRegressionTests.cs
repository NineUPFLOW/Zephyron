using System.Net;
using Xunit;
using Zephyron.Core.Diagnostics;
using Zephyron.Core.Updates;
using Zephyron.Proxy;

namespace Zephyron.Core.Tests;

public sealed class ConnectivityRegressionTests
{
    [Theory]
    [InlineData("::ffff:127.0.2.2")]
    [InlineData("::ffff:0.0.0.0")]
    [InlineData("::")]
    public void LocalResolverIsNotAnExternalDestination(string input)
    {
        var address = IPAddress.Parse(input);
        Assert.True(HostsFile.IsBlocking(address));
        Assert.True(BlockCheck.IsStub(address));
        Assert.True(SystemDnsCheck.Poisoned(name => name == "ya.ru" ? [IPAddress.Parse("8.8.8.8")] : [address]));
    }

    [Fact]
    public void MappedAddressesUseV4PrefixesAndPrivateRangeChecks()
    {
        Assert.True(SystemDnsCheck.Poisoned(name => name == "ya.ru" ?
            [IPAddress.Parse("::ffff:8.8.8.8")] : [IPAddress.Parse("::ffff:192.168.1.1")]));
        Assert.True(BlockCheck.IsHome(IPAddress.Parse("::ffff:10.1.2.3")));
        Assert.False(BlockCheck.IsHome(IPAddress.Parse("a00::1")));
        Assert.Equal("1.1.1.1/32", SystemResolvers.ToPrefix(IPAddress.Parse("::ffff:1.1.1.1")));
    }

    [Fact]
    public void ArchiveBelongsToTheRequestedVersion()
    {
        var release = Assert.Single(UpdateCheck.FromReleases("""
            [{"tag_name":"v2.0.6","assets":[
              {"name":"Zephyron-2.0.5.zip","browser_download_url":"old"},
              {"name":"Zephyron-2.0.6.zip","browser_download_url":"new","size":12}]}]
            """));
        Assert.Equal("new", release.ArchiveUrl);
        Assert.Equal(12, release.ArchiveSize);
    }

    [Fact]
    public void ArchiveKeepsAnApiFallbackForTheSameAsset()
    {
        var release = Assert.Single(UpdateCheck.FromReleases("""
            [{"tag_name":"v2.0.6","assets":[
              {"name":"Zephyron-2.0.6.zip","browser_download_url":"download","url":"api","size":12}]}]
            """));
        Assert.Equal("api", release.ArchiveMirrorUrl);
    }

    [Fact]
    public void ExtraZipDoesNotBecomeAnUpdate()
    {
        var release = Assert.Single(UpdateCheck.FromReleases("""
            [{"tag_name":"v2.0.6","assets":[{"name":"symbols.zip","browser_download_url":"symbols"}]}]
            """));
        Assert.Empty(release.ArchiveUrl);
    }
}
