using System.Security.Cryptography;
using System.Text;

namespace Metia.Services;

// Diagnostic metadata only. Never include it in the Discord payload.
internal sealed record NotificationTrace(string Kind, Guid Operation, string Subject)
{
    internal static NotificationTrace Create(string kind, string? key, Guid? operation = null)
    {
        var subject = string.IsNullOrEmpty(key)
            ? "unknown"
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 8));
        return new(kind, operation ?? Guid.NewGuid(), subject);
    }
}
