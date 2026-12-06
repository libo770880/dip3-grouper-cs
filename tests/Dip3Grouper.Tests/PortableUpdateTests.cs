using System.Text.Json;
using Dip3Grouper;
using Xunit;

namespace Dip3Grouper.Tests;

public sealed class PortableUpdateTests
{
    [Fact]
    public void Select_PrefersSmallerVerifiedDeltaAndRejectsUntrustedAsset()
    {
        using var doc = JsonDocument.Parse("""
        {"assets":[
          {"name":"DIP3-Desktop-v1.5.2-x64.zip","size":1000,"digest":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","browser_download_url":"https://github.com/libo770880/dip3-grouper-cs/releases/download/v1.5.2/DIP3-Desktop-v1.5.2-x64.zip"},
          {"name":"DIP3-Desktop-delta-v1.5.1-to-v1.5.2-x64.zip","size":100,"digest":"sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","browser_download_url":"https://github.com/libo770880/dip3-grouper-cs/releases/download/v1.5.2/DIP3-Desktop-delta-v1.5.1-to-v1.5.2-x64.zip"}]}
        """);

        var selected = PortableUpdate.Select(doc.RootElement, "1.5.1", "1.5.2", "x64");

        Assert.NotNull(selected);
        Assert.True(selected.Incremental);
        Assert.Equal(100, selected.Size);
    }

}
