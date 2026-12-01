using System.Text.RegularExpressions;

namespace DmGodot.Runtime;

public sealed partial class DmRuntime {
    // The slot is a one-based hint. Only this runtime's exact object at the slot
    // is a member. The registry belongs to the candidate world, independently of
    // game-authored lists and map cells.
    private readonly record struct NullspaceMovable(DmObject Instance, bool Opaque);
    private readonly List<NullspaceMovable> _nullspaceMobs = [];
    // Objects in nullspace have no map cell or owning contents list. Screens
    // retain only a token, so world membership never keeps an abandoned screen alive.
    private readonly NullspaceScreenState _clearScreen = new(false), _opaqueScreen = new(true);
    private const string NullspaceWork = "null-location movable construction or access";

    private void RegisterNullspaceMovable(DmObject instance, bool isScreen) {
        ChargeNullspaceWork(32); // Fixed native slot reads and one registry entry.
        if (instance.IsNullspaceMovable)
            throw new CompatibilityException("Null-location movable was already registered.");
        if (!instance.TryGetVariable("opacity", out var value) || value.Value is not float opacity || opacity is not (0 or 1))
            throw new CompatibilityException("Null-location movable requires a declared zero or one opacity.");
        if (!IsNull("loc") || !IsZero("x") || !IsZero("y") || !IsZero("z") || !IsNull("tag"))
            throw new CompatibilityException("Custom null-location movable loc, coordinates or tag defaults are not implemented.");
        if (isScreen) {
            instance.ScreenState = opacity == 0 ? _clearScreen : _opaqueScreen;
            return;
        }
        if (!IsNull("client") || !IsNull("key") || !IsNull("ckey"))
            throw new CompatibilityException("Custom null-location mob client, key or ckey defaults are not implemented.");

        if (_nullspaceMobs.Count == _nullspaceMobs.Capacity) {
            if (_nullspaceMobs.Count == Array.MaxLength)
                throw new CompatibilityException("Null-location mob registry is full.");
            int capacity = (int)Math.Min(Array.MaxLength, Math.Max(4L, (long)_nullspaceMobs.Count * 2));
            ChargeNullspaceWork((long)capacity + _nullspaceMobs.Count);
            _nullspaceMobs.Capacity = capacity;
        }
        _nullspaceMobs.Add(new(instance, opacity != 0));
        instance.NullspaceSlot = _nullspaceMobs.Count;

        bool IsNull(string field) => instance.TryGetVariable(field, out var value) && value.IsNull;
        bool IsZero(string field) => instance.TryGetVariable(field, out var number) && number.Value is 0f;
    }

    private NullspaceMovable OwnedNullspaceMovable(DmObject instance) {
        ChargeNullspaceWork(1);
        if (instance.ScreenState is { } screen) {
            if (!ReferenceEquals(screen, _clearScreen) && !ReferenceEquals(screen, _opaqueScreen))
                throw new CompatibilityException("Null-location screen object does not belong to this world.");
            return new(instance, screen.Opaque);
        }
        var index = instance.NullspaceSlot - 1;
        if ((uint)index >= (uint)_nullspaceMobs.Count || !ReferenceEquals(_nullspaceMobs[index].Instance, instance))
            throw new CompatibilityException("Null-location mob does not belong to this world.");
        return _nullspaceMobs[index];
    }

    private bool IsNullspaceWorldMember(DmValue candidate) {
        ChargeNullspaceWork(1);
        switch (candidate.Value) {
            case DmObject { IsNullspaceMovable: true } movable:
                OwnedNullspaceMovable(movable);
                return true;
            case null or float or string or DmResource or DmList:
                return false;
            case DmTypeReference type:
                if (!HasTypeIdentity(type.Id, type.Path, NullspaceWork))
                    throw new CompatibilityException("World membership has invalid type identity.");
                return false;
            case DmObject obj:
                if (ReferenceEquals(obj, World)) return false;
                if (!HasTypeIdentity(obj.TypeId, obj.TypePath, NullspaceWork))
                    throw new CompatibilityException("World membership has invalid object identity.");
                // Keep native types, aliases with explicit parent_type and
                // unowned atoms outside the verified ordinary datum negative.
                for (int? current = obj.TypeId; current is int id; current = Data.Types[id].Parent) {
                    ChargeNullspaceWork(1);
                    var ancestor = Data.Types[id];
                    if (ancestor.Path == "/datum" && ancestor.Parent == 0 &&
                        Data.Types[0].Path == "/" && Data.Types[0].Parent is null) return false;
                    if (!ancestor.Path.StartsWith("/datum/", StringComparison.Ordinal)) break;
                }
                break;
        }
        throw new CompatibilityException("World membership for unowned atoms or this operand representation is not implemented.");
    }

    private static bool IsNativeNullspaceField(DmObject instance, string name) =>
        ProtectedAtomField(name) || UnsupportedMovableFields.Contains(name) ||
        (instance.ScreenState is null && UnsupportedMobFields.Contains(name)) || name is "vars" or "tag";

    private static string NullspaceRole(DmObject instance) => instance.ScreenState is null ? "mob" : "screen object";

    private static bool IsScreenAppearanceField(DmObject instance, string name) =>
        instance.ScreenState is not null && name is ("name" or "icon" or "icon_state" or "screen_loc" or "layer" or "plane" or "mouse_opacity");

    private const string ScreenCorner = @"(?:WEST|EAST)(?:[+-][0-9])?,(?:SOUTH|NORTH)(?:[+-][0-9])?";

    // These are bounded storage forms. Client HUD layout is a separate operation.
    [GeneratedRegex(@"\A(?:[A-Za-z0-9, ]{1,27}|" + ScreenCorner + " to " + ScreenCorner + @")\z", RegexOptions.CultureInvariant)]
    private static partial Regex ScreenLocationPattern();

    private DmValue ScreenAppearanceValue(DmObject instance, string name, DmValue value) {
        switch (name) {
            case "icon":
                if (value.IsNull) return DmValue.Null;
                if (value.Value is DmResource resource) return new(ResolveMapIcon(resource.Path));
                break;
            case "screen_loc":
                if (value.IsNull) return DmValue.Null;
                if (value.Value is string location) {
                    if (location.Length > 32) throw new CompatibilityException("Unsupported null-location screen object.screen_loc length.");
                    ChargeNullspaceWork(location.Length);
                    if (location.Length == 0) return DmValue.Null;
                    if (location[0] == ' ' || location[^1] == ' ' || !ScreenLocationPattern().IsMatch(location))
                        throw new CompatibilityException("Unsupported null-location screen object.screen_loc text.");
                    return value;
                }
                break;
            case "name": case "icon_state":
                if (value.IsNull) {
                    // A null declaration can derive a type-based name in BYOND.
                    // Only a text prototype distinguishes a later assignment of null.
                    if (name == "name" && _typeDefaults[instance.TypeId].Variables.GetValueOrDefault(name).Value is not string)
                        throw new CompatibilityException("Reading or assigning an implicit screen name is not implemented.");
                    return DmValue.Null;
                }
                if (value.Value is string text) {
                    // Engine limits for these data fields, independent of native layout parsing.
                    var limit = name == "icon_state" ? 15 : 27;
                    if (text.Length > limit || (name != "name" && (text.StartsWith(' ') || text.EndsWith(' '))))
                        throw new CompatibilityException($"Unsupported null-location screen object.{name} text length or padding.");
                    ChargeNullspaceWork(text.Length);
                    foreach (var ch in text)
                        if (!char.IsAsciiLetterOrDigit(ch) && ch != ' ' && !(name == "icon_state" && ch == '-'))
                            throw new CompatibilityException($"Unsupported character in null-location screen object.{name}.");
                    return value;
                }
                break;
            case "mouse_opacity":
                if (value.Value is 0f or 1f or 2f) return value;
                break;
            case "layer":
                if (value.Value is float layer && layer is >= -1 and <= 31) return value;
                break;
            case "plane":
                // The bounded native fixture checked every integral value in this range.
                if (value.Value is float n && n is >= -1 and <= 31 && n == MathF.Truncate(n)) return value;
                break;
        }
        throw new CompatibilityException($"This value for null-location screen object.{name} is not implemented.");
    }

    private DmValue ReadNullspaceField(DmObject instance, string name) {
        var movable = OwnedNullspaceMovable(instance);
        ChargeNullspaceWork(1L + name.Length);
        switch (name) {
            case "opacity": return movable.Opaque ? 1 : 0;
            case "x": case "y": case "z": return 0;
            case "loc": case "client" when instance.ScreenState is null: return DmValue.Null;
            case "type": return _typeDefaults[instance.TypeId].Type;
            case "parent_type": return _typeDefaults[instance.TypeId].ParentType;
        }
        var screenAppearance = IsScreenAppearanceField(instance, name);
        if (!screenAppearance && IsNativeNullspaceField(instance, name))
            throw new CompatibilityException($"Reading null-location {NullspaceRole(instance)}.{name} is not implemented.");
        if (!instance.TryGetVariable(name, out var value)) throw new CompatibilityException($"Unknown field '{name}'.");
        return screenAppearance ? ScreenAppearanceValue(instance, name, value) : value;
    }

    private void WriteNullspaceField(DmObject instance, string name, DmValue value) {
        var movable = OwnedNullspaceMovable(instance);
        ChargeNullspaceWork(1L + name.Length);
        var screenAppearance = IsScreenAppearanceField(instance, name);
        if (!screenAppearance && name != "opacity" && (IsNativeNullspaceField(instance, name) || name is "type" or "parent_type"))
            throw new CompatibilityException($"Mutation of null-location {NullspaceRole(instance)}.{name} is not implemented.");
        if (!instance.HasVariable(name)) throw new CompatibilityException($"Cannot assign field '{name}'.");

        for (int? id = instance.TypeId; id is int current; id = Data.Types[current].Parent) {
            var type = Data.Types[current];
            ChargeNullspaceWork(1L + name.Length);
            if (type.ConstVariables is null || type.Variables?.ContainsKey(name) != true) continue;
            foreach (var declared in type.ConstVariables) {
                ChargeNullspaceWork(1);
                if (declared.Length != name.Length) continue;
                ChargeNullspaceWork(name.Length);
                if (declared == name)
                    throw new CompatibilityException($"Mutation of const null-location {NullspaceRole(instance)}.{name} is not implemented.");
            }
        }
        if (name == "opacity") {
            if (value.Value is not float opacity || !float.IsFinite(opacity))
                throw new CompatibilityException($"Null-location {NullspaceRole(instance)} opacity assignment requires a finite number.");
            if (instance.ScreenState is not null) instance.ScreenState = opacity == 0 ? _clearScreen : _opaqueScreen;
            else _nullspaceMobs[instance.NullspaceSlot - 1] = movable with { Opaque = opacity != 0 };
            return;
        }
        if (screenAppearance) value = ScreenAppearanceValue(instance, name, value);
        if (instance.DeferredVariables is { } slots) {
            ChargeNullspaceWork(4);
            foreach (var key in slots.Keys) ChargeNullspaceWork(1L + key.Length);
        }
        instance.SetVariable(name, value);
    }
}
