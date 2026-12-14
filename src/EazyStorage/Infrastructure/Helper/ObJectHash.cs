using System;
using System.Security.Cryptography;
using System.Text;

namespace EazyStorage.Infrastructure.Helper
{
    public static class ObjectHash
    {
        public static string Compute(string value)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);

            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        public static string ComputeNormalized(string value)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            return Compute(value.ToLowerInvariant());
        }
    }
}
