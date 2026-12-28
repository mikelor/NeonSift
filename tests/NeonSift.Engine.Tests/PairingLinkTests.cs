using NeonSift.Contracts;

namespace NeonSift.Engine.Tests;

/// <summary>The link in the QR code for the phone app: everything in it is checked, since it comes from a camera (sprint 11).</summary>
public sealed class PairingLinkTests
{
    private const string Cert = "E2DB013F8A69051350021B72F537B7D42C9E8233F7F75FEF4D7064360DE85D58";

    [Fact]
    public void A_link_says_what_it_was_made_from_and_does_not_show_its_code_when_printed()
    {
        var made = new PairingLink(["192.168.4.20", "10.0.0.4", "fd00::20"], 7311, "482913", Cert);

        var read = PairingLink.TryParse(made.ToUriString());

        Assert.NotNull(read);
        Assert.Equal(made.Hosts, read.Hosts);
        Assert.Equal((made.Port, made.Code, made.CertificateSha256), (read.Port, read.Code, read.CertificateSha256));
        Assert.DoesNotContain("482913", made.ToString(), StringComparison.Ordinal);
        Assert.StartsWith("neonsift://pair?", made.ToUriString(), StringComparison.Ordinal);
        Assert.EndsWith("#code=482913", made.ToUriString(), StringComparison.Ordinal);
        Assert.DoesNotContain("482913", made.ToUriString().Split('#')[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://192.168.4.20:7321/pair#482913")]                                       // the browser's link is not the app's
    [InlineData("neonsift://other?host=192.168.4.20&port=7311&cert=" + Cert + "#code=482913")]
    [InlineData("neonsift://pair")]
    [InlineData("neonsift://pair?host=192.168.4.20&port=7311&code=482913&cert=" + Cert)]        // the code goes after the #, never in the query
    [InlineData("neonsift://pair?host=192.168.4.20&port=7311&cert=" + Cert)]                    // no code
    [InlineData("neonsift://pair?host=192.168.4.20&port=7311&cert=" + Cert + "#482913")]
    [InlineData("neonsift://pair?host=192.168.4.20&port=7311#code=482913")]                     // no certificate to expect
    [InlineData("neonsift://pair?host=192.168.4.20&port=7311&cert=E2DB#code=482913")]
    [InlineData("neonsift://pair?host=192.168.4.20&port=7311&cert=" + Cert + "00#code=482913")]
    [InlineData("neonsift://pair?host=photos.example&port=7311&cert=" + Cert + "#code=482913")]      // a name could be made to mean another machine
    [InlineData("neonsift://pair?host=192.168.4.20:8080&port=7311&cert=" + Cert + "#code=482913")]
    [InlineData("neonsift://pair?host=192.168.004.020&port=7311&cert=" + Cert + "#code=482913")]
    [InlineData("neonsift://pair?host=192.168.4.20,&port=7311&cert=" + Cert + "#code=482913")]
    [InlineData("neonsift://pair?host=&port=7311&cert=" + Cert + "#code=482913")]
    [InlineData("neonsift://pair?host=192.168.4.20&port=0&cert=" + Cert + "#code=482913")]
    [InlineData("neonsift://pair?host=192.168.4.20&port=70000&cert=" + Cert + "#code=482913")]
    [InlineData("neonsift://pair?host=192.168.4.20&port=+7311&cert=" + Cert + "#code=482913")]
    [InlineData("neonsift://pair?host=192.168.4.20&port=7311&cert=" + Cert + "#code=48a913")]
    [InlineData("neonsift://pair?host=192.168.4.20&port=7311&cert=" + Cert + "#code=12")]
    [InlineData("neonsift://pair?host=192.168.4.20&port=7311&cert=" + Cert + "&token=x#code=482913")]   // nothing unexpected
    [InlineData("neonsift://pair?host=192.168.4.20&host=10.0.0.4&port=7311&cert=" + Cert + "#code=482913")]
    public void Anything_that_is_not_exactly_such_a_link_is_not_read(string? text) =>
        Assert.Null(PairingLink.TryParse(text));

    [Fact]
    public void A_link_far_too_long_to_be_one_is_not_read() =>
        Assert.Null(PairingLink.TryParse("neonsift://pair?host=" + string.Join(',', Enumerable.Repeat("192.168.4.20", 60)) + "&port=7311&cert=" + Cert + "#code=482913"));

    [Theory]
    [InlineData("E2:DB:01:3F:8A:69:05:13:50:02:1B:72:F5:37:B7:D4:2C:9E:82:33:F7:F7:5F:EF:4D:70:64:36:0D:E8:5D:58", Cert)]
    [InlineData("e2db013f8a69051350021b72f537b7d42c9e8233f7f75fef4d7064360de85d58", Cert)]
    [InlineData("E2 DB 01 3F 8A 69 05 13 50 02 1B 72 F5 37 B7 D4 2C 9E 82 33 F7 F7 5F EF 4D 70 64 36 0D E8 5D 58", Cert)]
    [InlineData("E2:DB", null)]
    [InlineData("not a fingerprint", null)]
    [InlineData(null, null)]
    public void A_fingerprint_is_compared_in_one_form_however_it_was_shown(string? shown, string? expected) =>
        Assert.Equal(expected, PairingLink.NormalizeFingerprint(shown));
}
