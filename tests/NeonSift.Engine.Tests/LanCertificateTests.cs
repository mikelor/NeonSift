using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Hosting;
using NeonSift.Engine.Tests.Support;

namespace NeonSift.Engine.Tests;

/// <summary>The certificate of the LAN listeners, and the rule that only they leave this machine (sprint 10).</summary>
public sealed class LanCertificateTests : IDisposable
{
    private readonly TempFolder _data = new("neonsift-cert");

    public void Dispose() => _data.Dispose();

    private string File_ => Path.Combine(_data.Path, "lan-certificate.pfx");

    [Fact]
    public void The_first_use_makes_one_with_its_key_and_leaves_nothing_half_written()
    {
        using var made = LanCertificate.GetOrCreate(_data.Path, out var replaced);

        Assert.Null(replaced);
        Assert.True(made.HasPrivateKey);
        Assert.True(made.NotAfter > DateTime.Now.AddYears(4));
        Assert.Equal(["lan-certificate.pfx"], Directory.GetFiles(_data.Path).Select(Path.GetFileName));
        Assert.Matches("^([0-9A-F]{2}:){31}[0-9A-F]{2}$", LanCertificate.Fingerprint(made));
    }

    [Fact]
    public void The_same_one_is_used_at_every_start_after_that()
    {
        using var first = LanCertificate.GetOrCreate(_data.Path);
        using var second = LanCertificate.GetOrCreate(_data.Path, out var replaced);

        Assert.Null(replaced);
        Assert.Equal(LanCertificate.Fingerprint(first), LanCertificate.Fingerprint(second));
        Assert.True(second.HasPrivateKey);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]      // with something there that every starter would want to replace
    public async Task Hosts_that_start_at_the_same_moment_all_present_the_same_one(bool damaged)
    {
        if (damaged)
        {
            File.WriteAllBytes(File_, [1, 2, 3, 4]);
        }

        // The engine and the web host do this, each in its own process; the file that keeps
        // them apart works the same between threads.
        using var together = new Barrier(8);
        var starts = Enumerable.Range(0, 8).Select(_ => Task.Factory.StartNew(
            () =>
            {
                together.SignalAndWait(TestContext.Current.CancellationToken);
                using var used = LanCertificate.GetOrCreate(_data.Path, out var replaced);
                return (Fingerprint: LanCertificate.Fingerprint(used), Replaced: replaced is not null);
            },
            TestContext.Current.CancellationToken,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)).ToArray();
        var results = await Task.WhenAll(starts);

        Assert.Single(results.Select(result => result.Fingerprint).Distinct());
        Assert.Equal(damaged ? 1 : 0, results.Count(result => result.Replaced));      // one made it; the rest found it
        Assert.Equal(["lan-certificate.pfx"], Directory.GetFiles(_data.Path).Select(Path.GetFileName));

        using var kept = LanCertificate.GetOrCreate(_data.Path);
        Assert.Equal(results[0].Fingerprint, LanCertificate.Fingerprint(kept));
    }

    [Fact]
    public void A_damaged_file_is_replaced_and_the_host_is_told_why()
    {
        using var first = LanCertificate.GetOrCreate(_data.Path);
        File.WriteAllBytes(File_, [1, 2, 3, 4]);

        using var second = LanCertificate.GetOrCreate(_data.Path, out var replaced);

        Assert.Equal("the one kept in the data folder could not be read", replaced);
        Assert.NotEqual(LanCertificate.Fingerprint(first), LanCertificate.Fingerprint(second));

        // And the new one is what is kept.
        using var third = LanCertificate.GetOrCreate(_data.Path, out var again);
        Assert.Null(again);
        Assert.Equal(LanCertificate.Fingerprint(second), LanCertificate.Fingerprint(third));
    }

    [Theory]
    [InlineData(20, true)]      // less than thirty days left
    [InlineData(-1, true)]      // run out already
    [InlineData(45, false)]
    public void One_about_to_run_out_is_replaced_and_the_host_is_told_why(int daysLeft, bool expected)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=old", key, HashAlgorithmName.SHA256);
        using var old = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddYears(-1), DateTimeOffset.UtcNow.AddDays(daysLeft));
        File.WriteAllBytes(File_, old.Export(X509ContentType.Pkcs12));

        using var used = LanCertificate.GetOrCreate(_data.Path, out var replaced);

        Assert.Equal(expected, replaced is not null);
        Assert.Equal(expected, LanCertificate.Fingerprint(old) != LanCertificate.Fingerprint(used));
        if (expected)
        {
            Assert.StartsWith("the one kept in the data folder runs out on ", replaced, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void One_without_its_key_is_replaced()
    {
        using var first = LanCertificate.GetOrCreate(_data.Path);
        File.WriteAllBytes(File_, first.Export(X509ContentType.Cert));

        using var second = LanCertificate.GetOrCreate(_data.Path, out var replaced);

        Assert.NotNull(replaced);
        Assert.True(second.HasPrivateKey);
    }

    [Theory]
    [InlineData("http://0.0.0.0:5310")]
    [InlineData("http://*:5310")]
    [InlineData("http://+:5310")]
    [InlineData("http://[::]:5310")]
    [InlineData("http://192.168.1.20:5310")]
    [InlineData("https://example.com")]
    [InlineData("http://127.0.0.1:5310;http://0.0.0.0:5311")]
    [InlineData("not an address")]
    public void With_lan_access_on_a_host_told_to_listen_anywhere_but_this_machine_does_not_start(string configured)
    {
        var refused = Assert.Throws<InvalidOperationException>(() => LanCertificate.LoopbackUrls(configured, "http://127.0.0.1:5310"));
        Assert.Contains("is not a loopback address", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Loopback_addresses_are_kept_as_given_and_the_fallback_is_used_when_none_are()
    {
        Assert.Equal(
            ["http://localhost:1/", "http://127.0.0.1:2/", "http://[::1]:3/"],
            LanCertificate.LoopbackUrls("http://localhost:1; http://127.0.0.1:2;http://[::1]:3;", "http://127.0.0.1:9").Select(url => url.AbsoluteUri));
        Assert.Equal(["http://127.0.0.1:9/"], LanCertificate.LoopbackUrls(" ", "http://127.0.0.1:9").Select(url => url.AbsoluteUri));
    }
}
