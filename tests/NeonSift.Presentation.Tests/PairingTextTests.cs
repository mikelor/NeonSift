using System.Globalization;
using NeonSift.Contracts;

namespace NeonSift.Presentation.Tests;

public sealed class PairingTextTests
{
    [Theory]
    [InlineData("482913", "482 913")]
    [InlineData("12", "12")]
    public void A_code_is_set_in_two_groups(string code, string expected) => Assert.Equal(expected, PairingText.Spaced(code));

    [Theory]
    [InlineData(300, "5 min 00 s")]
    [InlineData(61, "1 min 01 s")]
    [InlineData(59.2, "60 seconds")]
    [InlineData(1, "1 second")]
    [InlineData(0, "")]
    [InlineData(-5, "")]
    public void Time_left_is_said_in_words(double seconds, string expected) => Assert.Equal(expected, PairingText.TimeLeft(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void The_link_in_the_qr_keeps_the_code_after_the_hash_where_no_server_is_sent_it()
    {
        var link = new Uri(PairingText.PairingLink("192.168.4.20", 7321, "482913"));

        Assert.Equal("https://192.168.4.20:7321/pair", link.GetLeftPart(UriPartial.Query));
        Assert.Equal("#482913", link.Fragment);
        Assert.Empty(link.Query);
    }

    [Fact]
    public void The_apps_qr_holds_where_the_engine_is_the_code_and_the_certificate_to_expect()
    {
        var lan = new LanStatus(true, 7311, ["192.168.4.20", "10.0.0.4"], "E2:DB:01:3F:8A:69:05:13:50:02:1B:72:F5:37:B7:D4:2C:9E:82:33:F7:F7:5F:EF:4D:70:64:36:0D:E8:5D:58");

        var read = PairingLink.TryParse(PairingText.AppLink(lan, "482913"));

        Assert.NotNull(read);
        Assert.Equal((7311, "482913", "E2DB013F8A69051350021B72F537B7D42C9E8233F7F75FEF4D7064360DE85D58"), (read.Port, read.Code, read.CertificateSha256));
        Assert.Equal(["192.168.4.20", "10.0.0.4"], read.Hosts);
    }

    [Theory]
    [InlineData(false, 7311, "192.168.4.20", "E2:DB")]      // no certificate worth the name
    [InlineData(true, 7311, null, null)]
    [InlineData(true, null, "192.168.4.20", null)]
    public void Without_an_address_a_port_and_a_certificate_there_is_no_qr_for_the_app(bool enabled, int? port, string? address, string? fingerprint) =>
        Assert.Null(PairingText.AppLink(new LanStatus(enabled, port, address is null ? [] : [address], fingerprint), "482913"));

    [Fact]
    public void A_qr_is_a_square_path_with_a_quiet_border()
    {
        var (path, side) = PairingText.Qr(PairingText.PairingLink("192.168.4.20", 7321, "482913"));

        Assert.StartsWith("M", path, StringComparison.Ordinal);
        Assert.InRange(side, 21 + 6, 60);
    }

    [Theory]
    [InlineData(null, "not used yet")]
    [InlineData(1, "in use now")]
    [InlineData(20, "last used 20 minutes ago")]
    [InlineData(90, "last used an hour ago")]
    [InlineData(300, "last used 5 hours ago")]
    public void When_a_device_was_last_used_is_said_plainly(int? minutesAgo, string expected)
    {
        var now = new DateTimeOffset(2026, 12, 27, 18, 0, 0, TimeSpan.Zero);
        Assert.Equal(expected, PairingText.LastSeen(minutesAgo is { } minutes ? now.AddMinutes(-minutes) : null, now));
    }
}
