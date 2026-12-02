using System.Security.Cryptography;
using System.Text;

namespace Gannet.Core.Security;

/// <summary>API keys: generated once, shown once, stored only as a SHA-256 hash in configuration.</summary>
public static class ApiKeys
{
    public const string Prefix = "gnt_";
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";

    public static string Generate() => Prefix + RandomNumberGenerator.GetString(Alphabet, 32);

    public static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    public static bool Matches(string key, string? sha256Hex) =>
        !string.IsNullOrWhiteSpace(sha256Hex)
        && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(key)), Encoding.ASCII.GetBytes(sha256Hex.Trim().ToLowerInvariant()));
}
