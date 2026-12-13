namespace Hadramout.Core;

/// <summary>
/// Builds minimal, scannable QR payloads for MikroTik voucher login without leaking administrative data.
/// Uses the canonical <see cref="VoucherLoginMode"/> defined in <see cref="SecureVoucherGenerator"/>.
/// </summary>
public static class VoucherQrPayload
{
    public const int MaxPayloadLength = 256;

    public static string BuildHotspotLoginUrl(
        string portalHost,
        VoucherLoginMode mode,
        string username,
        string? password = null,
        bool useHttps = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portalHost);
        ArgumentException.ThrowIfNullOrWhiteSpace(username);

        string cleanHost = portalHost.Trim().TrimEnd('/');
        if (cleanHost.Contains("://", StringComparison.Ordinal) ||
            cleanHost.Contains('/', StringComparison.Ordinal) ||
            cleanHost.Contains('?', StringComparison.Ordinal) ||
            cleanHost.Contains('#', StringComparison.Ordinal))
        {
            throw new ArgumentException("Portal host must be a bare host or IP address.", nameof(portalHost));
        }

        string encodedUser = Uri.EscapeDataString(username.Trim());
        string scheme = useHttps ? "https" : "http";

        string url = mode switch
        {
            VoucherLoginMode.UsernameOnly =>
                $"{scheme}://{cleanHost}/login?username={encodedUser}",

            VoucherLoginMode.Identical =>
                $"{scheme}://{cleanHost}/login?username={encodedUser}&password={encodedUser}",

            VoucherLoginMode.Different =>
                BuildDistinctUrl(scheme, cleanHost, encodedUser, password),

            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported voucher login mode.")
        };

        if (url.Length > MaxPayloadLength)
        {
            throw new InvalidOperationException(
                $"QR payload exceeds maximum safe scannable length ({MaxPayloadLength} characters).");
        }

        return url;
    }

    private static string BuildDistinctUrl(string scheme, string cleanHost, string encodedUser, string? password)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            throw new ArgumentException(
                "Password is required when using Different mode.",
                nameof(password));
        }

        string encodedPass = Uri.EscapeDataString(password.Trim());
        return $"{scheme}://{cleanHost}/login?username={encodedUser}&password={encodedPass}";
    }
}
