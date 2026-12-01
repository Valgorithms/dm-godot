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

    private double ReserveMovableSpawn(Frame frame, float delay, int jump) {
        var tenTicksPerSecond = World.GetVariableOrDefault("tick_lag").Value is 1f && World.GetVariableOrDefault("fps").Value is 10f;
        double due;
        if (frame.CanQueueScreenTimer) {
            if (!tenTicksPerSecond || delay is <= 0 or > 1)
                throw new CompatibilityException("Screen helper spawn requires a positive delay of at most one tick at ten ticks per second.");
            // A positive sub-tick delay wakes on the next tick. Keep identical
            // due times so the queue's insertion sequence breaks ties.
            due = Time + 1;
            if (!double.IsFinite(due) || due - Time != 1)
                throw new CompatibilityException("The next screen timer tick cannot be represented.");
        } else {
            if (!frame.MovableNew || frame.Src is not { NullspaceSlot: > 0 })
                throw new CompatibilityException("Constructor spawn requires the mob's New frame, its super, or a direct screen helper with an unused timer.");
            if (!tenTicksPerSecond || delay <= 0 || delay != MathF.Truncate(delay) || (double)delay > int.MaxValue)
                throw new CompatibilityException("Constructor spawn requires a positive whole-decisecond delay at ten ticks per second.");
            due = Time + delay;
        }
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
        ChargeWork(work, frame.CanQueueScreenTimer ? "screen helper spawn" : "null-location mob spawn");
        _queue.EnsureCapacity(capacity);
        return due;
    }

    // Only implicit src calls can reach here. A constructor can start a timer
    // in its direct helper. A callback can hand off once to that exact helper
    // on the captured receiver, keeping at most one successor in the queue.
    private bool EnterScreenTimerHelper(Fiber fiber, Procedure proc, DmObject? src) {
        var caller = fiber.Frames[^1];
        if (src?.ScreenState is null || !ReferenceEquals(caller.Src, src) ||
            !Data.Types[proc.OwningTypeId].HasScreenAncestor || proc.Name is "New" or "Del" or "<init>" ||
            proc.Bytecode is not { Length: > 0 }) return false;
        if (caller.MovableNew) return true;
        if (fiber.ScreenTimer == ScreenTimerPhase.None || !ReferenceEquals(caller, fiber.Frames[0]) ||
            !ReferenceEquals(proc, caller.Proc)) return false;
        if (fiber.ScreenTimer == ScreenTimerPhase.HandedOff)
            throw new CompatibilityException("A screen timer callback can re-enter its helper only once.");
        fiber.ScreenTimer = ScreenTimerPhase.HandedOff;
        return true;
    }

    private void PushCall(Fiber fiber, Procedure proc, DmObject? src, DmValue[] args, DmValue usr,
        bool movableNew = false, bool implicitSrc = false) {
        if (fiber.Frames.Count >= 512) throw new CompatibilityException("Procedure call depth limit exceeded.");
        var screenHelper = false;
        if (fiber.BoundedMovableCalls) {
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
            screenHelper = implicitSrc && EnterScreenTimerHelper(fiber, proc, src);
        }
        fiber.Frames.Add(new Frame(proc, src, args) { Usr = usr, MovableNew = movableNew, CanQueueScreenTimer = screenHelper });
    }
}
