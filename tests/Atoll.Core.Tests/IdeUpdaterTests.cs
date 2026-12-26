using System.Security.Cryptography;
using System.Text;
using Atoll.Core.Plugins;
using Atoll.Core.Updates;

namespace Atoll.Core.Tests;

public sealed class IdeUpdaterTests : IDisposable
{
    private const string Name = "Atoll-0.9.1-Setup-x64.exe";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "atoll-update-" + Guid.NewGuid().ToString("N"));
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly Dictionary<string, byte[]> _web = new();
    private readonly byte[] _setup = RandomNumberGenerator.GetBytes(700_000);
    private int _opened;

    public void Dispose()
    {
        _key.Dispose();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>Puts a release on the "web": the installer, the list, the signature.</summary>
    private void Release(string? list = null, ECDsa? signedBy = null, bool signature = true, byte[]? served = null)
    {
        var sums = Encoding.UTF8.GetBytes(list ?? $"{Hash(_setup)}  {Name}\r\n");
        _web[Name] = served ?? _setup;
        _web[IdeUpdater.ChecksumsFile] = sums;
        if (signature)
        {
            _web[IdeUpdater.ChecksumsFile + ".sig"] = Encoding.UTF8.GetBytes(CatalogSignature.Create(sums, signedBy ?? _key));
        }
    }

    private IdeUpdater Updater(string? architecture = "x64", Func<string, Stream>? open = null) =>
        new("0.9.0", architecture, _folder, [CatalogSignature.PublicKeyText(_key)],
            _ => Task.FromResult<AvailableUpdate?>(new AvailableUpdate("0.9.1", "https://github.com/x")
            {
                Files = _web.ToDictionary(f => f.Key, f => new ReleaseFile(f.Key, f.Key == Name ? _setup.Length : f.Value.Length)),
            }),
            (url, _) =>
            {
                _opened += url == Name ? 1 : 0;
                return Task.FromResult(open is not null && url == Name ? open(url) : new MemoryStream(_web[url]));
            });

    private async Task<IdeUpdater> Downloaded(IdeUpdater updater)
    {
        Assert.True(await updater.CheckAsync(CancellationToken.None));
        await updater.DownloadAsync();
        return updater;
    }

    [Fact]
    public async Task A_signed_update_is_downloaded_and_ready()
    {
        Release();
        var updater = Updater();
        var stages = new List<UpdateStage>();
        updater.Changed += () =>
        {
            lock (stages) // progress comes on other threads when there is no window
            {
                stages.Add(updater.Stage);
            }
        };
        await Downloaded(updater);

        Assert.Equal(UpdateStage.Ready, updater.Stage);
        Assert.Null(updater.Error);
        Assert.Equal(_setup, File.ReadAllBytes(updater.Setup!.Path));
        lock (stages)
        {
            Assert.Equal([UpdateStage.Checking, UpdateStage.Available, UpdateStage.Downloading, UpdateStage.Ready], stages.Distinct());
        }

        using var file = IdeUpdater.OpenChecked(updater.Setup);
        Assert.NotNull(file);
    }

    private async Task Refused()
    {
        var updater = await Downloaded(Updater());
        Assert.Equal(UpdateStage.Available, updater.Stage);
        Assert.NotNull(updater.Error);
        Assert.Null(updater.Setup);
        Assert.False(Directory.Exists(_folder) && Directory.EnumerateFiles(_folder).Any());
    }

    [Fact]
    public async Task A_list_signed_by_someone_else_is_refused_before_the_download()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Release(signedBy: other);
        await Refused();
        Assert.Equal(0, _opened);
    }

    [Fact]
    public async Task A_list_changed_after_signing_is_refused()
    {
        Release();
        _web[IdeUpdater.ChecksumsFile] = Encoding.UTF8.GetBytes($"{Hash([1])}  {Name}\n");
        await Refused();
    }

    [Fact]
    public async Task A_signed_list_of_an_older_release_does_not_pass_for_a_new_one()
    {
        Release(list: $"{Hash(_setup)}  Atoll-0.8.0-Setup-x64.exe\n");
        await Refused();
    }

    [Fact]
    public async Task A_replaced_installer_is_refused_and_deleted()
    {
        Release(served: [1, 2, 3]);
        await Refused();
    }

    [Fact]
    public async Task An_endless_download_is_stopped()
    {
        Release(served: new byte[5_000_000]);
        await Refused();
    }

    [Fact]
    public async Task Without_a_signature_or_an_installation_only_the_page_is_offered()
    {
        Release(signature: false);
        var unsigned = Updater();
        await unsigned.CheckAsync(CancellationToken.None);
        Assert.Null(unsigned.Installer);

        Release();
        var portable = Updater(architecture: null);
        await portable.CheckAsync(CancellationToken.None);
        Assert.Null(portable.Installer);
        await portable.DownloadAsync();
        Assert.Equal(UpdateStage.Available, portable.Stage);

        var other = Updater("arm64");
        await other.CheckAsync(CancellationToken.None);
        Assert.Null(other.Installer);
    }

    [Fact]
    public async Task A_cancelled_download_can_be_started_again()
    {
        Release();
        IdeUpdater updater = null!;
        updater = Updater(open: _ => new Cancelling(() => updater.CancelDownload()));
        await Downloaded(updater);

        Assert.Equal(UpdateStage.Available, updater.Stage);
        Assert.Null(updater.Error);
        Assert.Empty(Directory.EnumerateFiles(_folder));
    }

    [Fact]
    public async Task An_installer_downloaded_before_is_not_downloaded_again_but_a_damaged_one_is()
    {
        Release();
        await Downloaded(Updater());
        await Downloaded(Updater());
        Assert.Equal(1, _opened);

        File.WriteAllBytes(Path.Combine(_folder, Name), [0]);
        Assert.Equal(UpdateStage.Ready, (await Downloaded(Updater())).Stage);
        Assert.Equal(2, _opened);
    }

    [Fact]
    public async Task An_installer_replaced_after_the_check_is_not_started()
    {
        Release();
        var setup = (await Downloaded(Updater())).Setup!;
        File.WriteAllBytes(setup.Path, [1]);
        Assert.Null(IdeUpdater.OpenChecked(setup));
        File.Delete(setup.Path);
        Assert.Null(IdeUpdater.OpenChecked(setup));
    }

    [Fact]
    public async Task A_failed_check_says_so_and_keeps_what_was_known()
    {
        var updater = new IdeUpdater("0.9.0", "x64", _folder, [], _ => throw new HttpRequestException("no network"), (_, _) => throw new IOException());
        Assert.False(await updater.CheckAsync(CancellationToken.None));
        Assert.Equal((UpdateStage.None, "no network"), (updater.Stage, updater.Error));
    }

    [Fact]
    public void The_next_start_knows_whether_the_installation_happened_and_cleans_up()
    {
        Assert.Null(IdeUpdater.FinishPrevious(_folder, "0.9.0")); // nothing was ever downloaded
        Directory.CreateDirectory(_folder);
        var setup = Path.Combine(_folder, Name);
        File.WriteAllText(setup, "");
        File.WriteAllText(setup + ".part", "");
        IdeUpdater.MarkStarted(_folder, "0.9.1");

        Assert.Equal("0.9.1", IdeUpdater.FinishPrevious(_folder, "0.9.0"));
        Assert.Equal([setup], Directory.GetFiles(_folder)); // still to be installed
        Assert.Null(IdeUpdater.FinishPrevious(_folder, "0.9.0")); // said once

        IdeUpdater.MarkStarted(_folder, "0.9.1");
        Assert.Null(IdeUpdater.FinishPrevious(_folder, "0.9.1"));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    private sealed class Cancelling(Action cancel) : MemoryStream(new byte[1000])
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }
}
