using Zephyron.Core.Updates;
using Xunit;

namespace Zephyron.Core.Tests;

public class UpdateRequiresHashTests
{
    [Fact]
    public async Task Stage_refuses_release_without_sha256_before_any_download()
    {
        var release = new ReleaseInfo { Version = "9.9.9", Tag = "v9.9.9", ArchiveUrl = "http://127.0.0.1:1/x.zip", ArchiveSha256 = null };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => UpdateInstaller.StageAsync(release, null, CancellationToken.None));

        Assert.Contains("контрольной суммы", ex.Message);
    }
}
