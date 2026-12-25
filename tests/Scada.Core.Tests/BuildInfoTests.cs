using Scada.Core;

namespace Scada.Core.Tests;

public sealed class BuildInfoTests
{
    [Fact]
    public void RepoManifestAndEmbeddedFallbackMatch()
    {
        var root = Repo.Root();
        var manifestPath = Path.Combine(root, "build-info.json");

        var embedded = BuildInfo.LoadFromDirectory(Path.Combine(root, "missing-build-info"));
        var file = BuildInfo.Parse(File.ReadAllText(manifestPath), manifestPath);

        Assert.Equal("Scada", file.Product);
        Assert.Equal("Scada", embedded.Product);
        Assert.Equal(file.Version, embedded.Version);
        Assert.Equal(file.Commit, embedded.Commit);
        Assert.Equal(file.BuildTime, embedded.BuildTime);
        Assert.Equal(file.Schema.Config, embedded.Schema.Config);
        Assert.Equal(file.Schema.Runtime, embedded.Schema.Runtime);
        Assert.Equal(file.Schema.History, embedded.Schema.History);
        Assert.True(int.Parse(file.Schema.Config, System.Globalization.CultureInfo.InvariantCulture) > 0);
        Assert.True(int.Parse(file.Schema.Runtime, System.Globalization.CultureInfo.InvariantCulture) > 0);
        Assert.True(int.Parse(file.Schema.History, System.Globalization.CultureInfo.InvariantCulture) > 0);
    }

    [Fact]
    public void PackageFileOverridesEmbeddedBaseline()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scada-build-info-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            const string json = """
                {
                  "product": "Scada",
                  "version": "9.8.7",
                  "commit": "abcdef1",
                  "buildTime": "2026-12-25T23:18:00+08:00",
                  "schema": { "config": "31", "runtime": "31", "history": "1" }
                }
                """;
            File.WriteAllText(Path.Combine(directory, BuildInfo.FileName), json);
            var loaded = BuildInfo.LoadFromDirectory(directory);
            Assert.Equal("9.8.7", loaded.Version);
            Assert.Equal("abcdef1", loaded.Commit);
            Assert.Equal("31", loaded.Schema.Runtime);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"product":"Scada","version":"0.1.0","commit":"xyz","buildTime":"2026-12-25T23:18:00+08:00","schema":{"config":"31","runtime":"31","history":"1"}}""")]
    [InlineData("""{"product":"Scada","version":"0.1.0","commit":"abcdef1","buildTime":"not-a-date","schema":{"config":"31","runtime":"31","history":"1"}}""")]
    [InlineData("""{"product":"Scada","version":"0.1.0","commit":"abcdef1","buildTime":"2026-12-25T23:18:00+08:00","schema":{"config":"x","runtime":"31","history":"1"}}""")]
    public void InvalidManifestIsRejected(string json) =>
        Assert.Throws<InvalidDataException>(() => BuildInfo.Parse(json));
}
