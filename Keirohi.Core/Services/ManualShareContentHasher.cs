using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Keirohi_App.Models;

namespace Keirohi_App.Services;

public static class ManualShareContentHasher
{
    private static readonly JsonSerializerOptions HashJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>手動共有 JSON の payload（data 部分）の SHA-256 十六進。端末間比較用。</summary>
    public static string ComputeHashFromShareJson(string shareJson)
    {
        var bundle = JsonSerializer.Deserialize<ManualDataShareBundle>(shareJson, HashJsonOptions)
            ?? throw new InvalidOperationException("JSON を読み取れませんでした。");
        if (bundle.Data is null)
        {
            throw new InvalidOperationException("data が空です。");
        }

        return ComputeHashFromData(bundle.Data);
    }

    public static string ComputeHashFromData(ManualDataShareData data)
    {
        var json = JsonSerializer.Serialize(data, HashJsonOptions);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
