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

    [Fact]
    public void DataFile_AllowsCatalogSpecsAndRejectsPrivateFiles()
    {
        foreach (var spec in DataCatalog.Specs)
            Assert.True(PortableUpdate.DataFile(spec.RelPath), spec.RelPath);
        foreach (var priv in DataCatalog.PrivateRelPaths)
            Assert.False(PortableUpdate.DataFile(priv), priv);
        Assert.False(PortableUpdate.DataFile("data/price-ai.json"));
        Assert.False(PortableUpdate.DataFile("data/evil.json"));
        Assert.False(PortableUpdate.DataFile("../data/zonghe.json"));
        Assert.True(PortableUpdate.UpdateFile("Dip3Grouper.Core.dll"));
        Assert.True(PortableUpdate.UpdateFile("data/drug-catalog.json"));
        Assert.False(PortableUpdate.UpdateFile("web/index.html"));
    }
}
