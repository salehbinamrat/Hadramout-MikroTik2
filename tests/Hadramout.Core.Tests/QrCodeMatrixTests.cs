using Hadramout.Core;
using Xunit;

namespace Hadramout.Core.Tests;

public sealed class QrCodeMatrixTests
{
    [Fact]
    public void EncodesHotspotLoginUrlWithValidFinderPatternsAndQuietZone()
    {
        string url = VoucherQrPayload.BuildHotspotLoginUrl(
            "wifi.local",
            VoucherLoginMode.Different,
            "94827163",
            "P@ss99");

        QrCodeMatrix matrix = QrCodeMatrix.Encode(url);

        Assert.True(matrix.Version >= 2);
        Assert.Equal(matrix.Version * 4 + 17, matrix.Size);
        Assert.Equal(4, matrix.QuietZoneModules);
        // Top-left finder center and corners must be dark
        Assert.True(matrix.IsDark(0, 0));
        Assert.True(matrix.IsDark(3, 3));
        Assert.False(matrix.IsDark(1, 1));
        // Top-right and bottom-left finder centers must be dark
        Assert.True(matrix.IsDark(3, matrix.Size - 4));
        Assert.True(matrix.IsDark(matrix.Size - 4, 3));
    }

    [Fact]
    public void RejectsEmptyOrOversizedPayloads()
    {
        Assert.Throws<ArgumentException>(() => QrCodeMatrix.Encode(string.Empty));
        Assert.Throws<ArgumentException>(() => QrCodeMatrix.Encode(new string('A', 220)));
    }
}
