using System.Text.Json;

namespace DmGodot.Runtime;

public sealed partial class DmRuntime {
    private TypeDefaults? _iconPrototype;

    private void IconWork(long cost) {
        _startupCancellation.ThrowIfCancellationRequested();
        if (cost > _budget) throw new CompatibilityException("Icon construction work budget exhausted.");
        _budget -= (int)cost;
    }

    private static void CheckIconField(string name) {
        if (name is "icon" or "tag")
            throw new CompatibilityException($"Native /icon field '{name}' is not implemented.");
    }

    private TypeDefaults GetIconPrototype(int id) {
        if (_iconPrototype is not null) return _iconPrototype;
        var icon = Data.Types[id];
        if (icon.Parent is not int datum || Data.Types[datum].Path != "/datum" || Data.Types[datum].Parent != 0 ||
            Data.Types[0].Path != "/" || Data.Types[0].Parent is not null ||
            icon.Variables is null || !icon.Variables.TryGetValue("icon", out var slot) ||
            slot.ValueKind != JsonValueKind.Null)
            throw new CompatibilityException("Resource icon construction requires the pinned /icon layout.");

        // Only the standard native New hook is handled here. Do not skip an
        // executable replacement or an inherited type initializer.
        Procedure? hook = null;
        foreach (var chain in icon.Procs ?? []) {
            IconWork(1L + chain.Length);
            foreach (var index in chain) {
                var proc = Data.Procs[index];
                if (proc.Name != "New") continue;
                if (hook is not null) throw new CompatibilityException("Overridden /icon.New is not implemented.");
                hook = proc;
            }
        }
        if (hook is not { Attributes: 2, MaxVariableId: 0, Bytecode.Length: 0, SourceInfo.Length: 0,
            Arguments: [{ Name: "icon" }, { Name: "icon_state" }, { Name: "dir" }, { Name: "frame" }, { Name: "moving" }] } ||
            hook.OwningTypeId != id)
            throw new CompatibilityException("Only the standard native /icon.New constructor is implemented.");

        TypeDefaults? prototype = null;
        foreach (var ancestor in new[] { 0, datum, id }) {
            IconWork(1);
            if (Data.Types[ancestor].InitProc is not null)
                throw new CompatibilityException("Executable /icon type initialization is not implemented.");
            prototype = GetNativeDefaults(ancestor, prototype, IconWork);
        }
        return _iconPrototype = prototype!;
    }

    private DmObject CreateResourceIcon(Frame frame, int typeId, byte mode, int count) {
        if (mode != 1 || count is < 1 or > 5)
            throw new CompatibilityException("Resource icon construction requires a positional DMI and no non-null selectors.");
        IconWork(4 + count);
        // The standard icon() wrapper forwards all four omitted selectors as null.
        for (int i = 1; i < count; i++)
            if (!frame.Pop().IsNull) throw new CompatibilityException("Icon state, direction, frame and moving selectors are not implemented.");
        if (frame.Pop().Value is not DmResource resource)
            throw new CompatibilityException("Resource icon construction requires a compiler DMI resource.");
        var source = _mapIcons?.ResolveIconSource(resource.Path, cost => IconWork(cost))
            ?? throw new CompatibilityException("Icon construction requires approved DMI content.");
        var prototype = GetIconPrototype(typeId);
        // Sharing the original bytes is safe. Every DM construction receives its
        // own object identity and private instance variables.
        return DmObject.CreateResourceIcon(typeId, prototype, source);
    }
}
