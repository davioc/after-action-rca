using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace AfterAction.Api.IngestBridge;

/// <summary>
/// Result of verifying an ingest request's HMAC signature and timestamp.
/// </summary>
public enum IngestAuthOutcome
{
    Ok,
    MissingHeaders,
    BadTimestamp,
    TimestampOutsideWindow,
    BadSignature,
}

/// <summary>
/// Verifies the machine-to-machine ingest signature: HMAC-SHA256 over
/// "{timestamp}.{raw body}", hex-encoded, carried in
/// <see cref="SignatureHeader"/> with the Unix-seconds timestamp in
/// <see cref="TimestampHeader"/>. The timestamp bounds replay: a signature
/// older (or futuristic) than the window is refused even when the HMAC is
/// valid, so a captured request expires instead of living forever.
/// </summary>
public static class HmacIngestVerifier
{
    public const string SignatureHeader = "X-AfterAction-Signature";
    public const string TimestampHeader = "X-AfterAction-Timestamp";

    private const int SignatureByteLength = 32;

    public static IngestAuthOutcome Verify(
        string secret,
        string? signatureHeader,
        string? timestampHeader,
        ReadOnlySpan<byte> body,
        DateTimeOffset nowUtc,
        TimeSpan replayWindow)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader) || string.IsNullOrWhiteSpace(timestampHeader))
        {
            return IngestAuthOutcome.MissingHeaders;
        }

        if (!long.TryParse(timestampHeader, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unixSeconds))
        {
            return IngestAuthOutcome.BadTimestamp;
        }

        var sentAt = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
        if (nowUtc - sentAt > replayWindow || sentAt - nowUtc > replayWindow)
        {
            return IngestAuthOutcome.TimestampOutsideWindow;
        }

        if (!TryReadHex(signatureHeader, out var providedSignature)
            || providedSignature.Length != SignatureByteLength)
        {
            return IngestAuthOutcome.BadSignature;
        }

        var expected = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret),
            BuildMessage(timestampHeader, body));

        return CryptographicOperations.FixedTimeEquals(expected, providedSignature)
            ? IngestAuthOutcome.Ok
            : IngestAuthOutcome.BadSignature;
    }

    private static byte[] BuildMessage(string timestampHeader, ReadOnlySpan<byte> body)
    {
        var prefix = Encoding.UTF8.GetBytes(timestampHeader + ".");
        var message = new byte[prefix.Length + body.Length];
        prefix.CopyTo(message, 0);
        body.CopyTo(message.AsSpan(prefix.Length));
        return message;
    }

    private static bool TryReadHex(string value, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (value.Length % 2 != 0)
        {
            return false;
        }

        var result = new byte[value.Length / 2];
        for (var index = 0; index < result.Length; index++)
        {
            if (!byte.TryParse(
                    value.AsSpan(index * 2, 2),
                    NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture,
                    out var parsed))
            {
                return false;
            }

            result[index] = parsed;
        }

        bytes = result;
        return true;
    }
}