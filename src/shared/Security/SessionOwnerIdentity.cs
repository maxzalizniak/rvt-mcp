#nullable disable
using System;
using System.Security.Cryptography;
using System.Text;

namespace RvtMcp.Shared.Security
{
    public sealed class SessionOwnerIdentityValue
    {
        public string OwnerId { get; set; }
        public string Source { get; set; }
        public bool IsAvailable => !string.IsNullOrWhiteSpace(OwnerId);
    }

    public static class SessionOwnerIdentity
    {
        private static readonly string[] Sources =
        {
            "RVT_MCP_SESSION_OWNER",
            "CODEX_THREAD_ID",
            "CODEX_SESSION_ID"
        };

        public static SessionOwnerIdentityValue Resolve()
        {
            return Resolve(Environment.GetEnvironmentVariable);
        }

        public static SessionOwnerIdentityValue Resolve(Func<string, string> readVariable)
        {
            if (readVariable == null) throw new ArgumentNullException(nameof(readVariable));
            var direct = readVariable("RVT_MCP_SESSION_OWNER_ID");
            if (IsFingerprint(direct))
            {
                return new SessionOwnerIdentityValue
                {
                    OwnerId = direct.Trim().ToLowerInvariant(),
                    Source = "RVT_MCP_SESSION_OWNER_ID"
                };
            }
            foreach (var source in Sources)
            {
                var value = readVariable(source);
                if (string.IsNullOrWhiteSpace(value)) continue;
                return new SessionOwnerIdentityValue
                {
                    OwnerId = Fingerprint(value),
                    Source = source
                };
            }

            return new SessionOwnerIdentityValue();
        }

        public static string Fingerprint(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            using (var sha256 = SHA256.Create())
            {
                var bytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(value.Trim()));
                var builder = new StringBuilder(bytes.Length * 2);
                foreach (var item in bytes) builder.Append(item.ToString("x2"));
                return builder.ToString();
            }
        }

        private static bool IsFingerprint(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Trim().Length != 64) return false;
            foreach (var character in value.Trim())
            {
                if (!(character >= '0' && character <= '9') &&
                    !(character >= 'a' && character <= 'f') &&
                    !(character >= 'A' && character <= 'F')) return false;
            }
            return true;
        }
    }
}
