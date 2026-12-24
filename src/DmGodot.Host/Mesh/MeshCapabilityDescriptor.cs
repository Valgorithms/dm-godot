using System.Text.Json;
using System.Text.Json.Serialization;

namespace DmGodot.Host.Mesh;

/// <summary>
/// Pure metadata descriptor advertising opt-in Rigmesh remote rendering offload capabilities.
/// Contains no secrets, hostnames, usernames, filesystem paths, or IP addresses.
/// </summary>
public sealed record MeshCapabilityDescriptor {
    public const string ExpectedSchema = "dm-godot.mesh.capabilities.v1";
    public const int CurrentProtocolVersion = 1;
    public const string VgpuTag = "rigmesh-vgpu";
    public const string StreamTag = "rigmesh-stream";

    private static readonly HashSet<string> AllowedRoles = new(StringComparer.Ordinal) {
        "host",
        "client",
    };

    private static readonly HashSet<string> AllowedProvenanceValues = new(StringComparer.Ordinal) {
        "measured",
        "simulated",
        "untested",
        "wsl2",
    };

    private static readonly HashSet<string> AllowedCapabilityTags = new(StringComparer.Ordinal) {
        VgpuTag,
        StreamTag,
    };

    private static readonly JsonSerializerOptions SerializerOptions = new() {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    [JsonPropertyName("schema")]
    public string Schema { get; init; } = ExpectedSchema;

    [JsonPropertyName("role")]
    public string Role { get; init; } = "host";

    [JsonPropertyName("supports_vgpu_offload")]
    public bool SupportsVgpuOffload { get; init; }

    [JsonPropertyName("supports_stream_view")]
    public bool SupportsStreamView { get; init; }

    [JsonPropertyName("requires_authenticated_tunnel")]
    public bool RequiresAuthenticatedTunnel { get; init; } = true;

    [JsonPropertyName("protocol_version")]
    public int ProtocolVersion { get; init; } = CurrentProtocolVersion;

    [JsonPropertyName("provenance")]
    public string Provenance { get; init; } = "untested";

    [JsonPropertyName("capabilities")]
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>
    /// Creates an honest default descriptor for a host that requires authenticated tunneling
    /// and has not yet claimed measured remote rendering offload support.
    /// </summary>
    public static MeshCapabilityDescriptor CreateDefaultHost() => new() {
        Schema = ExpectedSchema,
        Role = "host",
        SupportsVgpuOffload = false,
        SupportsStreamView = false,
        RequiresAuthenticatedTunnel = true,
        ProtocolVersion = CurrentProtocolVersion,
        Provenance = "untested",
        Capabilities = [],
    };

    /// <summary>
    /// Creates a validated descriptor with canonical capability tags derived from offload flags.
    /// </summary>
    public static MeshCapabilityDescriptor Create(
        string role,
        bool supportsVgpuOffload,
        bool supportsStreamView,
        string provenance,
        bool requiresAuthenticatedTunnel = true,
        int protocolVersion = CurrentProtocolVersion
    ) {
        var tags = new List<string>(2);
        if (supportsVgpuOffload) tags.Add(VgpuTag);
        if (supportsStreamView) tags.Add(StreamTag);

        var descriptor = new MeshCapabilityDescriptor {
            Schema = ExpectedSchema,
            Role = role,
            SupportsVgpuOffload = supportsVgpuOffload,
            SupportsStreamView = supportsStreamView,
            RequiresAuthenticatedTunnel = requiresAuthenticatedTunnel,
            ProtocolVersion = protocolVersion,
            Provenance = provenance,
            Capabilities = tags.ToArray(),
        };
        descriptor.Validate();
        return descriptor;
    }

    public void Validate() {
        if (!string.Equals(Schema, ExpectedSchema, StringComparison.Ordinal))
            throw new ArgumentException($"Capability schema must be '{ExpectedSchema}'.");
        if (Role is null || !AllowedRoles.Contains(Role))
            throw new ArgumentException("Capability role must be 'host' or 'client'.");
        if (ProtocolVersion < 1)
            throw new ArgumentException("Capability protocol_version must be at least 1.");
        if (Provenance is null || !AllowedProvenanceValues.Contains(Provenance))
            throw new ArgumentException("Capability provenance must be one of: measured, simulated, untested, wsl2.");
        if ((SupportsVgpuOffload || SupportsStreamView) && !RequiresAuthenticatedTunnel)
            throw new ArgumentException("Remote rendering offload capabilities require an authenticated tunnel.");
        if (Capabilities is null)
            throw new ArgumentException("Capability tag list must not be null.");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tag in Capabilities) {
            if (tag is null || !AllowedCapabilityTags.Contains(tag))
                throw new ArgumentException("Capability tag is not in the allowed Rigmesh offload tag set.");
            if (!seen.Add(tag))
                throw new ArgumentException("Capability tag list must not contain duplicates.");
        }

        if (seen.Contains(VgpuTag) != SupportsVgpuOffload)
            throw new ArgumentException($"Capability tag '{VgpuTag}' must match supports_vgpu_offload.");
        if (seen.Contains(StreamTag) != SupportsStreamView)
            throw new ArgumentException($"Capability tag '{StreamTag}' must match supports_stream_view.");
    }

    public string ToJson() {
        Validate();
        return JsonSerializer.Serialize(this, SerializerOptions);
    }

    public JsonElement ToJsonElement() {
        Validate();
        return JsonSerializer.SerializeToElement(this, SerializerOptions);
    }

    public static MeshCapabilityDescriptor FromJson(string json) {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        var descriptor = JsonSerializer.Deserialize<MeshCapabilityDescriptor>(json, SerializerOptions)
            ?? throw new JsonException("Capability descriptor JSON must decode to an object.");
        descriptor.Validate();
        return descriptor;
    }
}
