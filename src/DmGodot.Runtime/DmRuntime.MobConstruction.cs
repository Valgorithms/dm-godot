namespace DmGodot.Runtime;

public sealed partial class DmRuntime {
    private void MobWork(long cost) => ChargeWork(cost, NullspaceWork);

    // Only the owned global-initialization phase can discard every DM-visible
    // side effect (including aliases in game lists) if a constructor fails.
    private void BeginNullspaceMob(Fiber fiber, Frame caller, int typeId, byte mode, int count) {
        DmValue[] args = (mode, count) switch {
            (0, 0) => [],
            (1, 1) when caller.Pop().IsNull => [DmValue.Null],
            _ => throw new CompatibilityException("Null-location mob construction accepts no arguments or one positional null.")
        };
        if (fiber.Frames.Count >= 512) throw new CompatibilityException("Procedure call depth limit exceeded.");

        var lineage = new Stack<int>();
        for (int? current = typeId; current is int id; current = Data.Types[id].Parent) {
            MobWork(3);
            var type = Data.Types[id];
            var parent = type.Parent is int parentId ? Data.Types[parentId].Path : null;
            var valid = type.Path switch {
                "/mob" => parent == "/atom/movable",
                "/atom/movable" => parent == "/atom",
                "/atom" => parent == "/datum",
                "/datum" => type.Parent == 0 && parent == "/",
                "/" => id == 0 && parent is null,
                _ => parent is not null
            };
            if (!valid) throw new CompatibilityException("Null-location mob requires the pinned native type hierarchy.");
            lineage.Push(id);
        }

        TypeDefaults? prototype = null;
        foreach (var id in lineage)
            prototype = GetNativeDefaults(id, prototype, MobWork, initializeLater: true);

        var initializer = ResolveInitializer(typeId, meter: true);
        var constructor = ResolveProc(typeId, "New", meter: true)
            ?? throw new CompatibilityException("Missing null-location mob constructor.");
        MobWork(8L + Math.Max(256, caller.Proc.MaxVariableId + 1) + count);
        var instance = new DmObject(typeId, Data.Types[typeId].Path, prototype!);
        var frame = new Frame(caller.Proc, instance, args) {
            Usr = caller.Usr, Construction = new(instance, initializer, constructor)
        };

        // Native world membership and initial appearance precede DM <init>.
        // An omitted loc and an explicit null loc both leave xyz at zero;
        // their argument counts remain distinct when New is dispatched.
        RegisterNullspaceMob(instance);
        fiber.ConstructingMob = true;
        PushFrame(fiber, frame);
    }

    private void PushCall(Fiber fiber, Procedure proc, DmObject? src, DmValue[] args, DmValue usr) {
        if (fiber.Frames.Count >= 512) throw new CompatibilityException("Procedure call depth limit exceeded.");
        if (fiber.ConstructingMob) {
            if (proc.Bytecode is not { Length: > 0 } &&
                !(src is { NullspaceSlot: > 0 } && Data.Types[proc.OwningTypeId].Path == "/datum" &&
                  proc is { Name: "New", Attributes: 0, MaxVariableId: 0, Bytecode.Length: 0, SourceInfo.Length: 0 } &&
                  proc.Arguments is null or { Length: 0 }))
                throw new CompatibilityException($"Unverified empty procedure '{proc.Name}' during null-location mob construction.");
            MobWork(2L + Math.Max(256, proc.MaxVariableId + 1) + args.Length);
        }
        fiber.Frames.Add(new Frame(proc, src, args) { Usr = usr });
    }
}
