extern alias updated;

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Genie.Core.Update;
using Genie.Core.Update.Sources;
using Genie.Core.Update.Updaters;
using Genie.TestPlugin;
using Xunit;

namespace Genie.Core.Tests;

public sealed class PluginUpdateIdentityTests : IAsyncDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly GenieCore _core;
    private readonly PalettePlugin _unrelated = new("test.unrelated", "0.5.0");
    private readonly string _target;
    private readonly PluginUpdater _updater;

    public PluginUpdateIdentityTests()
    {
        _core = new GenieCore(dataDirectoryOverride: _dir, gameThreadOverride: false);
        _core.Plugins.Register(_unrelated);
        var feed = new FeedEntry { AssetPattern = "Palette-{os}.dll" };
        var asset = PluginUpdater.ResolveAssetName(feed.AssetPattern);
        _target = Path.Combine(_dir, asset);
        File.Copy(typeof(PalettePlugin).Assembly.Location, _target);
        _updater = new PluginUpdater(feed, new Release(asset), _dir, _core.Plugins);
    }

    [Fact]
    public async Task AnUnloadedDllUsesItsFileVersionWithAnotherPluginRegistered()
    {
        Assert.Equal(FileVersionInfo.GetVersionInfo(_target).FileVersion, _updater.CurrentVersion);
        Assert.True((await _updater.CheckAsync()).UpdateAvailable);
        File.Delete(_target);
        Assert.Equal("(not installed)", _updater.CurrentVersion);
    }

    [Fact]
    public async Task LoadedTargetUsesItsDeclaredVersion()
    {
        Assert.True(_core.Plugins.LoadFile(_target));
        Assert.Equal("3.0.0", _updater.CurrentVersion);
        Assert.False((await _updater.CheckAsync()).UpdateAvailable);
    }

    [Fact]
    public async Task ApplyReloadsEveryRegistrationFromTheTargetFileAndKeepsTheOtherPlugin()
    {
        Assert.True(_core.Plugins.LoadFile(_target));
        var loaded = _core.Plugins.Plugins.Where(p => p != _unrelated).ToArray();
        Assert.Equal(2, loaded.Length);
        loaded[0].Enabled = false;

        var result = await _updater.ApplyAsync();

        Assert.True(result.Succeeded, result.Summary);
        Assert.Contains("(reloaded)", result.Summary);
        Assert.Contains(_unrelated, _core.Plugins.Plugins);
        Assert.Equal("4.0.0", _updater.CurrentVersion);
        foreach (var previous in loaded)
        {
            var current = _core.Plugins.Plugins.Single(p => p.Id == previous.Id);
            Assert.NotSame(previous, current);
            Assert.Equal(previous.Enabled, current.Enabled);
            Assert.Equal("Original palette", Message(previous));
            Assert.Equal("Replacement palette and accent colours", Message(current));
            Assert.Equal(_dir, Path.GetDirectoryName(current.GetType().Assembly.Location));
            Assert.True(File.Exists(current.GetType().Assembly.Location));
        }
    }

    [Fact]
    public async Task FailedWriteKeepsTheInstalledDllAndItsRunningPlugins()
    {
        Assert.True(_core.Plugins.LoadFile(_target));
        var previous = _core.Plugins.Plugins.ToArray();
        var bytes = File.ReadAllBytes(_target);
        var attributes = File.GetAttributes(_target);
        try
        {
            File.SetAttributes(_target, attributes | FileAttributes.ReadOnly);
            var asset = Path.GetFileName(_target);
            var updater = new PluginUpdater(new FeedEntry { AssetPattern = asset }, new Release(asset), _dir, _core.Plugins);
            var result = await updater.ApplyAsync();
            Assert.False(result.Succeeded);
            Assert.Equal(previous, _core.Plugins.Plugins.ToArray());
            Assert.Equal(bytes, File.ReadAllBytes(_target));
        }
        finally { File.SetAttributes(_target, attributes); }
    }

    [Fact]
    public async Task FeedCasingKeepsTheOriginalInstalledFilename()
    {
        var name = Path.GetFileName(_target);
        var updater = new PluginUpdater(new FeedEntry { AssetPattern = name.ToLowerInvariant() },
            new Release(name), _dir, _core.Plugins);
        Assert.True(_core.Plugins.LoadFile(_target));
        Assert.Equal("3.0.0", updater.CurrentVersion);
        Assert.Contains("(reloaded)", (await updater.ApplyAsync()).Summary);
        Assert.Single(Directory.EnumerateFiles(_dir, "*.dll"));
    }

    private static string Message(Genie.Plugins.IGeniePlugin plugin)
    {
        using var reader = new StreamReader(plugin.GetType().Assembly.GetManifestResourceStream("message.txt")!);
        return reader.ReadToEnd().Trim();
    }

    public async ValueTask DisposeAsync()
    {
        await _core.DisposeAsync();
        Directory.Delete(_dir, recursive: true);
    }

    private sealed class Release(string name) : IReleaseSource
    {
        public string Description => "Test release";
        public Task<ReleaseInfo?> GetLatestReleaseAsync(string channel = "stable", CancellationToken ct = default)
            => Task.FromResult<ReleaseInfo?>(new("2.0.0", null, null, DateTimeOffset.UnixEpoch, false,
                [new ReleaseAsset(name, "", 0, null)]));
        public Task<byte[]> DownloadAssetAsync(ReleaseAsset asset, CancellationToken ct = default)
            => File.ReadAllBytesAsync(typeof(updated::Genie.TestPlugin.PalettePlugin).Assembly.Location, ct);
    }
}
