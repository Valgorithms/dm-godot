namespace DmGodot.Runtime;

public sealed partial class DmRuntime {
    // The slot is a one-based hint. Only this runtime's exact object at the slot
    // is a member. The registry belongs to the candidate world, independently of
    // game-authored lists and map cells.
    private readonly record struct NullspaceMob(DmObject Instance, bool Opaque);
    private readonly List<NullspaceMob> _nullspaceMobs = [];
    private const string NullspaceWork = "null-location mob construction or access";

    private void RegisterNullspaceMob(DmObject instance) {
        MobWork(32); // Fixed native slot reads and one registry entry.
        if (instance.NullspaceSlot != 0)
            throw new CompatibilityException("Null-location mob was already registered.");
        if (!instance.TryGetVariable("opacity", out var value) || value.Value is not float opacity || opacity is not (0 or 1))
            throw new CompatibilityException("Null-location mob requires a declared zero or one opacity.");
        if (!IsNull("loc") || !IsZero("x") || !IsZero("y") || !IsZero("z") ||
            !IsNull("client") || !IsNull("key") || !IsNull("ckey") || !IsNull("tag"))
            throw new CompatibilityException("Custom null-location mob loc, coordinates, client, key, ckey or tag defaults are not implemented.");

        if (_nullspaceMobs.Count == _nullspaceMobs.Capacity) {
            if (_nullspaceMobs.Count == Array.MaxLength)
                throw new CompatibilityException("Null-location mob registry is full.");
            int capacity = (int)Math.Min(Array.MaxLength, Math.Max(4L, (long)_nullspaceMobs.Count * 2));
            MobWork((long)capacity + _nullspaceMobs.Count);
            _nullspaceMobs.Capacity = capacity;
        }
        _nullspaceMobs.Add(new(instance, opacity != 0));
        instance.NullspaceSlot = _nullspaceMobs.Count;

        bool IsNull(string field) => instance.TryGetVariable(field, out var value) && value.IsNull;
        bool IsZero(string field) => instance.TryGetVariable(field, out var number) && number.Value is 0f;
    }

    private NullspaceMob OwnedNullspaceMob(DmObject instance) {
        MobWork(1);
        var index = instance.NullspaceSlot - 1;
        if ((uint)index >= (uint)_nullspaceMobs.Count || !ReferenceEquals(_nullspaceMobs[index].Instance, instance))
            throw new CompatibilityException("Null-location mob does not belong to this world.");
        return _nullspaceMobs[index];
    }

    private bool IsNullspaceWorldMember(DmValue candidate) {
        MobWork(1);
        switch (candidate.Value) {
            case DmObject { NullspaceSlot: > 0 } mob:
                OwnedNullspaceMob(mob);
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
                    MobWork(1);
                    var ancestor = Data.Types[id];
                    if (ancestor.Path == "/datum" && ancestor.Parent == 0 &&
                        Data.Types[0].Path == "/" && Data.Types[0].Parent is null) return false;
                    if (!ancestor.Path.StartsWith("/datum/", StringComparison.Ordinal)) break;
                }
                break;
        }
        throw new CompatibilityException("World membership for unowned atoms or this operand representation is not implemented.");
    }

    // All three families apply to a mob. Never return compiler placeholders
    // for unimplemented native fields just because this atom has no map cell.
    private static bool IsNativeMobField(string name) =>
        ProtectedAtomField(name) || UnsupportedMovableFields.Contains(name) ||
        UnsupportedMobFields.Contains(name) || name is "vars" or "tag";

    private DmValue ReadNullspaceField(DmObject instance, string name) {
        var mob = OwnedNullspaceMob(instance);
        MobWork(1L + name.Length);
        switch (name) {
            case "opacity": return mob.Opaque ? 1 : 0;
            case "x": case "y": case "z": return 0;
            case "loc": case "client": return DmValue.Null;
            case "type": return _typeDefaults[instance.TypeId].Type;
            case "parent_type": return _typeDefaults[instance.TypeId].ParentType;
        }
        if (IsNativeMobField(name)) throw new CompatibilityException($"Reading null-location mob.{name} is not implemented.");
        return instance.TryGetVariable(name, out var value) ? value : throw new CompatibilityException($"Unknown field '{name}'.");
    }

    private void WriteNullspaceField(DmObject instance, string name, DmValue value) {
        var mob = OwnedNullspaceMob(instance);
        MobWork(1L + name.Length);
        if (name != "opacity" && (IsNativeMobField(name) || name is "type" or "parent_type"))
            throw new CompatibilityException($"Mutation of null-location mob.{name} is not implemented.");
        if (!instance.HasVariable(name)) throw new CompatibilityException($"Cannot assign field '{name}'.");

        for (int? id = instance.TypeId; id is int current; id = Data.Types[current].Parent) {
            var type = Data.Types[current];
            MobWork(1L + name.Length);
            if (type.ConstVariables is null || type.Variables?.ContainsKey(name) != true) continue;
            foreach (var declared in type.ConstVariables) {
                MobWork(1);
                if (declared.Length != name.Length) continue;
                MobWork(name.Length);
                if (declared == name)
                    throw new CompatibilityException($"Mutation of const null-location mob.{name} is not implemented.");
            }
        }
        if (name == "opacity") {
            if (value.Value is not float opacity || !float.IsFinite(opacity))
                throw new CompatibilityException("Null-location mob opacity assignment requires a finite number.");
            _nullspaceMobs[instance.NullspaceSlot - 1] = mob with { Opaque = opacity != 0 };
            return;
        }
        if (instance.DeferredVariables is { } slots) {
            MobWork(4);
            foreach (var key in slots.Keys) MobWork(1L + key.Length);
        }
        instance.SetVariable(name, value);
    }
}
