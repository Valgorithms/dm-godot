using System.Globalization;
using System.Text.Json;

namespace DmGodot.Runtime;

/// <summary>DM values keep float32 numbers and reference identity for objects/lists.</summary>
public readonly record struct DmValue(object? Value) {
    public static readonly DmValue Null = new(null);
    public bool IsNull => Value is null;
    public bool IsTruthy => Value switch { null => false, float n => n != 0, string s => s.Length != 0, _ => true };
    public float Number => Value switch { null => 0, float n => n, _ => throw new CompatibilityException($"Expected a DM number, got {Value?.GetType().Name}.") };
    public override string ToString() => Value switch {
        null => "", float n => n.ToString("G9", CultureInfo.InvariantCulture), string s => s,
        DmTypeReference t => t.Path, DmResource r => r.Path, DmGlobalProcReference proc => proc.Path,
        DmObject { IconSource: not null } => throw new CompatibilityException("Icon stringification is not implemented."),
        DmObject { IsNullspaceMovable: true } => throw new CompatibilityException("Null-location movable stringification is not implemented."),
        DmObject { IsNativeMatrix: true } => throw new CompatibilityException("Matrix stringification is not implemented."),
        DmObject o => o.TryGetVariable("name", out var n) && !n.IsNull ? n.ToString() : o.TypePath,
        DmList => throw new CompatibilityException("List stringification is not implemented."),
        DmAssocList => throw new CompatibilityException("Strict associative list stringification is not implemented."),
        _ => throw new CompatibilityException($"Unsupported DM value {Value.GetType().Name}.")
    };
    public static implicit operator DmValue(float value) => new(value);
    public static implicit operator DmValue(int value) => new((float)value);
    public static implicit operator DmValue(string value) => new(value);
}
public sealed record DmTypeReference(int Id, string Path);
public sealed record DmResource(string Path);
// One token per eligible declaration in a compiled project. Equality and hashing use identity.
internal sealed class DmGlobalProcReference(string path) {
    internal string Path { get; } = path;
}
internal sealed record TypeDefaults(IReadOnlyDictionary<string, DmValue> Variables,
    DmValue Type, DmValue ParentType, string? ExecutableInitializerType);

internal sealed class NullspaceScreenState(bool opaque) {
    public bool Opaque { get; } = opaque;
}

public sealed class DmObject {
    internal int NullspaceSlot { get; set; }
    private object? _nativeState;
    internal DmIconSource? IconSource => _nativeState as DmIconSource;
    internal NullspaceScreenState? ScreenState {
        get => _nativeState as NullspaceScreenState;
        set => _nativeState = value;
    }
    internal bool IsNullspaceMovable => NullspaceSlot != 0 || ScreenState is not null;
    internal bool IsNativeMatrix { get; private init; }
    public int TypeId { get; }
    public string TypePath { get; }
    private Dictionary<string, DmValue>? _variables;
    private TypeDefaults? _defaults;

    // Preserve the public mutable Dictionary API and stable alias identity. Once
    // exposed or written, this dictionary is authoritative, even after Clear/Remove.
    public Dictionary<string, DmValue> Variables => MaterializeVariables();

    public DmObject(int typeId, string typePath) {
        TypeId = typeId; TypePath = typePath;
        _variables = new(StringComparer.Ordinal);
    }
    internal DmObject(int typeId, string typePath, TypeDefaults defaults) {
        TypeId = typeId; TypePath = typePath;
        _defaults = defaults;
    }
    internal static DmObject CreateNativeMatrix(int id, TypeDefaults defaults) =>
        new(id, "/matrix", defaults) { IsNativeMatrix = true };
    internal static DmObject CreateResourceIcon(int id, TypeDefaults defaults, DmIconSource source) =>
        new(id, "/icon", defaults) { _nativeState = source };

    private Dictionary<string, DmValue> MaterializeVariables() {
        if (_variables is not null) return _variables;
        var defaults = _defaults!.Variables;
        var count = defaults.Count + (defaults.ContainsKey("type") ? 0 : 1) + (defaults.ContainsKey("parent_type") ? 0 : 1);
        var variables = new Dictionary<string, DmValue>(count, StringComparer.Ordinal);
        foreach (var pair in defaults) variables.Add(pair.Key, pair.Value);
        // Existing metadata keys keep their positions; missing keys append in order.
        variables["type"] = _defaults!.Type;
        variables["parent_type"] = _defaults!.ParentType;
        _variables = variables;
        _defaults = null;
        return variables;
    }
    internal bool TryGetVariable(string name, out DmValue value) {
        if (_variables is not null) return _variables.TryGetValue(name, out value);
        if (name == "type") { value = _defaults!.Type; return true; }
        if (name == "parent_type") { value = _defaults!.ParentType; return true; }
        return _defaults!.Variables.TryGetValue(name, out value);
    }
    internal DmValue GetVariableOrDefault(string name) => TryGetVariable(name, out var value) ? value : DmValue.Null;
    internal bool HasVariable(string name) => TryGetVariable(name, out _);
    internal IReadOnlyDictionary<string, DmValue>? DeferredVariables => _defaults?.Variables;
    internal void SetVariable(string name, DmValue value) => MaterializeVariables()[name] = value;
}
/// <summary>Ordered list entries plus associative keys, distinct from a host dictionary.</summary>
public sealed class DmList {
    public List<DmValue> Values { get; } = [];
    public Dictionary<DmValue, DmValue> Associations { get; }
    public DmList() { Associations = []; }
    internal DmList(IEqualityComparer<DmValue> comparer) { Associations = new(comparer); }
    public DmValue Get(DmValue index) {
        if (index.Value is float n) {
            return Values[NumericIndex(n)];
        }
        return Associations.GetValueOrDefault(index);
    }
    private int NumericIndex(float number) {
        var index = Math.Truncate((double)number);
        if (!double.IsFinite(index) || index < 1 || index > Values.Count)
            throw new CompatibilityException("DM list index out of bounds.");
        return (int)index - 1;
    }
    public void Set(DmValue index, DmValue value) {
        if (index.Value is float n) {
            Values[NumericIndex(n)] = value;
        } else {
            if (!Values.Contains(index)) Values.Add(index);
            Associations[index] = value;
        }
    }
}
/// <summary>Strict associative lists have exact keys, including null and numbers.</summary>
public sealed class DmAssocList {
    private readonly Dictionary<DmValue, DmValue> _pairs = [];
    public int Count => _pairs.Count;
    public bool ContainsKey(DmValue key) => _pairs.ContainsKey(key);
    public DmValue Get(DmValue key) => _pairs.GetValueOrDefault(key);
    public void Set(DmValue key, DmValue value) => _pairs[key] = value;
}
public sealed record WorldTile(int X, int Y, int Z, bool Density, string Type, string? Color = null);
public sealed record MapEntity(int X, int Y, int Z, string Type) {
    internal const int South = 2;
    public int Direction { get; init; } = South;
    public int PixelX { get; init; }
    public int PixelY { get; init; }
}
public sealed record RuntimeLog(double Time, string Text);

/// <summary>Retained static map objects; diagnostic records remain separate snapshots.</summary>
public sealed record MapCellObjects(int X, int Y, int Z, DmObject Turf, DmObject Area, IReadOnlyList<DmObject> Entities);
