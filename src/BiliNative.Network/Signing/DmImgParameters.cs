using System.Globalization;
using System.Text;
using BiliNative.Network.Internal;

namespace BiliNative.Network.Signing;

/// <summary>
/// Browser fingerprint parameters (<c>dm_img_list</c>, <c>dm_img_str</c>, <c>dm_cover_img_str</c>, <c>dm_img_inter</c>)
/// that the web client attaches to risk-controlled WBI endpoints. The gateway checks their presence and shape:
/// <c>dm_img_str</c> / <c>dm_cover_img_str</c> are <c>btoa(value).slice(0, -2)</c> of the WebGL version and renderer.
/// </summary>
internal static class DmImgParameters
{
    private const string WebGlVersion = "WebGL 1.0 (OpenGL ES 2.0 Chromium)";

    /// <summary>Typical ANGLE renderer strings of Windows desktops; one is picked per device and persisted.</summary>
    internal static readonly string[] CommonRenderers =
    [
        "ANGLE (Intel, Intel(R) UHD Graphics 630 (0x00003E9B) Direct3D11 vs_5_0 ps_5_0, D3D11)Google Inc. (Intel)",
        "ANGLE (Intel, Intel(R) Iris(R) Xe Graphics (0x00009A49) Direct3D11 vs_5_0 ps_5_0, D3D11)Google Inc. (Intel)",
        "ANGLE (NVIDIA, NVIDIA GeForce RTX 3060 (0x00002504) Direct3D11 vs_5_0 ps_5_0, D3D11)Google Inc. (NVIDIA)",
        "ANGLE (NVIDIA, NVIDIA GeForce RTX 4060 (0x00002882) Direct3D11 vs_5_0 ps_5_0, D3D11)Google Inc. (NVIDIA)",
        "ANGLE (AMD, AMD Radeon(TM) Graphics (0x00001638) Direct3D11 vs_5_0 ps_5_0, D3D11)Google Inc. (AMD)",
    ];

    public static void Append(QueryParameters query, string webGlRenderer)
    {
        query.Add("dm_img_list", "[]");
        query.Add("dm_img_str", BtoaTrimmed(WebGlVersion));
        query.Add("dm_cover_img_str", BtoaTrimmed(webGlRenderer));
        query.Add("dm_img_inter", BuildInteraction());
    }

    private static string BtoaTrimmed(string value)
    {
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
        return encoded.Length > 2 ? encoded[..^2] : encoded;
    }

    private static string BuildInteraction()
    {
        // Shape matches the browser's idle-page value: no interaction samples, window metrics and offsets.
        var random = Random.Shared;
        var offset = random.Next(100, 500);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{{\"ds\":[],\"wh\":[{random.Next(3000, 7000)},{random.Next(5000, 7500)},{random.Next(0, 100)}],\"of\":[{offset},{offset * 2},{offset}]}}");
    }
}
