using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.TestHarness.Core;

public static class CanonicalJson
{
    public static string Serialize(JToken token) =>
        Sort(token).ToString(Formatting.None);

    public static string Sha256(JToken token) => Sha256(Encoding.UTF8.GetBytes(Serialize(token)));

    public static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static string Sha256(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static JToken Sort(JToken token)
    {
        return token switch
        {
            JObject obj => new JObject(obj.Properties()
                .OrderBy(property => property.Name, StringComparer.Ordinal)
                .Select(property => new JProperty(property.Name, Sort(property.Value)))),
            JArray array => new JArray(array.Select(Sort)),
            _ => token.DeepClone()
        };
    }
}
