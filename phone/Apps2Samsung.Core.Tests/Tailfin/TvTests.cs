using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Apps2Samsung.Models;
using Tailfin;

namespace Apps2Samsung.Tests.TailfinTests;

public class TvTests
{
    // phone/test.sh starts these and names them here; without them the tests that need one pass unrun.
    private static readonly string? Lg = Environment.GetEnvironmentVariable("TEST_LG_TV");
    private static readonly string? Adb = Environment.GetEnvironmentVariable("TEST_ADB_PORT");
    private const string Passphrase = "A1B2C3";

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    [Fact]
    public void LgInstallStates()
    {
        Assert.False(LgTv.InstallFinished(Json("""{"returnValue":true,"subscribed":true}""")));
        Assert.False(LgTv.InstallFinished(Json("""{"details":{"state":"installing"}}""")));
        Assert.True(LgTv.InstallFinished(Json("""{"details":{"state":"installed"}}""")));
        Assert.True(LgTv.InstallFinished(Json("""{"details":{"state":"SUCCESS"}}""")));
        var failed = Assert.Throws<TvException>(() => LgTv.InstallFinished(
            Json("""{"details":{"state":"install FAILED","errorCode":-5,"reason":"FAILED_IPKG_INSTALL"}}""")));
        Assert.Contains("storage", failed.Message);
    }

    [Theory]
    [InlineData("""{"result":"success","errorCode":"200","errorMsg":"GNL"}""", true)]
    [InlineData("""{"result":"fail","errorCode":"ERR_005","errorMsg":"Check user session"}""", false)]
    [InlineData("<html>maintenance</html>", false)]
    [InlineData("[]", false)]
    public void LgRenewAnswers(string answer, bool renewed) => Assert.Equal(renewed, LgTv.Renewed(answer));

    [Fact]
    public void HostsStayInTheNetwork()
    {
        var hosts = TvFinder.Hosts(new LocalNetwork(IPAddress.Parse("192.168.1.20"), IPAddress.Parse("255.255.0.0"))).ToList();
        Assert.Equal(253, hosts.Count);
        Assert.Equal("192.168.1.1", hosts[0]);
        Assert.Equal("192.168.1.254", hosts[^1]);
        Assert.DoesNotContain("192.168.1.20", hosts);
        Assert.Equal(["10.0.0.130"], TvFinder.Hosts(new LocalNetwork(IPAddress.Parse("10.0.0.129"), IPAddress.Parse("255.255.255.252"))));
    }

    [Fact]
    public void AdbPublicKeyIsWhatTheTvComputesWith()
    {
        using var key = RSA.Create(2048);
        var blob = Convert.FromBase64String(AdbDevice.PublicKey(key));
        Assert.Equal(524, blob.Length);
        Assert.Equal(64u, BitConverter.ToUInt32(blob, 0));
        // n * n0inv = -1 mod 2^32
        Assert.Equal(uint.MaxValue, unchecked(BitConverter.ToUInt32(blob, 4) * BitConverter.ToUInt32(blob, 8)));
        Assert.Equal(key.ExportParameters(false).Modulus, blob[8..264].Reverse());
        Assert.Equal(65537u, BitConverter.ToUInt32(blob, 520));
    }

    [Fact]
    public async Task LgInstall()
    {
        if (Lg is null) return;
        using var http = new HttpClient();
        var key = await LgTv.FetchKeyAsync(http, Lg);

        var wrong = await Assert.ThrowsAsync<TvException>(() => new LgTv(Lg, key, "a1b2c3").ReadSessionTokenAsync());
        Assert.Equal(TvProblem.WrongPassphrase, wrong.Problem);

        var tv = new LgTv(Lg, key, Passphrase);
        Assert.Equal("0123456789abcdef0123456789abcdef", await tv.ReadSessionTokenAsync());

        var broken = await Assert.ThrowsAsync<TvException>(() => tv.InstallAsync(new MemoryStream("no package"u8.ToArray()), 10, null, null));
        Assert.Equal(TvProblem.InstallFailed, broken.Problem);
        Assert.Contains("FAILED_IPKG_INSTALL", broken.Message);

        await using var package = File.OpenRead(Environment.GetEnvironmentVariable("TEST_IPK")!);
        double last = 0;
        await tv.InstallAsync(package, package.Length, "0123456789abcdef", share => { Assert.True(share >= last); last = share; });
        Assert.Equal(1, last);
    }

    [Fact]
    public async Task LgNotReady()
    {
        using var http = new HttpClient();
        var noServer = await Assert.ThrowsAsync<TvException>(() => LgTv.FetchKeyAsync(http, "127.0.0.1", port: 1));
        Assert.Equal(TvProblem.KeyServerOff, noServer.Problem);
        using var rsa = RSA.Create(2048);
        var off = await Assert.ThrowsAsync<TvException>(() =>
            new LgTv("127.0.0.1", rsa.ExportRSAPrivateKeyPem(), "") { Port = 1 }.ReadSessionTokenAsync());
        Assert.Equal(TvProblem.DeveloperModeOff, off.Problem);
    }

    [Fact]
    public async Task AdbInstall()
    {
        var off = await Assert.ThrowsAsync<TvException>(() => AdbDevice.ConnectAsync("127.0.0.1", RSA.Create(2048), null, port: 1));
        Assert.Equal(TvProblem.AdbOff, off.Problem);
        if (Adb is null) return;

        using var key = RSA.Create();
        key.ImportFromPem(File.ReadAllText(Environment.GetEnvironmentVariable("TEST_ADB_KEY")!));
        using var tv = await AdbDevice.ConnectAsync("127.0.0.1", key, null, port: int.Parse(Adb));
        Assert.StartsWith("device::", tv.Banner);
        Assert.Equal("hello", (await tv.ShellAsync("echo hello")).Trim());

        var broken = await Assert.ThrowsAsync<TvException>(() => tv.InstallAsync(new MemoryStream(Encoding.ASCII.GetBytes("no app")), 6, null));
        Assert.Equal(TvProblem.InstallFailed, broken.Problem);

        await using var apk = File.OpenRead(Environment.GetEnvironmentVariable("TEST_APK")!);
        await tv.InstallAsync(apk, apk.Length, null);
        Assert.Contains("org.jellyfin.androidtv", await tv.ShellAsync("pm list packages org.jellyfin.androidtv"));
    }
}
