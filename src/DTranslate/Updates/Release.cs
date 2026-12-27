using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DTranslate.Updates;

/// <summary>A release as the GitHub API describes it; only the fields the app needs.</summary>
internal sealed class Release
{
    [JsonPropertyName("tag_name")]
    public string TagName { get; set; } = "";

    [JsonPropertyName("published_at")]
    public DateTimeOffset? PublishedAt { get; set; }

    [JsonPropertyName("body")]
    public string? Body { get; set; }

    [JsonPropertyName("html_url")]
    public string? PageUrl { get; set; }

    [JsonPropertyName("assets")]
    public List<ReleaseAsset> Assets { get; set; } = [];

    /// <summary>The version from the tag ("v1.2.0"), or null when the tag is not a version.</summary>
    [JsonIgnore]
    public Version? Version => ParseVersion(TagName);

    [JsonIgnore]
    public ReleaseAsset? Package => Assets.Find(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

    public bool IsNewerThan(Version current) => Version is { } version && version > Normalize(current);

    public static Version? ParseVersion(string? text) =>
        System.Version.TryParse(text?.Trim().TrimStart('v', 'V'), out var version) ? Normalize(version) : null;

    /// <summary>Missing numbers are -1, so 1.2.0 would be less than 1.2.0.0.</summary>
    public static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

    /// <summary>The description as plain text: bullets instead of dashes, no Markdown marks.</summary>
    public static string PlainNotes(string? markdown)
    {
        var text = (markdown ?? "").Replace("\r\n", "\n").Trim();
        text = Regex.Replace(text, @"^#{1,6}\s+", "", RegexOptions.Multiline);
        text = Regex.Replace(text, @"^(\s*)[-*]\s+", "$1• ", RegexOptions.Multiline);
        text = Regex.Replace(text, @"\[([^\]]+)\]\([^)]+\)", "$1");
        return text.Replace("**", "").Replace("`", "");
    }
}

internal sealed class ReleaseAsset
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("size")]
    public long Size { get; set; }

    /// <summary>"sha256:…", or null for old releases.</summary>
    [JsonPropertyName("digest")]
    public string? Digest { get; set; }

    [JsonPropertyName("browser_download_url")]
    public string DownloadUrl { get; set; } = "";
}

[JsonSerializable(typeof(Release))]
internal sealed partial class ReleaseJsonContext : JsonSerializerContext;
