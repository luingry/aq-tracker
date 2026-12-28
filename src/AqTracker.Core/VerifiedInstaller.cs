using System.Security.Cryptography;

namespace AqTracker.Core;

/// <summary>
/// A downloaded installer whose content matches the digest published with its release. The file stays open without
/// write or delete sharing until disposed, so the verified content is what runs.
/// </summary>
public sealed class VerifiedInstaller : IDisposable
{
    private const string DigestPrefix = "sha256:";
    private readonly FileStream _content;

    private VerifiedInstaller(string path, FileStream content) { Path = path; _content = content; }

    public string Path { get; }

    /// <exception cref="InvalidDataException">The digest is missing or malformed, or the content does not match it.</exception>
    public static VerifiedInstaller Open(string path, string? digest)
    {
        var expected = ParseDigest(digest);
        var content = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            using var sha = SHA256.Create();
            if (!string.Equals(Net48Compatibility.ToHexString(sha.ComputeHash(content)), expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Update installer does not match its published digest.");
            return new(path, content);
        }
        catch
        {
            content.Dispose();
            throw;
        }
    }

    /// <summary>The 64 hex digits of a "sha256:&lt;hex&gt;" digest.</summary>
    public static string ParseDigest(string? digest)
    {
        if (digest is not null && digest.StartsWith(DigestPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var hex = digest.Substring(DigestPrefix.Length);
            if (hex.Length == 64 && hex.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F')) return hex;
        }
        throw new InvalidDataException("Update release has no usable SHA-256 digest.");
    }

    public void Dispose() => _content.Dispose();
}
