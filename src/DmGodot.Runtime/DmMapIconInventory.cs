using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace DmGodot.Runtime;

/// <summary>A host-approved association between a compiler resource token and a tracked icon asset.</summary>
public sealed record DmMapIconBinding(int ResourceIndex, string ResourceToken, string InventoryPath) {
    public DmIconContent? Content { get; init; }
}

/// <summary>Explicit host approval for the original bytes of this binding.</summary>
public sealed record DmIconContent(byte[] Bytes, int ByteLength, string BlobId, string Sha256);

/// <summary>Original DMI bytes shared by icons constructed from the same approved resource.</summary>
internal sealed class DmIconSource(DmResource resource, byte[] ownedBytes) {
    internal DmResource Resource { get; } = resource;
    internal ReadOnlySpan<byte> Bytes => ownedBytes;
}

/// <summary>Immutable per-project grants for map resource identity and optional icon construction.</summary>
public sealed class DmMapIconInventory {
    public const int MaximumBindings = 256;
    public const int MaximumNameUnits = 1_048_576;
    public const int MaximumIconBytes = 64 * 1024;
    public const int MaximumTotalIconBytes = 1024 * 1024;
    private const int ConstructionWork = 4_194_304;
    private sealed record ApprovedIcon(string InventoryPath, DmResource Resource, DmIconSource? Source);
    private readonly ApprovedIcon[] _bindings;
    internal CompiledProject Project { get; }

    public DmMapIconInventory(CompiledProject project, DmFileInventory assets, IEnumerable<DmMapIconBinding> bindings) {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(bindings);
        var entries = new List<ApprovedIcon>();
        var remaining = ConstructionWork;
        var names = 0;
        var totalBytes = 0;
        void Work(int cost) {
            if (cost > remaining) throw new CompatibilityException("Map icon inventory construction work limit exceeded.");
            remaining -= cost;
        }

        foreach (var binding in bindings) {
            if (entries.Count == MaximumBindings) throw new CompatibilityException("Map icon inventory binding count limit exceeded.");
            if (binding is null || string.IsNullOrEmpty(binding.ResourceToken) || string.IsNullOrEmpty(binding.InventoryPath) ||
                binding.ResourceToken.Length > DmFileInventory.MaximumPathLength || binding.InventoryPath.Length > DmFileInventory.MaximumPathLength)
                throw new CompatibilityException("Invalid map icon inventory name length.");
            var token = binding.ResourceToken;
            var path = binding.InventoryPath;
            names += token.Length + path.Length;
            if (names > MaximumNameUnits) throw new CompatibilityException("Map icon inventory name limit exceeded.");
            Work(1 + token.Length * 2 + path.Length * 2);
            // The compiler token is an opaque identity and may contain relocation components.
            // Only the independently supplied canonical path is an inventory query.
            if (token.Any(char.IsControl) || !token.EndsWith(".dmi", StringComparison.Ordinal) ||
                !path.EndsWith(".dmi", StringComparison.Ordinal))
                throw new CompatibilityException("Map icon inventory requires literal .dmi resources.");
            var resources = project.Data.Resources ?? throw new CompatibilityException("Map icon inventory requires an available compiler resource table.");
            if ((uint)binding.ResourceIndex >= (uint)resources.Length ||
                !string.Equals(resources[binding.ResourceIndex], token, StringComparison.Ordinal))
                throw new CompatibilityException("Map icon inventory compiler resource index/token mismatch.");
            DmFileInventory.ValidatePath(path, allowDirectory: false);
            if (!assets.ContainsRegularFile(path, Work))
                throw new CompatibilityException("Map icon inventory requires a tracked regular asset file.");
            foreach (var previous in entries) {
                Work(1 + Math.Min(previous.InventoryPath.Length, path.Length));
                if (previous.InventoryPath == path) throw new CompatibilityException("Duplicate map icon inventory path.");
            }
            var index = Search(entries, token, Work);
            if (index >= 0) throw new CompatibilityException("Duplicate map icon inventory token.");
            Work(3 + entries.Count); // Immutable literal, entry, and bounded insertion work.
            var resource = new DmResource(token);
            DmIconSource? source = null;
            if (binding.Content is { } content) {
                var length = content.ByteLength;
                if (content.Bytes is null || length != content.Bytes.Length || length is < 1 or > MaximumIconBytes ||
                    length > MaximumTotalIconBytes - totalBytes)
                    throw new CompatibilityException("Icon content byte bounds or length mismatch.");
                Work(3 * length + 1); // Own the bytes and verify both source digests.
                totalBytes += length;
                var owned = (byte[])content.Bytes.Clone();
                using var blob = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
                blob.AppendData(Encoding.ASCII.GetBytes(FormattableString.Invariant($"blob {length}\0")));
                blob.AppendData(owned);
                if (Convert.ToHexStringLower(blob.GetHashAndReset()) != content.BlobId ||
                    Convert.ToHexStringLower(SHA256.HashData(owned)) != content.Sha256)
                    throw new CompatibilityException("Icon content does not match the approved blob digests.");
                if (!HasDmiEnvelope(owned, Work))
                    throw new CompatibilityException("Icon content requires an approved DMI PNG.");
                source = new DmIconSource(resource, owned);
            }
            entries.Insert(~index, new(path, resource, source));
        }
        Project = project;
        _bindings = entries.ToArray();
    }

    // The host attests the DMI kind. Check the PNG structure and Description
    // envelope without inflating image data or interpreting icon states.
    private static bool HasDmiEnvelope(ReadOnlySpan<byte> bytes, Action<int> work) {
        ReadOnlySpan<byte> header = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82];
        if (!bytes.StartsWith(header) || bytes.Length < 33) return false;
        var chunks = bytes[33..]; // Skip signature and complete IHDR.
        var description = false;
        var image = false;
        while (chunks.Length >= 12) {
            work(1);
            var length = BinaryPrimitives.ReadUInt32BigEndian(chunks);
            if (length > chunks.Length - 12) return false;
            var type = chunks.Slice(4, 4);
            var data = chunks.Slice(8, (int)length);
            chunks = chunks[(12 + (int)length)..];
            if (type.SequenceEqual("IEND"u8)) return length == 0 && chunks.IsEmpty && description && image;
            if (type.SequenceEqual("IDAT"u8) && !data.IsEmpty) image = true;
            if (type.SequenceEqual("tEXt"u8) && data.StartsWith("Description\0# BEGIN DMI"u8) ||
                type.SequenceEqual("zTXt"u8) && data.StartsWith("Description\0\0"u8) && data.Length > 13)
                description = true;
        }
        return false;
    }

    private static int Search(IReadOnlyList<ApprovedIcon> entries, string token, Action<int> work) {
        var low = 0;
        var high = entries.Count - 1;
        while (low <= high) {
            var middle = low + (high - low) / 2;
            var candidate = entries[middle].Resource.Path;
            work(1 + Math.Min(candidate.Length, token.Length));
            var order = string.CompareOrdinal(candidate, token);
            if (order == 0) return middle;
            if (order < 0) low = middle + 1;
            else high = middle - 1;
        }
        return ~low;
    }

    private ApprovedIcon? Find(string token, Action<int> work) {
        if (string.IsNullOrEmpty(token) || token.Length > DmFileInventory.MaximumPathLength)
            return null;
        var index = Search(_bindings, token, work);
        return index < 0 ? null : _bindings[index];
    }

    internal bool ContainsToken(string token, Action<int> work) => Find(token, work) is not null;

    internal DmIconSource ResolveIconSource(string token, Action<int> work) =>
        Find(token, work)?.Source ?? throw new CompatibilityException("Icon construction requires approved DMI content.");

    internal DmResource Resolve(string token, Action<int> work) {
        var binding = Find(token, work) ?? throw new CompatibilityException("Map icon resource has no approved inventory binding.");
        return binding.Resource;
    }
}
