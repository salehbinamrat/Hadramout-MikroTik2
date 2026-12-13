using Hadramout.Core;
using Xunit;

namespace Hadramout.Core.Tests;

public sealed class VoucherQrPayloadTests
{
    [Fact]
    public void BuildsUsernameOnlyUrlWithoutPasswordParameter()
    {
        string url = VoucherQrPayload.BuildHotspotLoginUrl(
            "wifi.local",
            VoucherLoginMode.UsernameOnly,
            "94827163");

        Assert.Equal("http://wifi.local/login?username=94827163", url);
    }

    [Fact]
    public void BuildsSameUsernameAndPasswordUrl()
    {
        string url = VoucherQrPayload.BuildHotspotLoginUrl(
            "10.5.50.1",
            VoucherLoginMode.Identical,
            "A1B2C3");

        Assert.Equal("http://10.5.50.1/login?username=A1B2C3&password=A1B2C3", url);
    }

    [Fact]
    public void BuildsDistinctCredentialsUrlAndRejectsMissingPassword()
    {
        string url = VoucherQrPayload.BuildHotspotLoginUrl(
            "hotspot.net",
            VoucherLoginMode.Different,
            "user+1",
            "p@ss#2",
            useHttps: true);

        Assert.Equal("https://hotspot.net/login?username=user%2B1&password=p%40ss%232", url);
        Assert.Throws<ArgumentException>(() =>
            VoucherQrPayload.BuildHotspotLoginUrl("hotspot.net", VoucherLoginMode.Different, "u1", null));
    }
}
