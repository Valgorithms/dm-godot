namespace DmGodot.Runtime;

public sealed partial class DmRuntime {
    private void ChargeNullspaceWork(long cost) => ChargeWork(cost, NullspaceWork);

    // Only the owned global-initialization phase can discard every DM-visible
    // side effect (including aliases in game lists) if a constructor fails.
    private void BeginNullspaceMovable(Fiber fiber, Frame caller, int typeId, byte mode, int count, bool isScreen) {
        DmValue[] args = (mode, count) switch {
            (0, 0) => [],
            (1, 1) when caller.Pop().IsNull => [DmValue.Null],
            _ => throw new CompatibilityException("Null-location movable construction accepts no arguments or one positional null.")
        };
        if (fiber.Frames.Count >= 512) throw new CompatibilityException("Procedure call depth limit exceeded.");

        var lineage = new Stack<int>();
        for (int? current = typeId; current is int id; current = Data.Types[id].Parent) {
            ChargeNullspaceWork(3);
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
            if (!valid) throw new CompatibilityException("Null-location movable requires the pinned native type hierarchy.");
            lineage.Push(id);
        }

        TypeDefaults? prototype = null;
        foreach (var id in lineage)
            prototype = GetNativeDefaults(id, prototype, ChargeNullspaceWork, initializeLater: true);

        var initializer = ResolveInitializer(typeId, meter: true);
        var constructor = ResolveProc(typeId, "New", meter: true)
            ?? throw new CompatibilityException("Missing null-location movable constructor.");
        ChargeNullspaceWork(8L + Math.Max(256, caller.Proc.MaxVariableId + 1) + args.Length);
        var instance = new DmObject(typeId, Data.Types[typeId].Path, prototype!);
        var frame = new Frame(caller.Proc, instance, args) {
            Usr = caller.Usr, Construction = new(instance, initializer, constructor)
        };

        // Native world membership and initial appearance precede DM <init>.
        // An omitted loc and an explicit null loc both leave xyz at zero;
        // the constructor frame supplies any omitted screen formals.
        RegisterNullspaceMovable(instance, isScreen);
        fiber.ConstructingNullspaceMovable = true;
        PushFrame(fiber, frame);
    }

    private void ReserveMobSpawn(Frame frame, float delay, int jump) {
        if (!frame.MovableNew || frame.Src is not { NullspaceSlot: > 0 })
            throw new CompatibilityException("Constructor spawn is only implemented directly in the mob's New or its super call.");
        if (delay <= 0 || delay != MathF.Truncate(delay) || (double)delay > int.MaxValue ||
            World.GetVariableOrDefault("tick_lag").Value is not 1f || World.GetVariableOrDefault("fps").Value is not 10f)
            throw new CompatibilityException("Constructor spawn requires a positive whole-decisecond delay at ten ticks per second.");
        if (frame.Stack.Count != 0 || jump <= frame.Reader.Position)
            throw new CompatibilityException("Constructor spawn requires an empty expression stack and a forward parent continuation.");

        // The child owns one frame with shallow copies of arguments and locals,
        // an empty enumerator array and an independent fiber. Reserve the copy,
        // fixed storage and the priority queue's heap work before creating it.
        long work = 32L + 2L * (frame.Arguments.Length + (long)frame.Locals.Length)
            + 2L * (1 + System.Numerics.BitOperations.Log2((uint)_queue.Count + 1));
        int capacity = _queue.Capacity;
        if (_queue.Count == capacity) {
            if (capacity == Array.MaxLength) throw new CompatibilityException("Constructor spawn queue is full.");
            capacity = (int)Math.Min(Array.MaxLength, Math.Max(4L, 2L * capacity));
            work += (long)capacity + _queue.Count;
        }
        ChargeWork(work, "null-location mob spawn");
        _queue.EnsureCapacity(capacity);
    }

    private void PushCall(Fiber fiber, Procedure proc, DmObject? src, DmValue[] args, DmValue usr, bool movableNew = false) {
        if (fiber.Frames.Count >= 512) throw new CompatibilityException("Procedure call depth limit exceeded.");
        if (fiber.ConstructingNullspaceMovable) {
            if (proc.Bytecode is not { Length: > 0 } &&
                !(src is { IsNullspaceMovable: true } && Data.Types[proc.OwningTypeId].Path == "/datum" &&
                  proc is { Name: "New", Attributes: 0, MaxVariableId: 0, Bytecode.Length: 0, SourceInfo.Length: 0 } &&
                  proc.Arguments is null or { Length: 0 }))
                throw new CompatibilityException($"Unverified empty procedure '{proc.Name}' during null-location movable construction.");
            // Each screen New in the explicit super chain pads its own formal
            // slots. An overriding constructor can declare fewer than its parent.
            if (movableNew && src?.ScreenState is not null && proc.Arguments is { } formals && args.Length < formals.Length) {
                ChargeNullspaceWork((long)formals.Length + args.Length);
                Array.Resize(ref args, formals.Length);
            }
            ChargeNullspaceWork(2L + Math.Max(256, proc.MaxVariableId + 1) + args.Length);
        }
        fiber.Frames.Add(new Frame(proc, src, args) { Usr = usr, MovableNew = movableNew });
    }
}
