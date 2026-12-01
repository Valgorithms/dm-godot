using DmGodot.Runtime;
using DMCompiler.Bytecode;
using System.Text.Json.Nodes;

var path = args.Length > 0 ? args[0] : "build/smoke.json";
var tests = new List<(string Name, Action Run)>();
void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
void Throws(Action action, string contains) {
    try { action(); throw new Exception("Expected CompatibilityException."); }
    catch (CompatibilityException ex) { Check(ex.Message.Contains(contains, StringComparison.OrdinalIgnoreCase), $"Expected '{contains}', got {ex.Message}"); }
}

tests.Add(("real compiler artifact / map dimensions and density", () => {
    var runtime = new DmRuntime(CompiledProject.Load(path));
    Check(runtime.Width == 5 && runtime.Height == 5 && runtime.Levels == 1, "Dimensions changed.");
    Check(runtime.Tiles.Count == 25, "Expected 25 turfs.");
    Check(runtime.Tiles.Count(t => t.Density) == 16, "Expected 16 walls.");
    Check(runtime.MapEntities.Single().Type == "/mob/player", "Missing mapped mob.");
    Check(runtime.MapEntities.Single().X == 3 && runtime.MapEntities.Single().Y == 3, "Mapped mob coordinate changed.");
}));
tests.Add(("nested sleep suspends caller; spawn runs independently", () => {
    var runtime = new DmRuntime(CompiledProject.Load(path));
    runtime.Boot();
    Check(runtime.Logs.Select(x => x.Text).SequenceEqual(new[] { "boot", "sleep-start" }), "Boot execution order.");
    runtime.AdvanceBy(1);
    Check(runtime.Logs.Select(x => x.Text).SequenceEqual(new[] { "boot", "sleep-start", "spawn" }), "spawn did not execute while parent slept.");
    runtime.AdvanceBy(1);
    Check(runtime.Logs.Select(x => x.Text).SequenceEqual(new[] { "boot", "sleep-start", "spawn", "sleep-end", "ready" }), "sleep did not restore callers.");
    Check(runtime.Logs.Select(x => x.Time).SequenceEqual(new double[] { 0, 0, 1, 2, 2 }), "Decisecond scheduling mismatch.");
    Check(runtime.PendingThreads == 0, "Leaked scheduled thread.");
}));
tests.Add(("opcode version mismatch rejected", () => {
    var json = JsonNode.Parse(File.ReadAllText(path))!;
    json["Metadata"]!["Version"] = "wrong-version";
    Throws(() => CompiledProject.Parse(json.ToJsonString()), "bytecode version");
}));
tests.Add(("truncated bytecode rejected before execution", () => {
    var json = JsonNode.Parse(File.ReadAllText(path))!;
    json["Procs"]![1]!["Bytecode"] = Convert.ToBase64String(new byte[] { 0x03, 0x01 });
    Throws(() => CompiledProject.Parse(json.ToJsonString()), "truncated");
}));
tests.Add(("unknown opcode rejected before execution", () => {
    var json = JsonNode.Parse(File.ReadAllText(path))!;
    json["Procs"]![1]!["Bytecode"] = Convert.ToBase64String(new byte[] { 0xff });
    Throws(() => CompiledProject.Parse(json.ToJsonString()), "unknown opcode");
}));
tests.Add(("unsupported operation reports DM source", () => {
    var json = JsonNode.Parse(File.ReadAllText(path))!;
    json["Procs"]![1]!["Bytecode"] = Convert.ToBase64String(new byte[] { 0x3d }); // browse, valid opcode but deliberately unsupported
    var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
    Throws(runtime.Boot, "world.dm:8");
}));
tests.Add(("bad jump target rejected", () => {
    var json = JsonNode.Parse(File.ReadAllText(path))!;
    json["Procs"]![1]!["Bytecode"] = Convert.ToBase64String(new byte[] { 0x0e, 2, 0, 0, 0 });
    Throws(() => CompiledProject.Parse(json.ToJsonString()), "instruction boundary");
}));
tests.Add(("non-yielding loop has bounded execution", () => {
    var json = JsonNode.Parse(File.ReadAllText(path))!;
    json["Procs"]![1]!["Bytecode"] = Convert.ToBase64String(new byte[] { 0x0e, 0, 0, 0, 0 });
    var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())) { InstructionBudget = 100 };
    Throws(runtime.Boot, "budget exhausted");
}));
tests.Add(("type parent cycle rejected", () => {
    var json = JsonNode.Parse(File.ReadAllText(path))!;
    json["Types"]![1]!["Parent"] = 1;
    Throws(() => CompiledProject.Parse(json.ToJsonString()), "cyclic");
}));

tests.Add(("null metadata is rejected cleanly", () => {
    var json = JsonNode.Parse(File.ReadAllText(path))!;
    json["Metadata"] = null;
    Throws(() => CompiledProject.Parse(json.ToJsonString()), "required metadata");
}));
tests.Add(("non-initializer procedure on mapped movable fails preflight", () => {
    var json = JsonNode.Parse(File.ReadAllText(path))!;
    var mappedType = json["Types"]!.AsArray().First(t => t!["Path"]!.GetValue<string>() == "/mob/player")!;
    mappedType["InitProc"] = 1;
    Throws(() => new DmRuntime(CompiledProject.Parse(json.ToJsonString())), "Movable initializer");
}));
tests.Add(("direct unknown native procedure invocation fails explicitly", () => {
    var runtime = new DmRuntime(CompiledProject.Load(path)); runtime.Boot();
    Throws(() => runtime.InvokeGlobal("alert"), "native proc");
}));

void Malformed(string name, Action<JsonNode> mutate) {
    tests.Add((name, () => {
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        mutate(json);
        Throws(() => CompiledProject.Parse(json.ToJsonString()), "artifact");
    }));
}
Malformed("null Types array rejected", j => j["Types"] = null);
Malformed("null Procs array rejected", j => j["Procs"] = null);
Malformed("null Strings array rejected", j => j["Strings"] = null);
Malformed("null type entry rejected", j => j["Types"]![0] = null);
Malformed("null type path rejected", j => j["Types"]![0]!["Path"] = null);
Malformed("null proc entry rejected", j => j["Procs"]![0] = null);
Malformed("null proc name rejected", j => j["Procs"]![0]!["Name"] = null);
Malformed("null procedure chain rejected", j => j["Types"]![1]!["Procs"]![0] = null);
Malformed("null string entry rejected", j => j["Strings"]![0] = null);
Malformed("null argument entry rejected", j => j["Procs"]![3]!["Arguments"]![0] = null);
Malformed("null argument name rejected", j => j["Procs"]![3]!["Arguments"]![0]!["Name"] = null);
Malformed("null source map rejected", j => j["Procs"]![1]!["SourceInfo"] = null);
Malformed("null source entry rejected", j => j["Procs"]![1]!["SourceInfo"]![0] = null);
Malformed("null global names collection rejected", j => j["Globals"]!["Names"] = null);
Malformed("null global values collection rejected", j => j["Globals"]!["Globals"] = null);
Malformed("null global name rejected", j => j["Globals"]!["Names"]![0] = null);
Malformed("null map entry rejected", j => j["Maps"]![0] = null);
Malformed("null map definitions rejected", j => j["Maps"]![0]!["CellDefinitions"] = null);
Malformed("null map cell definition rejected", j => j["Maps"]![0]!["CellDefinitions"]!["a"] = null);
Malformed("null map objects collection rejected", j => j["Maps"]![0]!["CellDefinitions"]!["a"]!["Objects"] = null);
Malformed("null map object rejected", j => j["Maps"]![0]!["CellDefinitions"]!["c"]!["Objects"]![0] = null);
Malformed("null map blocks collection rejected", j => j["Maps"]![0]!["Blocks"] = null);
Malformed("null map block rejected", j => j["Maps"]![0]!["Blocks"]![0] = null);
Malformed("null map block cells rejected", j => j["Maps"]![0]!["Blocks"]![0]!["Cells"] = null);
Malformed("null map block cell key rejected", j => j["Maps"]![0]!["Blocks"]![0]!["Cells"]![0] = null);
Malformed("null tagged type reference rejected", j => j["Types"]![1]!["Variables"]!["turf"]!["value"] = null);
Malformed("null tagged value kind rejected", j => j["Types"]![1]!["Variables"]!["turf"]!["type"] = null);
Malformed("null tagged resource path rejected", j => {
    var turf = j["Types"]!.AsArray().First(t => t!["Path"]!.GetValue<string>() == "/turf")!;
    turf["Variables"]!["icon"]!["resourcePath"] = null;
});
tests.Add(("map area overrides rejected rather than ignored", () => {
    var json = JsonNode.Parse(File.ReadAllText(path))!;
    json["Maps"]![0]!["CellDefinitions"]!["a"]!["Area"]!["VarOverrides"] = new JsonObject { ["name"] = "custom area" };
    Throws(() => new DmRuntime(CompiledProject.Parse(json.ToJsonString())), "area variable overrides");
}));

var semanticsPath = args.Length > 1 ? args[1] : "build/semantics.json";
var optimizedPath = args.Length > 2 ? args[2] : "build/semantics-optimized.json";

T StartupError<T>(Action action) where T : Exception {
    try { action(); }
    catch (T error) { return error; }
    throw new Exception($"Expected startup to throw {typeof(T).Name}.");
}

CompiledProject StartupProject(string artifact, bool loopInWorldNew = false, string globalInitializer = "test_startup_global_init",
    string worldInitializer = "test_arithmetic", Action<JsonNode>? configure = null) {
    var json = JsonNode.Parse(File.ReadAllText(artifact))!;
    var procs = json["Procs"]!.AsArray();
    JsonNode Fixture(string name) => procs.Single(p => p!["Name"]!.GetValue<string>() == name)!;
    // Use the compiler-emitted fixture bodies without running this setup for unrelated DM tests.
    json["GlobalInitProc"] = Fixture(globalInitializer).DeepClone();
    int world = TypeId(json, "/world");
    var chain = json["Types"]![world]!["Procs"]!.AsArray().Single(c => procs[c![0]!.GetValue<int>()]!["Name"]!.GetValue<string>() == "New");
    var worldNew = procs[chain!.AsArray()[^1]!.GetValue<int>()]!;
    var body = Fixture(worldInitializer);
    worldNew["Bytecode"] = loopInWorldNew
        ? Convert.ToBase64String([(byte)DreamProcOpcode.Jump, 0, 0, 0, 0])
        : body["Bytecode"]!.GetValue<string>();
    worldNew["SourceInfo"] = loopInWorldNew ? new JsonArray() : body["SourceInfo"]!.DeepClone();
    configure?.Invoke(json);
    return CompiledProject.Parse(json.ToJsonString());
}

var startupInventory = new DmFileInventory(["startup.txt"]);
var startupText = new DmTextFileSnapshot(startupInventory, new Dictionary<string, byte[]> {
    ["startup.txt"] = System.Text.Encoding.UTF8.GetBytes("ok")
});

tests.Add(("startup publishes the fully booted runtime once and preserves direct Boot order", () => {
    var project = StartupProject(semanticsPath);
    var direct = new DmRuntime(project, startupInventory, startupText); direct.Boot();
    using var token = new CancellationTokenSource();
    using var session = new DmStartupSession(project, startupInventory, startupText, token.Token);
    Check(session.Advance() is null && session.LogCount == 1 && session.PendingThreads == 2,
        "Global initialization published the runtime or ran queued work.");
    var published = session.Advance() ?? throw new Exception("Completed startup returned no runtime.");
    Check(published.Logs.Select(l => l.Text).SequenceEqual(new[] { "startup prefix", "arithmetic-ok", "startup due=12" }),
        "world.New and due work ran out of order.");
    Check(published.GetGlobal("init_count").Number == 12 && published.Logs.SequenceEqual(direct.Logs) &&
        published.PendingThreads == 1 && published.Time == 0 && session.LogCount == 3 && session.PendingThreads == 1,
        "Published runtime differs from direct Boot.");
    StartupError<InvalidOperationException>(() => session.Advance());
    token.Cancel(); session.Dispose();
    published.AdvanceBy(1); direct.AdvanceBy(1);
    Check(published.Logs.SequenceEqual(direct.Logs) && published.GetGlobal("init_count").Number == 112 &&
        published.GetGlobal("init_count") == direct.GetGlobal("init_count") && published.PendingThreads == 0 &&
        published.Time == 1, "Publication retained the startup cancellation token or lost the delayed continuation.");
    Check(session.LogCount == 3 && session.PendingThreads == 1, "Session diagnostics changed after handoff.");
}));

tests.Add(("global work includes native charges and is conserved across dispatch slices", () => {
    var project = StartupProject(semanticsPath);
    using var oneShot = new DmStartupSession(project, startupInventory, startupText);
    Check(oneShot.GlobalWork is null && oneShot.Advance() is null, "Expected an unstarted session and a globals-only first advance.");
    var reference = oneShot.GlobalWork ?? throw new Exception("One-shot global work was not reported.");
    var direct = oneShot.Advance() ?? throw new Exception("The reference world did not finish boot.");
    foreach (var quota in new[] { 1, 17, 256 }) {
        using var session = new DmStartupSession(project, startupInventory, startupText);
        var remaining = DmRuntime.DefaultInstructionBudget;
        var total = 0;
        var largestStep = 0;
        bool complete;
        do {
            complete = session.AdvanceGlobals(quota);
            var work = session.GlobalWork ?? throw new Exception("Missing executed step.");
            Check(work.StepSpent > 0 && work.Remaining >= 0 && remaining - work.StepSpent == work.Remaining,
                "Charged global work was lost or counted twice.");
            remaining = work.Remaining;
            total += work.StepSpent;
            largestStep = Math.Max(largestStep, work.StepSpent);
        } while (!complete);
        Check(total == reference.StepSpent && remaining == reference.Remaining,
            "Global work changed with the dispatch slice size.");
        if (quota == 1) Check(largestStep > 1, "file2text work was reduced to one dispatch.");

        var last = session.GlobalWork;
        Check(session.AdvanceGlobals(1) && last.Equals(session.GlobalWork), "Polling completed globals changed their work.");
        var result = session.Advance() ?? throw new Exception("The stepped world did not finish boot.");
        Check(result.Logs.SequenceEqual(direct.Logs) && result.GetGlobal("init_count") == direct.GetGlobal("init_count") &&
            result.PendingThreads == direct.PendingThreads && result.Time == direct.Time, "Slicing changed startup behavior.");
        Check(last.Equals(session.GlobalWork), "Finishing boot replaced the global work report.");
        session.Dispose();
        StartupError<InvalidOperationException>(() => session.AdvanceGlobals(1));
        Check(last.Equals(session.GlobalWork), "Closing a session replaced the global work report.");
    }
}));

DmStartupSession ProfileSession(CompiledProject project, DmTextFileSnapshot texts) =>
    new(project, startupInventory, texts, default, null, DmGlobalInitializationProfile.Extended);

DmTextFileSnapshot ProfileText(int length) => new(startupInventory, new Dictionary<string, byte[]> {
    ["startup.txt"] = System.Text.Encoding.ASCII.GetBytes(new string('x', length))
});

tests.Add(("extended globals admit separate bounded calls and conserve work across dispatch slices", () => {
    var texts = ProfileText(44_000);
    var project = StartupProject(semanticsPath, globalInitializer: "test_startup_profile_text");
    using var standard = new DmStartupSession(project, startupInventory, texts);
    Throws(() => standard.Advance(), "splittext work budget");
    StartupError<InvalidOperationException>(() => standard.Advance());

    int? referenceCost = null;
    foreach (var quota in new[] { 1, 256 }) {
        using var session = ProfileSession(project, texts);
        var remaining = 200_000;
        bool complete;
        do {
            complete = session.AdvanceGlobals(quota);
            var work = session.GlobalWork ?? throw new Exception("Missing extended global work report.");
            Check(work.StepSpent > 0 && remaining - work.StepSpent == work.Remaining,
                "Changing the slice boundary lost global work.");
            remaining = work.Remaining;
        } while (!complete);
        var cost = 200_000 - remaining;
        Check(cost > 100_000 && remaining > 0 && (referenceCost is null || cost == referenceCost),
            "Unexpected cumulative work across extended dispatch slices.");
        referenceCost = cost;
        var published = session.Advance() ?? throw new Exception("Completed startup failed to publish.");
        var fields = (DmList)published.GetGlobal("split_result").Value!;
        Check(fields.Values.Count == 1 && Equals(fields.Values[0].Value, texts.ReadText("startup.txt")),
            "Slicing changed the completed split.");
        Throws(() => published.InvokeGlobal("test_startup_profile_text"), "splittext work budget");
    }
}));

tests.Add(("extended globals reject an oversized single dispatch with cumulative work left", () => {
    const int length = 52_000;
    using var session = ProfileSession(StartupProject(semanticsPath, globalInitializer: "test_startup_profile_text"),
        ProfileText(length));
    Throws(() => session.Advance(), "splittext work budget");
    // The 52k source scan fits the atomic allowance. Copying its single field would take
    // another 52k and exceeds that allowance even though that much cumulative work remains.
    Check(session.GlobalWork is { } work && work.StepSpent + work.Remaining == 200_000 &&
        work.StepSpent >= 2 * length && work.Remaining >= length, "The native fault lost or overcharged work.");
    StartupError<InvalidOperationException>(() => session.Advance());
}));

tests.Add(("extended globals retain a finite cumulative ceiling and reject undefined profiles", () => {
    var project = StartupProject(semanticsPath, globalInitializer: "test_dispatch_spin");
    StartupError<ArgumentOutOfRangeException>(() => new DmStartupSession(project, null, null, default, null,
        (DmGlobalInitializationProfile)200_001));
    using var session = ProfileSession(project, startupText);
    Check(!session.AdvanceGlobals(100_000) && session.GlobalWork is { StepSpent: 100_000, Remaining: 100_000 },
        "The first slice did not consume its share of the extended allowance.");
    Throws(() => session.AdvanceGlobals(100_001), "Instruction budget exhausted");
    Check(session.GlobalWork is { StepSpent: 100_000, Remaining: 0 }, "The cumulative ceiling reset across slices.");
    StartupError<InvalidOperationException>(() => session.Advance());
}));

tests.Add(("world.New inherits at most the ordinary allowance and the global remainder", () => {
    var texts = ProfileText(44_000);
    using var capped = ProfileSession(StartupProject(semanticsPath, globalInitializer: "test_arithmetic",
        worldInitializer: "test_startup_profile_text"), texts);
    Check(capped.AdvanceGlobals(int.MaxValue) && capped.GlobalWork is { Remaining: > 100_000 },
        "The light global initializer should leave more than the ordinary allowance.");
    Throws(() => capped.Advance(), "splittext work budget");
    StartupError<InvalidOperationException>(() => capped.Advance());

    using var nearlySpent = ProfileSession(StartupProject(semanticsPath, globalInitializer: "test_startup_profile_text",
        worldInitializer: "test_startup_global_init"), texts);
    Check(nearlySpent.AdvanceGlobals(int.MaxValue) && nearlySpent.GlobalWork is { Remaining: > 0 and < 44_000 },
        "The heavy initializer should leave less than one more file return.");
    Throws(() => nearlySpent.Advance(), "file2text work budget");
    StartupError<InvalidOperationException>(() => nearlySpent.Advance());
}));

tests.Add(("an absent global initializer reports zero work on its first advance", () => {
    var json = JsonNode.Parse(File.ReadAllText(semanticsPath))!;
    json["GlobalInitProc"] = null;
    using var session = new DmStartupSession(CompiledProject.Parse(json.ToJsonString()));
    Check(session.GlobalWork is null, "Global work was reported before advancing.");
    Check(session.AdvanceGlobals(1) && session.GlobalWork is { StepSpent: 0, Remaining: DmRuntime.DefaultInstructionBudget },
        "An empty global phase charged work or failed to report a completed step.");
}));

tests.Add(("two startup callers can transfer the runtime only once", () => {
    using var session = new DmStartupSession(StartupProject(semanticsPath), startupInventory, startupText);
    Check(session.Advance() is null, "First step published a runtime.");
    using var gate = new Barrier(2);
    DmRuntime? Attempt() {
        if (!gate.SignalAndWait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Startup callers failed to rendezvous.");
        try { return session.Advance() ?? throw new Exception("Completed phase did not transfer the runtime."); }
        catch (InvalidOperationException) { return null; }
    }
    Task<DmRuntime?> Caller() => Task.Factory.StartNew(Attempt, CancellationToken.None,
        TaskCreationOptions.LongRunning, TaskScheduler.Default);
    var first = Caller(); var second = Caller();
    Check(Task.WaitAll([first, second], TimeSpan.FromSeconds(15)), "Concurrent startup did not terminate.");
    var published = new[] { first.Result, second.Result }.OfType<DmRuntime>().Single();
    Check(published.GetGlobal("init_count").Number == 12 && published.Logs.Count == 3 && published.PendingThreads == 1,
        "Concurrent handoff repeated or skipped initial callbacks.");
    StartupError<InvalidOperationException>(() => session.Advance());
}));

tests.Add(("startup failures preserve phase diagnostics and never publish the mutated candidate", () => {
    foreach (var loopInWorldNew in new[] { false, true }) {
        var project = StartupProject(semanticsPath, loopInWorldNew);
        var texts = loopInWorldNew ? startupText : new DmTextFileSnapshot(startupInventory, []);
        var direct = new DmRuntime(project, startupInventory, texts);
        var reference = StartupError<CompatibilityException>(direct.Boot);
        Check(reference.Message.Contains(loopInWorldNew ? "Instruction budget exhausted" : "content capability excludes") &&
            direct.GetGlobal("init_count").Number == (loopInWorldNew ? 2 : 1) && direct.Logs.Count == 1 &&
            direct.PendingThreads == 2, "Reference fixture did not fail after its mutations.");
        using var session = new DmStartupSession(project, startupInventory, texts);
        if (loopInWorldNew) Check(session.Advance() is null, "A candidate escaped before world.New.");
        var fault = StartupError<CompatibilityException>(() => session.Advance());
        Check(fault.Message == reference.Message && session.LogCount == direct.Logs.Count &&
            session.PendingThreads == direct.PendingThreads, "Failed startup lost the original fault or diagnostics.");
        StartupError<InvalidOperationException>(() => session.Advance());
        session.Dispose();
        StartupError<InvalidOperationException>(() => session.Advance());
        direct.AdvanceBy(0);
        Check(direct.GetGlobal("init_count").Number == (loopInWorldNew ? 12 : 11),
            "Direct runtime postfault behavior changed.");
    }
}));

tests.Add(("startup cancellation and disposal discard the candidate before publication", () => {
    var project = StartupProject(semanticsPath);
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    StartupError<OperationCanceledException>(() => new DmStartupSession(project, startupInventory, startupText, cancelled.Token));
    foreach (var advanceGlobals in new[] { false, true }) {
        foreach (var dispose in new[] { false, true }) {
            using var token = new CancellationTokenSource();
            using var session = new DmStartupSession(project, startupInventory, startupText, token.Token);
            if (advanceGlobals) Check(session.Advance() is null, "First step published a runtime.");
            if (dispose) session.Dispose();
            else {
                token.Cancel();
                StartupError<OperationCanceledException>(() => session.Advance());
            }
            StartupError<InvalidOperationException>(() => session.Advance());
            Check(session.LogCount == (advanceGlobals ? 1 : 0) && session.PendingThreads == (advanceGlobals ? 2 : 0),
                "Discarded startup executed subsequent DM or lost the last diagnostic counts.");
        }
    }
}));

[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
(DmStartupSession Session, WeakReference<CompiledProject> Project) ParkStartup(string artifact, CancellationToken token) {
    var project = StartupProject(artifact);
    var session = new DmStartupSession(project, startupInventory, startupText, token);
    Check(session.Advance() is null, "First step published a runtime.");
    return (session, new WeakReference<CompiledProject>(project));
}

[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static bool ProjectAlive(WeakReference<CompiledProject> project) => project.TryGetTarget(out _);

tests.Add(("cancelling a parked session releases its candidate without another host step", () => {
    using var token = new CancellationTokenSource();
    var (session, project) = ParkStartup(semanticsPath, token.Token);
    using (session) {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        Check(ProjectAlive(project), "Positive control lost the live candidate project.");
        token.Cancel();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        Check(!ProjectAlive(project), "A cancelled parked session still retains its candidate.");
        Check(session.LogCount == 1 && session.PendingThreads == 2, "Discarding the candidate lost its diagnostics.");
        GC.KeepAlive(session);
    }
}));

foreach (var artifact in new[] { semanticsPath, optimizedPath }) {
    tests.Add(($"global dispatch slices retain call and immediate-spawn state: {artifact}", () => {
        const string initializer = "test_dispatch_globals";
        var project = StartupProject(artifact, globalInitializer: initializer, worldInitializer: "test_dispatch_world");
        var direct = new DmRuntime(project); direct.Boot();
        int oneAtATime = 0;
        const DmGlobalInitializationProfile standard = DmGlobalInitializationProfile.Standard;
        foreach (var (quota, profile) in new[] { (1, standard), (7, standard), (int.MaxValue, standard),
            (7, DmGlobalInitializationProfile.Extended) }) {
            using var session = new DmStartupSession(project, null, null, default, null, profile);
            int calls = 0;
            bool complete;
            do {
                var priorLogs = session.LogCount;
                complete = session.AdvanceGlobals(quota);
                Check(session.LogCount - priorLogs <= quota && ++calls < 512, "Step exceeded its allowance or stopped making progress.");
            } while (!complete);
            if (quota == 1) oneAtATime = calls;
            else Check(calls == (oneAtATime - 1) / quota + 1, "Dispatch count depends on the host's slice size.");
            Check(session.GlobalWork?.Remaining == (int)profile - oneAtATime, "Nested dispatch work changed with the global profile.");
            Check(session.LogCount == 4 && session.PendingThreads == 2, "DM yield or queued work was mistaken for a host pause.");
            Check(session.AdvanceGlobals(1) && session.LogCount == 4 && session.PendingThreads == 2,
                "Polling global completion executed new work.");
            var result = session.Advance() ?? throw new Exception("Completed globals did not permit transfer.");
            Check(result.GetGlobal("init_count").Number == 8 && result.Logs.Count == 6 && result.PendingThreads == 1,
                "Locals, nested return values, constructors or spawn order changed.");
            Check(result.Logs.Select(l => l.Text).SequenceEqual(new[] { "outer", "inner", "outer-end", "global=8", "world-started", "due" }),
                "Immediate and deferred callbacks ran out of order.");
            result.AdvanceBy(1);
            Check(result.Logs[^1] == new RuntimeLog(1, "resumed") && result.PendingThreads == 0, "Sleeping immediate-spawn child did not resume once.");
            if (quota == 1) direct.AdvanceBy(1);
            Check(result.Logs.SequenceEqual(direct.Logs) && result.GetGlobal("init_count") == direct.GetGlobal("init_count"),
                "Stepped outcome differs from direct Boot.");
            StartupError<InvalidOperationException>(() => session.AdvanceGlobals(1));
        }

        // This fixture has no native work charges. The reference budget moves from the final
        // global dispatch to the first world.New dispatch at exactly the measured single-step count.
        var shortByOne = new DmRuntime(project) { InstructionBudget = oneAtATime - 1 };
        var exact = new DmRuntime(project) { InstructionBudget = oneAtATime };
        var lastGlobal = StartupError<CompatibilityException>(shortByOne.Boot).Message;
        var firstWorld = StartupError<CompatibilityException>(exact.Boot).Message;
        Check(lastGlobal.Contains("Instruction budget exhausted") && lastGlobal.Contains($"(//{initializer}, byte ") &&
            firstWorld.Contains("Instruction budget exhausted") && firstWorld.Contains("(/world/New, byte 0)"),
            "The host's dispatch quota differs from the original executor debit.");
    }));
}

tests.Add(("global steps compose with Advance and invalid sizes preserve progress", () => {
    var project = StartupProject(semanticsPath, globalInitializer: "test_dispatch_globals", worldInitializer: "test_dispatch_world");
    using var session = new DmStartupSession(project);
    StartupError<ArgumentOutOfRangeException>(() => session.AdvanceGlobals(0));
    Check(!session.AdvanceGlobals(1), "One dispatch finished an entire global initializer.");
    StartupError<ArgumentOutOfRangeException>(() => session.AdvanceGlobals(-1));
    Check(session.Advance() is null && session.LogCount == 4 && session.PendingThreads == 2, "Advance failed to drain partial globals.");
    Check(session.AdvanceGlobals(1), "Finished globals restarted under stepped execution.");
    var result = session.Advance() ?? throw new Exception("Second phase did not transfer the runtime.");
    Check(result.GetGlobal("init_count").Number == 8 && result.Logs.Count == 6, "Mixed entry points repeated or skipped work.");
}));

tests.Add(("partial global initialization can be cancelled or disposed between dispatches", () => {
    var project = StartupProject(semanticsPath, globalInitializer: "test_dispatch_globals", worldInitializer: "test_dispatch_world");
    foreach (var dispose in new[] { false, true }) {
        using var token = new CancellationTokenSource();
        using var session = new DmStartupSession(project, cancellationToken: token.Token);
        for (int i = 0; i < 3; i++) Check(!session.AdvanceGlobals(1), "Expected a partially executed initializer.");
        int logs = session.LogCount, pending = session.PendingThreads;
        var lastWork = session.GlobalWork ?? throw new Exception("Missing parked global work.");
        if (dispose) session.Dispose();
        else {
            token.Cancel();
            StartupError<OperationCanceledException>(() => session.AdvanceGlobals(1));
        }
        StartupError<InvalidOperationException>(() => session.Advance());
        Check(session.LogCount == logs && session.PendingThreads == pending, "Terminated partial globals executed more work.");
        Check(lastWork.Equals(session.GlobalWork), "Discarding partial globals replaced the last executed step.");
    }
}));

tests.Add(("global stepping preserves immediate-spawn faults and rejects a yielding global root", () => {
    foreach (var (proc, diagnostic) in new[] {
        ("test_dispatch_nested_fault", "world.tick_usage is not implemented"), ("test_zero_delay", "yielding global initializer")
    }) {
        var project = StartupProject(semanticsPath, globalInitializer: proc);
        var direct = new DmRuntime(project);
        var reference = StartupError<CompatibilityException>(direct.Boot);
        using var session = new DmStartupSession(project);
        var fault = StartupError<CompatibilityException>(() => {
            for (var i = 0; i < 256; i++) {
                if (session.AdvanceGlobals(1)) throw new Exception("Faulting initializer completed.");
            }
            throw new Exception("Faulting initializer stalled.");
        });
        Check(reference.Message.Contains(diagnostic, StringComparison.OrdinalIgnoreCase) && fault.Message == reference.Message &&
            session.LogCount == direct.Logs.Count && session.PendingThreads == direct.PendingThreads, "Global fault location or effects changed.");
        if (proc == "test_dispatch_nested_fault") {
            Check(fault.Message.Contains("(//test_world_tick_usage, byte ") &&
                fault.Message.Split("(//test_dispatch_nested_fault, byte ").Length == 3,
                "The original source site and both immediate-spawn call sites must be retained.");
        } else {
            Check(session.LogCount == 1 && session.PendingThreads == 2,
                "Root yield must fault after the prefix, before draining spawn(0) or sleep(0).");
        }
        StartupError<InvalidOperationException>(() => session.Advance());
    }
}));

tests.Add(("stepping a non-yielding initializer retains the single 100000-dispatch limit", () => {
    var project = StartupProject(semanticsPath, globalInitializer: "test_dispatch_spin");
    var direct = new DmRuntime(project);
    var reference = StartupError<CompatibilityException>(direct.Boot);
    using var session = new DmStartupSession(project);
    for (var i = 0; i < 999; i++) Check(!session.AdvanceGlobals(100), "Infinite initializer completed.");
    Check(session.GlobalWork is { StepSpent: 100, Remaining: 100 }, "Global work did not carry across slices.");
    var fault = StartupError<CompatibilityException>(() => session.AdvanceGlobals(101));
    Check(fault.Message.Contains("Instruction budget exhausted") && fault.Message == reference.Message,
        "Repeated positive slices reset the original hard budget or changed its fault location.");
    Check(session.GlobalWork is { StepSpent: 100, Remaining: 0 },
        "A faulting advance must report its successful debits and exclude the rejected dispatch.");
    StartupError<InvalidOperationException>(() => session.AdvanceGlobals(100));
}));

void Semantics(string name, string proc, string[] immediate, string[] afterOne, bool optimized = false) {
    tests.Add((name, () => {
        var runtime = new DmRuntime(CompiledProject.Load(optimized ? optimizedPath : semanticsPath));
        runtime.Boot(); runtime.InvokeGlobal(proc);
        Check(runtime.Logs.Select(x => x.Text).SequenceEqual(immediate), "Immediate logs: " + string.Join(", ", runtime.Logs.Select(x => x.Text)));
        runtime.AdvanceBy(1);
        Check(runtime.Logs.Select(x => x.Text).SequenceEqual(afterOne), "Delayed logs: " + string.Join(", ", runtime.Logs.Select(x => x.Text)));
        Check(runtime.PendingThreads == 0, "Continuation leaked.");
    }));
}
Semantics("waitfor=0 detaches only when callee sleeps", "test_waitfor",
    ["caller-start", "worker-start", "caller-after"], ["caller-start", "worker-start", "caller-after", "worker-end"]);
Semantics("spawn copies local bindings", "test_spawn_copy",
    ["parent-local=2"], ["parent-local=2", "spawn-local=1"]);
Semantics("spawn retains shared list references", "test_shared_list", [], ["spawn-list=2"]);
Semantics("zero-delay scheduler preserves FIFO continuation order", "test_zero_delay",
    ["before-zero", "spawn-zero", "after-zero"], ["before-zero", "spawn-zero", "after-zero"]);
Semantics("negative spawn executes before caller continues", "test_negative_spawn",
    ["spawn-negative", "after-negative"], ["spawn-negative", "after-negative"]);
Semantics("DM arithmetic and branch execution", "test_arithmetic", ["arithmetic-ok"], ["arithmetic-ok"]);

Semantics("integer modulo truncates floats and handles signed minimum", "test_integer_modulo", ["mod=1", "mod=-1", "mod=0"], ["mod=1", "mod=-1", "mod=0"]);
Semantics("static world fields and implemented time remain readable", "test_world_static", ["time=0, fps=10"], ["time=0, fps=10"]);
void SemanticFailure(string name, string proc, string error) {
    tests.Add((name, () => {
        var runtime = new DmRuntime(CompiledProject.Load(semanticsPath)); runtime.Boot();
        Throws(() => runtime.InvokeGlobal(proc), error);
    }));
}
SemanticFailure("fractional divisor coercing to zero raises DM diagnostic", "test_fractional_modulo_error", "Modulo divisor becomes zero after integer coercion");
SemanticFailure("modulo failure retains source location", "test_fractional_modulo_error", "semantics.dm:");
SemanticFailure("recursive negative spawn is bounded without host stack overflow", "test_negative_spawn_recursion", "Immediate spawn depth limit");
SemanticFailure("world.tick_usage placeholder is rejected", "test_world_tick_usage", "world.tick_usage is not implemented");
SemanticFailure("world.contents placeholder is rejected", "test_world_contents", "world.contents is not implemented");
SemanticFailure("world.realtime placeholder is rejected", "test_world_realtime", "world.realtime is not implemented");

Semantics("optimized literal lists preserve order and duplicates", "test_literal_lists",
    ["numbers=3:3,1,3", "strings=3:third,first,third", "resources=2:../tests/DmGodot.Runtime.Tests/Fixtures/semantics.dm,../tests/DmGodot.Runtime.Tests/Fixtures/semantics.dme"],
    ["numbers=3:3,1,3", "strings=3:third,first,third", "resources=2:../tests/DmGodot.Runtime.Tests/Fixtures/semantics.dm,../tests/DmGodot.Runtime.Tests/Fixtures/semantics.dme"], optimized: true);
Semantics("optimized reference lists preserve shared identity", "test_reference_lists",
    ["references=2:7,7", "shared=9,9"], ["references=2:7,7", "shared=9,9"], optimized: true);

tests.Add(("pinned optimizer emits numeric, string and resource list constructors", () => {
    var json = JsonNode.Parse(File.ReadAllText(optimizedPath))!;
    foreach (var (proc, opcode) in new[] {
        ("literal_numbers", DreamProcOpcode.CreateListNFloats),
        ("literal_strings", DreamProcOpcode.CreateListNStrings),
        ("literal_resources", DreamProcOpcode.CreateListNResources)
    }) {
        var definition = json["Procs"]!.AsArray().Single(p => p!["Name"]!.GetValue<string>() == proc)!;
        var code = Convert.FromBase64String(definition["Bytecode"]!.GetValue<string>());
        Check(code.Length > 0 && code[0] == (byte)opcode, $"Expected {proc} to start with {opcode}; bytecode={Convert.ToHexString(code)}.");
    }
}));

tests.Add(("reference list instruction preserves shared identity", () => {
    // The pinned optimizer leaves argument-reference lists as individual pushes.
    // Exercise its supported wire instruction explicitly in the compiled fixture.
    var json = JsonNode.Parse(File.ReadAllText(optimizedPath))!;
    var definition = json["Procs"]!.AsArray().Single(p => p!["Name"]!.GetValue<string>() == "literal_refs")!;
    byte[] code = [(byte)DreamProcOpcode.CreateListNRefs, 2, 0, 0, 0,
        8, 0, 8, 1, (byte)DreamProcOpcode.Return];
    definition["Bytecode"] = Convert.ToBase64String(code);
    var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
    runtime.Boot();
    runtime.InvokeGlobal("test_reference_lists");
    Check(runtime.Logs.Select(x => x.Text).SequenceEqual(new[] {
        "references=2:7,7", "shared=9,9"
    }), "Reference list construction copied or reordered shared values.");
    Check(runtime.PendingThreads == 0, "Continuation leaked.");
}));

Semantics("datum init inheritance, New args and instance identity", "test_datum_initialization",
    ["init=1,2,3,4", "args=5,9", "lists=7,1", "distinct=1"],
    ["init=1,2,3,4", "args=5,9", "lists=7,1", "distinct=1"]);
Semantics("sleeping New suspends construction and caller", "test_sleeping_constructor",
    ["caller-start", "new-start"], ["caller-start", "new-start", "new-end", "caller-result=7"]);
Semantics("waitfor zero New returns object at suspension", "test_detached_constructor",
    ["detached-start", "detached-result=1"], ["detached-start", "detached-result=1", "detached-end", "detached-later=2"]);
Semantics("nested construction retains continuation across sleep", "test_nested_constructor",
    ["new-start"], ["new-start", "new-end", "nested-result=11"]);
Semantics("dynamic type reference construction preserves arguments", "test_dynamic_datum",
    ["dynamic=6"], ["dynamic=6"]);
Semantics("plain datum construction returns object", "test_plain_datum", ["plain=1"], ["plain=1"]);
SemanticFailure("native atom allocation remains explicit", "test_native_creation_error", "native/atom type");
SemanticFailure("construction errors retain DM source", "test_native_creation_error", "semantics.dm:");
SemanticFailure("recursive constructors have bounded frames", "test_constructor_depth", "call depth limit");

SemanticFailure("native datum allocation remains explicit", "test_native_datum_error", "native/atom type");

Semantics("datum parent_type reflects inheritance", "test_datum_parent_type", ["parent=1"], ["parent=1"]);
SemanticFailure("datum vars view is explicit", "test_datum_vars_error", "datum.vars is not implemented");
SemanticFailure("datum parent_type cannot be changed", "test_datum_parent_write_error", "Mutation of datum.parent_type");

Semantics("child without own initializer inherits initialization once", "test_inherited_initializer",
    ["inherited=1,3"], ["inherited=1,3"]);
Semantics("detached outer New retains sleeping nested construction", "test_detached_nested_constructor",
    ["new-start", "outer-returned=1"], ["new-start", "outer-returned=1", "new-end", "outer-done", "outer-later=12"]);

Semantics("instance calls dispatch by receiver and preserve argument order", "test_instance_dispatch",
    ["override=145", "relay=23", "receivers=45,23", "identity=1,1", "usr=1"],
    ["override=145", "relay=23", "receivers=45,23", "identity=1,1", "usr=1"]);
Semantics("sleeping method retains receiver and caller continuation", "test_sleeping_method",
    ["method-start=0"], ["method-start=0", "method-end=6", "method-result=6", "method-caller=6"]);
Semantics("detached method retains receiver after returning to caller", "test_detached_method",
    ["method-detached-start", "method-caller=0"],
    ["method-detached-start", "method-caller=0", "method-detached-end=9", "method-later=9"]);
SemanticFailure("null method receiver is explicit", "test_null_method", "null or non-object receiver");
SemanticFailure("missing instance method is explicit", "test_missing_method", "no procedure");
SemanticFailure("native instance method remains explicit", "test_native_method", "Native proc");
SemanticFailure("method failures retain source location", "test_null_method", "semantics.dm:");
SemanticFailure("recursive instance methods are bounded", "test_method_depth", "call depth limit");

SemanticFailure("non-object method receiver is explicit", "test_nonobject_method", "null or non-object receiver");
SemanticFailure("named method arguments remain explicit", "test_named_method_error", "argument mode");

Semantics("empty user datum methods return null through instance, self and super calls", "test_empty_methods",
    ["empty=1,1,1"], ["empty=1,1,1"]);
SemanticFailure("inherited native stub is not treated as empty user method", "test_inherited_native_method", "Native proc");


tests.Add(("map retains turf, shared area and mapped object identity", () => {
    var runtime = new DmRuntime(CompiledProject.Load(path));
    Check(runtime.MapCells.Count == 25, "Expected retained map cell for each turf.");
    Check(runtime.MapCells.Select(c => c.Turf).Distinct().Count() == 25, "Turfs must be distinct objects.");
    Check(runtime.MapCells.Select(c => c.Area).Distinct().Count() == 1, "Identical area prototypes must share an area.");
    var cell = runtime.MapCells.Single(c => c.X == 3 && c.Y == 3);
    var entity = cell.Entities.Single();
    Check(entity.TypePath == "/mob/player", "Mapped entity identity type mismatch.");
    runtime.Boot(); runtime.AdvanceBy(2);
    var start = runtime.Logs.Count;
    runtime.InvokeGlobal("test_mapped_instance", new(entity), new(cell.Turf), new(cell.Area));
    runtime.InvokeGlobal("test_mapped_instance", new(entity), new(cell.Turf), new(cell.Area));
    Check(runtime.Logs.Skip(start).Select(l => l.Text).SequenceEqual(new[] {
        "links=1,1,1", "coordinates=3,3,1", "visits=1",
        "links=1,1,1", "coordinates=3,3,1", "visits=2"
    }), "Mapped DM reads or persistent method state mismatch.");
    Check(ReferenceEquals(entity, runtime.MapCells.Single(c => c.X == 3 && c.Y == 3).Entities.Single()), "Mapped identity changed.");
}));
tests.Add(("repeated mapped entities are distinct instances", () => {
    var json = JsonNode.Parse(File.ReadAllText(path))!;
    var objects = json["Maps"]![0]!["CellDefinitions"]!["c"]!["Objects"]!.AsArray();
    objects.Add(objects[0]!.DeepClone());
    var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
    var cell = runtime.MapCells.Single(c => c.X == 3 && c.Y == 3);
    Check(cell.Entities.Count == 2 && !ReferenceEquals(cell.Entities[0], cell.Entities[1]), "Mapped entities were coalesced.");
    runtime.Boot(); runtime.AdvanceBy(2);
    runtime.InvokeGlobal("test_mapped_instance", new(cell.Entities[0]), new(cell.Turf), new(cell.Area));
    Check(cell.Entities[0].Variables["map_visits"].Number == 1 && cell.Entities[1].Variables["map_visits"].Number == 0, "Instance state leaked.");
}));
tests.Add(("default area is retained and area coordinates follow lowest turf", () => {
    var json = JsonNode.Parse(File.ReadAllText(path))!;
    foreach (var cell in json["Maps"]![0]!["CellDefinitions"]!.AsObject())
        cell.Value!["Area"] = null;
    var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
    var region = runtime.MapCells[0].Area;
    Check(region.TypePath == "/area" && runtime.MapCells.All(c => ReferenceEquals(c.Area, region)), "world.area fallback was not shared.");
    runtime.Boot(); runtime.AdvanceBy(2);
    runtime.InvokeGlobal("test_map_coordinates", new DmValue(region));
    Check(runtime.Logs[^1].Text == "coordinates=1,1,1", "Area coordinates must come from lowest turf.");
}));
tests.Add(("different area types retain distinct identities and coordinates", () => {
    var json = JsonNode.Parse(File.ReadAllText(path))!;
    var areaId = json["Types"]!.AsArray().Select((type, id) => (type, id)).Single(p => p.type!["Path"]!.GetValue<string>() == "/area").id;
    json["Maps"]![0]!["CellDefinitions"]!["a"]!["Area"]!["Type"] = areaId;
    var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
    Check(runtime.MapCells.Select(c => c.Area).Distinct().Count() == 2, "Different areas coalesced.");
    var station = runtime.MapCells.First(c => c.Area.TypePath == "/area/station").Area;
    runtime.Boot(); runtime.AdvanceBy(2); runtime.InvokeGlobal("test_map_coordinates", new DmValue(station));
    Check(runtime.Logs[^1].Text == "coordinates=2,2,1", "Area coordinate order mismatch.");
}));
void MapFailure(string name, Action<JsonNode> mutate, string error) {
    tests.Add((name, () => {
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        mutate(json);
        Throws(() => new DmRuntime(CompiledProject.Parse(json.ToJsonString())), error);
    }));
}
int TypeId(JsonNode json, string typePath) => json["Types"]!.AsArray().Select((type, id) => (type, id)).Single(p => p.type!["Path"]!.GetValue<string>() == typePath).id;
MapFailure("non-turf cell type rejected", j => j["Maps"]![0]!["CellDefinitions"]!["a"]!["Turf"]!["Type"] = TypeId(j, "/mob/player"), "Map turf must");
MapFailure("non-area cell type rejected", j => j["Maps"]![0]!["CellDefinitions"]!["a"]!["Area"]!["Type"] = TypeId(j, "/turf/floor"), "Map area must");
MapFailure("non-movable mapped entity rejected", j => j["Maps"]![0]!["CellDefinitions"]!["c"]!["Objects"]![0]!["Type"] = TypeId(j, "/area/station"), "Map entity must");
MapFailure("managed turf overrides are rejected", j => j["Maps"]![0]!["CellDefinitions"]!["a"]!["Turf"]!["VarOverrides"] = new JsonObject { ["loc"] = null }, "Map turf override");
MapFailure("malformed area initializer linkage is rejected", j => {
    foreach (var cell in j["Maps"]![0]!["CellDefinitions"]!.AsObject()) cell.Value!["Area"] = null;
    j["Types"]![TypeId(j, "/area")]!["InitProc"] = 1;
}, "Area initializer");
void MapFieldFailure(string proc, string error) {
    tests.Add((error, () => {
        var runtime = new DmRuntime(CompiledProject.Load(path));
        runtime.Boot(); runtime.AdvanceBy(2);
        var entity = runtime.MapCells.Single(c => c.X == 3 && c.Y == 3).Entities.Single();
        Throws(() => runtime.InvokeGlobal(proc, new DmValue(entity)), error);
    }));
}
MapFieldFailure("test_map_contents", "Map atom.contents is not implemented");
MapFieldFailure("test_map_overlays", "Map atom.overlays is not implemented");
MapFieldFailure("test_map_loc_write", "Mutation of map atom.loc");
MapFieldFailure("test_map_coordinate_write", "Mutation of map atom.x");
MapFieldFailure("test_map_density_write", "Mutation of map atom.density");
MapFieldFailure("test_map_color_write", "Mutation of map atom.color");

MapFieldFailure("test_map_color_read", "Map atom.color is not implemented");
MapFieldFailure("test_map_bounds_read", "Map atom.bound_width is not implemented");
MapFieldFailure("test_map_client_read", "Map atom.client is not implemented");
MapFieldFailure("test_map_sight_write", "Mutation of map atom.sight");

MapFieldFailure("test_map_output", "Map atom stringification is not implemented");

MapFailure("empty area override prototypes are rejected", j => j["Maps"]![0]!["CellDefinitions"]!["a"]!["Area"]!["VarOverrides"] = new JsonObject(), "Map area variable overrides");

tests.Add(("multi-level area identity survives while coordinates fail explicitly", () => {
    var json = JsonNode.Parse(File.ReadAllText(path))!;
    var map = json["Maps"]![0]!;
    map["MaxZ"] = 2;
    var secondLevel = map["Blocks"]![0]!.DeepClone();
    secondLevel["Z"] = 2;
    map["Blocks"]!.AsArray().Add(secondLevel);
    var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
    Check(runtime.MapCells.Count == 50, "Second map level missing.");
    Check(runtime.MapCells.Select(c => c.Area).Distinct().Count() == 1, "Area identity must remain shared across levels.");
    var cell = runtime.MapCells.Single(c => c.X == 3 && c.Y == 3 && c.Z == 2);
    runtime.Boot(); runtime.AdvanceBy(2);
    var start = runtime.Logs.Count;
    runtime.InvokeGlobal("test_mapped_instance", new(cell.Entities.Single()), new(cell.Turf), new(cell.Area));
    Check(runtime.Logs.Skip(start).Select(l => l.Text).SequenceEqual(new[] {
        "links=1,1,1", "coordinates=3,3,2", "visits=1"
    }), "Multilevel location links must remain readable.");
    Throws(() => runtime.InvokeGlobal("test_map_coordinates", new DmValue(cell.Area)), "Coordinates for multi-level map areas");
}));


tests.Add(("DM coordinate lookup retains turf identity and method state", () => {
    var runtime = new DmRuntime(CompiledProject.Load(path));
    runtime.Boot(); runtime.AdvanceBy(2);
    var start = runtime.Logs.Count;
    runtime.InvokeGlobal("test_locate_identity");
    Check(runtime.Logs.Skip(start).Select(l => l.Text).SequenceEqual(new[] {
        "same=1", "coordinates=2,3,1", "visits=1,2"
    }), "Located turf identity, coordinates or instance method state mismatch.");
    var expected = runtime.MapCells.Single(c => c.X == 2 && c.Y == 3 && c.Z == 1).Turf;
    Check(expected.Variables["lookup_visits"].Number == 2, "Located object was recreated instead of retained.");
    var mob = runtime.MapCells.Single(c => c.X == 3 && c.Y == 3 && c.Z == 1).Entities.Single();
    runtime.InvokeGlobal("test_locate_mapped_loc", new DmValue(mob));
    Check(runtime.Logs[^1].Text == "located-loc=1", "Locate result differs from mapped movable loc.");
}));
tests.Add(("coordinate lookup truncates fractions and rejects out-of-bounds coordinates", () => {
    var runtime = new DmRuntime(CompiledProject.Load(path));
    runtime.Boot(); runtime.AdvanceBy(2);
    void Locate(DmValue x, DmValue y, DmValue z, DmObject? expected) {
        runtime.InvokeGlobal("test_locate_coordinates", x, y, z);
        Check(ReferenceEquals(runtime.GetGlobal("located_turf").Value, expected), "Coordinate lookup result mismatch.");
    }
    var origin = runtime.MapCells.Single(c => c.X == 1 && c.Y == 1).Turf;
    var corner = runtime.MapCells.Single(c => c.X == 5 && c.Y == 5).Turf;
    var asymmetric = runtime.MapCells.Single(c => c.X == 2 && c.Y == 3).Turf;
    Locate(1, 1, 1, origin);
    Locate(5, 5, 1, corner);
    Locate(2.9f, 3.9f, 1.9f, asymmetric);
    Locate(5.9f, 5.9f, 1.9f, corner);
    foreach (var coordinates in new (float X, float Y, float Z)[] {
        (0, 1, 1), (1, 0, 1), (1, 1, 0), (-1, 1, 1), (1, -1, 1), (1, 1, -1),
        (6, 1, 1), (1, 6, 1), (1, 1, 2), (0.9f, 1, 1), (1, -0.9f, 1), (1, 1, 0.9f),
        (int.MinValue, 1, 1), (2147483520f, 1, 1)
    }) Locate(coordinates.X, coordinates.Y, coordinates.Z, null);
    Locate("1", 1, 1, null);
    Locate(1, DmValue.Null, 1, null);
    Locate(1, 1, new DmValue(origin), null);
    Locate(new DmValue(new DmTypeReference(origin.TypeId, origin.TypePath)), 1, 1, null);
}));
tests.Add(("coordinate lookup distinguishes z levels and returns null without a map", () => {
    var json = JsonNode.Parse(File.ReadAllText(path))!;
    var map = json["Maps"]![0]!;
    map["MaxZ"] = 2;
    var secondLevel = map["Blocks"]![0]!.DeepClone();
    secondLevel["Z"] = 2;
    map["Blocks"]!.AsArray().Add(secondLevel);
    var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
    runtime.Boot(); runtime.AdvanceBy(2);
    runtime.InvokeGlobal("test_locate_coordinates", 2, 3, 2);
    var expected = runtime.MapCells.Single(c => c.X == 2 && c.Y == 3 && c.Z == 2).Turf;
    Check(ReferenceEquals(runtime.GetGlobal("located_turf").Value, expected), "Z coordinate was ignored.");
    Check(!ReferenceEquals(expected, runtime.MapCells.Single(c => c.X == 2 && c.Y == 3 && c.Z == 1).Turf), "Levels share a turf.");
    runtime.InvokeGlobal("test_locate_coordinates", 2, 3, 3);
    Check(runtime.GetGlobal("located_turf").IsNull, "Above-world z must return null.");
    json["Maps"] = new JsonArray();
    var empty = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
    empty.Boot(); empty.AdvanceBy(2);
    empty.InvokeGlobal("test_locate_coordinates", 1, 1, 1);
    Check(empty.GetGlobal("located_turf").IsNull, "Empty map must return null.");
}));

tests.Add(("unsupported coordinate casts produce source diagnostics", () => {
    foreach (var coordinates in new (float X, float Y, float Z)[] {
        (float.MaxValue, 1, 1), (1, float.MinValue, 1), (1, 1, float.PositiveInfinity),
        (float.NaN, 1, 1), (1, float.NegativeInfinity, 1), (2147483648f, 1, 1)
    }) {
        var runtime = new DmRuntime(CompiledProject.Load(path));
        runtime.Boot(); runtime.AdvanceBy(2);
        try {
            runtime.InvokeGlobal("test_locate_coordinates", coordinates.X, coordinates.Y, coordinates.Z);
            throw new Exception("Expected unsupported coordinate cast.");
        } catch (CompatibilityException ex) {
            Check(ex.Message.Contains("finite signed 32-bit integer range"), "Missing coordinate range diagnostic.");
            Check(ex.Message.Contains("world.dm:"), "Missing DM source location.");
        }
    }
}));

var mapNewPath = args.Length > 3 ? args[3] : "build/map-new.json";
tests.Add(("static map New roots preserve phase order, inherited callbacks and suspension", () => {
    var runtime = new DmRuntime(CompiledProject.Load(mapNewPath));
    runtime.Boot();
    var roots = new[] { "area-a", "area-b", "area-unused", "turf-2,2", "turf-1,2", "turf-2,1", "turf-1,1",
        "obj-1,1", "obj-2,1", "obj-1,2", "obj-2,2", "world" };
    var prefixes = roots.Select(r => r.StartsWith("area-") ? r + ":1:1" : r.StartsWith("obj-") ? r + ":1" : r);
    Check(runtime.Logs.Select(l => l.Text).SequenceEqual(new[] { "global" }.Concat(prefixes).Concat(roots.Select(r => "spawn-" + r))),
        "Map callback prefixes/order or zero-delay scheduling changed: " + string.Join("|", runtime.Logs.Select(l => l.Text)));
    var unused = (DmObject)runtime.GetGlobal("unused_area").Value!;
    Check(!runtime.MapCells.Any(c => ReferenceEquals(c.Area, unused)), "Default area was not unused.");
    Check(new[] { "unused_x", "unused_y", "unused_z" }.All(n => runtime.GetGlobal(n).Number == 0), "Unused area coordinates must be zero.");
    var objects = runtime.MapCells.SelectMany(c => new[] { c.Area, c.Turf }.Concat(c.Entities)).Append(unused).Distinct().ToArray();
    Check(objects.All(o => o.Variables["new_count"].Number == 1), "New must run once per identity.");
    Check(runtime.MapCells.SelectMany(c => c.Entities).All(o => o.Variables["forwarding_count"].Number == 2), "Forwarding New prefixes did not run.");
    Check(runtime.PendingThreads == roots.Length, "Sleeping constructors must remain independent roots.");
    runtime.AdvanceBy(1);
    Check(runtime.Logs.TakeLast(roots.Length).Select(l => l.Text).SequenceEqual(roots.Select(r => "wake-" + r)), "Sleeping New wake order changed.");
    Check(runtime.PendingThreads == 0, "Map constructor continuations leaked.");
    Check(runtime.MapCells.SelectMany(c => c.Entities).All(o => o.Variables["forwarding_count"].Number == 4), "Forwarding New continuations did not resume.");
}));
tests.Add(("world executable initializer remains rejected", () => {
    var json = JsonNode.Parse(File.ReadAllText(mapNewPath))!;
    json["Types"]![TypeId(json, "/world")]!["InitProc"] = 1;
    Throws(() => new DmRuntime(CompiledProject.Parse(json.ToJsonString())), "Type initializers");
}));

tests.Add(("default area shares explicit identity and is skipped without levels", () => {
    var json = JsonNode.Parse(File.ReadAllText(mapNewPath))!;
    foreach (var definition in json["Maps"]![0]!["CellDefinitions"]!.AsObject())
        definition.Value!["Area"]!["Type"] = TypeId(json, "/area/region/unused");
    var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
    runtime.Boot();
    var area = runtime.GetGlobal("unused_area").Value;
    Check(runtime.MapCells.All(c => ReferenceEquals(c.Area, area)), "Explicit default area must share its retained identity.");
    Check(runtime.Logs.Count(l => l.Text == "area-unused:1:1") == 1, "Default area callback duplicated.");
    json["Maps"] = new JsonArray();
    var empty = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
    empty.Boot();
    Check(empty.GetGlobal("unused_area").IsNull, "Zero levels must not allocate a default area.");
    Check(empty.Logs.Select(l => l.Text).SequenceEqual(new[] { "global", "world", "spawn-world" }), "Empty map lifecycle changed.");
}));

tests.Add(("map New separates spatial turf order from block and cell object order", () => {
    var json = JsonNode.Parse(File.ReadAllText(mapNewPath))!;
    var map = json["Maps"]![0]!;
    foreach (var definition in map["CellDefinitions"]!.AsObject()) {
        var objects = definition.Value!["Objects"]!.AsArray();
        objects.Add(objects[0]!.DeepClone());
    }
    var first = map["Blocks"]![0]!.DeepClone();
    first["Z"] = 2;
    var second = map["Blocks"]![0]!.DeepClone();
    map["Blocks"] = new JsonArray(first, second); // construction order intentionally opposite z order
    map["MaxZ"] = 2;
    var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
    runtime.Boot();
    var ordered = runtime.MapCells.OrderByDescending(c => c.Z).ThenBy(c => c.Y).ThenBy(c => c.X).SelectMany(c => c.Entities).ToArray();
    Check(ordered.Select(o => o.Variables["new_order"].Number).SequenceEqual(Enumerable.Range(1, 16).Select(i => (float)i)),
        "Movables must retain block order, bottom-up rows and cell object order.");
    var turfs = runtime.MapCells.OrderBy(c => c.Z).ThenByDescending(c => c.Y).ThenByDescending(c => c.X).Select(c => c.Turf);
    Check(turfs.Select(o => o.Variables["new_order"].Number).SequenceEqual(Enumerable.Range(1, 8).Select(i => (float)i)),
        "Turf callbacks must use reverse XY per ascending z.");
    runtime.AdvanceBy(1);
    Check(ordered.All(o => o.Variables["forwarding_count"].Number == 4), "Multi-block constructor continuations did not complete.");
}));

var areaInitPath = args.Length > 4 ? args[4] : "build/area-init.json";
var areaInitOptimizedPath = args.Length > 5 ? args[5] : "build/area-init-optimized.json";
tests.Add(("area list initialization agrees across compiler modes with isolated inherited defaults", () => {
    string[]? reference = null;
    foreach (var artifact in new[] { areaInitPath, areaInitOptimizedPath }) {
        var runtime = new DmRuntime(CompiledProject.Load(artifact));
        var areas = runtime.MapCells.Select(c => c.Area).Distinct().ToArray();
        Check(areas.Length == 5 && ReferenceEquals(runtime.MapCells[0].Area, runtime.MapCells[1].Area), "Shared area prototype was allocated twice.");
        Check(areas.All(a => a.Variables["new_count"].Number == 0), "New ran during area initialization.");
        Check(areas.Select(a => a.Variables["empty"].Value).Distinct().Count() == 5, "Empty lists shared across area identities.");
        var firstList = (DmList)areas[0].Variables["items"].Value!;
        Check(firstList.Values[1].Value is DmList, "Nested list default missing.");
        var otherList = (DmList)areas[4].Variables["items"].Value!;
        Check(!ReferenceEquals(firstList, otherList) && !ReferenceEquals(firstList.Values[1].Value, otherList.Values[1].Value), "Inherited nested lists shared across distinct area types.");
        runtime.Boot();
        runtime.InvokeGlobal("check_area_lists");
        Check(otherList.Values[0].Number == 1, "Inherited list mutation leaked into another instance.");
        var logs = runtime.Logs.Select(l => l.Text).ToArray();
        Check(logs.SequenceEqual(new[] { "initial=1,3,1,7", "isolated=9,3", "new=1,1,1,1" }), "Area initialization result changed.");
        if (reference is not null) Check(logs.SequenceEqual(reference), "Optimized/unoptimized area initialization differs.");
        reference = logs;
    }
}));
foreach (var unsafeType in new[] { "/area/unsafe_helper", "/area/unsafe_sleep", "/area/unsafe_native", "/area/unsafe_read", "/area/unsafe_new", "/area/local/unsafe_child" })
    tests.Add(($"area initializer rejects unsupported effects: {unsafeType}", () => {
        foreach (var artifact in new[] { areaInitPath, areaInitOptimizedPath }) {
            var json = JsonNode.Parse(File.ReadAllText(artifact))!;
            foreach (var definition in json["Maps"]![0]!["CellDefinitions"]!.AsObject())
                definition.Value!["Area"]!["Type"] = TypeId(json, unsafeType);
            try {
                _ = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
                throw new Exception("Unsupported area initializer was accepted.");
            } catch (CompatibilityException ex) {
                Check(ex.Message.Contains("Area initializer") && ex.Message.Contains("area-init.dm:"), "Missing source-located area initializer diagnostic: " + ex.Message);
            }
        }
    }));

var turfNamePath = args.Length > 6 ? args[6] : "build/turf-name.json";
tests.Add(("turf overrides preserve raw definitions and normalize native names before New", () => {
    var project = CompiledProject.Load(turfNamePath);
    var runtime = new DmRuntime(project);
    runtime.Boot();
    Check(runtime.Logs.Select(l => l.Text).SequenceEqual(new[] {
        "8::3", "7::3", "6::3", "5:type-name:3", "4::3", "3::3",
        "2:mapped <b>name</b>:7", "1:mapped <b>name</b>:7"
    }), "Turf New saw incorrect normalized name or override value.");
    var cells = runtime.MapCells;
    Check(cells[2].Turf.Variables["name"].IsNull && cells[3].Turf.Variables["name"].Number == 42,
        "Native normalization destroyed raw null/numeric override values.");
    Check(cells[6].Turf.Variables["name"].Value is DmTypeReference && cells[7].Turf.Variables["name"].Value is DmResource,
        "Raw type/resource override values were dropped.");
    Check(!ReferenceEquals(cells[0].Turf, cells[1].Turf), "Repeated map prototype shared a turf.");
    runtime.InvokeGlobal("test_turf_override_isolation");
    Check(runtime.Logs.Last().Text == "markers=99,7", "Per-cell user override state leaked.");
    var second = new DmRuntime(project);
    second.Boot();
    Check(second.Logs.TakeLast(2).All(l => l.Text.EndsWith(":7")), "A runtime mutated shared project definition defaults.");
    Check(second.MapCells[4].Turf.Variables["name"].ToString() == "type-name", "Inherited type default was overwritten.");
}));
foreach (var (proc, error) in new[] {
    ("test_turf_name_write", "Mutation of map atom.name"),
    ("test_turf_name_output", "Map atom stringification")
}) tests.Add(($"{proc} remains unsupported", () => {
    var runtime = new DmRuntime(CompiledProject.Load(turfNamePath)); runtime.Boot();
    Throws(() => runtime.InvokeGlobal(proc), error);
}));
foreach (var field in new[] { "unknown_field", "tag", "type", "parent_type", "vars", "loc", "alpha" })
    tests.Add(($"turf override rejects {field}", () => {
        var json = JsonNode.Parse(File.ReadAllText(turfNamePath))!;
        json["Maps"]![0]!["CellDefinitions"]!["a"]!["Turf"]!["VarOverrides"] = new JsonObject { [field] = "bad" };
        Throws(() => new DmRuntime(CompiledProject.Parse(json.ToJsonString())), "Map turf override");
    }));
foreach (var kind in new[] { 2, 3 })
    tests.Add(($"turf name rejects unsupported compiler tag {kind}", () => {
        var json = JsonNode.Parse(File.ReadAllText(turfNamePath))!;
        json["Maps"]![0]!["CellDefinitions"]!["a"]!["Turf"]!["VarOverrides"] = new JsonObject {
            ["name"] = kind == 3 ? new JsonObject { ["type"] = 3, ["values"] = new JsonArray() } : new JsonObject { ["type"] = kind, ["value"] = 0 }
        };
        Throws(() => new DmRuntime(CompiledProject.Parse(json.ToJsonString())), "Compiler value kind");
    }));

var optimizedTurfNamePath = args.Length > 13 ? args[13] : "build/turf-name-optimized.json";
foreach (var artifact in new[] { turfNamePath, optimizedTurfNamePath }) {
    JsonNode MappedTurf(string type = "/turf/initialized_child/replaced", int repeatedCells = 2) {
        // Reuse the compiled DMM's two distinct override sets on the chosen initializer types.
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var map = json["Maps"]![0]!;
        var definitions = map["CellDefinitions"]!;
        definitions["a"]!["Turf"]!["Type"] = TypeId(json, type);
        definitions["b"]!["Turf"]!["Type"] = TypeId(json, "/turf/initialized_child");
        var keys = new JsonArray();
        for (var i = 0; i < repeatedCells; i++) keys.Add("a");
        keys.Add("b");
        var block = map["Blocks"]![0]!;
        map["MaxX"] = keys.Count;
        block["Width"] = keys.Count;
        block["Cells"] = keys;
        return json;
    }

    tests.Add(($"mapped turf inherited list defaults and raw overrides precede New: {artifact}", () => {
        var project = CompiledProject.Parse(MappedTurf().ToJsonString());
        var runtime = new DmRuntime(project);
        Check(runtime.Logs.Count == 0 && runtime.PendingThreads == 0, "Turf initialization ran a gameplay callback.");
        runtime.Boot();
        var expected = new[] { "init=3:3:2:3", "init=2:7:2:4", "init=1:7:2:4" };
        Check(runtime.Logs.Select(l => l.Text).SequenceEqual(expected), "Turf New observed incorrect field values or order.");
        var a = runtime.MapCells[0].Turf;
        var b = runtime.MapCells[1].Turf;
        DmList List(DmObject turf, string field) => (DmList)turf.Variables[field].Value!;
        var state = List(a, "state");
        var inner = (DmList)state.Get(2).Value!;
        var materials = List(a, "materials");
        var key = materials.Values.Single();
        Check(key.Value is DmTypeReference { Path: "/turf/base" } && materials.Get(key).Number == 50,
            "Type-keyed list lost its ordered key or value.");
        state.Set(1, 77);
        inner.Set(1, 88);
        List(a, "choice").Set(1, 66);
        materials.Set(key, 99);
        Check(runtime.GetGlobal("materials").Number == 13, "An instance field shadowing a global changed the global.");
        void CheckFresh(DmObject turf) {
            var fresh = List(turf, "state");
            Check(fresh.Get(1).Number == 1 && ((DmList)fresh.Get(2).Value!).Get(1).Number == 2 &&
                List(turf, "choice").Get(1).Number == 4 && List(turf, "materials").Get(key).Number == 50,
                "Mutable list state crossed a turf or runtime boundary.");
        }
        CheckFresh(b);
        var second = new DmRuntime(project);
        CheckFresh(second.MapCells[0].Turf);
        second.Boot();
        Check(second.Logs.Select(l => l.Text).SequenceEqual(expected), "A previous runtime changed subsequent initialization.");
    }));

    tests.Add(($"matrix values and atom transforms copy both boundaries: {artifact}", () => {
        var project = CompiledProject.Load(artifact);
        var runtime = new DmRuntime(project);
        runtime.Boot();
        var left = new DmValue(runtime.MapCells[0].Turf);
        var right = new DmValue(runtime.MapCells[1].Turf);
        DmValue Result(string proc, params DmValue[] args) {
            runtime.InvokeGlobal(proc, args);
            return runtime.GetGlobal("matrix_result");
        }
        void Coefficients(DmValue matrix, params float[] expected) {
            var result = (DmList)Result("matrix_report", matrix).Value!;
            Check(result.Values.Select(v => v.Number).SequenceEqual(expected), "Unexpected matrix coefficients.");
        }
        var identity = Result("matrix_identity");
        Coefficients(identity, 1, 0, 0, 0, 1, 0);
        var input = Result("matrix_six", 2, -3, 5, -7, 11, -13);
        Coefficients(input, 2, -3, 5, -7, 11, -13);
        runtime.InvokeGlobal("matrix_change_label", input, "edited");
        runtime.InvokeGlobal("matrix_store", left, input);
        runtime.InvokeGlobal("matrix_change_c", input, 29);
        Coefficients(input, 2, -3, 29, -7, 11, -13);
        var read = Result("matrix_read", left);
        var otherRead = Result("matrix_read", left);
        Check(read != otherRead && read != input, "Transform reads returned an existing matrix identity.");
        var matrix = (DmObject)read.Value!;
        Check(matrix.TypePath == "/matrix" && matrix.Variables["parent_type"].Value is DmTypeReference { Path: "/datum" } &&
            matrix.Variables["matrix_label"].ToString() == "default" &&
            ((DmObject)input.Value!).Variables["matrix_label"].ToString() == "edited",
            "A transform getter lost matrix type metadata or copied custom per-datum state from its input.");
        runtime.InvokeGlobal("matrix_change_c", read, 37);
        Coefficients(otherRead, 2, -3, 5, -7, 11, -13);
        Coefficients(Result("matrix_read", left), 2, -3, 5, -7, 11, -13);
        Coefficients(Result("matrix_read", right), 1, 0, 0, 0, 1, 0);
        runtime.InvokeGlobal("matrix_store", right, read);
        Coefficients(Result("matrix_read", right), 2, -3, 37, -7, 11, -13);
        Coefficients(Result("matrix_read", left), 2, -3, 5, -7, 11, -13);
        Check(runtime.GetGlobal("matrix_new_count").Number == 0, "A native matrix or transform copy ran game-defined /matrix/New.");
        Throws(() => runtime.InvokeGlobal("matrix_store", left, DmValue.Null), "Only native matrix assignment");
        Throws(() => runtime.InvokeGlobal("matrix_change_c", read, "text"), "Matrix coefficients require finite numbers");
        Coefficients(read, 2, -3, 37, -7, 11, -13);
        Coefficients(Result("matrix_read", left), 2, -3, 5, -7, 11, -13);
        var previous = runtime.GetGlobal("matrix_result");
        var logCount = runtime.Logs.Count;
        Throws(() => runtime.InvokeGlobal("matrix_output", input), "Matrix stringification is not implemented");
        Check(runtime.Logs.Count == logCount, "A failed matrix output added a log entry.");
        Throws(() => runtime.InvokeGlobal("matrix_one", input), "matrix requires zero or six");
        foreach (var value in new[] { DmValue.Null, new DmValue("3"), new DmValue(float.NaN), new DmValue(float.PositiveInfinity) })
            Throws(() => runtime.InvokeGlobal("matrix_six", 1, 2, value, 4, 5, 6), "Matrix coefficients require finite numbers");
        Throws(() => runtime.InvokeGlobal("matrix_new_explicit"), "Construction of native/atom type /matrix");
        Check(runtime.GetGlobal("matrix_result") == previous && runtime.GetGlobal("matrix_new_count").Number == 0,
            "An unsupported construction published a result or ran the game constructor.");
    }));
    tests.Add(($"mapped turf New sees the inherited identity or six-number transform: {artifact}", () => {
        var json = MappedTurf("/turf/initialized_child/translated_matrix");
        var definitions = json["Maps"]![0]!["CellDefinitions"]!;
        definitions["b"]!["Turf"]!["Type"] = TypeId(json, "/turf/initialized_child/identity_matrix");
        var project = CompiledProject.Parse(json.ToJsonString());
        var runtime = new DmRuntime(project);
        Check(runtime.MapCells.All(cell => cell.Turf.Variables["transform_at_new"].IsNull), "Map New ran during construction.");
        runtime.Boot();
        foreach (var cell in runtime.MapCells) {
            var seen = (DmList)cell.Turf.Variables["transform_at_new"].Value!;
            float offset = cell.X <= 2 ? -4 : 0;
            Check(seen.Values.Select(v => v.Number).SequenceEqual(new[] { 1f, 0, offset, 0, 1, offset }),
                "Mapped New did not observe the selected inherited transform.");
        }
        Check(runtime.GetGlobal("matrix_new_count").Number == 0, "Mapped initialization called /matrix/New.");
        definitions["a"]!["Turf"]!["VarOverrides"]!["transform"] = 7;
        Throws(() => new DmStartupSession(CompiledProject.Parse(json.ToJsonString())), "'transform' overlaps");
        var plain = JsonNode.Parse(File.ReadAllText(artifact))!;
        plain["Maps"]![0]!["CellDefinitions"]!["a"]!["Turf"]!["VarOverrides"]!["transform"] = 7;
        Throws(() => new DmStartupSession(CompiledProject.Parse(plain.ToJsonString())), "Map turf override 'transform'");
    }));
    tests.Add(($"mapped matrix initialization requires the native atom transform slot: {artifact}", () => {
        foreach (var detached in new[] { true, false }) {
            var json = MappedTurf("/turf/initialized_child/identity_matrix");
            var turf = json["Types"]![TypeId(json, "/turf")]!;
            if (detached) {
                turf["Parent"] = TypeId(json, "/datum");
                turf["Variables"]!["transform"] = null;
            } else {
                var leaf = json["Types"]![TypeId(json, "/turf/initialized_child/identity_matrix")]!;
                leaf["Variables"]!["transform"] = 7;
            }
            Throws(() => new DmStartupSession(CompiledProject.Parse(json.ToJsonString())), "requires a declared null transform on an atom");
        }
    }));
    tests.Add(($"native matrix construction checks defaults and reserves work before publication: {artifact}", () => {
        var json = MappedTurf("/turf/initialized_child/identity_matrix");
        var matrix = json["Types"]![TypeId(json, "/matrix")]!;
        matrix["Variables"]!["a"] = 11;
        matrix["Variables"]!["f"] = 16;
        json["Types"]![TypeId(json, "/datum")]!["Variables"]!["inherited_number"] = 19;
        var project = CompiledProject.Parse(json.ToJsonString());
        var normal = new DmRuntime(project);
        normal.Boot();
        normal.InvokeGlobal("matrix_identity");
        var unit = (DmObject)normal.GetGlobal("matrix_result").Value!;
        Check(unit.Variables["a"].Number == 1 && unit.Variables["f"].Number == 0 &&
            unit.Variables["inherited_number"].Number == 19, "Native identity or inherited custom fields changed.");

        var fields = matrix["Variables"]!;
        var expensiveName = new string('m', DmRuntime.DefaultInstructionBudget);
        fields[expensiveName] = 0;
        Throws(() => new DmStartupSession(CompiledProject.Parse(json.ToJsonString())), "Matrix work budget exhausted");
        json["Maps"] = new JsonArray();
        var limited = new DmRuntime(CompiledProject.Parse(json.ToJsonString())) { InstructionBudget = 64 };
        limited.Boot();
        Throws(() => limited.InvokeGlobal("matrix_identity"), "Matrix work budget exhausted");
        Check(limited.GetGlobal("matrix_result").Number == 17, "A matrix allocation fault published a partial value.");

        fields.AsObject().Remove(expensiveName);
        // Move the compiler's actual list initializer from the fixture subtype to /matrix itself.
        var subtype = json["Types"]![TypeId(json, "/matrix/with_list")]!;
        var initializer = subtype["InitProc"]!.GetValue<int>();
        subtype.AsObject().Remove("InitProc");
        matrix["InitProc"] = initializer;
        fields["entries"] = null;
        json["Procs"]![initializer]!["OwningTypeId"] = TypeId(json, "/matrix");
        var unsupported = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
        unsupported.Boot();
        Throws(() => unsupported.InvokeGlobal("matrix_identity"), "Executable /matrix type initialization");
    }));
    tests.Add(($"executable global matrix body stays ordinary and fails mapped preflight: {artifact}", () => {
        var json = MappedTurf("/turf/initialized_child/identity_matrix");
        var proc = json["Procs"]!.AsArray().Single(p => p!["Name"]!.GetValue<string>() == "matrix")!;
        proc["SourceInfo"] = new JsonArray(new JsonObject { ["Offset"] = 0, ["Line"] = 1 });
        Throws(() => new DmStartupSession(CompiledProject.Parse(json.ToJsonString())), "call 'matrix' is not implemented");
        var empty = json.DeepClone();
        empty["Maps"] = new JsonArray();
        var sourced = new DmRuntime(CompiledProject.Parse(empty.ToJsonString()));
        sourced.Boot();
        Throws(() => sourced.InvokeGlobal("matrix_identity"), "Native proc 'matrix' is not implemented");
        Check(sourced.GetGlobal("matrix_result").Number == 17, "An empty source-backed stub produced a native matrix.");
        var code = new List<byte> { (byte)DreamProcOpcode.ReturnFloat };
        code.AddRange(BitConverter.GetBytes(37f));
        proc["Bytecode"] = Convert.ToBase64String(code.ToArray());
        Throws(() => new DmStartupSession(CompiledProject.Parse(json.ToJsonString())), "call 'matrix' is not implemented");
        json["Maps"] = new JsonArray();
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
        runtime.Boot();
        runtime.InvokeGlobal("matrix_identity");
        Check(runtime.GetGlobal("matrix_result").Number == 37, "Executable global matrix body was replaced by native construction.");
    }));

    tests.Add(($"mapped turf rejects unsupported effects before startup publication: {artifact}", () => {
        foreach (var (type, reason) in new[] {
            ("unsafe_helper", "call 'effectful_turf_helper'"), ("unsafe_sleep", "call 'sleep'"),
            ("unsafe_global", "own user field"), ("unsafe_native", "field 'contents'"),
            ("dimensional", "CreateMultidimensionalList"), ("multiple_keys", "one type-literal associative key"),
            ("text_key", artifact == optimizedTurfNamePath ? "opcode PushStringFloat" : "one type-literal associative key"),
            ("bad_matrix", artifact == optimizedTurfNamePath ? "opcode PushStringFloat" : "six finite numeric literals"),
            ("matrix_to_user_field", "matrix result directly to transform"), ("list_transform", "field 'transform'")
        }) {
            var json = MappedTurf("/turf/initialized_child/" + type);
            var project = CompiledProject.Parse(json.ToJsonString());
            var error = StartupError<CompatibilityException>(() => new DmStartupSession(project));
            Check(error.Message.Contains("Turf initializer") && error.Message.Contains(reason) &&
                error.Message.Contains("/turf/initialized_child/" + type + "/<init>, byte "),
                $"Unexpected initializer rejection for {type}: {error.Message}");
        }
    }));
    tests.Add(($"mapped turf preserves role-specific field guards on parsed ancestry: {artifact}", () => {
        const string ordinary = "/turf/initialized_child/ordinary_key";
        var valid = new DmRuntime(CompiledProject.Parse(MappedTurf(ordinary).ToJsonString()));
        Check(((DmList)valid.MapCells[0].Turf.Variables["key"].Value!).Get(1).Number == 5,
            "Ordinary user-defined turf key was treated as a native mob field.");
        foreach (var field in new[] { "key", "locs" }) {
            var plain = JsonNode.Parse(File.ReadAllText(artifact))!;
            plain["Types"]![TypeId(plain, "/turf")]!["Parent"] = TypeId(plain, "/mob");
            plain["Maps"]![0]!["CellDefinitions"]!["a"]!["Turf"]!["VarOverrides"]![field] = null;
            Throws(() => new DmStartupSession(CompiledProject.Parse(plain.ToJsonString())), $"Map turf override '{field}' is not implemented");
        }
        var conflict = MappedTurf(ordinary);
        conflict["Types"]![TypeId(conflict, "/turf")]!["Parent"] = TypeId(conflict, "/mob");
        Throws(() => new DmStartupSession(CompiledProject.Parse(conflict.ToJsonString())), "Turf initializer has incompatible builtin ancestor /mob.");
    }));
    tests.Add(($"mapped turf rejects DMM fields written by any ancestor or child initializer: {artifact}", () => {
        foreach (var field in new[] { "state", "choice" }) {
            var json = MappedTurf();
            json["Maps"]![0]!["CellDefinitions"]!["a"]!["Turf"]!["VarOverrides"]![field] = 31;
            var error = StartupError<CompatibilityException>(() => new DmStartupSession(CompiledProject.Parse(json.ToJsonString())));
            Check(error.Message.Contains(field) && error.Message.Contains("overlap", StringComparison.OrdinalIgnoreCase),
                "Expected an explicit DMM field conflict: " + error.Message);
        }
    }));
    tests.Add(($"mapped turf requires one leading argument-free super call: {artifact}", () => {
        foreach (var duplicate in new[] { false, true }) {
            var json = MappedTurf();
            var type = json["Types"]![TypeId(json, "/turf/initialized_child/replaced")]!;
            var proc = json["Procs"]![type["InitProc"]!.GetValue<int>()]!;
            var code = Convert.FromBase64String(proc["Bytecode"]!.GetValue<string>());
            byte[] super = [(byte)DreamProcOpcode.Call, 6, 0, 0, 0, 0, 0];
            Check(code.AsSpan().StartsWith(super), "Fixture no longer has the expected compiler-emitted super.");
            proc["Bytecode"] = Convert.ToBase64String(duplicate ? [.. super, .. code] : code[super.Length..]);
            var error = StartupError<CompatibilityException>(() => new DmStartupSession(CompiledProject.Parse(json.ToJsonString())));
            Check(error.Message.Contains("Turf initializer") && error.Message.Contains("super", StringComparison.OrdinalIgnoreCase),
                "Malformed super chain was accepted or misdiagnosed: " + error.Message);
        }
    }));
    tests.Add(($"mapped turf initialization charges construction work across repeated cells: {artifact}", () => {
        // One cell with a wide inherited field table is valid. Repeated private copies share the constructor's fuel.
        JsonNode Wide(int cells) {
            var json = MappedTurf(repeatedCells: cells);
            var fields = json["Types"]![TypeId(json, "/turf/initialized_base")]!["Variables"]!;
            for (var i = 0; i < 1000; i++) fields["field_" + i] = i;
            return json;
        }
        var small = new DmRuntime(CompiledProject.Parse(Wide(1).ToJsonString()));
        Check(small.MapCells[0].Turf.Variables["field_999"].Number == 999, "Wide field table did not initialize.");
        var error = StartupError<CompatibilityException>(() => new DmStartupSession(CompiledProject.Parse(Wide(128).ToJsonString())));
        Check(error.Message.Contains("construction work budget exhausted"), "Construction did not stop at its work budget: " + error.Message);
    }));
    tests.Add(($"mapped turf meters inherited names and raw text per cell: {artifact}", () => {
        JsonNode WithText(string text, int cells, bool fieldName) {
            var json = MappedTurf(repeatedCells: cells);
            if (fieldName)
                json["Types"]![TypeId(json, "/turf/initialized_base")]!["Variables"]![text] = 1;
            else
                json["Maps"]![0]!["CellDefinitions"]!["a"]!["Turf"]!["VarOverrides"]!["name"] = text;
            return json;
        }
        var longText = new string('a', 3000);
        foreach (var fieldName in new[] { true, false }) {
            foreach (var control in new[] { WithText(longText, 1, fieldName), WithText("a", 40, fieldName) })
                _ = new DmRuntime(CompiledProject.Parse(control.ToJsonString()));
            var error = StartupError<CompatibilityException>(() => new DmStartupSession(
                CompiledProject.Parse(WithText(longText, 40, fieldName).ToJsonString())));
            Check(error.Message.Contains("construction work budget exhausted"), "Unexpected text-work fault: " + error.Message);
        }
    }));
    tests.Add(($"mapped turf list literals admit 256 elements and reject 257: {artifact}", () => {
        var packed = artifact == optimizedTurfNamePath;
        foreach (var count in new[] { 256, 257 }) {
            var json = MappedTurf();
            var type = json["Types"]![TypeId(json, "/turf/initialized_child/replaced")]!;
            var proc = json["Procs"]![type["InitProc"]!.GetValue<int>()]!;
            var template = Convert.FromBase64String(proc["Bytecode"]!.GetValue<string>());
            Check(template[0] == (byte)DreamProcOpcode.Call && template[^7] == (byte)DreamProcOpcode.Assign &&
                template[^1] == (byte)DreamProcOpcode.Pop, "Compiler fixture changed its super or assignment encoding.");
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            writer.Write(template, 0, 7); // leading super call
            if (packed) {
                writer.Write((byte)DreamProcOpcode.CreateListNFloats);
                writer.Write(count);
            }
            for (var i = 0; i < count; i++) {
                if (!packed) writer.Write((byte)DreamProcOpcode.PushFloat);
                writer.Write((float)i);
            }
            if (!packed) {
                writer.Write((byte)DreamProcOpcode.CreateList);
                writer.Write(count);
            }
            writer.Write(template, template.Length - 7, 7); // assign choice and pop
            proc["Bytecode"] = Convert.ToBase64String(bytes.ToArray());
            proc["MaxStackSize"] = count + 1;
            var project = CompiledProject.Parse(json.ToJsonString());
            if (count == 256) {
                var runtime = new DmRuntime(project);
                var list = (DmList)runtime.MapCells[0].Turf.Variables["choice"].Value!;
                Check(list.Values.Count == count && list.Get(count).Number == count - 1, "Boundary list lost an entry.");
            } else {
                Throws(() => new DmStartupSession(project), "literal count is invalid or exceeds 256");
            }
        }
    }));
}

tests.Add(("static turf layer preserves finite values and normalizes nonnumbers before New", () => {
    var runtime = new DmRuntime(CompiledProject.Load(turfNamePath)); runtime.Boot();
    Check(runtime.MapCells.Select(c => c.Turf.Variables["layer_seen"].Number)
        .SequenceEqual(new float[] { 4.75f, 4.75f, 0, -1, 2.5f, 0, 0, 0 }), "Layer default/override normalization changed.");
    Check(runtime.MapCells[5].Turf.Variables["layer"].Value is string &&
          runtime.MapCells[6].Turf.Variables["layer"].Value is DmTypeReference &&
          runtime.MapCells[7].Turf.Variables["layer"].Value is DmResource, "Raw layer overrides were destroyed.");
    Check(runtime.MapCells[2].Turf.Variables["layer"].IsNull, "Raw null layer was destroyed.");
    foreach (var value in new[] { float.MinValue, float.MaxValue, float.Epsilon, -0.25f, 0f, -1f, 123.75f }) {
        var json = JsonNode.Parse(File.ReadAllText(turfNamePath))!;
        json["Maps"]![0]!["CellDefinitions"]!["a"]!["Turf"]!["VarOverrides"]!["layer"] = value;
        var candidate = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); candidate.Boot();
        Check(candidate.MapCells[0].Turf.Variables["layer_seen"].Number == value, "Finite layer was clamped, rounded or remapped.");
        Check(candidate.MapCells[4].Turf.Variables["layer_seen"].Number == 2.5f, "Per-cell override mutated inherited layer defaults.");
    }
}));
tests.Add(("static turf layer preserves tagged infinities and final override precedence", () => {
    foreach (var kind in new[] { 4, 5 }) {
        var json = JsonNode.Parse(File.ReadAllText(turfNamePath))!;
        json["Maps"]![0]!["CellDefinitions"]!["a"]!["Turf"]!["VarOverrides"]!["layer"] = new JsonObject { ["type"] = kind };
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        var expected = kind == 4 ? float.PositiveInfinity : float.NegativeInfinity;
        Check(runtime.MapCells[0].Turf.Variables["layer_seen"].Number == expected, "Tagged infinity layer was changed.");
    }
    var inherited = JsonNode.Parse(File.ReadAllText(turfNamePath))!;
    inherited["Types"]![TypeId(inherited, "/turf/base")]!["Variables"]!["layer"] = new JsonObject { ["type"] = 4 };
    var original = new DmRuntime(CompiledProject.Parse(inherited.ToJsonString())); original.Boot();
    Check(float.IsPositiveInfinity(original.MapCells[4].Turf.Variables["layer_seen"].Number), "Inherited infinity layer was changed.");
    inherited["Maps"]![0]!["CellDefinitions"]!["d"]!["Turf"]!["VarOverrides"] = new JsonObject { ["layer"] = 3.5f };
    var overridden = new DmRuntime(CompiledProject.Parse(inherited.ToJsonString())); overridden.Boot();
    Check(overridden.MapCells[4].Turf.Variables["layer_seen"].Number == 3.5f,
        "Map overrides must replace inherited values before New observes native layer.");
}));
foreach (var (proc, error) in new[] {
    ("test_turf_layer_write", "Mutation of map atom.layer"),
    ("test_area_layer_read", "Map atom.layer")
}) tests.Add(($"{proc} remains unsupported", () => {
    var runtime = new DmRuntime(CompiledProject.Load(turfNamePath)); runtime.Boot();
    Throws(() => runtime.InvokeGlobal(proc), error);
}));
tests.Add(("movable layer reads remain unsupported", () => {
    var json = JsonNode.Parse(File.ReadAllText(turfNamePath))!;
    json["Maps"]![0]!["CellDefinitions"]!["a"]!["Objects"] = new JsonArray(new JsonObject { ["Type"] = TypeId(json, "/mob") });
    var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
    var mob = runtime.MapCells[0].Entities.Single();
    Throws(() => runtime.InvokeGlobal("test_movable_layer_read", new DmValue(mob)), "Map atom.layer");
}));

tests.Add(("cached defaults keep public dictionaries independent across mutation and future allocations", () => {
    foreach (var artifact in new[] { semanticsPath, optimizedPath }) {
        var project = CompiledProject.Load(artifact);
        var runtime = new DmRuntime(project); runtime.Boot();
        DmObject Allocate() {
            runtime.InvokeGlobal("test_cache_allocate");
            return (DmObject)runtime.GetGlobal("cache_last").Value!;
        }
        var first = Allocate();
        var keys = first.Variables.Keys.ToArray();
        var firstList = (DmList)first.Variables["items"].Value!;
        var second = Allocate();
        var secondList = (DmList)second.Variables["items"].Value!;
        Check(!ReferenceEquals(first.Variables, second.Variables), "Instances share their public dictionary.");
        Check(!ReferenceEquals(firstList, secondList) && !ReferenceEquals(firstList.Values[1].Value, secondList.Values[1].Value),
            "Initializer-created nested lists were cached.");
        firstList.Values[0] = 99;
        first.Variables["scalar"] = 99;
        first.Variables.Remove("text_value");
        first.Variables["new_host_field"] = 42;
        first.Variables.Clear();
        Check(second.Variables["scalar"].Number == 7 && second.Variables["text_value"].ToString() == "parent" &&
              secondList.Values[0].Number == 1, "Mutating one instance changed another.");
        var third = Allocate();
        Check(third.Variables.Keys.SequenceEqual(keys), "Cache changed dictionary keys/order after host mutation.");
        Check(third.Variables["scalar"].Number == 7 && third.Variables["text_value"].ToString() == "parent", "Future allocation inherited mutated state.");
        Check(((DmTypeReference)third.Variables["type"].Value!).Path == "/datum/cache_parent/child" &&
              ((DmTypeReference)third.Variables["parent_type"].Value!).Path == "/datum/cache_parent", "Cached metadata changed.");
        Check(third.Variables["resource_value"].Value is DmResource && third.Variables["type_value"].Value is DmTypeReference,
            "Immutable resource/type defaults changed.");
        var separate = new DmRuntime(project); separate.Boot(); separate.InvokeGlobal("test_cache_allocate");
        var fourth = (DmObject)separate.GetGlobal("cache_last").Value!;
        Check(fourth.Variables["scalar"].Number == 7 && ((DmList)fourth.Variables["items"].Value!).Values[0].Number == 1,
            "A runtime mutated shared project defaults.");
    }
}));
tests.Add(("cached initializeLater defaults cannot bypass later executable initializer guards", () => {
    var runtime = new DmRuntime(CompiledProject.Load(areaInitPath));
    var typeId = runtime.MapCells[0].Area.TypeId; // constructor populated this cache via initializeLater=true
    var create = typeof(DmRuntime).GetMethod("CreateInstance", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
    try {
        create.Invoke(runtime, new object[] { typeId, false });
        throw new Exception("Warm defaults bypassed the initializer guard.");
    } catch (System.Reflection.TargetInvocationException ex) {
        Check(ex.InnerException is CompatibilityException && ex.InnerException.Message.Contains("Type initializers are not implemented: /area/local"),
            "Unexpected warm-cache initializer diagnostic.");
    }
}));
tests.Add(("cold default conversion preserves ancestor error order and rejected values", () => {
    var json = JsonNode.Parse(File.ReadAllText(path))!;
    // World still uses the ordinary guarded default constructor. Its root ancestor must be converted first.
    var root = json["Types"]![TypeId(json, "/")]!;
    var world = json["Types"]![TypeId(json, "/world")]!;
    root["Variables"] = new JsonObject { ["unsupported_default"] = new JsonObject { ["type"] = 2, ["value"] = 0 } };
    world["Variables"]!["unsupported_default"] = 0;
    world["InitProc"] = 1;
    Throws(() => new DmRuntime(CompiledProject.Parse(json.ToJsonString())), "Compiler value kind 2");
    root["InitProc"] = 1;
    Throws(() => new DmRuntime(CompiledProject.Parse(json.ToJsonString())), "Type initializers are not implemented: /.");
}));


tests.Add(("public object constructor remains empty with stable ordinal dictionary", () => {
    var instance = new DmObject(0, "/datum");
    var alias = instance.Variables;
    Check(alias.Count == 0 && ReferenceEquals(alias, instance.Variables), "Public constructor acquired metadata or unstable dictionary.");
    alias["same"] = 1; alias["Same"] = 2;
    Check(alias.Count == 2, "Public dictionary comparer changed.");
}));
tests.Add(("deferred defaults preserve metadata collisions and insertion order", () => {
    var json = JsonNode.Parse(File.ReadAllText(semanticsPath))!;
    var datum = TypeId(json, "/datum");
    var child = TypeId(json, "/datum/storage_only");
    json["Types"]![datum]!["Variables"] = null;
    json["Types"]![child]!["Variables"] = new JsonObject {
        ["first"] = 1, ["parent_type"] = 99, ["middle"] = null, ["type"] = 98
    };
    var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
    runtime.Boot();
    DmObject Allocate() {
        runtime.InvokeGlobal("test_storage_allocate");
        return (DmObject)runtime.GetGlobal("storage_last").Value!;
    }
    var type = new DmValue(new DmTypeReference(child, "/datum/storage_only"));
    var parent = new DmValue(new DmTypeReference(datum, "/datum"));
    var instance = Allocate();
    var alias = instance.Variables;
    Check(alias.Keys.SequenceEqual(new[] { "first", "parent_type", "middle", "type" }), "Metadata override moved existing dictionary keys.");
    Check(alias["type"].Equals(type) && alias["parent_type"].Equals(parent) && alias.ContainsKey("middle") && alias["middle"].IsNull,
        "Metadata precedence or present-null field changed.");
    alias.Clear();
    Check(ReferenceEquals(alias, instance.Variables) && instance.Variables.Count == 0, "Clear resurrected defaults or metadata.");
    var sibling = Allocate().Variables;
    Check(sibling["first"].Number == 1 && sibling["type"].Equals(type) && sibling.Count == 4,
        "Exposing and clearing one instance mutated a sibling's defaults.");
}));
foreach (var artifact in new[] { semanticsPath, optimizedPath })
    tests.Add(($"dictionary exposure and internal writes preserve authoritative host aliases: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        DmObject Allocate() {
            runtime.InvokeGlobal("test_storage_allocate");
            return (DmObject)runtime.GetGlobal("storage_last").Value!;
        }
        var first = Allocate();
        var second = Allocate();
        runtime.InvokeGlobal("test_storage_read", new DmValue(first));
        Check(runtime.GetGlobal("storage_seen").Number == 7, "Unwritten default read changed.");
        runtime.InvokeGlobal("test_storage_write", new DmValue(first), 11);
        var alias = first.Variables;
        Check(alias["scalar"].Number == 11 && alias["nullable"].IsNull && alias.ContainsKey("nullable"), "First internal write lost defaults.");
        runtime.InvokeGlobal("test_storage_read", new DmValue(second));
        Check(runtime.GetGlobal("storage_seen").Number == 7, "First write affected another instance.");
        runtime.InvokeGlobal("test_storage_write", new DmValue(first), 12);
        Check(ReferenceEquals(alias, first.Variables) && alias["scalar"].Number == 12, "Internal write replaced an exposed dictionary.");
        alias["scalar"] = 23;
        runtime.InvokeGlobal("test_storage_read", new DmValue(first));
        Check(runtime.GetGlobal("storage_seen").Number == 23, "Host update was not visible to DM.");
        alias.Remove("scalar");
        Throws(() => runtime.InvokeGlobal("test_storage_read", new DmValue(first)), "Unknown field");
        Throws(() => runtime.InvokeGlobal("test_storage_write", new DmValue(first), 24), "Cannot assign field");
        alias.Remove("type");
        Throws(() => runtime.InvokeGlobal("test_storage_read_type", new DmValue(first)), "Unknown field");
        alias.Clear();
        alias["scalar"] = DmValue.Null;
        alias["extra"] = 31;
        runtime.InvokeGlobal("test_storage_read", new DmValue(first));
        Check(runtime.GetGlobal("storage_seen").IsNull, "Present-null field fell back to defaults.");
        runtime.InvokeGlobal("test_storage_read_extra", new DmValue(first));
        Check(runtime.GetGlobal("storage_seen").Number == 31 && alias.Count == 2 && ReferenceEquals(alias, first.Variables),
            "Host Clear/Add lost authority or resurrected metadata.");
        runtime.InvokeGlobal("test_storage_write", new DmValue(first), 32);
        Check(alias["scalar"].Number == 32 && !alias.ContainsKey("type"), "Write regenerated cleared metadata.");
        var third = Allocate();
        runtime.InvokeGlobal("test_storage_read", new DmValue(third));
        Check(runtime.GetGlobal("storage_seen").Number == 7 && second.Variables["scalar"].Number == 7,
            "Host mutation leaked to another or future object.");
    }));


foreach (var artifact in new[] { semanticsPath, optimizedPath }) {
    tests.Add(($"typesof follows actual parent preorder, concatenates duplicates and returns fresh lists: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var definitions = json["Types"]!.AsArray();
        var root = TypeId(json, "/datum/type_family");
        // Force an interleaved serialized-ID graph, independent of compiler ordering.
        var childIds = new[] { "/datum/type_family/zeta", "/datum/type_family/alpha",
            "/datum/type_family/zeta/deep", "/datum/type_elsewhere" }.Select(name => TypeId(json, name)).Order().ToArray();
        foreach (var id in childIds) definitions[id]!["Parent"] = root;
        definitions[childIds[^1]]!["Parent"] = childIds[0];
        int[] Preorder(int id) => new[] { id }.Concat(Enumerable.Range(0, definitions.Count)
            .Where(child => definitions[child]!["Parent"]?.GetValue<int>() == id)
            .SelectMany(Preorder)).ToArray();
        var expected = Preorder(root);
        var elsewhere = TypeId(json, "/datum/type_elsewhere");
        Check(expected.Contains(elsewhere) && !expected.SequenceEqual(expected.Order()), "Fixture must distinguish parent DFS from path prefixes and flat IDs.");
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        var type = new DmValue(new DmTypeReference(root, "/datum/type_family"));
        DmList Result() => (DmList)runtime.GetGlobal("types_result").Value!;
        int[] Ids() => Result().Values.Select(value => ((DmTypeReference)value.Value!).Id).ToArray();
        runtime.InvokeGlobal("test_typesof", type);
        Check(Ids().SequenceEqual(expected), "Root-inclusive actual-parent DFS order changed.");
        var first = Result();
        runtime.InvokeGlobal("test_typesof", "/datum/type_family");
        Check(Ids().SequenceEqual(expected) && !ReferenceEquals(first, Result()), "String lookup or fresh list identity changed.");
        first.Values.Clear();
        Check(Ids().SequenceEqual(expected), "Mutating an earlier result changed a new result.");
        var instance = new DmObject(root, "/datum/type_family");
        instance.Variables["type"] = new DmValue(new DmTypeReference(elsewhere, "/datum/type_elsewhere"));
        runtime.InvokeGlobal("test_typesof", new DmValue(instance));
        Check(Ids().SequenceEqual(expected), "Object type identity was replaced by public field metadata.");
        runtime.InvokeGlobal("test_typesof_multiple", type, new DmValue(new DmTypeReference(elsewhere, "/datum/type_elsewhere")));
        Check(Ids().SequenceEqual(expected.Concat(Preorder(elsewhere)).Concat(expected)), "Argument order or duplicate retention changed.");
        runtime.InvokeGlobal("test_typesof_empty");
        var empty = Result();
        Check(empty.Values.Count == 0, "No-argument typesof should be empty.");
        runtime.InvokeGlobal("test_typesof_ignored", new DmValue(new DmList()));
        Check(Result().Values.Count == 0 && !ReferenceEquals(empty, Result()), "Primitive/list arguments must be ignored without sharing empty results.");
        runtime.InvokeGlobal("test_typesof", new DmValue(new DmTypeReference(0, definitions[0]!["Path"]!.GetValue<string>())));
        Check(Ids().SequenceEqual(Preorder(0)), "Root type identity must remain supported independently of root string lookup.");
    }));
    tests.Add(($"typesof preserves preorder and result isolation on a shared multi-batch project: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var definitions = json["Types"]!.AsArray();
        var start = definitions.Count;
        // The two subtrees span three 256-ID batches. Parents may follow children in the artifact.
        const int first = 517, second = 310, group = 550, sibling = 599;
        var parents = new int?[600];
        parents[first] = group; parents[sibling] = group;
        parents[3] = first; parents[301] = 3; parents[518] = first; parents[0] = 518;
        parents[6] = second; parents[530] = second; parents[112] = 530;
        string PathFor(int offset) => $"/batch_type_{offset}";
        for (var i = 0; i < parents.Length; i++) {
            var definition = new JsonObject { ["Path"] = PathFor(i) };
            if (parents[i] is int parent) definition["Parent"] = start + parent;
            definitions.Add(definition);
        }
        int[] firstTree = [first, 3, 301, 518, 0];
        int[] secondTree = [second, 6, 530, 112];
        DmValue TypeAt(int offset) => new DmValue(new DmTypeReference(start + offset, PathFor(offset)));
        DmList Result(DmRuntime r) => (DmList)r.GetGlobal("types_result").Value!;
        void Expect(DmRuntime r, params int[] offsets) {
            var expected = offsets.Select(i => new DmTypeReference(start + i, PathFor(i)));
            Check(Result(r).Values.Select(value => (DmTypeReference)value.Value!).SequenceEqual(expected),
                "typesof returned incorrect IDs, paths, order or multiplicity.");
        }
        var project = CompiledProject.Parse(json.ToJsonString());
        var limited = new DmRuntime(project) { InstructionBudget = project.TypeCount - 1 };
        limited.Boot();
        limited.InvokeGlobal("test_typesof_empty");
        var seed = Result(limited);
        void ExpectLimited() {
            Throws(() => limited.InvokeGlobal("test_typesof", TypeAt(first)), "Instruction budget exhausted during typesof");
            Check(ReferenceEquals(seed, Result(limited)) && seed.Values.Count == 0, "Failed query replaced or mutated its prior result.");
        }
        ExpectLimited(); // Cold admission.
        var left = new DmRuntime(project); left.Boot();
        var right = new DmRuntime(project); right.Boot();
        // Each runtime has its own DM execution thread. Only project metadata is shared.
        Parallel.Invoke(new ParallelOptions { MaxDegreeOfParallelism = 2 },
            () => left.InvokeGlobal("test_typesof_multiple", TypeAt(first), TypeAt(second)),
            () => right.InvokeGlobal("test_typesof", TypeAt(first)));
        Expect(left, [.. firstTree, .. secondTree, .. firstTree]);
        Expect(right, firstTree);
        var previous = Result(right);
        previous.Values.Clear();
        Expect(left, [.. firstTree, .. secondTree, .. firstTree]);
        right.InvokeGlobal("test_typesof", TypeAt(first));
        Check(!ReferenceEquals(previous, Result(right)), "A warm call reused the prior result list.");
        Expect(right, firstTree);
        ExpectLimited(); // Same runtime and fuel after the shared project has been indexed.

        // A different project has the same serialized IDs and paths but a different actual parent.
        definitions[start + 301]!["Parent"] = start + second;
        var independent = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); independent.Boot();
        independent.InvokeGlobal("test_typesof_multiple", TypeAt(first), TypeAt(second));
        Expect(independent, first, 3, 518, 0, second, 6, 301, 530, 112, first, 3, 518, 0);
        right.InvokeGlobal("test_typesof", TypeAt(first));
        Expect(right, firstTree);
    }));
    foreach (var value in new[] { "/", "", "/datum/type_family/", "/DATUM/type_family", "/missing_type" })
        tests.Add(($"typesof rejects unknown exact string {value}: {artifact}", () => {
            var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
            Throws(() => runtime.InvokeGlobal("test_typesof", value), "typesof unknown type path");
        }));
    foreach (var value in new[] { "/datum/type_family/proc", "/datum/type_family/verb" })
        tests.Add(($"typesof rejects unsupported proc/verb enumeration {value}: {artifact}", () => {
            var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
            Throws(() => runtime.InvokeGlobal("test_typesof", value), "typesof proc/verb");
        }));
    tests.Add(($"typesof bounds shared-prefix text comparisons before publishing: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var definitions = json["Types"]!.AsArray();
        var parent = TypeId(json, "/datum");
        var prefix = "/datum/" + new string('a', 256);
        for (var index = 0; index < 32; index++)
            definitions.Add(new JsonObject { ["Path"] = prefix + index.ToString("D2"), ["Parent"] = parent });
        const string unicodePath = "/datum/café_😀";
        definitions.Add(new JsonObject { ["Path"] = unicodePath, ["Parent"] = parent });
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())) { InstructionBudget = 1000 };
        runtime.Boot();
        runtime.InvokeGlobal("test_typesof_empty"); var previous = runtime.GetGlobal("types_result");
        Throws(() => runtime.InvokeGlobal("test_typesof", prefix + "zz"), "Instruction budget exhausted during typesof");
        Check(runtime.GetGlobal("types_result") == previous, "Failed comparison published a result.");
        // A normal-budget lookup still resolves these exact paths, without a new path-length cap.
        var ordinary = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); ordinary.Boot();
        ordinary.InvokeGlobal("test_typesof", prefix + "31");
        var result = (DmList)ordinary.GetGlobal("types_result").Value!;
        Check(result.Values.Count == 1 && ((DmTypeReference)result.Values[0].Value!).Path == prefix + "31", "Bounded lookup changed exact matching.");
        ordinary.InvokeGlobal("test_typesof", unicodePath);
        result = (DmList)ordinary.GetGlobal("types_result").Value!;
        Check(result.Values.Count == 1 && ((DmTypeReference)result.Values[0].Value!).Path == unicodePath, "Ordinal Unicode path changed.");
    }));
    tests.Add(($"typesof bounds input processing and does not echo unknown paths: {artifact}", () => {
        var project = CompiledProject.Load(artifact);
        var limited = new DmRuntime(project) { InstructionBudget = 64 }; limited.Boot();
        foreach (var suffix in new[] { "", "/proc", "/verb" })
            Throws(() => limited.InvokeGlobal("test_typesof", "/" + new string('x', 256) + suffix), "Instruction budget exhausted during typesof");
        var runtime = new DmRuntime(project); runtime.Boot();
        var unknown = "/" + new string('q', 512);
        try { runtime.InvokeGlobal("test_typesof", unknown); throw new Exception("Expected unknown path failure."); }
        catch (CompatibilityException error) {
            Check(error.Message.Contains("typesof unknown type path (UTF-16 length 513)", StringComparison.Ordinal), "Missing bounded path diagnostic.");
            Check(!error.Message.Contains(new string('q', 64), StringComparison.Ordinal), "Unknown path was echoed.");
        }
    }));
    tests.Add(($"typesof retains strict-list and malformed identity guards: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        Throws(() => runtime.InvokeGlobal("test_typesof", new DmValue(new DmAssocList())), "strict associative");
        Throws(() => runtime.InvokeGlobal("test_typesof", new DmValue(new DmTypeReference(-1, "/invalid"))), "invalid type identity");
        Throws(() => runtime.InvokeGlobal("test_typesof", new DmValue(new DmObject(int.MaxValue, "/invalid"))), "invalid type identity");
        Throws(() => runtime.InvokeGlobal("test_typesof", new DmValue(new object())), "argument representation");
    }));
    tests.Add(($"typesof does not intercept an executable user procedure body: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var proc = json["Procs"]!.AsArray().Single(p => p!["Name"]!.GetValue<string>() == "typesof");
        proc!["Bytecode"] = Convert.ToBase64String(new byte[] { (byte)DreamProcOpcode.PushFloat, 0, 0, 224, 64, (byte)DreamProcOpcode.Return });
        proc["SourceInfo"] = new JsonArray();
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        runtime.InvokeGlobal("test_typesof", DmValue.Null);
        Check(runtime.GetGlobal("types_result").Number == 7, "Native dispatch replaced executable code.");
    }));
    tests.Add(($"typesof native work is instruction bounded before publishing results: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var root = TypeId(json, "/datum/type_family");
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())) { InstructionBudget = json["Types"]!.AsArray().Count - 1 };
        runtime.Boot();
        Throws(() => runtime.InvokeGlobal("test_typesof", new DmValue(new DmTypeReference(root, "/datum/type_family"))), "Instruction budget exhausted during typesof");
        Check(runtime.GetGlobal("types_result").IsNull, "Failed native work published a partial result.");
    }));
    tests.Add(($"typesof output lists share the public-boundary allocation budget: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var root = TypeId(json, "/datum/type_family");
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())) { InstructionBudget = 10_000_000 };
        runtime.Boot();
        var type = new DmValue(new DmTypeReference(root, "/datum/type_family"));
        Throws(() => runtime.InvokeGlobal("test_typesof_repeat", type, 0, 20_000), "List allocation budget");
        var last = (DmList)runtime.GetGlobal("types_result").Value!;
        Check(last.Values.Count == 5, "Exhaustion partially published a result.");
        runtime.InvokeGlobal("test_typesof", type);
        Check(((DmList)runtime.GetGlobal("types_result").Value!).Values.Count == 5, "New public boundary failed to reset allocation budget.");
    }));
    tests.Add(($"typesof subtraction excludes the root without changing descendant order: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        var type = new DmValue(new DmTypeReference(TypeId(json, "/datum/type_family"), "/datum/type_family"));
        runtime.InvokeGlobal("test_typesof", type);
        var expected = ((DmList)runtime.GetGlobal("types_result").Value!).Values.Skip(1).ToArray();
        runtime.InvokeGlobal("test_typesof_subtract", type);
        Check(((DmList)runtime.GetGlobal("types_result").Value!).Values.SequenceEqual(expected), "subtypesof root removal/order changed.");
    }));
}




foreach (var artifact in new[] { semanticsPath, optimizedPath }) {
    tests.Add(($"istype follows compiled parent types for dynamic, literal and inferred targets: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
        runtime.Boot();
        runtime.InvokeGlobal("test_istype_allocate");
        var candidate = runtime.GetGlobal("istype_result");
        Check(candidate.Value is DmObject { TypePath: "/datum/type_elsewhere" }, "Fixture did not allocate the redirected child.");
        var obj = (DmObject)candidate.Value!;
        obj.Variables["type"] = new DmValue(new DmTypeReference(TypeId(json, "/mob"), "/mob"));
        DmValue Type(string path) => new(new DmTypeReference(TypeId(json, path), path));
        void Query(DmValue value, string type, float expected) {
            runtime.InvokeGlobal("test_istype_dynamic", value, Type(type));
            Check(runtime.GetGlobal("istype_result").Value is float result && result == expected,
                $"Unexpected istype result for {type}, expected {expected}.");
        }
        Query(candidate, "/datum/type_elsewhere", 1);
        Query(candidate, "/datum/type_family/zeta", 1);
        Query(candidate, "/datum/type_family", 1);
        Query(candidate, "/datum", 1);
        Query(candidate, "/datum/type_family/alpha", 0);
        Query(candidate, "/datum/type_family/zeta/deep", 0);
        Query(candidate, "/mob", 0);
        Query(DmValue.Null, "/datum", 0);
        var mob = new DmValue(new DmObject(TypeId(json, "/mob"), "/mob"));
        Query(mob, "/atom/movable", 1);
        Query(mob, "/datum", 1);
        foreach (var proc in new[] { "test_istype_literal", "test_istype_inferred" }) {
            runtime.InvokeGlobal(proc, candidate);
            Check(runtime.GetGlobal("istype_result").Value is 1f, "Redirected child did not match the compiled type target.");
            runtime.InvokeGlobal(proc, mob);
            Check(runtime.GetGlobal("istype_result").Value is 0f, "Unrelated object matched the compiled type target.");
            runtime.InvokeGlobal(proc, DmValue.Null);
            Check(runtime.GetGlobal("istype_result").Value is 0f, "Null matched the compiled datum target.");
        }
    }));
    tests.Add(($"istype rejects unsupported representations and inconsistent type identity before assignment: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
        runtime.Boot();
        runtime.InvokeGlobal("test_istype_allocate");
        var original = runtime.GetGlobal("istype_result");
        var datumId = TypeId(json, "/datum");
        var target = new DmValue(new DmTypeReference(datumId, "/datum"));
        void Reject(DmValue value, DmValue type, string reason) {
            Throws(() => runtime.InvokeGlobal("test_istype_dynamic", value, type), reason);
            Check(ReferenceEquals(runtime.GetGlobal("istype_result").Value, original.Value),
                "A rejected type check overwrote its destination.");
        }
        foreach (var value in new DmValue[] { 0, "", target, new(new DmList()), new(new DmAssocList()) })
            Reject(value, target, "not implemented");
        foreach (var type in new DmValue[] { DmValue.Null, "/datum", original, new(new DmList()),
                 new(new DmTypeReference(0, "/")), new(new DmTypeReference(TypeId(json, "/list"), "/list")) })
            Reject(DmValue.Null, type, "not implemented");
        Reject(new DmValue(new DmObject(TypeId(json, "/list"), "/list")), target, "not implemented");
        Reject(new DmValue(new DmObject(-1, "/datum")), target, "identity");
        Reject(new DmValue(new DmObject(datumId, "/other")), target, "identity");
        Reject(DmValue.Null, new DmValue(new DmTypeReference(int.MaxValue, "/datum")), "identity");
        Reject(original, new DmValue(new DmTypeReference(datumId, "/other")), "identity");
    }));
    tests.Add(($"istype bounds ancestry walks and host path comparisons before assignment: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var types = json["Types"]!.AsArray();
        var parentId = TypeId(json, "/datum");
        for (int i = 0; i < 256; i++) {
            types.Add(new JsonObject { ["Path"] = $"/datum/check_{i}", ["Parent"] = parentId });
            parentId = types.Count - 1;
        }
        var longPath = "/datum/" + new string('x', 1024);
        var longId = types.Count;
        types.Add(new JsonObject { ["Path"] = longPath, ["Parent"] = TypeId(json, "/datum") });
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())) { InstructionBudget = 128 };
        runtime.Boot();
        runtime.InvokeGlobal("test_istype_allocate");
        var original = runtime.GetGlobal("istype_result");
        var datum = new DmValue(new DmTypeReference(TypeId(json, "/datum"), "/datum"));
        var deep = new DmValue(new DmObject(parentId, "/datum/check_255"));
        var longObject = new DmValue(new DmObject(longId, longPath));
        var longTarget = new DmValue(new DmTypeReference(longId, longPath));
        foreach (var (value, target) in new[] { (deep, datum), (longObject, datum), (DmValue.Null, longTarget) }) {
            Throws(() => runtime.InvokeGlobal("test_istype_dynamic", value, target), "budget");
            Check(ReferenceEquals(runtime.GetGlobal("istype_result").Value, original.Value),
                "Exhausted type check replaced its destination.");
        }
        runtime.InvokeGlobal("test_istype_dynamic", original, datum);
        Check(runtime.GetGlobal("istype_result").Value is 1f, "A new call did not reset the type-check work budget.");
    }));
}
tests.Add(("IsTypeDirect validates the immediate target ID even for a null candidate", () => {
    var json = JsonNode.Parse(File.ReadAllText(optimizedPath))!;
    var proc = json["Procs"]!.AsArray().Single(p => p!["Name"]!.GetValue<string>() == "test_istype_literal")!;
    var code = Convert.FromBase64String(proc["Bytecode"]!.GetValue<string>());
    Check(code[3] == (byte)DreamProcOpcode.IsTypeDirect, "Expected the optimized literal target to use IsTypeDirect.");
    Array.Fill(code, (byte)0xff, 4, sizeof(int)); // Invalid inline type ID, leaving the surrounding code intact.
    proc["Bytecode"] = Convert.ToBase64String(code);
    var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
    runtime.Boot();
    Throws(() => runtime.InvokeGlobal("test_istype_literal", DmValue.Null), "identity");
    Check(runtime.GetGlobal("istype_result").IsNull, "An invalid direct type ID published a result.");
}));

tests.Add(("optimized list AppendNoPush keeps the preceding stack value", () => {
    // The pinned optimizer retains Append + Pop for the source fixture.
    var json = JsonNode.Parse(File.ReadAllText(optimizedPath))!;
    var proc = json["Procs"]!.AsArray().Single(p => p!["Name"]!.GetValue<string>() == "test_registry_argument")!;
    var resultId = json["Globals"]!["Names"]!.AsArray().Select(n => n!.GetValue<string>()).ToList().IndexOf("registry_result");
    Check(resultId >= 0, "Missing list append fixture result.");
    byte[] code = [(byte)DreamProcOpcode.PushFloat, 0, 0, 128, 63, // 1, beneath the object to append
        (byte)DreamProcOpcode.PushReferenceValue, 8, 1, (byte)DreamProcOpcode.AppendNoPush, 8, 0,
        (byte)DreamProcOpcode.AssignNoPush, 10, .. BitConverter.GetBytes(resultId)];
    proc["Bytecode"] = Convert.ToBase64String(code);
    var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
    runtime.Boot();
    runtime.InvokeGlobal("test_storage_allocate");
    var member = runtime.GetGlobal("storage_last");
    var registry = new DmList();
    runtime.InvokeGlobal("test_registry_argument", new DmValue(registry), member);
    Check(runtime.GetGlobal("registry_result").Value is 1f && registry.Values.SequenceEqual(new[] { member }),
        "AppendNoPush returned a stack value or failed to append to the original list.");
}));

foreach (var artifact in new[] { semanticsPath, optimizedPath }) {
    DmList Positional(params DmValue[] values) { var list = new DmList(); list.Values.AddRange(values); return list; }
    DmRuntime ResizeRuntime(int budget = DmRuntime.DefaultInstructionBudget) {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)) { InstructionBudget = budget };
        runtime.Boot();
        return runtime;
    }

    tests.Add(($"timer PreInit grows its aliased bucket list to 600 null slots: {artifact}", () => {
        var runtime = ResizeRuntime();
        runtime.InvokeGlobal("test_timer_preinit");
        var aliases = ((DmList)runtime.GetGlobal("list_len_result").Value!).Values;
        var buckets = (DmList)aliases[0].Value!;
        Check(ReferenceEquals(buckets, aliases[1].Value) && buckets.Values.Count == 600 && buckets.Values.All(v => v.IsNull),
            "The timer field and its original alias did not share 600 null buckets.");
        runtime.InvokeGlobal("test_storage_allocate");
        var entry = runtime.GetGlobal("storage_last");
        buckets.Set(1, entry);
        buckets.Set(300, "removed");
        buckets.Set(600, entry);
        runtime.InvokeGlobal("test_list_len_set", aliases[1], 299);
        Check(runtime.GetGlobal("list_len_result").Value is 299f && buckets.Values.Count == 299 && buckets.Get(1) == entry,
            "Shrinking changed the retained entry or assignment expression.");
        runtime.InvokeGlobal("test_list_len_discard", aliases[0], 600);
        Check(ReferenceEquals(runtime.GetGlobal("list_len_result").Value, buckets) && buckets.Values.Count == 600 &&
            buckets.Get(1) == entry && buckets.Values.Skip(1).All(v => v.IsNull), "Regrowth restored removed values.");
        runtime.InvokeGlobal("test_list_len_set", aliases[0], 0);
        Check(buckets.Values.Count == 0 && runtime.GetGlobal("list_len_result").Value is 0f, "Clearing left live buckets.");
        runtime.InvokeGlobal("test_list_len_set", aliases[1], 3);
        Check(buckets.Values.Count == 3 && buckets.Values.All(v => v.IsNull), "Regrowth of a cleared list exposed stale values.");

        foreach (var newLength in new[] { 1, 4 }) {
            var original = Positional(entry, "middle", entry);
            var seen = Positional(DmValue.Null, DmValue.Null, DmValue.Null);
            runtime.InvokeGlobal("test_list_len_snapshot", new DmValue(original), new DmValue(seen), newLength);
            Check(original.Values.Count == newLength && seen.Values.SequenceEqual(new DmValue[] { entry, "middle", entry }) &&
                runtime.GetGlobal("list_len_result").Value is 3f, "Resizing the live list changed a running enumeration.");
        }
    }));

    tests.Add(($"list.len preserves associations on growth and refuses unimplemented partial trims atomically: {artifact}", () => {
        var runtime = ResizeRuntime();
        runtime.InvokeGlobal("test_storage_allocate");
        var member = runtime.GetGlobal("storage_last");
        var target = Positional("keep", member, "keep", member, "trailing");
        target.Associations[member] = "payload";
        target.Associations["keep"] = member;
        var associationAlias = target.Associations;
        var prefix = target.Values.ToArray();
        foreach (var length in new[] { 5, 7 }) {
            runtime.InvokeGlobal("test_list_len_set", new DmValue(target), length);
            Check(runtime.GetGlobal("list_len_result").Number == length && target.Values.Count == length &&
                target.Values.Take(prefix.Length).SequenceEqual(prefix) && target.Values.Skip(prefix.Length).All(v => v.IsNull) &&
                ReferenceEquals(target.Associations, associationAlias) && target.Get(member).Value is "payload" && target.Get("keep") == member,
                "Growth or an equal-length assignment changed list identity, order, or associations.");
        }
        var capacity = target.Values.Capacity;
        // Native removes the association for a duplicate key in the discarded suffix.
        // Until partial associative trims are supported, both occurrences and mappings must survive.
        Throws(() => runtime.InvokeGlobal("test_list_len_set", new DmValue(target), 2), "Partial shrink of a list with associations");
        Check(target.Values.Count == 7 && target.Values.Capacity == capacity && target.Values.Take(prefix.Length).SequenceEqual(prefix) &&
            target.Associations.Count == 2 && target.Get(member).Value is "payload" && target.Get("keep") == member &&
            runtime.GetGlobal("list_len_result").Value is 7f, "A denied partial trim changed an alias or result.");
        runtime.InvokeGlobal("test_list_len_set", new DmValue(target), 0);
        Check(target.Values.Count == 0 && associationAlias.Count == 0 && target.Get(member).IsNull &&
            target.Get("keep").IsNull, "Clearing mixed contents retained an association through an alias.");
        runtime.InvokeGlobal("test_list_len_set", new DmValue(target), 4);
        runtime.InvokeGlobal("test_registry_argument", new DmValue(target), member);
        Check(target.Values.Count == 5 && target.Values.Take(4).All(v => v.IsNull) && target.Values[4] == member &&
            target.Get(member).IsNull, "Reintroducing a cleared key restored its former association.");
    }));

    tests.Add(($"list.len rejects unsupported lengths and receivers before publication: {artifact}", () => {
        var runtime = ResizeRuntime();
        var target = Positional("original");
        foreach (var value in new DmValue[] { -1, 1.5f, 100_001, float.MaxValue, float.NaN, float.PositiveInfinity,
            float.NegativeInfinity, DmValue.Null, "3", new(new DmList()) })
            Throws(() => runtime.InvokeGlobal("test_list_len_set", new DmValue(target), value), "list.len");
        var strict = new DmAssocList();
        strict.Set("key", 9);
        Throws(() => runtime.InvokeGlobal("test_list_len_set", new DmValue(strict), 0), "Mutation of alist.len");
        Throws(() => runtime.InvokeGlobal("test_storage_write", new DmValue(target), 1), "Cannot assign field 'scalar'");
        Check(target.Values.Count == 1 && target.Get(1).Value is "original" && strict.Get("key").Value is 9f &&
            runtime.GetGlobal("list_len_result").Value is "untouched", "Rejected lengths or fields mutated their receivers.");

        // An externally supplied ordinary list can already exceed the supported live length.
        target.Values.AddRange(new DmValue[100_000]);
        Throws(() => runtime.InvokeGlobal("test_list_len_set", new DmValue(target), 0), "Existing list exceeds the supported resize limit");
        Check(target.Values.Count == 100_001 && target.Get(1).Value is "original", "An oversized source was partially cleared.");
    }));

    tests.Add(($"list.len reserves backing, logical slots and shrink work before mutation: {artifact}", () => {
        var limited = ResizeRuntime(256);
        var ample = ResizeRuntime(1_000_000);
        var target = Positional(Enumerable.Repeat(new DmValue("retained"), 160).ToArray());
        target.Associations["retained"] = 42;
        target.Values.Capacity = 160;
        Throws(() => limited.InvokeGlobal("test_list_len_set", new DmValue(target), 161), "Instruction budget exhausted");
        Check(target.Values.Count == 160 && target.Values.Capacity == 160 && target.Get("retained").Value is 42f &&
            limited.GetGlobal("list_len_result").Value is "untouched", "Unfunded backing growth changed the list.");
        target.Values.Capacity = 161;
        limited.InvokeGlobal("test_list_len_set", new DmValue(target), 161);
        Check(target.Values[^1].IsNull && target.Values.Count == 161 && target.Get("retained").Value is 42f,
            "The funded growth lost padding or an association.");
        var populated = Positional(Enumerable.Repeat(new DmValue("kept"), 512).ToArray());
        Throws(() => limited.InvokeGlobal("test_list_len_set", new DmValue(populated), 1), "Instruction budget exhausted");
        Check(populated.Values.Count == 512 && populated.Values.All(v => v.Value is "kept") &&
            limited.GetGlobal("list_len_result").Value is 161f, "Unfunded shrinking removed part of the suffix.");

        foreach (var sparse in new[] { Positional("key"), new DmList() }) {
            // The public list representation can have an orphaned association even at zero positional length.
            var count = sparse.Values.Count;
            var associationAlias = sparse.Associations;
            associationAlias["key"] = "value";
            var dictionarySize = associationAlias.EnsureCapacity(512);
            Throws(() => limited.InvokeGlobal("test_list_len_set", new DmValue(sparse), 0), "budget exhausted during list length shrink");
            Check(sparse.Values.Count == count && sparse.Get("key").Value is "value" &&
                associationAlias.EnsureCapacity(0) == dictionarySize && limited.GetGlobal("list_len_result").Value is 161f,
                "Unfunded clearing partially removed a sparse dictionary or its key.");
            ample.InvokeGlobal("test_list_len_set", new DmValue(sparse), 0);
            Check(sparse.Values.Count == 0 && associationAlias.Count == 0 && sparse.Get("key").IsNull,
                "A funded sparse clear left a live or orphaned association.");
        }

        foreach (var capacity in new[] { 2, 6 }) {
            var list = Positional("key", 3);
            list.Values.Capacity = capacity;
            list.Associations["key"] = 5;
            var previous = ample.GetGlobal("list_len_result");
            // Resizing to six needs six allocated backing slots, or four new logical slots
            // if capacity is already available. Leave exactly one less than that amount.
            var required = capacity == 2 ? 6 : 4;
            var reserved = 100_000 - required;
            Throws(() => ample.InvokeGlobal("test_list_len_reserve", new DmValue(list), 6, reserved), "List allocation budget exhausted");
            Check(list.Values.Count == 2 && list.Values.Capacity == capacity && list.Get("key").Value is 5f &&
                ample.GetGlobal("list_len_result") == previous, "Allocation exhaustion changed the receiver or its capacity.");
            ample.InvokeGlobal("test_list_len_reserve", new DmValue(list), 6, reserved - 1);
            Check(list.Values.Count == 6 && list.Values.Skip(2).All(v => v.IsNull) && list.Get("key").Value is 5f,
                "Exactly funded growth did not preserve the associations.");
        }
        var churn = Positional("prefix");
        var before = ample.GetGlobal("list_len_result");
        Throws(() => ample.InvokeGlobal("test_list_len_churn", new DmValue(churn), 50_001, 1), "List allocation budget exhausted");
        Check(churn.Values.Count == 1 && churn.Get(1).Value is "prefix" && churn.Values.Capacity >= 50_001 &&
            ample.GetGlobal("list_len_result") == before, "Shrink refunded allocation credit or an unfunded regrowth partially ran.");
        var atLimit = new DmList();
        ample.InvokeGlobal("test_list_len_set", new DmValue(atLimit), 100_000);
        Check(atLimit.Values.Count == 100_000 && atLimit.Values.All(v => v.IsNull), "Exactly the supported length failed to grow.");
    }));

    tests.Add(($"list append keeps duplicate datum references, expression identity and associations: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact));
        runtime.Boot();
        var registry = Positional("first");
        runtime.InvokeGlobal("test_registry_constructor", new DmValue(registry));
        var member = runtime.GetGlobal("registry_member");
        Check(member.Value is DmObject { TypePath: "/datum/registry_member" } &&
            ReferenceEquals(runtime.GetGlobal("registry_alias").Value, registry) &&
            registry.Values.SequenceEqual(new DmValue[] { "first", member }),
            "Constructor append did not register src through the existing list alias.");
        registry.Associations[member] = "associated";
        runtime.InvokeGlobal("test_registry_argument", new DmValue(registry), member);
        Check(ReferenceEquals(runtime.GetGlobal("registry_result").Value, registry),
            "A value-producing += returned a different list.");
        runtime.InvokeGlobal("test_registry_local", new DmValue(registry), member);
        Check(ReferenceEquals(runtime.GetGlobal("registry_result").Value, registry) &&
            registry.Values.SequenceEqual(new DmValue[] { "first", member, member, member }) &&
            registry.Associations.Count == 1 && registry.Get(member).Value is "associated",
            "Appending an existing key changed list identity, duplicate order or the associated value.");
    }));
    tests.Add(($"list append rejects unsupported operands and indexed references without mutating the list: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
        runtime.Boot();
        runtime.InvokeGlobal("test_storage_allocate");
        var member = runtime.GetGlobal("storage_last");
        var registry = Positional(member);
        registry.Associations[member] = 7;
        var value = new DmValue(registry);
        foreach (var other in new DmValue[] { DmValue.Null, 1, "key", new(new DmList()), new(new DmAssocList()),
                 new(new DmObject(TypeId(json, "/list"), "/list")), new(new DmObject(-1, "/datum")) })
            Throws(() => runtime.InvokeGlobal("test_registry_argument", value, other), "List append requires a single datum object");
        var inconsistent = new DmValue(new DmObject(TypeId(json, "/datum"), "/datum/other"));
        Throws(() => runtime.InvokeGlobal("test_registry_argument", value, inconsistent), "inconsistent object type identity");
        Throws(() => runtime.InvokeGlobal("test_registry_argument", new DmValue(new DmAssocList()), member),
            "Strict associative list append");
        var indexed = Positional(value);
        Throws(() => runtime.InvokeGlobal("test_registry_indexed", new DmValue(indexed), member), "compound");
        Check(ReferenceEquals(indexed.Values[0].Value, registry) && registry.Values.SequenceEqual(new[] { member }) &&
            registry.Associations.Count == 1 && registry.Get(member).Number == 7 && runtime.GetGlobal("registry_result").IsNull,
            "A rejected append changed list contents, aliases or the destination.");
        runtime.InvokeGlobal("test_registry_argument", "ab", "cd");
        Check(runtime.GetGlobal("registry_result").Value is "abcd", "Text += changed.");
        runtime.InvokeGlobal("test_registry_argument", 4, 7);
        Check(runtime.GetGlobal("registry_result").Number == 11, "Numeric += changed.");
    }));
    tests.Add(($"list append charges a backing-array resize before mutation: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)) { InstructionBudget = 100 };
        runtime.Boot();
        runtime.InvokeGlobal("test_storage_allocate");
        var member = runtime.GetGlobal("storage_last");
        var registry = Positional(Enumerable.Repeat(member, 128).ToArray());
        registry.Values.Capacity = registry.Values.Count;
        registry.Associations[member] = "payload";
        Throws(() => runtime.InvokeGlobal("test_registry_argument", new DmValue(registry), member), "budget");
        Check(registry.Values.Count == 128 && registry.Values.Capacity == 128 && registry.Values.All(v => v.Equals(member)) &&
            registry.Associations.Count == 1 && registry.Get(member).Value is "payload" && runtime.GetGlobal("registry_result").IsNull,
            "A rejected resize changed backing storage, list contents or the result.");
        registry.Values.EnsureCapacity(129);
        runtime.InvokeGlobal("test_registry_argument", new DmValue(registry), member);
        Check(registry.Values.Count == 129 && registry.Values[^1].Equals(member) &&
            ReferenceEquals(runtime.GetGlobal("registry_result").Value, registry), "Spare capacity did not avoid resize work.");
    }));
    tests.Add(($"list append reserves a logical slot before growing or using spare capacity: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)) { InstructionBudget = 5_000_000 };
        runtime.Boot();
        runtime.InvokeGlobal("test_storage_allocate");
        var member = runtime.GetGlobal("storage_last");
        foreach (var capacity in new[] { 1, 2 }) {
            var registry = Positional(member);
            registry.Values.Capacity = capacity;
            registry.Associations[member] = 7;
            var previous = runtime.GetGlobal("registry_result");
            // A one-dimensional DM list costs one list plus its positional slots.
            Throws(() => runtime.InvokeGlobal("test_registry_reservation", new DmValue(registry), member, 99_999),
                "List allocation budget");
            Check(registry.Values.Capacity == capacity && registry.Values.SequenceEqual(new[] { member }) &&
                registry.Get(member).Number == 7 && runtime.GetGlobal("registry_result").Equals(previous),
                "An exhausted allocation budget changed the list or published a result.");
            runtime.InvokeGlobal("test_registry_reservation", new DmValue(registry), member, 99_998);
            Check(registry.Values.SequenceEqual(new[] { member, member }) &&
                ReferenceEquals(runtime.GetGlobal("registry_result").Value, registry), "Append failed with exactly one logical slot.");
        }
    }));
    tests.Add(($"registry removes src in place after its inherited constructor registers it: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        var registry = Positional("existing");
        runtime.InvokeGlobal("test_registry_temporary", new DmValue(registry));
        var member = (DmObject)runtime.GetGlobal("registry_member").Value!;
        Check(member.Variables["registered_before_return"].Value is 1f && registry.Values.SequenceEqual(new DmValue[] { "existing" }) &&
            ReferenceEquals(runtime.GetGlobal("registry").Value, registry) && ReferenceEquals(runtime.GetGlobal("registry_alias").Value, registry),
            "Unregistering src changed the registry identity, skipped registration or removed another entry.");
        runtime.InvokeGlobal("test_registry_remove_call", new DmValue(member), new DmValue(member));
        Check(runtime.GetGlobal("registry_result").Value is 17f, "A datum's user-defined Remove was intercepted.");
    }));
    tests.Add(($"list -= and Remove match datum identity, order, associations and return values: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        DmValue Member() { runtime.InvokeGlobal("test_storage_allocate"); return runtime.GetGlobal("storage_last"); }
        var a = Member(); var b = Member(); var missing = Member();
        foreach (var call in new[] { "test_registry_remove_argument", "test_registry_remove_local", "test_registry_remove_call" }) {
            var registry = Positional(a, "other", b, a, DmValue.Null, a, 0, "0");
            registry.Associations[a] = "target"; registry.Associations[b] = a; registry.Associations["other"] = b;
            void Remove(DmValue item, bool hit, params DmValue[] expected) {
                runtime.InvokeGlobal(call, new DmValue(registry), item);
                var result = runtime.GetGlobal("registry_result");
                Check(call == "test_registry_remove_call" ? result.Value is float n && n == (hit ? 1 : 0) :
                    ReferenceEquals(result.Value, registry), "Unexpected removal result for " + call);
                Check(registry.Values.SequenceEqual(expected) && registry.Get(b).Equals(a) && registry.Get("other").Equals(b),
                    "Removal changed duplicate ordering or an unrelated association for " + call);
            }
            Remove(missing, false, a, "other", b, a, DmValue.Null, a, 0, "0");
            Check(registry.Get(a).Value is "target", "A miss removed the target's association.");
            Remove(a, true, a, "other", b, a, DmValue.Null, 0, "0");
            Check(!registry.Associations.ContainsKey(a), "The first hit must clear the association while earlier duplicates remain.");
            Remove(a, true, a, "other", b, DmValue.Null, 0, "0");
            Remove(a, true, "other", b, DmValue.Null, 0, "0");
            Remove(a, false, "other", b, DmValue.Null, 0, "0");
        }
        var empty = Positional();
        runtime.InvokeGlobal("test_registry_remove_argument", new DmValue(empty), a);
        Check(ReferenceEquals(runtime.GetGlobal("registry_result").Value, empty), "Empty -= lost the list identity.");
        runtime.InvokeGlobal("test_registry_remove_call", new DmValue(empty), a);
        Check(runtime.GetGlobal("registry_result").Value is 0f && empty.Values.Count == 0, "Remove on an empty list must return zero.");
    }));
    tests.Add(($"datum removal rejects unsupported operands, references and call shapes before mutation: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        runtime.InvokeGlobal("test_storage_allocate"); var member = runtime.GetGlobal("storage_last");
        var registry = Positional(member); registry.Associations[member] = 7;
        var receiver = new DmValue(registry);
        foreach (var call in new[] { "test_registry_remove_argument", "test_registry_remove_call" }) {
            foreach (var operand in new DmValue[] { DmValue.Null, 1, "key", new(new DmList()), new(new DmAssocList()),
                new(new DmObject(-1, "/datum")), new(new DmObject(TypeId(json, "/list"), "/list")) })
                Throws(() => runtime.InvokeGlobal(call, receiver, operand), "single datum object");
            Throws(() => runtime.InvokeGlobal(call, receiver, new DmValue(new DmObject(TypeId(json, "/datum"), "/other"))), "type identity");
            Throws(() => runtime.InvokeGlobal(call, new DmValue(new DmAssocList()), member), "not implemented");
        }
        var holder = Positional(receiver);
        runtime.InvokeGlobal("test_cache_allocate"); var obj = runtime.GetGlobal("cache_last");
        ((DmObject)obj.Value!).Variables["items"] = receiver;
        Throws(() => runtime.InvokeGlobal("test_registry_remove_index", new DmValue(holder), member), "argument, local or global");
        Throws(() => runtime.InvokeGlobal("test_registry_remove_field", obj, member), "argument, local or global");
        foreach (var proc in new[] { "test_registry_remove_pair", "test_registry_remove_no_args", "test_registry_remove_named" })
            Throws(() => runtime.InvokeGlobal(proc, receiver, member), "one positional datum argument");
        Throws(() => runtime.InvokeGlobal("test_registry_find_call", receiver, member), "Cannot call method 'Find'");
        Check(ReferenceEquals(holder.Values[0].Value, registry) && ReferenceEquals(((DmObject)obj.Value!).Variables["items"].Value, registry) &&
            registry.Values.SequenceEqual(new[] { member }) && registry.Associations.Count == 1 && registry.Get(member).Value is 7f &&
            runtime.GetGlobal("registry_result").IsNull, "Rejected removal changed a list, alias, association or destination.");
        // The public host dictionary can contain a non-DM key alongside the target.
        var unexpected = new SubtractionHostValue();
        registry.Associations[new DmValue(unexpected)] = "other";
        unexpected.EqualityCalls = unexpected.HashCalls = 0;
        foreach (var call in new[] { "test_registry_remove_argument", "test_registry_remove_call" }) {
            Throws(() => runtime.InvokeGlobal(call, receiver, member), "association key representation");
            Check(unexpected.EqualityCalls == 0 && unexpected.HashCalls == 0 && registry.Associations.Count == 2 &&
                registry.Values.Single().Equals(member) && runtime.GetGlobal("registry_result").IsNull &&
                registry.Associations.Any(pair => ReferenceEquals(pair.Key.Value, member.Value) && pair.Value.Value is 7f),
                "A rejected association key invoked host equality, mutated the registry or assigned a result.");
        }
    }));
    tests.Add(($"datum removal reserves the search, suffix shift and dictionary work before mutation: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)) { InstructionBudget = 100 }; runtime.Boot();
        runtime.InvokeGlobal("test_storage_allocate"); var member = runtime.GetGlobal("storage_last");
        foreach (var call in new[] { "test_registry_remove_argument", "test_registry_remove_call" }) {
            var expensiveScan = Positional(Enumerable.Repeat(DmValue.Null, 160).ToArray());
            var expensiveShift = Positional(member);
            expensiveShift.Values.AddRange(Enumerable.Repeat(DmValue.Null, 60));
            var sparse = Positional(member);
            sparse.Associations.EnsureCapacity(200);
            foreach (var list in new[] { expensiveScan, expensiveShift, sparse }) {
                list.Associations[member] = "keep";
                var before = list.Values.ToArray();
                var lastResult = runtime.GetGlobal("registry_result");
                Throws(() => runtime.InvokeGlobal(call, new DmValue(list), member), "budget exhausted during list removal");
                Check(list.Values.SequenceEqual(before) && list.Associations.Count == 1 && list.Get(member).Value is "keep" &&
                    lastResult.Equals(runtime.GetGlobal("registry_result")), "Exhaustion partly removed the entry or its association.");
            }
            expensiveShift.Values.Add(member);
            runtime.InvokeGlobal(call, new DmValue(expensiveShift), member);
            Check(expensiveShift.Values.Count == 61 && expensiveShift.Values[0].Equals(member) && expensiveShift.Associations.Count == 0,
                "A cheap tail removal failed in the same allowance.");
        }
    }));
    tests.Add(($"list Remove requires the canonical single-argument native declaration: {artifact}", () => {
        foreach (var change in new[] { "executable", "arguments", "owner", "duplicate" }) {
            var json = JsonNode.Parse(File.ReadAllText(artifact))!;
            var listId = TypeId(json, "/list");
            var procs = json["Procs"]!.AsArray();
            var chain = json["Types"]![listId]!["Procs"]!.AsArray().Single(c =>
                procs[c![0]!.GetValue<int>()]!["Name"]!.GetValue<string>() == "Remove")!.AsArray();
            var id = chain[0]!.GetValue<int>(); var native = procs[id]!;
            switch (change) {
                case "executable": native["Bytecode"] = Convert.ToBase64String([(byte)DreamProcOpcode.PushNull, (byte)DreamProcOpcode.Return]); break;
                case "arguments": native["Arguments"]![0]!["Name"] = "other"; break;
                case "owner": native["OwningTypeId"] = TypeId(json, "/datum"); break;
                default: chain.Add(id); break;
            }
            var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
            runtime.InvokeGlobal("test_storage_allocate"); var member = runtime.GetGlobal("storage_last");
            var registry = Positional(member);
            Throws(() => runtime.InvokeGlobal("test_registry_remove_call", new DmValue(registry), member), "native /list/Remove");
            Check(registry.Values.Single().Equals(member) && runtime.GetGlobal("registry_result").IsNull,
                "A noncanonical list method changed the list or published a result.");
        }
    }));
    tests.Add(($"ordinary subtraction removes the last occurrence once per RHS entry: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        DmList Subtract(DmList a, DmValue b) {
            runtime.InvokeGlobal("test_list_subtract", new DmValue(a), b);
            return (DmList)runtime.GetGlobal("types_result").Value!;
        }
        var source = Positional(1, 2, 1, 3, 1);
        var result = Subtract(source, 1);
        Check(result.Values.SequenceEqual(new DmValue[] { 1, 2, 1, 3 }) && source.Values.Count == 5,
            "Scalar subtraction removed all/first occurrences or mutated source.");
        var rhs = Positional(1, 1, 99);
        rhs.Associations[1] = 3; // RHS associated values are never removals.
        result = Subtract(source, new DmValue(rhs));
        Check(result.Values.SequenceEqual(new DmValue[] { 1, 2, 3 }) && rhs.Values.Count == 3 && rhs.Associations[1].Number == 3,
            "RHS duplicates/order/association values were interpreted incorrectly.");
        var missing = Subtract(source, 99);
        Check(!ReferenceEquals(missing, source) && missing.Values.SequenceEqual(source.Values), "Absent subtraction must still copy.");
        var empty = Subtract(source, new DmValue(source));
        Check(empty.Values.Count == 0 && source.Values.Count == 5, "Self subtraction must empty the copy, not source.");
        var nulls = Positional(DmValue.Null, 0, DmValue.Null);
        result = Subtract(nulls, DmValue.Null);
        Check(result.Values.SequenceEqual(new DmValue[] { DmValue.Null, 0 }), "Null must not compare equal to numeric zero.");
        var numbers = Positional(new DmValue(float.NaN), 0, new DmValue(-0f), new DmValue(float.NaN));
        result = Subtract(numbers, new DmValue(float.NaN));
        Check(result.Values.Count == 3 && float.IsNaN(result.Values[0].Number), "NaN equality/last occurrence changed.");
        result = Subtract(numbers, 0);
        Check(result.Values.Count == 3 && result.Values[1].Number == 0 && float.IsNaN(result.Values[2].Number),
            "Signed zero must compare equal and remove only the last zero.");
    }));
    tests.Add(($"subtraction shallow-copies live associations and removes association with duplicate key: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        var nested = Positional(4);
        var obj = new DmObject(0, "/");
        var source = Positional("a", "b", "a", new DmValue(nested));
        source.Associations["a"] = new DmValue(nested);
        source.Associations["b"] = new DmValue(obj);
        source.Associations["orphan"] = 99;
        runtime.InvokeGlobal("test_list_subtract", new DmValue(source), "a");
        var result = (DmList)runtime.GetGlobal("types_result").Value!;
        Check(result.Values.SequenceEqual(new DmValue[] { "a", "b", new(nested) }) && !result.Associations.ContainsKey("a"),
            "Removing duplicate associated key must delete association even when one key remains.");
        Check(!result.Associations.ContainsKey("orphan") && ReferenceEquals(result.Associations["b"].Value, obj),
            "Copy retained an orphan association or cloned an object.");
        Check(source.Associations.Count == 3 && source.Values.Count == 4, "Result removal changed source associations.");
        runtime.InvokeGlobal("test_list_subtract", new DmValue(source), new DmValue(new DmList()));
        var copy = (DmList)runtime.GetGlobal("types_result").Value!;
        Check(copy.Associations.Count == 2 && ReferenceEquals(copy.Associations["a"].Value, nested) &&
            ReferenceEquals(copy.Values[^1].Value, nested), "Nested values must remain shared in a shallow copy.");
        copy.Associations["b"] = 5;
        nested.Values[0] = 6;
        Check(ReferenceEquals(source.Associations["b"].Value, obj) &&
            ((DmList)source.Associations["a"].Value!).Values[0].Number == 6, "Dictionary isolation or shallow value alias changed.");
    }));
    tests.Add(($"subtraction uses nested list/object/alist identity and expands only ordinary RHS lists: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        var nested = Positional(1); var equalNested = Positional(1);
        var first = new DmAssocList(); var second = new DmAssocList();
        first.Set("key", 1); second.Set("key", 1);
        var obj = new DmObject(0, "/"); var other = new DmObject(0, "/");
        var source = Positional(new(nested), new(equalNested), 1, new(first), new(second), new(first), new(obj), new(other));
        runtime.InvokeGlobal("test_list_subtract", new DmValue(source), new DmValue(nested));
        var result = (DmList)runtime.GetGlobal("types_result").Value!;
        Check(result.Values.Count == 7 && ReferenceEquals(result.Values[0].Value, nested),
            "Ordinary RHS list must expand its positional contents, not remove its own identity.");
        runtime.InvokeGlobal("test_list_subtract", new DmValue(source), new DmValue(Positional(new(nested), new(obj))));
        result = (DmList)runtime.GetGlobal("types_result").Value!;
        Check(!result.Values.Contains(new(nested)) && result.Values.Contains(new(equalNested)) &&
            !result.Values.Contains(new(obj)) && result.Values.Contains(new(other)), "Reference identity was replaced by structural equality.");
        runtime.InvokeGlobal("test_list_subtract", new DmValue(source), new DmValue(first));
        result = (DmList)runtime.GetGlobal("types_result").Value!;
        Check(result.Values.Count == 7 && result.Values.Count(v => ReferenceEquals(v.Value, first)) == 1 &&
            result.Values.Contains(new(second)), "Strict RHS list must be one scalar identity, not enumerate keys.");
    }));
    tests.Add(($"subtraction preserves numeric behavior and rejects unsupported operators: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        runtime.InvokeGlobal("test_list_subtract", 7, 2);
        Check(runtime.GetGlobal("types_result").Number == 5, "Numeric subtraction changed.");
        runtime.InvokeGlobal("test_list_subtract", DmValue.Null, 2);
        Check(runtime.GetGlobal("types_result").Number == -2, "Null numeric subtraction changed.");
        Throws(() => runtime.InvokeGlobal("test_list_subtract", new DmValue(new DmAssocList()), 1), "Strict associative list subtraction");
        Throws(() => runtime.InvokeGlobal("test_list_subtract", 1, new DmValue(Positional(1))), "Expected a DM number");
        Throws(() => runtime.InvokeGlobal("test_list_subtract", new DmValue(new DmObject(0, "/")), 1), "Expected a DM number");
        Throws(() => runtime.InvokeGlobal("test_list_subtract", new DmValue(Positional(1)), new DmValue(new object())), "operand representation");
        var original = Positional(1, 2);
        Throws(() => runtime.InvokeGlobal("test_list_remove", new DmValue(original), 1), "not implemented");
        Check(original.Values.SequenceEqual(new DmValue[] { 1, 2 }), "Unsupported -= changed source.");
    }));
    tests.Add(($"subtraction charges search and shifting work before modifying copied results: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)) { InstructionBudget = 250 }; runtime.Boot();
        var source = Positional(Enumerable.Range(0, 100).Select(i => new DmValue((float)i)).ToArray());
        Throws(() => runtime.InvokeGlobal("test_list_subtract", new DmValue(source), 0), "Instruction budget exhausted during list subtraction");
        Check(runtime.GetGlobal("types_result").IsNull && source.Values.Count == 100, "Failed shift work published/mutated input.");
        runtime.InvokeGlobal("test_list_subtract", new DmValue(source), 99);
        Check(((DmList)runtime.GetGlobal("types_result").Value!).Values.Count == 99 && source.Values.Count == 100,
            "Cheap last removal failed or altered source.");
        var misses = Positional(Enumerable.Repeat(new DmValue(-1f), 100).ToArray());
        Throws(() => runtime.InvokeGlobal("test_list_subtract", new DmValue(source), new DmValue(misses)), "Instruction budget exhausted during list subtraction");
        Check(source.Values.Count == 100 && misses.Values.Count == 100, "Budget failure changed operands.");
    }));
    tests.Add(($"subtraction copies charge positional and unique live association slots: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)) { InstructionBudget = 5_000_000 }; runtime.Boot();
        var empty = new DmValue(new DmList());
        var source = Positional(Enumerable.Repeat(new DmValue(1f), 99_999).ToArray());
        source.Associations["orphan"] = 2; // Must not consume copied association slots.
        runtime.InvokeGlobal("test_list_subtract", new DmValue(source), empty);
        var success = (DmList)runtime.GetGlobal("types_result").Value!;
        Check(success.Values.Count == 99_999 && success.Associations.Count == 0, "Exact positional budget/orphan pruning failed.");
        source.Values.Add(1);
        Throws(() => runtime.InvokeGlobal("test_list_subtract", new DmValue(source), empty), "List allocation budget");
        Check(ReferenceEquals(success, runtime.GetGlobal("types_result").Value), "Failed copy replaced published result.");
        var keyed = Positional(Enumerable.Repeat(new DmValue("key"), 99_997).ToArray());
        keyed.Associations["key"] = 4;
        runtime.InvokeGlobal("test_list_subtract", new DmValue(keyed), empty);
        success = (DmList)runtime.GetGlobal("types_result").Value!;
        Check(success.Values.Count == 99_997 && success.Associations.Count == 1, "Duplicate keys charged association more than once.");
        keyed.Values.Add("key");
        Throws(() => runtime.InvokeGlobal("test_list_subtract", new DmValue(keyed), empty), "List allocation budget");
        Check(ReferenceEquals(success, runtime.GetGlobal("types_result").Value) && keyed.Associations["key"].Number == 4,
            "Association budget failure published partial output or mutated source.");
    }));
    tests.Add(($"subtraction bounds modest shared-prefix text comparisons without changing operands: {artifact}", () => {
        foreach (var resourceKeys in new[] { false, true }) {
            DmValue Key(string text) => resourceKeys ? new(new DmResource(text)) : new(text);
            var prefix = new string('a', 256);
            var source = Positional(Enumerable.Range(0, 8).Select(i => Key(prefix + i)).ToArray());
            var missing = Key(prefix + "z");
            var rhs = Positional(missing, Key(prefix + "y"));
            var sourceBefore = source.Values.ToArray(); var rhsBefore = rhs.Values.ToArray();
            foreach (var right in new[] { missing, new DmValue(rhs) }) {
                var runtime = new DmRuntime(CompiledProject.Load(artifact)) { InstructionBudget = 200 }; runtime.Boot();
                runtime.InvokeGlobal("test_list_subtract", 7, 2);
                var previous = runtime.GetGlobal("types_result");
                Throws(() => runtime.InvokeGlobal("test_list_subtract", new DmValue(source), right), "Instruction budget exhausted during list subtraction");
                Check(runtime.GetGlobal("types_result") == previous && source.Values.SequenceEqual(sourceBefore) && rhs.Values.SequenceEqual(rhsBefore) &&
                    source.Associations.Count == 0 && rhs.Associations.Count == 0, "Text work exhaustion published or changed operands.");
                runtime = new DmRuntime(CompiledProject.Load(artifact)) { InstructionBudget = 100_000 }; runtime.Boot();
                runtime.InvokeGlobal("test_list_subtract", new DmValue(source), right);
                var result = (DmList)runtime.GetGlobal("types_result").Value!;
                Check(!ReferenceEquals(result, source) && result.Values.SequenceEqual(sourceBefore), "Normal-budget text miss changed matching or shallow-copy semantics.");
            }
        }
    }));
    tests.Add(($"subtraction charges text-bearing association keys before copying and detaches result budgets: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var definitions = json["Types"]!.AsArray();
        var path = "/datum/" + new string('b', 256);
        var typeId = definitions.Count;
        definitions.Add(new JsonObject { ["Path"] = path, ["Parent"] = TypeId(json, "/datum") });
        var project = CompiledProject.Parse(json.ToJsonString());
        foreach (var key in new DmValue[] { new(path), new(new DmResource(path)), new(new DmTypeReference(typeId, path)) }) {
            var copiedPath = new string(path.ToCharArray());
            var equalKey = key.Value switch {
                string => new DmValue(copiedPath),
                DmResource => new DmValue(new DmResource(copiedPath)),
                _ => new DmValue(new DmTypeReference(typeId, copiedPath))
            };
            var equalitySource = Positional(key, key);
            var comparisonRuntime = new DmRuntime(project) { InstructionBudget = 200 }; comparisonRuntime.Boot();
            Throws(() => comparisonRuntime.InvokeGlobal("test_list_subtract", new DmValue(equalitySource), equalKey), "Instruction budget exhausted during list subtraction");
            Check(equalitySource.Values.Count == 2 && comparisonRuntime.GetGlobal("types_result").IsNull, "Text-bearing equality failure changed source or published output.");
            comparisonRuntime = new DmRuntime(project) { InstructionBudget = 100_000 }; comparisonRuntime.Boot();
            comparisonRuntime.InvokeGlobal("test_list_subtract", new DmValue(equalitySource), equalKey);
            Check(((DmList)comparisonRuntime.GetGlobal("types_result").Value!).Values.Single() == key && equalitySource.Values.Count == 2,
                "Equal text-bearing values must remove exactly the last matching occurrence.");
            var orphanSource = Positional(1); orphanSource.Associations[key] = 17;
            var orphanRuntime = new DmRuntime(project) { InstructionBudget = 200 }; orphanRuntime.Boot();
            Throws(() => orphanRuntime.InvokeGlobal("test_list_subtract", new DmValue(orphanSource), new DmValue(Positional())), "Instruction budget exhausted during list subtraction");
            Check(orphanRuntime.GetGlobal("types_result").IsNull && orphanSource.Values.Single().Number == 1 && orphanSource.Associations[key].Number == 17,
                "Orphan-key scratch work changed source or published output.");
            orphanRuntime = new DmRuntime(project) { InstructionBudget = 100_000 }; orphanRuntime.Boot();
            orphanRuntime.InvokeGlobal("test_list_subtract", new DmValue(orphanSource), new DmValue(Positional()));
            var orphanCopy = (DmList)orphanRuntime.GetGlobal("types_result").Value!;
            Check(orphanCopy.Values.Single().Number == 1 && orphanCopy.Associations.Count == 0 && orphanSource.Associations.Count == 1,
                "Scratch lookup retained an orphan in the observable output.");
            var source = Positional(key); var nested = Positional(42);
            source.Associations[key] = new(nested);
            var rhs = Positional();
            var runtime = new DmRuntime(project) { InstructionBudget = 200 }; runtime.Boot();
            runtime.InvokeGlobal("test_list_subtract", 7, 2);
            Throws(() => runtime.InvokeGlobal("test_list_subtract", new DmValue(source), new DmValue(rhs)), "Instruction budget exhausted during list subtraction");
            Check(runtime.GetGlobal("types_result").Number == 5 && source.Values.Count == 1 && source.Values[0] == key &&
                source.Associations.Count == 1 && ReferenceEquals(source.Associations[key].Value, nested) && rhs.Values.Count == 0,
                "Association-key budget failure changed input or published a partial copy.");
            runtime = new DmRuntime(project) { InstructionBudget = 100_000 }; runtime.Boot();
            runtime.InvokeGlobal("test_list_subtract", new DmValue(source), new DmValue(rhs));
            var result = (DmList)runtime.GetGlobal("types_result").Value!;
            Check(!ReferenceEquals(result, source) && result.Values.Single() == key && ReferenceEquals(result.Associations[key].Value, nested),
                "Normal-budget association copy lost identity or membership.");
            // Exhaust a later public call without changing the init-only budget.
            // Numeric misses need more than 100,000 comparisons with only 1,024 slots.
            var laterSource = Positional(Enumerable.Range(0, 512).Select(i => new DmValue((float)i)).ToArray());
            var laterRhs = Positional(Enumerable.Repeat(new DmValue(-1f), 512).ToArray());
            Throws(() => runtime.InvokeGlobal("test_list_subtract", new DmValue(laterSource), new DmValue(laterRhs)), "Instruction budget");
            Check(ReferenceEquals(runtime.GetGlobal("types_result").Value, result), "Later failure replaced the retained result.");
            Check(ReferenceEquals(result.Associations[equalKey].Value, nested), "Published dictionary retained an exhausted runtime comparer or changed key equality.");
            result.Associations[equalKey] = 8;
            Check(result.Associations[key].Number == 8 && result.Associations.Count == 1 && ReferenceEquals(source.Associations[key].Value, nested),
                "Public dictionary mutation charged a stale budget, changed key hashing, or changed source.");
            Check(result.Associations.Remove(equalKey) && result.Associations.Count == 0 && source.Associations.Count == 1,
                "Public dictionary remove retained old budget or changed source.");
        }
    }));
    tests.Add(($"subtraction bounds ordinary association lookup work with unchanged operands: {artifact}", () => {
        var source = Positional();
        for (var i = 0; i < 32; i++) { DmValue key = "k" + i; source.Values.Add(key); source.Associations[key] = i; }
        var valuesBefore = source.Values.ToArray(); var pairsBefore = source.Associations.ToArray();
        var rhs = Positional();
        var runtime = new DmRuntime(CompiledProject.Load(artifact)) { InstructionBudget = 1000 }; runtime.Boot();
        runtime.InvokeGlobal("test_list_subtract", 7, 2);
        Throws(() => runtime.InvokeGlobal("test_list_subtract", new DmValue(source), new DmValue(rhs)), "Instruction budget exhausted during list subtraction");
        Check(runtime.GetGlobal("types_result").Number == 5 && source.Values.SequenceEqual(valuesBefore) && source.Associations.SequenceEqual(pairsBefore) && rhs.Values.Count == 0,
            "Association-work failure changed operands or published a partial result.");
        runtime = new DmRuntime(CompiledProject.Load(artifact)) { InstructionBudget = 100_000 }; runtime.Boot();
        runtime.InvokeGlobal("test_list_subtract", new DmValue(source), new DmValue(rhs));
        var result = (DmList)runtime.GetGlobal("types_result").Value!;
        Check(!ReferenceEquals(result, source) && result.Values.SequenceEqual(valuesBefore) && result.Associations.SequenceEqual(pairsBefore),
            "Normal-budget ordinary associations lost values, order or copy isolation.");
    }));
    tests.Add(($"subtraction bounds sparse association capacity before enumerating tombstones: {artifact}", () => {
        var source = Positional(1000);
        for (var i = 0; i < 200; i++) source.Associations[i] = i;
        for (var i = 0; i < 199; i++) source.Associations.Remove(i);
        Check(source.Associations.Count == 1 && source.Associations.EnsureCapacity(0) >= 200, "Sparse dictionary control lacks tombstones.");
        var runtime = new DmRuntime(CompiledProject.Load(artifact)) { InstructionBudget = 200 }; runtime.Boot();
        Throws(() => runtime.InvokeGlobal("test_list_subtract", new DmValue(source), new DmValue(Positional())), "Instruction budget exhausted during list subtraction");
        Check(runtime.GetGlobal("types_result").IsNull && source.Values.Single().Number == 1000 && source.Associations.Count == 1 && source.Associations[199].Number == 199,
            "Sparse-capacity budget failure changed input or published output.");
        runtime = new DmRuntime(CompiledProject.Load(artifact)) { InstructionBudget = 100_000 }; runtime.Boot();
        runtime.InvokeGlobal("test_list_subtract", new DmValue(source), new DmValue(Positional()));
        var result = (DmList)runtime.GetGlobal("types_result").Value!;
        Check(result.Values.Single().Number == 1000 && result.Associations.Count == 0, "Sparse positive control retained orphan data.");
    }));
    tests.Add(($"subtraction rejects hostile host values before calling their equality or hash: {artifact}", () => {
        foreach (var position in new[] { "source", "rhs", "live-association", "orphan-association" }) {
            var hostile = new SubtractionHostValue(); var value = new DmValue(hostile);
            var source = Positional(1); var rhs = Positional(2);
            if (position == "source") source.Values.Add(value);
            if (position == "rhs") rhs.Values.Add(value);
            if (position.EndsWith("association", StringComparison.Ordinal)) {
                source.Associations[value] = 3;
                if (position == "live-association") source.Values.Add(value);
            }
            var sourceCount = source.Values.Count; var rhsCount = rhs.Values.Count; var associationCount = source.Associations.Count;
            hostile.EqualityCalls = hostile.HashCalls = 0;
            var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
            runtime.InvokeGlobal("test_list_subtract", 7, 2);
            Throws(() => runtime.InvokeGlobal("test_list_subtract", new DmValue(source), new DmValue(rhs)), "representation");
            Check(hostile.EqualityCalls == 0 && hostile.HashCalls == 0, "Unsupported host code ran during validation/equality/hash.");
            Check(runtime.GetGlobal("types_result").Number == 5 && source.Values.Count == sourceCount && rhs.Values.Count == rhsCount &&
                source.Associations.Count == associationCount, "Unsupported host value changed operands or published output.");
        }
    }));
    tests.Add(($"subtraction copy budgets aggregate within one public boundary: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)) { InstructionBudget = 1_000_000 }; runtime.Boot();
        var source = Positional(Enumerable.Repeat(new DmValue(1f), 60_000).ToArray());
        Throws(() => runtime.InvokeGlobal("test_list_subtract_twice", new DmValue(source)), "List allocation budget");
        Check(((DmList)runtime.GetGlobal("types_result").Value!).Values.Count == 60_000 && source.Values.Count == 60_000,
            "Second failed copy must preserve first result and input.");
        runtime.InvokeGlobal("test_list_subtract", new DmValue(source), DmValue.Null);
        Check(((DmList)runtime.GetGlobal("types_result").Value!).Values.Count == 60_000, "Public boundary failed to reset copy budget.");
    }));
}


foreach (var artifact in new[] { semanticsPath, optimizedPath }) {
    DmList EnumList(params DmValue[] values) { var list = new DmList(); list.Values.AddRange(values); return list; }
    tests.Add(($"enumeration preserves duplicates/null, keys and terminal null assignment: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        var list = EnumList(1, DmValue.Null, 1);
        runtime.InvokeGlobal("test_enum", new DmValue(list));
        Check(runtime.GetGlobal("enum_count").Number == 3 && runtime.GetGlobal("enum_last").IsNull &&
            runtime.Logs.Select(x => x.Text).SequenceEqual(new[] { "value=1", "value=", "value=1" }), "Positional snapshot/exhaustion changed.");
        var keyed = EnumList("key", "key", "plain");
        keyed.Associations["key"] = 99;
        runtime.InvokeGlobal("test_enum", new DmValue(keyed));
        Check(runtime.Logs.TakeLast(3).Select(x => x.Text).SequenceEqual(new[] { "value=key", "value=key", "value=plain" }),
            "Unfiltered enumeration must yield keys, not associated values.");
        foreach (var value in new DmValue[] { DmValue.Null, 5, "text", new(new DmTypeReference(0, "/")), new(new DmResource("unused")), new(new DmObject(0, "/")) }) {
            runtime.InvokeGlobal("test_enum", value);
            Check(runtime.GetGlobal("enum_count").Number == 0 && runtime.GetGlobal("enum_last").IsNull, "Ignored container did not create empty enumeration.");
        }
    }));
    tests.Add(($"enumeration snapshot survives source mutation and sleep with shallow references: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        var nested = EnumList(2);
        var source = EnumList(1, new(nested), 3);
        runtime.InvokeGlobal("test_enum_capture", new DmValue(source));
        Check(runtime.GetGlobal("enum_last").Number == 1 && runtime.PendingThreads == 1, "First enumeration suspension failed.");
        source.Values.Clear(); source.Values.Add(99); source.Associations["new"] = 100;
        nested.Values[0] = 7;
        runtime.AdvanceBy(1);
        Check(ReferenceEquals(runtime.GetGlobal("enum_last").Value, nested) && nested.Values[0].Number == 7,
            "Snapshot did not retain shallow nested reference.");
        runtime.AdvanceBy(1);
        Check(runtime.GetGlobal("enum_last").Number == 3 && runtime.GetGlobal("enum_count").Number == 3, "Mutation replaced remaining snapshot values.");
        runtime.AdvanceBy(1);
        Check(runtime.PendingThreads == 0 && source.Values[0].Number == 99, "Enumeration leaked thread or mutated input.");
    }));
    tests.Add(($"enumeration break/continue/return and callee slots remain independent: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        var source = new DmValue(EnumList(1, 2, 3));
        runtime.InvokeGlobal("test_enum_break", source);
        Check(runtime.GetGlobal("enum_last").Number == 2, "Break incorrectly exhausted/reset the current item.");
        runtime.InvokeGlobal("test_enum_continue", source);
        Check(runtime.Logs.TakeLast(2).Select(x => x.Text).SequenceEqual(new[] { "continue=1", "continue=3" }), "Continue recreated or lost cursor.");
        runtime.InvokeGlobal("test_enum_early", source);
        runtime.InvokeGlobal("test_enum_early", new DmValue(EnumList(8)));
        Check(runtime.GetGlobal("enum_last").Number == 8 && runtime.PendingThreads == 0, "Early return reused a prior frame cursor.");
        runtime.InvokeGlobal("test_enum_nested", new DmValue(EnumList(1, 2)));
        Check(runtime.Logs.TakeLast(6).Select(x => x.Text).SequenceEqual(new[] {
            "outer=1", "inner=1", "inner=2", "outer=2", "inner=1", "inner=2"
        }), "Callee enumerators changed caller cursor.");
        runtime.InvokeGlobal("test_enum_nested_same", new DmValue(EnumList(1, 2)));
        Check(runtime.Logs.TakeLast(4).Select(x => x.Text).SequenceEqual(new[] { "1:1", "1:2", "2:1", "2:2" }),
            "Nested loops in one frame shared a slot.");
    }));
    tests.Add(($"enumeration spawn captures locals and waitfor detachment preserves cursor: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        runtime.InvokeGlobal("test_enum_spawn", new DmValue(EnumList(1, 2)));
        Check(runtime.Logs.Select(x => x.Text).SequenceEqual(new[] { "parent=1", "parent=2", "spawn=1", "spawn=2" }),
            "Spawn changed parent cursor or copied local values incorrectly.");
        runtime.InvokeGlobal("test_enum_detached", new DmValue(EnumList(3, 4)));
        Check(runtime.Logs.TakeLast(2).Select(x => x.Text).SequenceEqual(new[] { "detached=3", "caller" }), "waitfor caller did not resume.");
        runtime.AdvanceBy(1);
        Check(runtime.Logs[^1].Text == "detached=4", "Detached frame lost enumerator cursor.");
        runtime.AdvanceBy(1);
        Check(runtime.PendingThreads == 0, "Detached enumerator frame leaked.");
    }));
    tests.Add(($"enumeration guards unsupported native/strict containers and invalid identities: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        Throws(() => runtime.InvokeGlobal("test_enum", new DmValue(new DmAssocList())), "Strict associative list enumeration");
        Throws(() => runtime.InvokeGlobal("test_enum", new DmValue(runtime.World)), "Native atom/world contents");
        Throws(() => runtime.InvokeGlobal("test_enum", new DmValue(new DmObject(TypeId(json, "/atom"), "/atom"))), "Native atom/world contents");
        Throws(() => runtime.InvokeGlobal("test_enum", new DmValue(new DmObject(-1, "/invalid"))), "invalid object type identity");
        Throws(() => runtime.InvokeGlobal("test_enum", new DmValue(new object())), "operand representation");
        Throws(() => runtime.InvokeGlobal("test_enum_filtered", new DmValue(EnumList())), "CreateFilteredListEnumerator");
    }));

    tests.Add(($"enumeration charges actual datum ancestry without inspecting long path text: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var definitions = json["Types"]!.AsArray(); var parent = TypeId(json, "/datum");
        for (var i = 0; i < 80; i++) {
            var id = definitions.Count;
            definitions.Add(new JsonObject { ["Path"] = "/datum/enumeration_depth_" + i, ["Parent"] = parent });
            parent = id;
        }
        var path = definitions[parent]!["Path"]!.GetValue<string>();
        var datum = new DmObject(parent, path); datum.Variables["untouched"] = 7;
        var project = CompiledProject.Parse(json.ToJsonString());
        var limited = new DmRuntime(project) { InstructionBudget = 64 }; limited.Boot();
        limited.InvokeGlobal("test_enum_early", new DmValue(EnumList(7)));
        Throws(() => limited.InvokeGlobal("test_enum", new DmValue(datum)), "Instruction budget exhausted during list enumeration");
        Check(limited.GetGlobal("enum_last").Number == 7 && datum.Variables["untouched"].Number == 7 && limited.Logs.Count == 0 && limited.PendingThreads == 0,
            "Ancestry failure iterated, mutated its container, or published terminal assignment.");
        var normal = new DmRuntime(project) { InstructionBudget = 10_000 }; normal.Boot();
        normal.InvokeGlobal("test_enum", new DmValue(datum));
        Check(normal.GetGlobal("enum_count").Number == 0 && normal.GetGlobal("enum_last").IsNull && normal.PendingThreads == 0,
            "An ordinary datum must remain an empty iterable with enough ancestry budget.");
        var longId = definitions.Count; var longPath = "/datum/" + new string('x', 4096) + "_😀";
        definitions.Add(new JsonObject { ["Path"] = longPath, ["Parent"] = TypeId(json, "/datum") });
        var shortWalk = new DmRuntime(CompiledProject.Parse(json.ToJsonString())) { InstructionBudget = 64 }; shortWalk.Boot();
        shortWalk.InvokeGlobal("test_enum", new DmValue(new DmObject(longId, longPath)));
        Check(shortWalk.GetGlobal("enum_count").Number == 0 && shortWalk.GetGlobal("enum_last").IsNull,
            "Fixed native-name checks should skip unequal-length text without scanning or imposing a path-length cap.");
    }));
    tests.Add(($"enumeration guards native families by actual parent edges and object representation: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!; var definitions = json["Types"]!.AsArray();
        var children = new List<(int Id, string Path)>();
        foreach (var family in new[] { "/atom", "/world", "/list", "/alist" }) {
            var path = "/datum/disguised_" + family[1..]; var id = definitions.Count;
            definitions.Add(new JsonObject { ["Path"] = path, ["Parent"] = TypeId(json, family) }); children.Add((id, path));
        }
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        foreach (var child in children) {
            var instance = new DmObject(child.Id, child.Path);
            Throws(() => runtime.InvokeGlobal("test_enum", new DmValue(instance)), "enumeration is not implemented");
            Check(runtime.PendingThreads == 0, "Unsupported native-family container retained a thread.");
        }
        runtime.InvokeGlobal("test_enum", new DmValue(EnumList(3)));
        Check(runtime.GetGlobal("enum_count").Number == 1, "Native container guards rejected ordinary DmList representation.");
    }));
    tests.Add(($"enumeration validates positional host values shallowly before publishing a snapshot: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        var hostile = new SubtractionHostValue(); var source = EnumList(1, new DmValue(hostile));
        runtime.InvokeGlobal("test_enum_early", new DmValue(EnumList(7)));
        hostile.EqualityCalls = hostile.HashCalls = 0;
        Throws(() => runtime.InvokeGlobal("test_enum_capture", new DmValue(source)), "representation");
        Check(hostile.EqualityCalls == 0 && hostile.HashCalls == 0 && source.Values.Count == 2 &&
            ReferenceEquals(source.Values[1].Value, hostile) && runtime.GetGlobal("enum_last").Number == 7 && runtime.PendingThreads == 0,
            "Unsupported positional value ran host callbacks, changed input, or published a partial snapshot.");
        var nested = EnumList(new DmValue(hostile)); var outer = EnumList(new DmValue(nested));
        // Keys and associated values are irrelevant to unfiltered positional snapshots.
        outer.Associations[new DmValue(hostile)] = new DmValue(hostile);
        hostile.EqualityCalls = hostile.HashCalls = 0;
        runtime.InvokeGlobal("test_enum_capture", new DmValue(outer));
        Check(ReferenceEquals(runtime.GetGlobal("enum_last").Value, nested) && runtime.PendingThreads == 1 &&
            hostile.EqualityCalls == 0 && hostile.HashCalls == 0, "Snapshot validation recursed into nested lists or inspected ignored associations.");
        runtime.AdvanceBy(1);
        Check(runtime.PendingThreads == 0 && ReferenceEquals(nested.Values[0].Value, hostile), "Shallow snapshot changed nested contents or leaked its frame.");
    }));

    // Explicit wire cases cover compiler optimization/lifetime paths without
    // pretending malformed bytecode is normal source output.
    var enumJson = JsonNode.Parse(File.ReadAllText(artifact))!;
    var enumGlobal = Array.FindIndex(enumJson["Globals"]!["Names"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray(), n => n == "enum_last");
    DmRuntime EnumWire(List<byte> code, int budget = 1_000_000) {
        var json = enumJson.DeepClone();
        var proc = json["Procs"]!.AsArray().Single(p => p!["Name"]!.GetValue<string>() == "test_enum_wire")!;
        proc["Bytecode"] = Convert.ToBase64String(code.ToArray()); proc["SourceInfo"] = new JsonArray();
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())) { InstructionBudget = budget };
        runtime.Boot(); return runtime;
    }
    void EInt(List<byte> code, int value) => code.AddRange(BitConverter.GetBytes(value));
    void EOp(List<byte> code, DreamProcOpcode opcode) => code.Add((byte)opcode);
    void ESet(List<byte> code, float value) {
        EOp(code, DreamProcOpcode.PushFloat); code.AddRange(BitConverter.GetBytes(value));
        EOp(code, DreamProcOpcode.AssignNoPush); code.Add(10); EInt(code, enumGlobal);
    }
    void EEnd(List<byte> code) { EOp(code, DreamProcOpcode.PushNull); EOp(code, DreamProcOpcode.Return); }
    void ECreate(List<byte> code, int id) {
        EOp(code, DreamProcOpcode.PushReferenceValue); code.AddRange(new byte[] { 8, 0 });
        EOp(code, DreamProcOpcode.CreateListEnumerator); EInt(code, id);
    }
    int EEnumerate(List<byte> code, int id, bool assign = true, byte reference = 10) {
        EOp(code, assign ? DreamProcOpcode.Enumerate : DreamProcOpcode.EnumerateNoAssign); EInt(code, id);
        if (assign) { code.Add(reference); if (reference == 10) EInt(code, enumGlobal); }
        var patch = code.Count; EInt(code, 0); return patch;
    }
    void EPatch(List<byte> code, int patch, int target) {
        var bytes = BitConverter.GetBytes(target);
        for (var i = 0; i < 4; i++) code[patch + i] = bytes[i];
    }
    foreach (var mode in new[] { "missing", "empty", "destroyed" })
        tests.Add(($"enumeration {mode} slot preserves pinned terminal assignment: {artifact}", () => {
            var code = new List<byte>(); ESet(code, 99);
            if (mode != "missing") ECreate(code, 0);
            if (mode == "destroyed") {
                EOp(code, DreamProcOpcode.DestroyEnumerator); EInt(code, 0);
                EOp(code, DreamProcOpcode.DestroyEnumerator); EInt(code, 0);
            }
            var jump = EEnumerate(code, 0); ESet(code, 777);
            EPatch(code, jump, code.Count); EEnd(code);
            var runtime = EnumWire(code); runtime.InvokeGlobal("test_enum_wire", DmValue.Null);
            Check(mode == "empty" ? runtime.GetGlobal("enum_last").IsNull : runtime.GetGlobal("enum_last").Number == 99,
                "Missing slot/exhausted snapshot distinction changed.");
        }));
    tests.Add(($"enumeration exhaustion assigns through guarded references before failure jump: {artifact}", () => {
        var code = new List<byte>(); ECreate(code, 0);
        var jump = EEnumerate(code, 0, reference: 5); EPatch(code, jump, code.Count); EEnd(code);
        var runtime = EnumWire(code);
        Throws(() => runtime.InvokeGlobal("test_enum_wire", DmValue.Null), "Write reference kind 5");
    }));
    tests.Add(($"EnumerateNoAssign advances to exhaustion without writing: {artifact}", () => {
        var code = new List<byte>(); ESet(code, 0); ECreate(code, 15);
        var jumps = new List<int>();
        for (var i = 1; i <= 3; i++) { jumps.Add(EEnumerate(code, 15, assign: false)); ESet(code, i); }
        foreach (var jump in jumps) EPatch(code, jump, code.Count);
        EEnd(code);
        var runtime = EnumWire(code); runtime.InvokeGlobal("test_enum_wire", new DmValue(EnumList(1, 2)));
        Check(runtime.GetGlobal("enum_last").Number == 2, "NoAssign did not advance cursor or use slot 15.");
    }));
    tests.Add(($"spawned frame starts with empty enumerator slots: {artifact}", () => {
        var code = new List<byte>(); ESet(code, 99); ECreate(code, 0);
        EOp(code, DreamProcOpcode.PushFloat); code.AddRange(BitConverter.GetBytes(0f));
        EOp(code, DreamProcOpcode.Spawn); var parentJump = code.Count; EInt(code, 0);
        var childJump = EEnumerate(code, 0); ESet(code, 777);
        EPatch(code, childJump, code.Count); EEnd(code);
        EPatch(code, parentJump, code.Count); EEnd(code);
        var runtime = EnumWire(code); runtime.InvokeGlobal("test_enum_wire", new DmValue(EnumList(1)));
        Check(runtime.GetGlobal("enum_last").Number == 99 && runtime.PendingThreads == 0, "Spawn inherited/shared the parent's active enumerator.");
    }));
    foreach (var id in new[] { -1, 16 })
        foreach (var opcode in new[] { DreamProcOpcode.CreateListEnumerator, DreamProcOpcode.DestroyEnumerator, DreamProcOpcode.Enumerate, DreamProcOpcode.EnumerateNoAssign })
            tests.Add(($"enumeration rejects {opcode} slot {id}: {artifact}", () => {
                var code = new List<byte>();
                if (opcode == DreamProcOpcode.CreateListEnumerator) ECreate(code, id);
                else if (opcode is DreamProcOpcode.Enumerate or DreamProcOpcode.EnumerateNoAssign) {
                    var jump = EEnumerate(code, id, opcode == DreamProcOpcode.Enumerate); EPatch(code, jump, code.Count);
                } else { EOp(code, opcode); EInt(code, id); }
                EEnd(code);
                var runtime = EnumWire(code);
                Throws(() => runtime.InvokeGlobal("test_enum_wire", DmValue.Null), "slot must be in 0..15");
            }));

    tests.Add(($"unsupported associative/type/range enumerators remain guarded: {artifact}", () => {
        foreach (var opcode in new[] { DreamProcOpcode.EnumerateAssoc, DreamProcOpcode.CreateTypeEnumerator, DreamProcOpcode.CreateRangeEnumerator }) {
            var code = new List<byte>(); EOp(code, opcode); EInt(code, 0);
            if (opcode == DreamProcOpcode.EnumerateAssoc) {
                code.Add(10); EInt(code, enumGlobal); code.Add(10); EInt(code, enumGlobal);
                var jump = code.Count; EInt(code, 0); EPatch(code, jump, code.Count);
            }
            EEnd(code);
            var runtime = EnumWire(code);
            Throws(() => runtime.InvokeGlobal("test_enum_wire", DmValue.Null), $"Opcode {opcode}");
        }
    }));
    tests.Add(($"enumerator failure jumps require instruction boundaries: {artifact}", () => {
        var code = new List<byte>(); ECreate(code, 0);
        var jump = EEnumerate(code, 0); EPatch(code, jump, 1); EEnd(code);
        Throws(() => EnumWire(code), "instruction boundary");
    }));
    tests.Add(($"snapshot allocations aggregate and copy work is bounded: {artifact}", () => {
        var code = new List<byte>(); ECreate(code, 0); ECreate(code, 1); EEnd(code);
        var runtime = EnumWire(code);
        var source = EnumList(Enumerable.Repeat(new DmValue(1f), 60_000).ToArray());
        Throws(() => runtime.InvokeGlobal("test_enum_wire", new DmValue(source)), "List allocation budget");
        Check(source.Values.Count == 60_000 && runtime.GetGlobal("enum_last").IsNull, "Failed snapshot changed input or ran body.");
        code = []; ECreate(code, 0); EEnd(code);
        var cheap = EnumWire(code, 250);
        Throws(() => cheap.InvokeGlobal("test_enum_wire", new DmValue(source)), "Instruction budget exhausted during list enumeration snapshot");
        var boundary = EnumWire(code);
        boundary.InvokeGlobal("test_enum_wire", new DmValue(EnumList(Enumerable.Repeat(new DmValue(1f), 99_999).ToArray())));
        Throws(() => boundary.InvokeGlobal("test_enum_wire", new DmValue(EnumList(Enumerable.Repeat(new DmValue(1f), 100_000).ToArray()))), "List allocation budget");
        boundary.InvokeGlobal("test_enum_wire", new DmValue(EnumList(1)));
        Check(boundary.PendingThreads == 0, "Snapshot public-boundary reset failed.");
    }));
}


foreach (var artifact in new[] { semanticsPath, optimizedPath }) {
    JsonNode InitialJson() {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var index = Array.FindIndex(json["Globals"]!["Names"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray(), n => n == "initial_result");
        var code = new List<byte> {
            (byte)DreamProcOpcode.PushReferenceValue, 8, 0,
            (byte)DreamProcOpcode.PushReferenceValue, 8, 1,
            (byte)DreamProcOpcode.Initial, (byte)DreamProcOpcode.AssignNoPush, 10
        };
        code.AddRange(BitConverter.GetBytes(index));
        code.Add((byte)DreamProcOpcode.PushNull); code.Add((byte)DreamProcOpcode.Return);
        var proc = json["Procs"]!.AsArray().Single(p => p!["Name"]!.GetValue<string>() == "test_initial_wire")!;
        proc["Bytecode"] = Convert.ToBase64String(code.ToArray()); proc["SourceInfo"] = new JsonArray();
        return json;
    }
    tests.Add(($"initial preserves declared inheritance/null despite current instance mutation: {artifact}", () => {
        var json = InitialJson();
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        runtime.InvokeGlobal("test_initial_allocate");
        var instance = (DmObject)runtime.GetGlobal("initial_owner").Value!;
        Check(instance.Variables["items"].Value is DmList, "Fixture must have executed a per-instance list initializer.");
        instance.Variables["scalar"] = 99;
        runtime.InvokeGlobal("test_initial", new DmValue(instance));
        Check(runtime.GetGlobal("initial_result").Number == 7, "Initial read current instance state.");
        instance.Variables.Clear();
        instance.Variables["type"] = new DmValue(new DmTypeReference(0, "/"));
        instance.Variables["never_declared"] = 22;
        runtime.InvokeGlobal("test_initial", new DmValue(instance));
        Check(runtime.GetGlobal("initial_result").Number == 7, "Host Clear/metadata spoof changed original declared value.");
        var type = new DmValue(new DmTypeReference(instance.TypeId, instance.TypePath));
        runtime.InvokeGlobal("test_initial", type);
        Check(runtime.GetGlobal("initial_result").Number == 7, "Type owner did not use inherited declarations.");
        foreach (var key in new[] { "nullable", "never_declared" }) {
            runtime.InvokeGlobal("test_initial_wire", new DmValue(instance), key);
            Check(runtime.GetGlobal("initial_result").IsNull, "Explicit child null/missing field used current state or ancestor fallback.");
        }
        Throws(() => runtime.InvokeGlobal("test_initial_wire", new DmValue(instance), "items"), "ambiguous executable initializer");
        runtime.InvokeGlobal("test_initial_wire", type, "type_value");
        Check(runtime.GetGlobal("initial_result").Value is DmTypeReference value && value.Path == "/datum/initial_parent", "Inherited type default changed.");
        runtime.InvokeGlobal("test_initial_wire", type, "resource_value");
        Check(runtime.GetGlobal("initial_result").Value is DmResource, "Inherited immutable resource default changed.");
        runtime.InvokeGlobal("test_initial_wire", DmValue.Null, "scalar");
        Check(runtime.GetGlobal("initial_result").IsNull, "Null owner must return null for a string field.");
    }));
    tests.Add(($"initial never executes initializers or validates unrelated default values: {artifact}", () => {
        var json = InitialJson();
        var id = TypeId(json, "/datum/initial_effect");
        var variables = json["Types"]![id]!["Variables"]!;
        variables["unrelated"] = new JsonObject { ["type"] = 3, ["values"] = new JsonArray() };
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        var type = new DmValue(new DmTypeReference(id, "/datum/initial_effect"));
        runtime.InvokeGlobal("test_initial", type);
        Check(runtime.GetGlobal("initial_result").Number == 11, "Targeted query converted unrelated mutable defaults.");
        Throws(() => runtime.InvokeGlobal("test_initial_wire", type, "effect"), "ambiguous executable initializer");
        Check(runtime.GetGlobal("initial_result").Number == 11 && runtime.Logs.Count == 0 && runtime.PendingThreads == 0,
            "Initial executed an effectful initializer, fabricated null, or replaced the prior result.");
        Throws(() => runtime.InvokeGlobal("test_initial_wire", type, "unrelated"), "Compiler value kind 3");
        Check(runtime.Logs.Count == 0, "Rejected mutable default produced effects.");
    }));
    tests.Add(($"initial static guards respect instance precedence and root-global noninheritance: {artifact}", () => {
        var json = InitialJson();
        var id = TypeId(json, "/datum/initial_parent/child");
        var globals = json["Globals"]!["Names"]!.AsArray();
        var index = Array.FindIndex(globals.Select(n => n!.GetValue<string>()).ToArray(), n => n == "initial_result");
        json["Types"]![0]!["GlobalVariables"] ??= new JsonObject();
        json["Types"]![0]!["GlobalVariables"]!["root_only"] = index;
        json["Types"]![id]!["GlobalVariables"] ??= new JsonObject();
        json["Types"]![id]!["GlobalVariables"]!["scalar"] = index;
        json["Types"]![id]!["Variables"]!.AsObject().Remove("scalar");
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        var type = new DmValue(new DmTypeReference(id, "/datum/initial_parent/child"));
        Throws(() => runtime.InvokeGlobal("test_initial_wire", type, "shared"), "static/global field");
        runtime.InvokeGlobal("test_initial", type);
        Check(runtime.GetGlobal("initial_result").Number == 4, "Derived static mapping incorrectly shadowed inherited instance Variables.");
        runtime.InvokeGlobal("test_initial_wire", type, "root_only");
        Check(runtime.GetGlobal("initial_result").IsNull, "Root global was incorrectly inherited.");
        Throws(() => runtime.InvokeGlobal("test_initial_wire", new DmValue(new DmTypeReference(0, "/")), "root_only"), "static/global field");
    }));
    tests.Add(($"initial rejects native/meta/numeric-index and invalid owner/key forms: {artifact}", () => {
        var json = InitialJson();
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        var type = new DmValue(new DmTypeReference(TypeId(json, "/datum/initial_parent"), "/datum/initial_parent"));
        foreach (var name in new[] { "type", "parent_type", "vars", "tag" })
            Throws(() => runtime.InvokeGlobal("test_initial_wire", type, name), "native/metadata");
        foreach (var (path, field) in new[] { ("/atom", "name"), ("/atom", "text"), ("/atom", "density"), ("/world", "maxx"), ("/list", "len"), ("/dm_filter", "x"), ("/pixloc", "x") })
            Throws(() => runtime.InvokeGlobal("test_initial_wire", new DmValue(new DmTypeReference(TypeId(json, path), path)), field), "native/metadata");
        runtime.InvokeGlobal("test_initial", new DmValue(new DmTypeReference(TypeId(json, "/filter"), "/filter")));
        Check(runtime.GetGlobal("initial_result").Number == 13, "User /filter path was misclassified as native /dm_filter.");
        foreach (var primitive in new DmValue[] { 1, "text", DmValue.Null }) {
            runtime.InvokeGlobal("test_initial_wire", primitive, "scalar");
            Check(runtime.GetGlobal("initial_result").IsNull, "Native-compatible primitive owner did not return null.");
        }
        Throws(() => runtime.InvokeGlobal("test_initial_wire", type, 1), "numeric indexing");
        Throws(() => runtime.InvokeGlobal("test_initial_wire", DmValue.Null, DmValue.Null), "string field name");
        foreach (var owner in new DmValue[] { new(new DmList()), new(new DmAssocList()) })
            Throws(() => runtime.InvokeGlobal("test_initial_wire", owner, "scalar"), "type or object owner");
        Throws(() => runtime.InvokeGlobal("test_initial_wire", new DmValue(new DmTypeReference(-1, "/bad")), "scalar"), "invalid type identity");
        Throws(() => runtime.InvokeGlobal("test_initial_wire", new DmValue(new DmObject(int.MaxValue, "/bad")), "scalar"), "invalid type identity");
    }));
    foreach (var kind in new[] { 2, 3, 6 })
        tests.Add(($"initial rejects requested unsupported encoded default {kind}: {artifact}", () => {
            var json = InitialJson();
            var id = TypeId(json, "/datum/initial_effect");
            var raw = new JsonObject { ["type"] = kind };
            if (kind == 2) raw["value"] = 0; else raw["values"] = new JsonArray();
            json["Types"]![id]!["Variables"]!["unsupported"] = raw;
            var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
            Throws(() => runtime.InvokeGlobal("test_initial_wire", new DmValue(new DmTypeReference(id, "/datum/initial_effect")), "unsupported"), $"Compiler value kind {kind}");
        }));
    tests.Add(($"initial evaluates its compiled owner expression exactly once: {artifact}", () => {
        var json = InitialJson(); var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        runtime.InvokeGlobal("test_initial_allocate");
        var instance = (DmObject)runtime.GetGlobal("initial_owner").Value!; instance.Variables["scalar"] = 99;
        runtime.InvokeGlobal("test_initial_owner_evaluation", new DmValue(instance));
        Check(runtime.GetGlobal("initial_result").Number == 7 && runtime.Logs.Select(x => x.Text).SequenceEqual(new[] { "initial-owner-evaluated" }),
            "Initial skipped/repeated owner evaluation or read its mutable current field.");
        runtime.InvokeGlobal("test_initial_owner_evaluation", DmValue.Null);
        Check(runtime.GetGlobal("initial_result").IsNull && runtime.Logs.Count == 2, "Null owner bypassed or repeated its expression side effect.");
    }));
    tests.Add(($"initial bounds shared-prefix field lookup and long query names: {artifact}", () => {
        var json = InitialJson(); var id = TypeId(json, "/datum/initial_effect"); var fields = json["Types"]![id]!["Variables"]!;
        var prefix = new string('q', 128);
        for (var i = 0; i < 32; i++) fields[prefix + i.ToString("D2")] = i;
        var project = CompiledProject.Parse(json.ToJsonString()); var type = new DmValue(new DmTypeReference(id, "/datum/initial_effect"));
        var limited = new DmRuntime(project) { InstructionBudget = 1000 }; limited.Boot();
        limited.InvokeGlobal("test_initial", type);
        Throws(() => limited.InvokeGlobal("test_initial_wire", type, prefix + "31"), "Instruction budget exhausted during initial ancestry lookup");
        Check(limited.GetGlobal("initial_result").Number == 11 && limited.Logs.Count == 0, "Field scan failure replaced prior result or ran an initializer.");
        var normal = new DmRuntime(project); normal.Boot(); normal.InvokeGlobal("test_initial_wire", type, prefix + "31");
        Check(normal.GetGlobal("initial_result").Number == 31, "Normal-budget exact field lookup changed.");
        var shortBudget = new DmRuntime(project) { InstructionBudget = 64 }; shortBudget.Boot();
        var longName = new string('z', 512);
        try { shortBudget.InvokeGlobal("test_initial_wire", type, longName); throw new Exception("Expected query budget failure."); }
        catch (CompatibilityException e) {
            Check(e.Message.Contains("Instruction budget exhausted during initial ancestry lookup", StringComparison.Ordinal) && !e.Message.Contains(longName, StringComparison.Ordinal),
                "Long-query guard echoed text or failed outside the intended budget.");
        }
    }));
    tests.Add(($"initial bounds selected default decoding independently of query length: {artifact}", () => {
        foreach (var form in new[] { "text", "resource", "wide-resource" }) {
            var json = InitialJson(); var id = TypeId(json, "/datum/initial_effect"); var text = new string('x', 2048) + "é😀";
            JsonNode selected;
            if (form == "text") selected = JsonValue.Create(text)!;
            else {
                var tagged = new JsonObject();
                if (form == "wide-resource") for (var i = 0; i < 64; i++) tagged["padding_" + i] = new string('p', 32);
                tagged["type"] = 0; tagged["resourcePath"] = form == "resource" ? text : "short.dmi"; selected = tagged;
            }
            json["Types"]![id]!["Variables"]!["large"] = selected;
            var project = CompiledProject.Parse(json.ToJsonString()); var type = new DmValue(new DmTypeReference(id, "/datum/initial_effect"));
            var limited = new DmRuntime(project) { InstructionBudget = 512 }; limited.Boot(); limited.InvokeGlobal("test_initial", type);
            Throws(() => limited.InvokeGlobal("test_initial_wire", type, "large"), "Instruction budget exhausted during initial ancestry lookup");
            Check(limited.GetGlobal("initial_result").Number == 11 && limited.Logs.Count == 0 && limited.PendingThreads == 0,
                "Selected JSON decoding failure changed prior output or ran effects.");
            var normal = new DmRuntime(project); normal.Boot(); normal.InvokeGlobal("test_initial_wire", type, "large");
            var result = normal.GetGlobal("initial_result");
            Check(form == "text" ? result.Value is string actual && actual == text : result.Value is DmResource resource && resource.Path == (form == "resource" ? text : "short.dmi"),
                "Normal-budget selected default decoding changed.");
        }
    }));
    tests.Add(($"initial ambiguous null guard follows declaring initializer rather than whole ancestry: {artifact}", () => {
        var json = InitialJson(); var parent = TypeId(json, "/datum/initial_parent"); var child = TypeId(json, "/datum/initial_parent/child");
        Check(json["Types"]![parent]!["InitProc"] is not null && json["Types"]![child]!["InitProc"] is null,
            "Fixture must distinguish own initializer from inherited initializer.");
        json["Types"]![parent]!["Variables"]!["literal_null"] = null;
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        var type = new DmValue(new DmTypeReference(child, "/datum/initial_parent/child"));
        runtime.InvokeGlobal("test_initial", type);
        foreach (var field in new[] { "items", "literal_null" })
            Throws(() => runtime.InvokeGlobal("test_initial_wire", type, field), "ambiguous executable initializer");
        Check(runtime.GetGlobal("initial_result").Number == 7 && runtime.Logs.Count == 0, "Ambiguous null guard executed or published a value.");
        runtime.InvokeGlobal("test_initial_wire", type, "nullable");
        Check(runtime.GetGlobal("initial_result").IsNull, "A child constant null was incorrectly rejected due to its parent's unrelated initializer.");
        runtime.InvokeGlobal("test_initial_wire", type, "missing_constant");
        Check(runtime.GetGlobal("initial_result").IsNull, "Missing field was confused with a serialized initializer placeholder.");
    }));
    tests.Add(($"initial ancestry work is bounded without partially publishing a result: {artifact}", () => {
        var json = InitialJson();
        var types = json["Types"]!.AsArray();
        var parent = TypeId(json, "/datum");
        for (var depth = 0; depth < 50; depth++) {
            var id = types.Count;
            types.Add(new JsonObject { ["Path"] = $"/datum/initial_deep_{depth}", ["Parent"] = parent, ["Variables"] = new JsonObject { ["scalar"] = 1 } });
            parent = id;
        }
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())) { InstructionBudget = 32 }; runtime.Boot();
        Throws(() => runtime.InvokeGlobal("test_initial", new DmValue(new DmTypeReference(parent, "/datum/initial_deep_49"))),
            "Instruction budget exhausted during initial ancestry lookup");
        Check(runtime.GetGlobal("initial_result").IsNull, "Failed lookup published an incomplete value.");
    }));
    tests.Add(($"static metadata remains optional and invalid mappings fail during load: {artifact}", () => {
        var json = InitialJson();
        foreach (var type in json["Types"]!.AsArray()) type!.AsObject().Remove("GlobalVariables");
        _ = CompiledProject.Parse(json.ToJsonString());
        var id = TypeId(json, "/datum/initial_parent");
        foreach (var (name, index) in new[] { ("bad", -1), ("bad", json["Globals"]!["GlobalCount"]!.GetValue<int>()), ("", 0) }) {
            json["Types"]![id]!["GlobalVariables"] = new JsonObject { [name] = index };
            Throws(() => CompiledProject.Parse(json.ToJsonString()), "invalid static/global variable mapping");
        }
    }));
}

var movableInitPath = args.Length > 7 ? args[7] : "build/movable-init.json";
var movableInitOptimizedPath = args.Length > 8 ? args[8] : "build/movable-init-optimized.json";
foreach (var artifact in new[] { movableInitPath, movableInitOptimizedPath }) {
    tests.Add(($"movable literal initialization is deferred and fresh: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact));
        var objects = runtime.MapCells.SelectMany(c => c.Entities).ToArray();
        Check(objects.Length == 4 && objects.All(o => o.Variables["items"].IsNull), "Movable initializer ran during map loading.");
        Check(runtime.Logs.Count == 0 && runtime.PendingThreads == 0, "Load produced callbacks or scheduled work.");
        // Model an earlier callback changing a published eager identity: its initializer
        // must still execute at its own phase and replace this placeholder.
        objects[0].Variables["items"] = 123;
        runtime.Boot();
        Check(runtime.Logs.Select(l => l.Text).SequenceEqual(new[] { "area", "turf", "turf", "obj=1", "obj=1", "obj=9", "nulled", "world" }),
            "Initializer/New ordering or deferred scheduling changed.");
        Check(objects.All(o => o.Variables["new_count"].Number == 1 && o.Variables["loc_seen"].Number == 1), "New count or location argument changed.");
        Check(objects.Take(3).All(o => o.Variables["usr_seen"].Number == 1), "Map root usr must be null.");
        var first = (DmList)objects[0].Variables["items"].Value!;
        var second = (DmList)objects[1].Variables["items"].Value!;
        Check(!ReferenceEquals(first, second) && !ReferenceEquals(first.Values[1].Value, second.Values[1].Value), "Inherited lists share instance state.");
        ((DmList)first.Values[1].Value!).Values[0] = 99;
        Check(((DmList)second.Values[1].Value!).Values[0].Number == 2, "Nested list mutation leaked.");
        Check(objects[3].Variables["items"].IsNull, "Constant child override lost to inherited initialization.");
        Check(objects.Select(o => o.Variables["empty"].Value).Distinct().Count() == 4, "Empty lists share state.");
        var keyed = (DmList)objects[0].Variables["keyed"].Value!;
        Check(keyed.Values.Count == 2 && ((DmList)keyed.Get("a").Value!).Values[0].Number == 4, "Named associations or duplicate keys changed.");
        Check(keyed.Values[1].Value is DmList && keyed.Get(keyed.Values[1]).Value is DmTypeReference, "List key identity/type value lost.");
        var matrix = (DmList)objects[0].Variables["sized"].Value!;
        Check(matrix.Values.Count == 2 && !ReferenceEquals(matrix.Values[0].Value, matrix.Values[1].Value), "Dimension rows alias.");
        Check(matrix.Values.All(v => v.Value is DmList row && row.Values.Count == 3 && row.Values.All(x => x.IsNull)), "Dimension shape/null leaves changed.");
        runtime.AdvanceBy(1);
        Check(runtime.Logs.TakeLast(3).Select(l => l.Text).SequenceEqual(new[] { "awake=1", "awake=1", "awake=9" }), "Movable sleep continuation changed.");
    }));
    tests.Add(($"ordinary associative constructor preserves ordered entries: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        runtime.InvokeGlobal("literal_lists");
        var list = (DmList)runtime.GetGlobal("result").Value!;
        Check(list.Values.Select(v => v.ToString()).SequenceEqual(new[] { "replaced", "plain", "null-value", "grown", "plain" }), "Mixed key/value entry order changed.");
        Check(list.Get("a").Number == 2, "Numeric replacement incorrectly removed old association.");
        runtime.InvokeGlobal("bare_null_key");
        var namedNull = (DmList)runtime.GetGlobal("result").Value!;
        Check(namedNull.Values.Single().ToString() == "null" && namedNull.Get("null").ToString() == "named-null", "Compiler bare null key must remain a named string key.");
        runtime.InvokeGlobal("fractional_list_keys");
        list = (DmList)runtime.GetGlobal("result").Value!;
        Check(list.Get(1.9f).ToString() == "changed" && list.Get(2.9f).ToString() == "second", "Numeric constructor/read indices must truncate.");
        list.Set(1.9f, "write");
        Check(list.Get(1).ToString() == "write", "Numeric list writes must truncate.");
        foreach (var proc in new[] { "assoc_zero", "assoc_gap" }) Throws(() => runtime.InvokeGlobal(proc), "list index out of bounds");
        foreach (var number in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.MaxValue })
            Throws(() => runtime.InvokeGlobal("assoc_number", new DmValue(number)), "out-of-range list size/index");
    }));
    tests.Add(($"dimensioned constructors coerce values and bound aggregate work: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        runtime.InvokeGlobal("dimension_sizes", 2.9f, 3.9f);
        var list = (DmList)runtime.GetGlobal("result").Value!;
        Check(list.Values.Count == 2 && list.Values.All(v => ((DmList)v.Value!).Values.Count == 3), "Dimensions do not truncate.");
        runtime.InvokeGlobal("dimension_sizes", 2, -3);
        list = (DmList)runtime.GetGlobal("result").Value!;
        Check(list.Values.Count == 2 && list.Values.All(v => ((DmList)v.Value!).Values.Count == 0), "Multidimension negative size must become zero.");
        runtime.InvokeGlobal("dimension_sizes", "bad", 3);
        Check(((DmList)runtime.GetGlobal("result").Value!).Values.Count == 0, "Nonnumeric dimension must become zero.");
        runtime.InvokeGlobal("single_dimension", "bad");
        Check(((DmList)runtime.GetGlobal("result").Value!).Values.Count == 0, "Nonnumeric single dimension must be empty.");
        Throws(() => runtime.InvokeGlobal("single_dimension", -1), "Negative single-dimension");
        foreach (var number in new[] { float.NaN, float.PositiveInfinity, float.MaxValue })
            Throws(() => runtime.InvokeGlobal("single_dimension", new DmValue(number)), "out-of-range list size/index");
        Throws(() => runtime.InvokeGlobal("dimension_sizes", 1000, 1000), "allocation budget");
        Throws(() => runtime.InvokeGlobal("aggregate_lists"), "allocation budget");
        runtime.InvokeGlobal("single_dimension", 3);
        Check(((DmList)runtime.GetGlobal("result").Value!).Values.Count == 3, "Allocation budget did not reset for next invocation.");
    }));
    tests.Add(($"Boot retains list budget across deferred continuations: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var code = json["Procs"]!.AsArray().Single(p => p!["Name"]!.GetValue<string>() == "boot_allocation_budget")!["Bytecode"]!.DeepClone();
        var worldId = TypeId(json, "/world");
        var worldNew = json["Procs"]!.AsArray().Last(p => p!["Name"]!.GetValue<string>() == "New" && p["OwningTypeId"]!.GetValue<int>() == worldId)!;
        worldNew["Bytecode"] = code;
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
        Throws(runtime.Boot, "allocation budget");
        runtime.InvokeGlobal("single_dimension", 3);
        Check(((DmList)runtime.GetGlobal("result").Value!).Values.Count == 3, "Next public execution boundary failed to reset budget.");
    }));
    foreach (var unsafeType in new[] { "/obj/unsafe_helper", "/obj/unsafe_sleep", "/obj/unsafe_read", "/obj/unsafe_native", "/obj/unsafe_new", "/obj/local/unsafe_child" })
        tests.Add(($"mapped initializer preflight rejects {unsafeType}: {artifact}", () => {
            var json = JsonNode.Parse(File.ReadAllText(artifact))!;
            // Last instance is unsafe: validation must finish before any Boot effects.
            json["Maps"]![0]!["CellDefinitions"]!["b"]!["Objects"]![1]!["Type"] = TypeId(json, unsafeType);
            try {
                _ = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
                throw new Exception("Unsupported movable initializer accepted.");
            } catch (CompatibilityException ex) {
                Check(ex.Message.Contains("Movable initializer") && ex.Message.Contains("movable-init.dm:"), "Missing source-located preflight diagnostic: " + ex.Message);
            }
        }));
}

var alistPath = args.Length > 9 ? args[9] : "build/alist.json";
var alistOptimizedPath = args.Length > 10 ? args[10] : "build/alist-optimized.json";
foreach (var artifact in new[] { alistPath, alistOptimizedPath }) {
    DmRuntime AlistRuntime() { var runtime = new DmRuntime(CompiledProject.Load(artifact)) { InstructionBudget = 2_000_000 }; runtime.Boot(); return runtime; }
    tests.Add(($"strict associative literals retain exact keys: {artifact}", () => {
        var runtime = AlistRuntime(); runtime.InvokeGlobal("key_literals");
        var list = (DmAssocList)runtime.GetGlobal("result").Value!;
        Check(list.Count == 6 && list.Get(0).ToString() == "updated" && list.Get(-1).ToString() == "negative", "Numeric keys were positional or duplicates changed length.");
        Check(list.Get(2.9f).ToString() == "fraction" && list.Get(2).IsNull, "Fractional key was truncated.");
        Check(list.Get(DmValue.Null).ToString() == "true-null" && list.Get("null").ToString() == "named-null", "True null and parser string-null keys collided.");
        Check(list.ContainsKey("empty") && list.Get("empty").IsNull && !list.ContainsKey("absent"), "Null-valued entry or absent key changed.");
        runtime.InvokeGlobal("lengths", new DmValue(list));
        Check(((DmList)runtime.GetGlobal("result").Value!).Values.All(v => v.Number == 6), "length/len dispatch lost strict list entries.");
        runtime.InvokeGlobal("exact_index", new DmValue(list), 2.9f);
        Check(runtime.GetGlobal("result").ToString() == "fraction", "Strict index read used ordinary positional coercion.");
        runtime.InvokeGlobal("index_update", new DmValue(list), 0, 7);
        runtime.InvokeGlobal("separate_index_update", new DmValue(list), 0);
        Throws(() => runtime.InvokeGlobal("compound_index", new DmValue(list), 0), "Compound indexed/field assignment");
        Check(runtime.GetGlobal("result").Number == 8 && list.Count == 6, "Reference-index update/read or duplicate assignment changed.");
    }));
    tests.Add(($"strict numeric keys preserve infinities NaN and signed zero: {artifact}", () => {
        var runtime = AlistRuntime();
        runtime.InvokeGlobal("numeric_keys", new DmValue(float.PositiveInfinity), new DmValue(float.NegativeInfinity), new DmValue(float.NaN));
        var list = (DmAssocList)runtime.GetGlobal("result").Value!;
        Check(list.Count == 3 && list.Get(new(float.PositiveInfinity)).Number == 1 && list.Get(new(float.NegativeInfinity)).Number == 2 &&
            list.Get(new(float.NaN)).Number == 3, "Nonfinite keys were rejected or conflated.");
        runtime.InvokeGlobal("numeric_keys", 0f, -0f, new DmValue(float.NaN));
        list = (DmAssocList)runtime.GetGlobal("result").Value!;
        Check(list.Count == 2 && list.Get(0).Number == 2, "Signed zero equality differs from pinned value equality.");
        runtime.InvokeGlobal("index_update", new DmValue(list), new DmValue(float.NaN), 9);
        Check(list.Count == 2 && list.Get(new(float.NaN)).Number == 9, "Repeated NaN key did not replace its value.");
    }));
    tests.Add(($"strict list object and collection keys use reference identity: {artifact}", () => {
        var runtime = AlistRuntime(); runtime.InvokeGlobal("identity_keys");
        var list = (DmAssocList)runtime.GetGlobal("result").Value!;
        Check(list.Count == 4 && list.Get(runtime.GetGlobal("key_one")).Number == 1 && list.Get(runtime.GetGlobal("key_two")).Number == 2 &&
            list.Get(runtime.GetGlobal("strict_one")).Number == 3 && list.Get(runtime.GetGlobal("strict_two")).Number == 4, "Equal-content collection keys collided.");
        runtime.InvokeGlobal("object_keys");
        list = (DmAssocList)runtime.GetGlobal("result").Value!;
        Check(list.Count == 2 && list.Get(runtime.GetGlobal("key_one")).Number == 1 && list.Get(runtime.GetGlobal("key_two")).Number == 2, "Datum keys lost identity.");
        runtime.InvokeGlobal("value_properties");
        Check(((DmList)runtime.GetGlobal("result").Value!).Values.Select(v => v.Number).SequenceEqual(new float[] { 1, 0, 1, 0, 0 }), "Strict lists lost identity equality, truthiness or empty length.");
    }));
    tests.Add(($"strict inherited mutable defaults run per instance at Boot: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact));
        var objects = runtime.MapCells.SelectMany(c => c.Entities).ToArray();
        Check(objects.All(o => o.Variables["items"].IsNull), "Strict initializer ran before Boot.");
        runtime.Boot();
        var first = (DmAssocList)objects[0].Variables["items"].Value!;
        var second = (DmAssocList)objects[1].Variables["items"].Value!;
        Check(!ReferenceEquals(first, second) && !ReferenceEquals(first.Get(0).Value, second.Get(0).Value), "Strict/nested list defaults are shared.");
        ((DmList)first.Get(0).Value!).Values[0] = 77;
        Check(((DmList)second.Get(0).Value!).Values[0].Number == 1, "Nested mutation leaked.");
        Check(((DmList)((DmAssocList)objects[2].Variables["items"].Value!).Get(0).Value!).Values[0].Number == 9 &&
            objects[3].Variables["items"].IsNull, "Child initializer override order changed.");
        Check(objects.All(o => o.Variables["new_count"].Number == 1) && objects.Select(o => o.Variables["empty"].Value).Distinct().Count() == 4, "New counts or fresh empty defaults changed.");
    }));
    foreach (var (proc, error) in new[] {
        ("type_guard", "alist.type"), ("islist_guard", "islist"), ("istype_guard", "not implemented"),
        ("string_guard", "stringification"), ("output_guard", "stringification"),
        ("operator_guard", "Expected a DM number"), ("enumeration_guard", "not implemented"),
        ("native_guard", "non-object receiver"), ("new_guard", "native/atom"),
        ("len_write_guard", "Mutation of alist.len"), ("type_write_guard", "Mutation of alist.type")
    }) tests.Add(($"strict unsupported operation stays explicit {proc}: {artifact}", () => {
        var runtime = AlistRuntime();
        Throws(() => runtime.InvokeGlobal(proc), error);
    }));
    tests.Add(($"strict list insertion budget charges new keys only: {artifact}", () => {
        var runtime = AlistRuntime();
        Throws(() => runtime.InvokeGlobal("growth_budget", 1), "allocation budget");
        var list = (DmAssocList)runtime.GetGlobal("result").Value!;
        Check(list.Count == 49_999 && list.Get(49_999).Number == 49_999 && !list.ContainsKey(50_000), "Rejected insertion mutated the list or escaped the budget.");
        runtime.InvokeGlobal("overwrite_budget", 1);
        list = (DmAssocList)runtime.GetGlobal("result").Value!;
        Check(list.Count == 1 && list.Get(0).Number == 60_000, "Overwriting an existing key consumed new-key budget.");
    }));
    foreach (var count in new[] { -1, 1, int.MaxValue })
        tests.Add(($"strict malformed pair count is rejected {count}: {artifact}", () => {
            var json = JsonNode.Parse(File.ReadAllText(artifact))!;
            var proc = json["Procs"]!.AsArray().Single(p => p!["Name"]!.GetValue<string>() == "probe")!;
            proc["Bytecode"] = Convert.ToBase64String(new[] { (byte)DreamProcOpcode.CreateStrictAssociativeList }.Concat(BitConverter.GetBytes(count)).Append((byte)DreamProcOpcode.Return).ToArray());
            var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
            Throws(() => runtime.InvokeGlobal("probe"), "strict associative list pair count");
        }));
    tests.Add(($"strict constructor allocation is bounded before materialization: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        using var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(bytes, System.Text.Encoding.UTF8, true)) {
            writer.Write((byte)DreamProcOpcode.PushNFloats); writer.Write(100_000);
            for (var i = 0; i < 100_000; i++) writer.Write(0f);
            writer.Write((byte)DreamProcOpcode.CreateStrictAssociativeList); writer.Write(50_000);
            writer.Write((byte)DreamProcOpcode.Return);
        }
        json["Procs"]!.AsArray().Single(p => p!["Name"]!.GetValue<string>() == "probe")!["Bytecode"] = Convert.ToBase64String(bytes.ToArray());
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        Throws(() => runtime.InvokeGlobal("probe"), "allocation budget");
    }));
    tests.Add(($"strict reference-index read dispatch stays distinct: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var globalIndex = json["Globals"]!["Names"]!.AsArray().Select((name, index) => (name, index)).Single(p => p.name!.GetValue<string>() == "result").index;
        var code = new List<byte> {
            (byte)DreamProcOpcode.PushReferenceValue, 8, 0,
            (byte)DreamProcOpcode.PushReferenceValue, 8, 1,
            (byte)DreamProcOpcode.PushReferenceValue, 7,
            (byte)DreamProcOpcode.AssignNoPush, 10
        };
        code.AddRange(BitConverter.GetBytes(globalIndex));
        code.Add((byte)DreamProcOpcode.PushNull); code.Add((byte)DreamProcOpcode.Return);
        json["Procs"]!.AsArray().Single(p => p!["Name"]!.GetValue<string>() == "probe")!["Bytecode"] = Convert.ToBase64String(code.ToArray());
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        var list = new DmAssocList(); list.Set(2.9f, 91);
        runtime.InvokeGlobal("probe", new DmValue(list), 2.9f);
        Check(runtime.GetGlobal("result").Number == 91, "Reference kind7 used ordinary list indexing.");
    }));
    tests.Add(($"strict truncated pair operand stays rejected by loader: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        json["Procs"]!.AsArray().Single(p => p!["Name"]!.GetValue<string>() == "probe")!["Bytecode"] =
            Convert.ToBase64String(new byte[] { (byte)DreamProcOpcode.CreateStrictAssociativeList, 1 });
        Throws(() => CompiledProject.Parse(json.ToJsonString()), "truncated");
    }));
    foreach (var type in new[] { "/obj/unsafe_alist_helper", "/obj/unsafe_alist_read", "/obj/unsafe_alist_native" })
        tests.Add(($"strict initializer does not widen effect permission {type}: {artifact}", () => {
            var json = JsonNode.Parse(File.ReadAllText(artifact))!;
            json["Maps"]![0]!["CellDefinitions"]!["b"]!["Objects"]![1]!["Type"] = TypeId(json, type);
            Throws(() => new DmRuntime(CompiledProject.Parse(json.ToJsonString())), "Movable initializer");
        }));
    foreach (var referenceKind in new byte[] { 10, 13 })
        tests.Add(($"optimized null assignment cannot widen initializer writes {referenceKind}: {artifact}", () => {
            var json = JsonNode.Parse(File.ReadAllText(artifact))!;
            var id = referenceKind == 10
                ? json["Globals"]!["Names"]!.AsArray().Select((name, index) => (name, index)).Single(p => p.name!.GetValue<string>() == "result").index
                : json["Strings"]!.AsArray().Select((name, index) => (name, index)).Single(p => p.name!.GetValue<string>() == "type").index;
            var init = json["Types"]![TypeId(json, "/obj/holder")]!["InitProc"]!.GetValue<int>();
            var code = new List<byte> { (byte)DreamProcOpcode.NullRef, referenceKind };
            code.AddRange(BitConverter.GetBytes(id)); code.Add((byte)DreamProcOpcode.PushNull); code.Add((byte)DreamProcOpcode.Return);
            json["Procs"]![init]!["Bytecode"] = Convert.ToBase64String(code.ToArray());
            Throws(() => new DmRuntime(CompiledProject.Parse(json.ToJsonString())),
                referenceKind == 10 ? "own user variables" : "native/metadata assignment");
        }));
    tests.Add(($"strict tagged compiler constant stays out of shared defaults: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        json["Types"]![TypeId(json, "/obj/holder")]!["Variables"]!["items"] = new JsonObject { ["type"] = 6, ["values"] = new JsonArray() };
        Throws(() => new DmRuntime(CompiledProject.Parse(json.ToJsonString())), "Compiler value kind 6");
    }));
}

var entityOverridePath = args.Length > 11 ? args[11] : "build/entity-overrides.json";
var entityOverrideOptimizedPath = args.Length > 12 ? args[12] : "build/entity-overrides-optimized.json";
foreach (var artifact in new[] { entityOverridePath, entityOverrideOptimizedPath }) {

    tests.Add(($"native atom predicates classify retained map objects and compiled subtypes: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
        runtime.Boot();

        DmValue ObjectOf(string path) => new(new DmObject(TypeId(json, path), path));
        void Results(DmValue value, params float[] expected) {
            runtime.InvokeGlobal("test_atom_predicates", value);
            var result = (DmList)runtime.GetGlobal("predicate_result").Value!;
            Check(result.Values.Count == expected.Length, "Unexpected native predicate result count.");
            for (var i = 0; i < expected.Length; i++)
                Check(result.Values[i].Value is float n && n == expected[i],
                    $"Predicate {i} returned the wrong numeric result for {value.Value?.GetType().Name}.");
        }

        var cell = runtime.MapCells.First(c => c.Entities.Count != 0);
        var placed = cell.Entities[0];
        // Result order follows the DM fixture: turf, area, mob, obj, loc, movable.
        Results(new DmValue(cell.Turf), 1, 0, 0, 0, 1, 0);
        Results(new DmValue(cell.Area), 0, 1, 0, 0, 1, 0);
        Results(new DmValue(placed), 0, 0, 0, 1, 1, 1);
        runtime.InvokeGlobal("test_turf_location", new DmValue(placed));
        Check(runtime.GetGlobal("predicate_result").Value is 1f, "isturf did not recognize a movable's actual location.");
        Results(ObjectOf("/mob"), 0, 0, 1, 0, 1, 1);
        Results(ObjectOf("/atom/movable/predicate_standalone"), 0, 0, 0, 1, 1, 1);
        Results(ObjectOf("/datum/predicate_redirected"), 0, 0, 0, 1, 1, 1);
        foreach (var other in new DmValue[] { DmValue.Null, 1, "/turf", new(new DmList()), new(new DmAssocList()),
                 new(new DmResource("icons/sign.dmi")), new(runtime.World),
                 ObjectOf("/datum"), new(new DmTypeReference(TypeId(json, "/turf"), "/turf")) })
            Results(other, 0, 0, 0, 0, 0, 0);
    }));
    tests.Add(($"native atom predicate limits and invalid identities precede assignment: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        json["Maps"] = new JsonArray();
        var types = json["Types"]!.AsArray();
        var parent = TypeId(json, "/turf");
        for (int i = 0; i < 192; i++) {
            types.Add(new JsonObject { ["Path"] = $"/turf/check_{i}", ["Parent"] = parent });
            parent = types.Count - 1;
        }
        var widePath = "/turf/" + new string('x', 512);
        var wideId = types.Count;
        types.Add(new JsonObject { ["Path"] = widePath, ["Parent"] = TypeId(json, "/turf") });
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())) { InstructionBudget = 80 };
        runtime.Boot();
        void Reject(DmValue value, string reason) {
            Throws(() => runtime.InvokeGlobal("test_turf_predicate", value), reason);
            Check(runtime.GetGlobal("predicate_result").Value is 17f, "Failed predicate changed its destination.");
        }
        Reject(new DmValue(new DmObject(parent, "/turf/check_191")), "budget exhausted during isturf");
        Reject(new DmValue(new DmObject(wideId, widePath)), "budget exhausted during isturf");
        Reject(new DmValue(new DmObject(-1, "/turf")), "identity");
        Reject(new DmValue(new DmObject(TypeId(json, "/turf"), "/area")), "identity");
        Reject(new DmValue(new DmTypeReference(int.MaxValue, "/turf")), "identity");
        Reject(new DmValue(new DmTypeReference(TypeId(json, "/turf"), "/area")), "identity");
        Reject(new DmValue(new object()), "not implemented");
        Reject(new DmValue(new DmObject(TypeId(json, "/atom"), "/atom")), "not implemented");
        runtime.InvokeGlobal("test_turf_predicate", DmValue.Null);
        Check(runtime.GetGlobal("predicate_result").Value is 0f, "A fresh call did not recover after rejection.");
    }));
    tests.Add(($"atom predicate calls require a single positional argument: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        json["Maps"] = new JsonArray();
        var proc = json["Procs"]!.AsArray().Single(p => p!["Name"]!.GetValue<string>() == "test_turf_predicate")!;
        var code = Convert.FromBase64String(proc["Bytecode"]!.GetValue<string>());
        Check(code[3] == (byte)DreamProcOpcode.Call && code[4] == 11 && code[9] == 1 && BitConverter.ToInt32(code, 10) == 1,
            "The pinned unary fixture did not compile to a one-argument global Call.");
        var id = BitConverter.ToInt32(code, 5);
        Check(json["Procs"]![id]!["Name"]!.GetValue<string>() == "isturf", "Fixture Call selected a different global.");
        foreach (var (mode, count) in new[] { (0, 0), (4, 0), (1, int.MaxValue) }) {
            var invalid = (byte[])code.Clone();
            invalid[9] = (byte)mode;
            BitConverter.GetBytes(count).CopyTo(invalid, 10);
            proc["Bytecode"] = Convert.ToBase64String(invalid);
            var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
            runtime.Boot();
            Throws(() => runtime.InvokeGlobal("test_turf_predicate", DmValue.Null), "one positional");
            Throws(() => runtime.InvokeGlobal("test_turf_predicate_pair", DmValue.Null, DmValue.Null), "one positional");
            Check(runtime.GetGlobal("predicate_result").Value is 17f, "An invalid native call assigned a result.");
        }
    }));
    tests.Add(($"atom predicates recognize only the pinned native global declaration: {artifact}", () => {
        foreach (var alteration in new[] { "source", "arguments", "owner", "unlisted", "duplicate", "executable" }) {
            var json = JsonNode.Parse(File.ReadAllText(artifact))!;
            json["Maps"] = new JsonArray();
            var procs = json["Procs"]!.AsArray();
            var proc = procs.Single(p => p!["Name"]!.GetValue<string>() == "isturf")!;
            var globals = json["GlobalProcs"]!.AsArray();
            var id = procs.IndexOf(proc);
            switch (alteration) {
                case "source": proc["SourceInfo"] = new JsonArray(new JsonObject { ["Offset"] = 0, ["Line"] = 1 }); break;
                case "arguments": proc["Arguments"]![0]!["Name"] = "different"; break;
                case "owner": proc["OwningTypeId"] = TypeId(json, "/datum/predicate_plain"); break;
                case "unlisted": globals.RemoveAt(globals.Select(v => v!.GetValue<int>()).ToList().IndexOf(id)); break;
                case "duplicate": globals.Add(procs.Count); procs.Add(proc.DeepClone()); break;
                case "executable": proc["Bytecode"] = Convert.ToBase64String([(byte)DreamProcOpcode.ReturnFloat, .. BitConverter.GetBytes(37f)]); break;
            }
            var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
            runtime.Boot();
            if (alteration == "executable") {
                runtime.InvokeGlobal("test_turf_predicate", DmValue.Null);
                Check(runtime.GetGlobal("predicate_result").Value is 37f, "Native binding intercepted executable game code.");
            } else {
                Throws(() => runtime.InvokeGlobal("test_turf_predicate", DmValue.Null), "not implemented");
                Check(runtime.GetGlobal("predicate_result").Value is 17f, "Unbound empty stub silently assigned a result.");
            }
        }
    }));

    JsonNode OffsetMap() {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var map = json["Maps"]![0]!;
        map["MaxX"] = 4;
        map["MaxY"] = 2;
        var block = map["Blocks"]![0]!;
        block["Width"] = 4;
        block["Height"] = 2;
        block["Cells"] = new JsonArray("0", "1", "2", "3", "4", "5", "6", "7");
        return json;
    }

    tests.Add(($"mapped pixel offsets agree in New, later reads and entity snapshots without shifting tile coordinates: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Parse(OffsetMap().ToJsonString()));
        // DMM order runs across the upper row first. Cell "0" contains an
        // overridden marker next to an unmodified same-type peer.
        (int X, int Y, int Px, int Py)[] expected = [
            (1, 2, 4, 8), (1, 2, 13, -11), (2, 2, -7, -11), (3, 2, 13, 3), (4, 2, 0, 0),
            (1, 1, 0, 0), (2, 1, 0, -12), (3, 1, 6, 0), (4, 1, 4, -3)
        ];
        var entities = runtime.MapEntities;
        var placements = runtime.MapCells.OrderByDescending(cell => cell.Y).ThenBy(cell => cell.X)
            .SelectMany(cell => cell.Entities.Select(obj => (cell, obj))).ToArray();
        Check(entities.Count == expected.Length && placements.Length == expected.Length &&
            placements.Select(p => p.obj).Distinct().Count() == expected.Length &&
            placements.All(p => p.obj.Variables["birth_px"].IsNull && p.obj.Variables["birth_py"].IsNull),
            "Marker construction coalesced objects or invoked New early.");
        Check(entities.Select(e => (e.X, e.Y, e.PixelX, e.PixelY)).SequenceEqual(expected) &&
            entities.All(e => e.Z == 1) && entities.Select(e => e.Type).SequenceEqual(placements.Select(p => p.obj.TypePath)),
            "The initial snapshot changed offset, tile, type or DMM object order.");
        runtime.Boot();
        for (var i = 0; i < placements.Length; i++) {
            var (cell, obj) = placements[i];
            var (x, y, px, py) = expected[i];
            Check(obj.Variables["birth_px"].Value is float bx && bx == px &&
                obj.Variables["birth_py"].Value is float by && by == py &&
                obj.Variables["birth_x"].Number == x && obj.Variables["birth_y"].Number == y && obj.Variables["birth_z"].Number == 1 &&
                ReferenceEquals(obj.Variables["birth_turf"].Value, cell.Turf) && obj.Variables["where_matches"].IsTruthy,
                "New observed a different offset, tile or loc.");
            runtime.InvokeGlobal("read_offsets", new DmValue(obj));
            Check(runtime.GetGlobal("observed_px").Value is float rx && rx == px &&
                runtime.GetGlobal("observed_py").Value is float ry && ry == py, "A later DM read disagreed with New.");
        }
        var first = new DmValue(placements[0].obj);
        Throws(() => runtime.InvokeGlobal("write_offset_x", first), "Mutation of map atom.pixel_x");
        Throws(() => runtime.InvokeGlobal("write_offset_y", first), "Mutation of map atom.pixel_y");
        Throws(() => runtime.InvokeGlobal("initial_offset", first), "initial native/metadata field");
        Throws(() => runtime.InvokeGlobal("read_offsets", new DmValue(placements[0].cell.Turf)), "Map atom.pixel_x");
        Throws(() => runtime.InvokeGlobal("read_offset_y", new DmValue(placements[0].cell.Area)), "Map atom.pixel_y");
        Check(entities.Select(e => (e.X, e.Y, e.PixelX, e.PixelY)).SequenceEqual(expected),
            "A callback or rejected write changed the placement snapshot.");
    }));

    tests.Add(($"mapped pixel offsets truncate and saturate on both axes: {artifact}", () => {
        (float Raw, int Seen)[] cases = [
            (-0.5f, 0), (0.5f, 0), (-1.75f, -1), (1.75f, 1), (32766, 32766),
            (32767, 32767), (-32767, -32767), (-32768, -32767), (32768, 32767),
            (-32768.75f, -32767), (32768.75f, 32767), (float.MinValue, -32767), (float.MaxValue, 32767)
        ];
        var json = OffsetMap();
        var map = json["Maps"]![0]!;
        var definitions = map["CellDefinitions"]!;
        var keys = new JsonArray();
        for (var i = 0; i < cases.Length; i++) {
            var key = "pair" + i;
            var cell = definitions["7"]!.DeepClone();
            var overrides = cell["Objects"]![0]!["VarOverrides"]!;
            overrides["pixel_x"] = cases[i].Raw;
            overrides["pixel_y"] = cases[^(i + 1)].Raw;
            definitions[key] = cell;
            keys.Add(key);
        }
        map["MaxX"] = keys.Count;
        map["MaxY"] = 1;
        var block = map["Blocks"]![0]!;
        block["Width"] = keys.Count;
        block["Height"] = 1;
        block["Cells"] = keys;
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
        runtime.Boot();
        for (var i = 0; i < cases.Length; i++) {
            var seen = (cases[i].Seen, cases[^(i + 1)].Seen);
            var entity = runtime.MapEntities[i];
            var marker = runtime.MapCells[i].Entities[0];
            Check((entity.PixelX, entity.PixelY) == seen &&
                BitConverter.SingleToInt32Bits(marker.Variables["birth_px"].Number) == BitConverter.SingleToInt32Bits(seen.Item1) &&
                BitConverter.SingleToInt32Bits(marker.Variables["birth_py"].Number) == BitConverter.SingleToInt32Bits(seen.Item2),
                "Placed offset saturation, truncation or signed-zero handling changed.");
        }

        var declared = OffsetMap();
        var defaults = declared["Types"]![TypeId(declared, "/obj/offset_marker/shifted")]!["Variables"]!;
        defaults["pixel_x"] = float.MaxValue;
        defaults["pixel_y"] = float.MinValue;
        var inherited = new DmRuntime(CompiledProject.Parse(declared.ToJsonString()));
        inherited.Boot();
        // The second marker in DMM cell "0" inherits both axes from its parent type.
        var snapshot = inherited.MapEntities[1];
        var peer = inherited.MapCells.Single(c => c.X == 1 && c.Y == 2).Entities[1];
        Check((snapshot.PixelX, snapshot.PixelY) == (32767, -32767) &&
            peer.Variables["birth_px"].Number == 32767 && peer.Variables["birth_py"].Number == -32767,
            "An inherited extreme offset disagreed between the snapshot and constructor.");
    }));

    tests.Add(($"mapped pixel offsets fail explicitly for unsupported shapes on either axis: {artifact}", () => {
        foreach (var field in new[] { "pixel_x", "pixel_y" }) {
            foreach (var raw in new JsonNode[] { JsonValue.Create("4")!, JsonNode.Parse("1e99")!,
                new JsonObject { ["type"] = 0, ["resourcePath"] = "unused.dmi" },
                new JsonObject { ["type"] = 1, ["value"] = 0 }, new JsonObject { ["type"] = 4 } }) {
                var json = OffsetMap();
                json["Maps"]![0]!["CellDefinitions"]!["0"]!["Objects"]![0]!["VarOverrides"]![field] = raw;
                Throws(() => new DmStartupSession(CompiledProject.Parse(json.ToJsonString())), $"Map {field} requires a finite number or null");
            }
            foreach (var raw in new JsonNode?[] { null, JsonValue.Create("4"), JsonNode.Parse("1e99") }) {
                var json = OffsetMap();
                // Cell "7" overrides both axes. A placement cannot conceal an invalid inherited declaration.
                json["Maps"]![0]!["Blocks"]![0]!["Cells"] = new JsonArray("7", "7", "7", "7", "7", "7", "7", "7");
                json["Types"]![TypeId(json, "/obj/offset_marker/shifted")]!["Variables"]![field] = raw;
                Throws(() => new DmStartupSession(CompiledProject.Parse(json.ToJsonString())), $"Map {field} declaration requires a finite number");
            }
        }
    }));

    tests.Add(($"mapped pixel offsets preserve native and const write guards and startup bounds: {artifact}", () => {
        foreach (var field in new[] { "pixel_x", "pixel_y" }) {
            var constant = OffsetMap();
            constant["Types"]![TypeId(constant, "/obj/offset_marker/shifted")]!["ConstVariables"] = new JsonArray(field);
            Throws(() => new DmStartupSession(CompiledProject.Parse(constant.ToJsonString())), "const field override");
            var oversized = OffsetMap();
            oversized["Maps"]![0]!["CellDefinitions"]!["0"]!["Objects"]![0]!["VarOverrides"]![field] =
                new string('x', DmRuntime.DefaultInstructionBudget);
            Throws(() => new DmStartupSession(CompiledProject.Parse(oversized.ToJsonString())), $"Map {field} work budget exhausted");
        }
        var mixed = OffsetMap();
        var turf = TypeId(mixed, "/turf");
        mixed["Types"]![turf]!["Parent"] = TypeId(mixed, "/atom/movable");
        mixed["Maps"]![0]!["CellDefinitions"]!["0"]!["Objects"]![0]!["Type"] = turf;
        Throws(() => new DmStartupSession(CompiledProject.Parse(mixed.ToJsonString())), "declared pixel_x on a mapped movable atom");
        var adjacent = OffsetMap();
        adjacent["Maps"]![0]!["CellDefinitions"]!["0"]!["Objects"]![0]!["VarOverrides"]!["pixel_z"] = 1;
        Throws(() => new DmStartupSession(CompiledProject.Parse(adjacent.ToJsonString())), "native field override is not implemented");
        using var token = new CancellationTokenSource();
        using var cancelled = new DmStartupSession(CompiledProject.Parse(OffsetMap().ToJsonString()), cancellationToken: token.Token);
        token.Cancel();
        StartupError<OperationCanceledException>(() => cancelled.Advance());
        StartupError<InvalidOperationException>(() => cancelled.Advance());
    }));

    JsonNode DirectionMap() {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        json["Maps"]![0]!["Blocks"]![0]!["Cells"] = new JsonArray("s", "t", "u", "v", "w", "u", "v");
        return json;
    }
    JsonNode DirectionOverrides(JsonNode map) => map["Maps"]![0]!["CellDefinitions"]!["s"]!["Objects"]![0]!["VarOverrides"]!;

    tests.Add(($"mapped dir agrees in New, later DM reads and authoritative entity snapshots: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Parse(DirectionMap().ToJsonString()));
        var cells = runtime.MapCells;
        var markers = cells.SelectMany(cell => cell.Entities).ToArray();
        // The first cell contains both an overridden marker and a same-type sibling.
        // Null and zero DMM inputs leave the inherited NORTHWEST direction intact.
        int[] expected = [4, 9, 9, 9, 2, 9, 9, 2];
        int[] xs = [1, 1, 2, 3, 4, 5, 6, 7];
        Check(markers.Length == expected.Length && markers.Distinct().Count() == expected.Length &&
            markers.All(obj => obj.Variables["direction_at_new"].IsNull), "A placed marker shared identity or called New during construction.");
        var entities = runtime.MapEntities;
        var (x, y, z, type) = new MapEntity(1, 2, 3, "/obj");
        Check((x, y, z, type) == (1, 2, 3, "/obj"), "The existing map entity construction or deconstruction contract changed.");
        Check(entities.Select(e => e.Direction).SequenceEqual(expected) && entities.Select(e => e.X).SequenceEqual(xs) &&
            entities.All(e => e.Y == 1 && e.Z == 1) && entities.Select(e => e.Type).SequenceEqual(markers.Select(obj => obj.TypePath)),
            "The authoritative map lost a direction, position or entity ordering during construction.");
        runtime.Boot();
        for (var i = 0; i < markers.Length; i++) {
            Check(markers[i].Variables["direction_at_new"].Value is float seen && seen == expected[i] &&
                markers[i].Variables["where_at_new"].IsTruthy, "Mapped New observed the wrong direction or location.");
            runtime.InvokeGlobal("read_direction", new DmValue(markers[i]));
            Check(runtime.GetGlobal("observed_direction").Value is float direction && direction == expected[i],
                "DM observed the wrong direction after New.");
        }
        Throws(() => runtime.InvokeGlobal("write_direction", new DmValue(markers[0])), "Mutation of map atom.dir");
        Throws(() => runtime.InvokeGlobal("initial_direction", new DmValue(markers[0])), "initial native/metadata field");
        Throws(() => runtime.InvokeGlobal("read_direction", new DmValue(cells[0].Turf)), "Map atom.dir");
        Throws(() => runtime.InvokeGlobal("read_direction", new DmValue(cells[0].Area)), "Map atom.dir");
        Check(runtime.MapEntities.Select(e => e.Direction).SequenceEqual(expected), "The direction snapshot changed after New or a rejected write.");
        runtime.InvokeGlobal("read_direction", new DmValue(markers[0]));
        Check(runtime.GetGlobal("observed_direction").Number == 4, "The rejected write changed the mapped instance.");
    }));

    tests.Add(($"mapped dir normalizes declarations separately from placed numeric values: {artifact}", () => {
        // Both native builds distinguish type-declaration compass values from
        // the positive byte values a DMM override may actually store.
        (float Raw, int Placed, int Declared)[] cases = [
            (0, 9, 2), (0.5f, 9, 2), (1.5f, 1, 1), (2, 2, 2), (3, 3, 2), (4, 4, 4),
            (5, 5, 5), (6, 6, 6), (7, 7, 2), (8.75f, 8, 8), (9, 9, 9), (10, 10, 10),
            (15, 15, 2), (32, 32, 2), (254, 254, 2), (255.75f, 255, 2), (256, 255, 2),
            (1e10f, 255, 2), (float.MaxValue, 255, 2)
        ];
        var json = DirectionMap();
        var map = json["Maps"]![0]!;
        var definitions = map["CellDefinitions"]!;
        var cells = new JsonArray();
        var placements = cases.Select(c => (c.Raw, c.Placed)).Concat([(-0.5f, 9), (-2.75f, 9), (float.MinValue, 9)]).ToArray();
        foreach (var (raw, _) in placements) {
            var key = "dir" + cells.Count;
            var cell = definitions["t"]!.DeepClone();
            cell["Objects"]![0]!["VarOverrides"]!["dir"] = raw;
            definitions[key] = cell;
            cells.Add(key);
        }
        map["MaxX"] = cells.Count;
        map["Blocks"]![0]!["Width"] = cells.Count;
        map["Blocks"]![0]!["Cells"] = cells;
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
        runtime.Boot();
        var placed = placements.Select(c => c.Item2).ToArray();
        Check(runtime.MapEntities.Select(e => e.Direction).SequenceEqual(placed) &&
            runtime.MapCells.Select(c => c.Entities[0].Variables["direction_at_new"].Number).SequenceEqual(placed.Select(n => (float)n)),
            "Map override normalization disagreed with the native snapshot or New observations.");

        var declared = DirectionMap();
        var child = declared["Types"]![TypeId(declared, "/obj/direction_marker/angled/child")]!;
        foreach (var (raw, _, expected) in cases) {
            child["Variables"] = new JsonObject { ["dir"] = raw };
            var withDefault = new DmRuntime(CompiledProject.Parse(declared.ToJsonString()));
            withDefault.Boot();
            // Cell 3 has an omitted DMM override. Its type declaration sits on a child of NORTHWEST.
            Check(withDefault.MapEntities[3].Direction == expected &&
                withDefault.MapCells[2].Entities[0].Variables["direction_at_new"].Number == expected,
                "Child type direction was not normalized from its own declaration.");
        }
    }));

    tests.Add(($"mapped dir rejects unsupported DMM shapes and invalid type defaults: {artifact}", () => {
        foreach (var raw in new JsonNode[] { JsonValue.Create("EAST")!, JsonNode.Parse("1e99")!,
            new JsonObject { ["type"] = 0, ["resourcePath"] = "unused.dmi" },
            new JsonObject { ["type"] = 1, ["value"] = 0 }, new JsonObject { ["type"] = 4 } }) {
            var json = DirectionMap();
            DirectionOverrides(json)["dir"] = raw;
            Throws(() => new DmStartupSession(CompiledProject.Parse(json.ToJsonString())), "Map dir requires a finite number or null");
        }
        foreach (var raw in new JsonNode?[] { null, JsonValue.Create(-0.5f), JsonValue.Create("NORTH"), JsonNode.Parse("1e99") }) {
            var json = DirectionMap();
            var map = json["Maps"]![0]!;
            // Every placed marker has a valid explicit override. Its malformed declaration must still fail.
            map["CellDefinitions"]!["s"]!["Objects"]!.AsArray().RemoveAt(1);
            map["Blocks"]![0]!["Cells"] = new JsonArray("s", "s", "s", "s", "s", "s", "s");
            json["Types"]![TypeId(json, "/obj/direction_marker/angled")]!["Variables"]!["dir"] = raw;
            Throws(() => new DmStartupSession(CompiledProject.Parse(json.ToJsonString())), "Map dir declaration requires a finite nonnegative number");
        }
    }));

    tests.Add(($"mapped dir rejects const overrides and mixed native roles before publication: {artifact}", () => {
        var constant = DirectionMap();
        constant["Types"]![TypeId(constant, "/obj/direction_marker/angled")]!["ConstVariables"] = new JsonArray("dir");
        Throws(() => new DmStartupSession(CompiledProject.Parse(constant.ToJsonString())), "const field override");
        var mixed = DirectionMap();
        var turf = TypeId(mixed, "/turf");
        mixed["Types"]![turf]!["Parent"] = TypeId(mixed, "/atom/movable");
        mixed["Maps"]![0]!["CellDefinitions"]!["s"]!["Objects"]![0]!["Type"] = turf;
        Throws(() => new DmStartupSession(CompiledProject.Parse(mixed.ToJsonString())), "declared dir on a mapped movable atom");
    }));

    tests.Add(($"mapped dir meters override bytes and honors startup cancellation: {artifact}", () => {
        var oversized = DirectionMap();
        DirectionOverrides(oversized)["dir"] = new string('x', DmRuntime.DefaultInstructionBudget);
        Throws(() => new DmStartupSession(CompiledProject.Parse(oversized.ToJsonString())), "Map dir work budget exhausted");
        using var token = new CancellationTokenSource();
        using var abandoned = new DmStartupSession(CompiledProject.Parse(DirectionMap().ToJsonString()), cancellationToken: token.Token);
        token.Cancel();
        StartupError<OperationCanceledException>(() => abandoned.Advance());
        StartupError<InvalidOperationException>(() => abandoned.Advance());
    }));

    JsonNode DescriptionMap() {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        json["Maps"]![0]!["Blocks"]![0]!["Cells"] = new JsonArray("o", "p", "q", "r", "o", "q", "r");
        return json;
    }
    JsonNode DescriptionOverrides(JsonNode map) => map["Maps"]![0]!["CellDefinitions"]!["o"]!["Objects"]![0]!["VarOverrides"]!;

    tests.Add(($"mapped desc preserves text, explicit null and inherited defaults in New: {artifact}", () => {
        var json = DescriptionMap();
        var project = CompiledProject.Parse(json.ToJsonString());
        var runtime = new DmRuntime(project);
        var items = runtime.MapCells.Select(cell => cell.Entities[0]).ToArray();
        const string painted = "<b>café</b> &amp; 🌈";
        string?[] expected = [painted, "", null, "inherited description", painted, null, "inherited description"];
        Check(items.Distinct().Count() == items.Length && items.All(obj => Equals(obj.Variables["description_at_new"].Value, "before New")),
            "Placed items shared identity or called New during construction.");
        runtime.Boot();
        for (var i = 0; i < items.Length; i++) {
            Check(Equals(items[i].Variables["description_at_new"].Value, expected[i]), "New read a different description.");
            runtime.InvokeGlobal("read_description", new DmValue(items[i]));
            Check(Equals(runtime.GetGlobal("observed_description").Value, expected[i]), "A later DM field read changed a description.");
        }
        Throws(() => runtime.InvokeGlobal("write_description", new DmValue(items[0])), "Mutation of map atom.desc");
        Throws(() => runtime.InvokeGlobal("read_description", new DmValue(runtime.MapCells[0].Turf)), "Map atom.desc");
        Check(Equals(items[0].Variables["desc"].Value, painted) && Equals(items[3].Variables["desc"].Value, expected[3]),
            "A rejected mutation changed an item or its sibling.");

        json["Types"]![TypeId(json, "/obj/described_item")]!["Variables"]!["desc"] = null;
        var fresh = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
        fresh.Boot();
        Check(fresh.MapCells[3].Entities[0].Variables["description_at_new"].IsNull &&
            Equals(fresh.MapCells[1].Entities[0].Variables["description_at_new"].Value, ""),
            "A null inherited description or explicit empty override changed during startup.");
    }));

    tests.Add(($"mapped desc rejects unproven values, native roles and const overrides: {artifact}", () => {
        foreach (var value in new JsonNode[] { JsonValue.Create(37)!,
            new JsonObject { ["type"] = 0, ["resourcePath"] = "unused.dmi" },
            new JsonObject { ["type"] = 1, ["value"] = 0 }, new JsonObject { ["type"] = 3, ["values"] = new JsonArray("text") } }) {
            var json = DescriptionMap();
            DescriptionOverrides(json)["desc"] = value;
            Throws(() => new DmStartupSession(CompiledProject.Parse(json.ToJsonString())), "Map desc requires text or null");
        }
        foreach (var malformed in new JsonNode[] { JsonValue.Create(true)!, new JsonArray("text") }) {
            var json = DescriptionMap();
            DescriptionOverrides(json)["desc"] = malformed;
            Throws(() => CompiledProject.Parse(json.ToJsonString()), "map cell o.desc has an invalid tagged value");
        }
        var wrongDefault = DescriptionMap();
        wrongDefault["Types"]![TypeId(wrongDefault, "/obj/described_item")]!["Variables"]!["desc"] = 37;
        using var failed = new DmStartupSession(CompiledProject.Parse(wrongDefault.ToJsonString()));
        Check(failed.Advance() is null, "A partially constructed world was published.");
        Throws(() => failed.Advance(), "Map desc requires text or null");
        StartupError<InvalidOperationException>(() => failed.Advance());

        var constant = DescriptionMap();
        constant["Types"]![TypeId(constant, "/obj/described_item")]!["ConstVariables"] = new JsonArray("desc");
        Throws(() => new DmStartupSession(CompiledProject.Parse(constant.ToJsonString())), "const field override");
        var mixed = DescriptionMap();
        var turf = TypeId(mixed, "/turf");
        mixed["Types"]![turf]!["Parent"] = TypeId(mixed, "/atom/movable");
        mixed["Maps"]![0]!["CellDefinitions"]!["o"]!["Objects"]![0]!["Type"] = turf;
        Throws(() => new DmStartupSession(CompiledProject.Parse(mixed.ToJsonString())), "declared desc on a mapped movable atom");
        var adjacent = DescriptionMap();
        DescriptionOverrides(adjacent)["suffix"] = "unimplemented";
        Throws(() => new DmStartupSession(CompiledProject.Parse(adjacent.ToJsonString())), "native field override is not implemented");
    }));

    tests.Add(($"mapped desc rejects malformed compiler strings in overrides and inherited defaults: {artifact}", () => {
        foreach (var inherited in new[] { false, true }) {
            var json = DescriptionMap();
            var owner = inherited ? json["Types"]![TypeId(json, "/obj/described_item")]!["Variables"]! : DescriptionOverrides(json);
            owner["desc"] = "BAD_DESCRIPTION_ESCAPE";
            var malformed = json.ToJsonString().Replace("\"BAD_DESCRIPTION_ESCAPE\"", "\"\\uD800\"", StringComparison.Ordinal);
            Throws(() => new DmStartupSession(CompiledProject.Parse(malformed)), "Malformed compiler text");
        }
    }));

    tests.Add(($"mapped desc meters override bytes and first dictionary copy and honors cancellation: {artifact}", () => {
        var oversized = DescriptionMap();
        DescriptionOverrides(oversized)["desc"] = new string('d', DmRuntime.DefaultInstructionBudget);
        Throws(() => new DmStartupSession(CompiledProject.Parse(oversized.ToJsonString())), "Map desc work budget exhausted");
        var expensiveCopy = DescriptionMap();
        expensiveCopy["Types"]![TypeId(expensiveCopy, "/obj/described_item")]!["Variables"]![new string('f', DmRuntime.DefaultInstructionBudget)] = null;
        Throws(() => new DmStartupSession(CompiledProject.Parse(expensiveCopy.ToJsonString())), "Map desc work budget exhausted");
        using var token = new CancellationTokenSource();
        using var cancelled = new DmStartupSession(CompiledProject.Parse(DescriptionMap().ToJsonString()), cancellationToken: token.Token);
        token.Cancel();
        StartupError<OperationCanceledException>(() => cancelled.Advance());
        StartupError<InvalidOperationException>(() => cancelled.Advance());
    }));

    JsonNode VisibilityMap() {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        json["Maps"]![0]!["Blocks"]![0]!["Cells"] = new JsonArray("l", "m", "n", "l", "m", "n", "n");
        return json;
    }

    tests.Add(($"mapped invisibility is visible in New and isolated per movable: {artifact}", () => {
        var project = CompiledProject.Parse(VisibilityMap().ToJsonString());
        var runtime = new DmRuntime(project);
        var signs = runtime.MapCells.Select(cell => cell.Entities[0]).ToArray();
        float[] expected = [100, 0, 7, 100, 0, 7, 7];
        Check(signs.Select(obj => obj.Variables["invisibility"].Number).SequenceEqual(expected) &&
            signs.All(obj => obj.Variables["seen_at_new"].IsNull), "Mapped invisibility was applied late or New ran early.");
        runtime.Boot();
        Check(signs.Select(obj => obj.Variables["seen_at_new"].Number).SequenceEqual(expected),
            "Mapped New did not see each object's override or inherited default.");
        for (var i = 0; i < signs.Length; i++) {
            runtime.InvokeGlobal("read_invisibility", new DmValue(signs[i]));
            Check(runtime.GetGlobal("observed_invisibility").Number == expected[i], "A mapped object's invisibility changed after New.");
        }
        Throws(() => runtime.InvokeGlobal("write_invisibility", new DmValue(signs[0])), "Mutation of map atom.invisibility");
        Throws(() => runtime.InvokeGlobal("read_invisibility", new DmValue(runtime.MapCells[0].Turf)), "Map atom.invisibility");
        Check(signs[0].Variables["invisibility"].Number == 100 && signs[2].Variables["invisibility"].Number == 7,
            "A rejected assignment modified the sign or its sibling.");
        using var token = new CancellationTokenSource();
        using var cancelled = new DmStartupSession(project, cancellationToken: token.Token);
        token.Cancel();
        StartupError<OperationCanceledException>(() => cancelled.Advance());
        var fresh = new DmRuntime(project);
        Check(fresh.MapCells[2].Entities[0].Variables["invisibility"].Number == 7,
            "An earlier construction modified a later world's inherited invisibility.");
    }));

    tests.Add(($"DMM invisibility truncates fractional values and saturates signed endpoints: {artifact}", () => {
        // Pinned native maps truncate fractions and saturate even beyond signed 32-bit range.
        // The largest finite float inputs also guard against overflow in the host implementation.
        (float Raw, float Seen)[] cases = [
            (2.75f, 2), (-2.75f, -2), (127, 127), (-127, -127), (127.75f, 127),
            (-127.75f, -127), (128, 127), (-128, -127), (1000, 127), (1e10f, 127), (-1e10f, -127),
            (float.MaxValue, 127), (float.MinValue, -127)
        ];
        var json = VisibilityMap();
        var map = json["Maps"]![0]!;
        var definitions = map["CellDefinitions"]!;
        var block = map["Blocks"]![0]!;
        var cells = new JsonArray();
        foreach (var (raw, _) in cases) {
            var key = "edge" + cells.Count;
            var cell = definitions["l"]!.DeepClone();
            cell["Objects"]![0]!["VarOverrides"]!["invisibility"] = raw;
            definitions[key] = cell;
            cells.Add(key);
        }
        cells.Add("n");
        map["MaxX"] = cells.Count;
        block["Width"] = cells.Count;
        block["Cells"] = cells;
        foreach (var (rawDefault, seenDefault) in new[] { (0f, 0f), (2.75f, 2f), (101f, 101f) }) {
            json["Types"]![TypeId(json, "/obj/visibility_sign")]!["Variables"]!["invisibility"] = rawDefault;
            var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
            runtime.Boot();
            Check(runtime.MapCells.Select(cell => cell.Entities[0].Variables["seen_at_new"].Number)
                .SequenceEqual(cases.Select(pair => pair.Seen).Append(seenDefault)),
                "An inherited default or a mapped literal was normalized incorrectly.");
        }
    }));

    tests.Add(($"mapped invisibility reads negative zero as positive zero: {artifact}", () => {
        var json = VisibilityMap();
        json["Maps"]![0]!["CellDefinitions"]!["l"]!["Objects"]![0]!["VarOverrides"]!["invisibility"] = JsonNode.Parse("-0.0");
        json["Types"]![TypeId(json, "/obj/visibility_sign")]!["Variables"]!["invisibility"] = JsonNode.Parse("-0.0");
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
        runtime.Boot();
        foreach (var index in new[] { 0, 2 }) {
            var seen = runtime.MapCells[index].Entities[0].Variables["seen_at_new"].Number;
            Check(BitConverter.SingleToInt32Bits(seen) == 0, "DM observed a signed negative zero for mapped invisibility.");
        }
    }));

    tests.Add(($"map invisibility rejects unsupported values, const overrides and mixed roles: {artifact}", () => {
        foreach (var value in new JsonNode?[] { null, JsonValue.Create("100"),
            new JsonObject { ["type"] = 0, ["resourcePath"] = "unused.dmi" },
            new JsonObject { ["type"] = 1, ["value"] = 0 }, new JsonObject { ["type"] = 4 }, new JsonObject { ["type"] = 5 } }) {
            var json = VisibilityMap();
            json["Maps"]![0]!["CellDefinitions"]!["l"]!["Objects"]![0]!["VarOverrides"]!["invisibility"] = value;
            Throws(() => new DmStartupSession(CompiledProject.Parse(json.ToJsonString())), "Map invisibility requires a numeric literal");
        }
        var overflow = VisibilityMap();
        overflow["Maps"]![0]!["CellDefinitions"]!["l"]!["Objects"]![0]!["VarOverrides"]!["invisibility"] = JsonNode.Parse("1e99");
        Throws(() => new DmStartupSession(CompiledProject.Parse(overflow.ToJsonString())), "finite number");
        foreach (var invalidDefault in new[] { -2.75f, -0.5f, 101.5f, 102f }) {
            var json = VisibilityMap();
            json["Types"]![TypeId(json, "/obj/visibility_sign")]!["Variables"]!["invisibility"] = invalidDefault;
            var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
            Throws(runtime.Boot, "declared invisibility must be between 0 and 101");
        }
        var constant = VisibilityMap();
        constant["Types"]![TypeId(constant, "/obj/visibility_sign")]!["ConstVariables"] = new JsonArray("invisibility");
        Throws(() => new DmStartupSession(CompiledProject.Parse(constant.ToJsonString())), "const field override");
        var mixed = VisibilityMap();
        var turf = TypeId(mixed, "/turf");
        mixed["Types"]![turf]!["Parent"] = TypeId(mixed, "/atom/movable");
        mixed["Maps"]![0]!["CellDefinitions"]!["l"]!["Objects"]![0]!["Type"] = turf;
        Throws(() => new DmStartupSession(CompiledProject.Parse(mixed.ToJsonString())), "declared invisibility on a mapped movable atom");
    }));

    tests.Add(($"mapped invisibility charges the first variable dictionary materialization: {artifact}", () => {
        var json = VisibilityMap();
        var definition = json["Types"]![TypeId(json, "/obj/visibility_sign")]!;
        definition["Variables"]![new string('v', DmRuntime.DefaultInstructionBudget)] = null;
        Throws(() => new DmStartupSession(CompiledProject.Parse(json.ToJsonString())), "Map invisibility work budget exhausted");
    }));

    const string iconAsset = "icons/sign.dmi";
    (JsonNode Json, string Token, int Index) SignMap() {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var map = json["Maps"]![0]!;
        map["Blocks"]![0]!["Cells"] = new JsonArray("h", "i", "j", "k", "j", "j", "j");
        var token = map["CellDefinitions"]!["h"]!["Objects"]![0]!["VarOverrides"]!["icon"]!["resourcePath"]!.GetValue<string>();
        var index = Array.IndexOf(json["Resources"]!.AsArray().Select(value => value!.GetValue<string>()).ToArray(), token);
        Check(index >= 0 && token != iconAsset, "Expected a compiled resource token distinct from the canonical asset name.");
        return (json, token, index);
    }
    DmMapIconInventory Grant(CompiledProject project, string token, int index) =>
        new(project, new DmFileInventory([iconAsset]), [new DmMapIconBinding(index, token, iconAsset)]);

    tests.Add(($"mapped sign New sees its own DMI and state: {artifact}", () => {
        var (json, token, index) = SignMap();
        var project = CompiledProject.Parse(json.ToJsonString());
        var runtime = new DmRuntime(project, mapIcons: Grant(project, token, index));
        var signs = runtime.MapCells.Select(cell => cell.Entities[0]).ToArray();
        Check(signs[0].Variables["icon_seen"].IsNull && signs[1].Variables["icon_seen"].IsNull,
            "Mapped New executed before startup.");
        runtime.Boot();
        foreach (var i in new[] { 0, 1, 3 })
            Check(signs[i].Variables["icon_seen"].Value is DmResource resource && resource.Path == token &&
                signs[i].Variables["matched_literal"].Number == 1,
                "The approved DMM or inherited icon differed from the compiled resource literal in New.");
        Check(signs[0].Variables["state_seen"].ToString() == "left" && signs[1].Variables["state_seen"].ToString() == "right",
            "One DMI resource did not preserve each sign's own icon_state.");
        Check(signs[2].Variables["icon_seen"].IsNull && signs[2].Variables["matched_literal"].Number == 0,
            "A mapped override modified an unoverridden sibling's null icon.");
        Throws(() => runtime.InvokeGlobal("write_sign_icon", new DmValue(signs[0])), "Mutation of map atom.icon");
        Throws(() => runtime.InvokeGlobal("sign_file_query"), "fexists requires an explicitly configured");
        Throws(() => runtime.InvokeGlobal("sign_icon_text", new DmValue(signs[0])), "Stringification of a mapped DMI resource");
        var named = new DmObject(TypeId(json, "/datum"), "/datum");
        named.Variables["name"] = signs[0].Variables["icon_seen"];
        Throws(() => runtime.InvokeGlobal("output_object", new DmValue(named)), "Stringification of a mapped DMI resource");
        var otherProject = CompiledProject.Parse(json.ToJsonString());
        Throws(() => new DmStartupSession(otherProject, mapIcons: Grant(project, token, index)), "same compiled project");
    }));
    tests.Add(($"mapped icons require an exact tracked regular DMI grant: {artifact}", () => {
        var (json, token, index) = SignMap();
        var project = CompiledProject.Parse(json.ToJsonString());
        var binding = new DmMapIconBinding(index, token, iconAsset);
        var files = new DmFileInventory([iconAsset, "icons/other.dmi", "icons/note.txt"]);
        Throws(() => new DmStartupSession(project, fileInventory: files), "approved DMI resource");
        var noBindings = new DmMapIconInventory(project, files, []);
        Throws(() => new DmStartupSession(project, mapIcons: noBindings), "no approved inventory binding");
        foreach (var unavailable in new[] {
            new DmFileInventory([]), new DmFileInventory([], [iconAsset]), new DmFileInventory([iconAsset + "/child"])
        }) Throws(() => new DmMapIconInventory(project, unavailable, [binding]), "tracked regular asset");
        Throws(() => new DmMapIconInventory(project, files, [binding with { ResourceIndex = -1 }]), "index/token mismatch");
        Throws(() => new DmMapIconInventory(project, files, [binding with { ResourceToken = "other.dmi" }]), "index/token mismatch");
        Throws(() => new DmMapIconInventory(project, files, [binding with { InventoryPath = token }]), "path component");
        Throws(() => new DmMapIconInventory(project, files, [binding with { InventoryPath = "icons/note.txt" }]), ".dmi");
        Throws(() => new DmMapIconInventory(project, files, [binding, binding]), "Duplicate");
        Throws(() => new DmMapIconInventory(project, files, [binding, binding with { InventoryPath = "icons/other.dmi" }]), "Duplicate");
    }));
    DmIconContent SignContent() {
        using var fixture = typeof(Program).Assembly.GetManifestResourceStream("icon-fixture.dmi")
            ?? throw new Exception("Missing embedded DMI fixture.");
        var bytes = new byte[fixture.Length];
        fixture.ReadExactly(bytes);
        return new(bytes, 334, "465c1d7acc342b454e5531344f334fe83b63e407",
            "1b7bd7936b9ba68d80ae20c10e947e4a65a26519e55ce80b80cf13143da83f0e");
    }
    DmMapIconInventory GrantContent(CompiledProject project, string token, int index, DmIconContent content) =>
        new(project, new DmFileInventory([iconAsset]), [new DmMapIconBinding(index, token, iconAsset) { Content = content }]);

    tests.Add(($"resource-backed icons have distinct identity with independent instance state: {artifact}", () => {
        var (_, token, index) = SignMap();
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var id = TypeId(json, "/icon");
        var literal = json["Procs"]!.AsArray().Single(p => p!["Name"]!.GetValue<string>() == "construct_literal_icon")!;
        json["GlobalInitProc"] = literal.DeepClone();
        var project = CompiledProject.Parse(json.ToJsonString());
        var content = SignContent();
        var icons = GrantContent(project, token, index, content);
        Array.Clear(content.Bytes);
        using var session = new DmStartupSession(project, mapIcons: icons);
        Check(session.Advance() is null, "Startup published during icon initialization.");
        var runtime = session.Advance() ?? throw new Exception("Completed startup did not publish.");
        var first = runtime.GetGlobal("constructed_icon");
        Check(first.Value is DmObject { TypePath: "/icon" } a && a.TypeId == id &&
            a.Variables["type"].Value is DmTypeReference { Path: "/icon" }, "Literal did not create a /icon instance.");
        var kind = new DmValue(new DmTypeReference(id, "/icon"));
        runtime.InvokeGlobal("construct_dynamic_icon", kind, new DmValue(new DmResource(token)));
        var second = runtime.GetGlobal("constructed_icon");
        Check(second.Value is DmObject { TypePath: "/icon" } && !ReferenceEquals(first.Value, second.Value),
            "Two constructors shared a mutable icon or returned a static resource.");
        runtime.InvokeGlobal("construct_wrapped_icon");
        var wrapped = runtime.GetGlobal("constructed_icon");
        Check(wrapped.Value is DmObject { TypePath: "/icon" } && !ReferenceEquals(wrapped.Value, second.Value),
            "The standard icon(resource) wrapper did not create a fresh instance.");
        // The bytes are intentionally unavailable to DM. Check their ownership until a pixel operation is supported.
        var sourceProperty = typeof(DmObject).GetProperty("IconSource",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var source = sourceProperty.GetValue(first.Value)!;
        var bytes = source.GetType().GetProperty("Bytes",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetGetMethod(true)!
            .CreateDelegate<ReadIconBytes>(source);
        Check(ReferenceEquals(source, sourceProperty.GetValue(second.Value)) && bytes().SequenceEqual(SignContent().Bytes),
            "Icons did not share immutable verified bytes independent of the caller's buffer.");
        foreach (var (other, equal) in new[] { (first, 1f), (second, 0f), (new DmValue(new DmResource(token)), 0f) }) {
            runtime.InvokeGlobal("compare_constructed_icons", first, other);
            Check(runtime.GetGlobal("constructed_icon").Number == equal, "DM equality disagreed with icon identity.");
        }
        runtime.InvokeGlobal("label_constructed_icon", first, "alias write");
        Check(ReferenceEquals(runtime.GetGlobal("constructed_icon").Value, first.Value) &&
            ((DmObject)first.Value!).Variables["fixture_label"].ToString() == "alias write" &&
            ((DmObject)second.Value!).Variables["fixture_label"].ToString() == "fresh",
            "Mutation through a DM alias did not stay on its own icon.");
        Throws(() => runtime.InvokeGlobal("inspect_icon_width", first), "Width");
        Throws(() => runtime.InvokeGlobal("output_object", first), "Icon stringification");
        Throws(() => runtime.InvokeGlobal("read_icon_native_slot", first), "Native /icon field");
        Throws(() => runtime.InvokeGlobal("write_icon_native_slot", first), "Native /icon field");
        Throws(() => runtime.InvokeGlobal("call_icon_new", first), "New");
        Throws(() => runtime.InvokeGlobal("call_icon_del", first), "Del");
        Check(ReferenceEquals(runtime.GetGlobal("constructed_icon").Value, first.Value),
            "Unsupported icon method changed the caller's target.");
    }));
    tests.Add(($"resource-backed icon construction requires exact admitted content and argument shape: {artifact}", () => {
        var (_, token, index) = SignMap();
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var project = CompiledProject.Parse(json.ToJsonString());
        foreach (var grant in new[] { null, Grant(project, token, index) }) {
            var denied = new DmRuntime(project, mapIcons: grant);
            denied.Boot();
            Throws(() => denied.InvokeGlobal("construct_literal_icon"), "DMI");
            Check(denied.GetGlobal("constructed_icon").Value is 17f, "Denied creation published a result.");
        }
        var runtime = new DmRuntime(project, mapIcons: GrantContent(project, token, index, SignContent()));
        runtime.Boot();
        var kind = new DmValue(new DmTypeReference(TypeId(json, "/icon"), "/icon"));
        foreach (var value in new DmValue[] { DmValue.Null, 1, token })
            Throws(() => runtime.InvokeGlobal("construct_dynamic_icon", kind, value), "resource");
        Throws(() => runtime.InvokeGlobal("construct_dynamic_icon", kind, new DmValue(new DmResource(iconAsset))), "approved DMI content");
        Throws(() => runtime.InvokeGlobal("construct_icon_with_state"), "selectors");
        Throws(() => runtime.InvokeGlobal("construct_icon_with_zero"), "selectors");
        Throws(() => runtime.InvokeGlobal("construct_icon_with_extra", kind), "resource");
        var subtype = new DmValue(new DmTypeReference(TypeId(json, "/icon/fixture_subtype"), "/icon/fixture_subtype"));
        Throws(() => runtime.InvokeGlobal("construct_dynamic_icon", subtype, new DmValue(new DmResource(token))), "/icon/fixture_subtype");
        Check(runtime.GetGlobal("constructed_icon").Value is 17f, "An unimplemented constructor form returned a value.");
    }));
    tests.Add(($"icon construction charges lookup before publication and validates source evidence: {artifact}", () => {
        var (_, token, index) = SignMap();
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        json["Maps"] = new JsonArray();
        var project = CompiledProject.Parse(json.ToJsonString());
        var content = SignContent();
        Throws(() => GrantContent(project, token, index, content with { ByteLength = content.ByteLength + 1 }), "length");
        Throws(() => GrantContent(project, token, index, content with { BlobId = new string('0', 40) }), "digest");
        Throws(() => GrantContent(project, token, index, content with { Sha256 = new string('0', 64) }), "digest");
        var icons = GrantContent(project, token, index, content);
        var limited = new DmRuntime(project, mapIcons: icons) { InstructionBudget = 16 };
        limited.Boot();
        Throws(() => limited.InvokeGlobal("construct_literal_icon"), "budget");
        Check(limited.GetGlobal("constructed_icon").Value is 17f, "Insufficient work leaked an icon result.");
        Throws(() => new DmStartupSession(CompiledProject.Parse(json.ToJsonString()), mapIcons: icons), "same compiled project");
    }));
    tests.Add(($"resource-backed icon cannot skip an executable initializer or replacement New: {artifact}", () => {
        var (_, token, index) = SignMap();
        foreach (var initializer in new[] { false, true }) {
            var json = JsonNode.Parse(File.ReadAllText(artifact))!;
            var iconId = TypeId(json, "/icon");
            var icon = json["Types"]![iconId]!;
            var procs = json["Procs"]!.AsArray();
            var ctor = procs.Single(p => p!["Name"]!.GetValue<string>() == "New" && p["OwningTypeId"]!.GetValue<int>() == iconId)!;
            if (initializer) {
                var init = procs.First(p => p!["Name"]!.GetValue<string>() == "<init>" && p["Bytecode"] is not null)!;
                var replacement = init.DeepClone();
                replacement["OwningTypeId"] = iconId;
                icon["InitProc"] = procs.Count;
                procs.Add(replacement);
            } else {
                ctor["Bytecode"] = Convert.ToBase64String([(byte)DreamProcOpcode.ReturnFloat, 0, 0, 0, 0]);
            }
            var project = CompiledProject.Parse(json.ToJsonString());
            var runtime = new DmRuntime(project, mapIcons: GrantContent(project, token, index, SignContent()));
            runtime.Boot();
            Throws(() => runtime.InvokeGlobal("construct_literal_icon"), initializer ? "initializ" : "New");
            Check(runtime.GetGlobal("constructed_icon").Value is 17f, "A replaced native hook returned an incomplete icon.");
        }
    }));
    tests.Add(($"incomplete optional resource tables cannot grant icons: {artifact}", () => {
        var good = JsonNode.Parse(File.ReadAllText(artifact))!;
        var token = good["Resources"]![0]!.GetValue<string>();
        var binding = new DmMapIconBinding(0, token, iconAsset);
        foreach (var invalid in new JsonNode[] {
            new JsonArray(token, new JsonObject { ["nested"] = new JsonArray("value") }, "later.dmi"),
            new JsonArray(token, new string('x', DmFileInventory.MaximumPathLength + 1)),
            new JsonObject { ["nested"] = new JsonArray(token) }
        }) {
            var json = good.DeepClone();
            json["Resources"] = invalid;
            var project = CompiledProject.Parse(json.ToJsonString());
            var unrelated = new DmRuntime(project);
            unrelated.Boot();
            Check(unrelated.MapCells.Count == 7, "An unused resource table changed the map.");
            Throws(() => new DmMapIconInventory(project, new DmFileInventory([iconAsset]), [binding]),
                "available compiler resource table");
        }
        Throws(() => CompiledProject.Parse("{\"Resources\":[[1],"), "Invalid OpenDream compiler JSON");
    }));
    tests.Add(($"mapped icon rejects unsupported values and ancestry before publication: {artifact}", () => {
        var (original, token, index) = SignMap();
        foreach (var raw in new JsonNode?[] {
            null, JsonValue.Create(37), JsonValue.Create("icons/sign.dmi"),
            new JsonObject { ["type"] = 1, ["value"] = 0 },
            new JsonObject { ["type"] = 0, ["resourcePath"] = token, ["extra"] = 1 }
        }) {
            var json = original.DeepClone();
            json["Maps"]![0]!["CellDefinitions"]!["h"]!["Objects"]![0]!["VarOverrides"]!["icon"] = raw;
            var project = CompiledProject.Parse(json.ToJsonString());
            Throws(() => new DmStartupSession(project, mapIcons: Grant(project, token, index)), "requires a tagged DMI resource");
        }
        foreach (var invalid in new[] { new JsonObject { ["type"] = 0 }, new JsonObject { ["type"] = 0, ["resourcePath"] = null } }) {
            var json = original.DeepClone();
            json["Maps"]![0]!["CellDefinitions"]!["h"]!["Objects"]![0]!["VarOverrides"]!["icon"] = invalid;
            Throws(() => CompiledProject.Parse(json.ToJsonString()), "null or invalid resource path");
        }
        var tooLong = original.DeepClone();
        tooLong["Maps"]![0]!["CellDefinitions"]!["h"]!["Objects"]![0]!["VarOverrides"]!["icon"]!["resourcePath"] =
            new string('x', 6 * DmFileInventory.MaximumPathLength + 3);
        var oversized = CompiledProject.Parse(tooLong.ToJsonString());
        Throws(() => new DmStartupSession(oversized, mapIcons: Grant(oversized, token, index)), "compiler token length");
        foreach (var detached in new[] { false, true }) {
            var json = original.DeepClone();
            var sign = json["Types"]![TypeId(json, "/obj/icon_sign")]!;
            if (detached) {
                json["Types"]![TypeId(json, "/atom/movable")]!["Parent"] = TypeId(json, "/datum");
                sign["Variables"]!["icon"] = null;
            } else sign["ConstVariables"] = new JsonArray("icon");
            var project = CompiledProject.Parse(json.ToJsonString());
            Throws(() => new DmStartupSession(project, mapIcons: Grant(project, token, index)),
                detached ? "declared icon on a mapped movable atom" : "const field");
        }
    }));
    tests.Add(($"map icon permission excludes mixed builtin roles: {artifact}", () => {
        var (json, token, index) = SignMap();
        var turf = TypeId(json, "/turf");
        json["Types"]![turf]!["Parent"] = TypeId(json, "/atom/movable");
        json["Maps"]![0]!["CellDefinitions"]!["h"]!["Objects"]![0]!["Type"] = turf;
        var project = CompiledProject.Parse(json.ToJsonString());
        Throws(() => new DmStartupSession(project, mapIcons: Grant(project, token, index)),
            "declared icon on a mapped movable atom");
    }));
    tests.Add(($"map icon materialization charges inherited fields before the first write: {artifact}", () => {
        var (json, token, index) = SignMap();
        var sign = json["Types"]![TypeId(json, "/obj/icon_sign")]!;
        sign["Variables"]![new string('a', DmRuntime.DefaultInstructionBudget)] = null;
        var project = CompiledProject.Parse(json.ToJsonString());
        Throws(() => new DmStartupSession(project, mapIcons: Grant(project, token, index)), "Map icon work budget exhausted");
    }));
    tests.Add(($"entity raw overrides precede inherited initialization and New: {artifact}", () => {
        var project = CompiledProject.Load(artifact);
        var runtime = new DmRuntime(project);
        var objects = runtime.MapCells.SelectMany(c => c.Entities).ToArray();
        Check(objects[0].Variables["items"].Number == 42 && objects[1].Variables["strict"].Number == 44 &&
            objects[2].Variables["items"].IsNull, "Raw overrides were lost or initializer ran early.");
        runtime.Boot();
        Check(objects.Take(4).All(o => o.Variables["loc_seen"].Number == 1), "Native loc/New argument order changed.");
        Check(objects.Take(4).Select(o => o.Variables["item_seen"].Number).SequenceEqual(new float[] { 2, 2, 2, 9 }), "Inherited/child initializer assignments must win over DMM overrides.");
        Check(objects.Take(4).All(o => o.Variables["strict_seen"].Number == 4), "Strict initializer did not replace raw overrides.");
        Check(objects.Take(3).Select(o => o.Variables["scalar_seen"].Number).SequenceEqual(new float[] { 11, 12, 1 }), "Scalar overrides leaked between cells or into type defaults.");
        Check(objects.Take(3).Select(o => o.Variables["name_seen"].ToString()).SequenceEqual(new[] { "A", "B", "inherited name" }), "Name override/inheritance order changed.");
        Check(objects[0].Variables["state_seen"].ToString() == "missing-state" && objects[1].Variables["state_seen"].Value is string empty && empty.Length == 0,
            "State strings require no loaded icon and empty must remain distinct from null.");
        var first = (DmList)objects[0].Variables["items"].Value!;
        var second = (DmList)objects[1].Variables["items"].Value!;
        Check(!ReferenceEquals(first, second) && !ReferenceEquals(first.Values[1].Value, second.Values[1].Value), "Per-instance nested list defaults are shared.");
        ((DmList)first.Values[1].Value!).Values[0] = 99;
        Check(((DmList)second.Values[1].Value!).Values[0].Number == 3, "Nested mutation crossed instance boundaries.");
        var a = (DmAssocList)objects[0].Variables["strict"].Value!;
        var b = (DmAssocList)objects[1].Variables["strict"].Value!;
        Check(!ReferenceEquals(a, b) && !ReferenceEquals(a.Get(0).Value, b.Get(0).Value), "Strict initializer lists are shared.");
        var fresh = new DmRuntime(project);
        Check(fresh.MapCells[2].Entities[0].Variables["scalar"].Number == 1 && fresh.MapCells[0].Entities[0].Variables["items"].Number == 42,
            "Runtime mutated shared project/cache defaults.");
        Check(objects[4].Variables["name_seen"].ToString() == "null name", "Null type name fallback must use the final type name.");
        Check(objects[5].Variables["name_seen"].ToString() == "leaf thing" && objects[6].Variables["name_seen"].ToString() == "reset name",
            "Inherited raw-null or explicit child-null names must use the child leaf, not a parent's normalized name.");
    }));
    tests.Add(($"movable appearance reads normalize supported raw values independently: {artifact}", () => {
        var original = JsonNode.Parse(File.ReadAllText(artifact))!;
        var values = new JsonNode?[] { null, JsonValue.Create(17), JsonValue.Create(""), JsonValue.Create("custom"),
            new JsonObject { ["type"] = 1, ["value"] = TypeId(original, "/obj/base") },
            new JsonObject { ["type"] = 0, ["resourcePath"] = "not-loaded.dmi" },
            new JsonObject { ["type"] = 4 }, new JsonObject { ["type"] = 5 } };
        foreach (var raw in values) {
            var json = original.DeepClone();
            var overrides = json["Maps"]![0]!["CellDefinitions"]!["a"]!["Objects"]![0]!["VarOverrides"]!;
            overrides["name"] = raw?.DeepClone(); overrides["icon_state"] = raw?.DeepClone(); overrides["scalar"] = raw?.DeepClone();
            var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
            var obj = runtime.MapCells[0].Entities[0];
            var expectedString = raw is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
            Check(obj.Variables["name_seen"].ToString() == (expectedString ?? ""), "Nonstring name must normalize to empty string.");
            Check(expectedString is null ? obj.Variables["state_seen"].IsNull : obj.Variables["state_seen"].Value is string state && state == expectedString,
                "Nonstring icon_state must normalize to null, preserving empty strings.");
            Check(obj.Variables["scalar_seen"].Equals(obj.Variables["scalar"]), "Declared user scalar was normalized as native appearance.");
            Check(obj.Variables["name"].Equals(obj.Variables["scalar"]) && obj.Variables["icon_state"].Equals(obj.Variables["scalar"]),
                "Read normalization destroyed raw map override values.");
            Check(runtime.MapCells[2].Entities[0].Variables["name_seen"].ToString() == "inherited name", "Override polluted same-type default.");
        }
        var nullName = original.DeepClone();
        nullName["Maps"]![0]!["CellDefinitions"]!["e"]!["Objects"]![0]!["VarOverrides"] = new JsonObject { ["name"] = null };
        var explicitNull = new DmRuntime(CompiledProject.Parse(nullName.ToJsonString())); explicitNull.Boot();
        Check(explicitNull.MapCells[4].Entities[0].Variables["name_seen"].ToString() == "", "Explicit null override must not regenerate a type name.");
    }));
    foreach (var (field, reason) in new[] {
        ("unknown_field", "unknown or non-instance"), ("only_global", "unknown or non-instance"),
        ("fixed", "const field"), ("type", "metadata/tag"), ("parent_type", "metadata/tag"), ("vars", "metadata/tag"), ("tag", "metadata/tag"),
        ("loc", "native field"), ("x", "native field"), ("plane", "native field"), ("icon", "requires a tagged DMI resource"), ("layer", "native field"),
        ("density", "native field"), ("screen_loc", "native field")
    }) tests.Add(($"entity override rejects {field}: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        json["Maps"]![0]!["CellDefinitions"]!["a"]!["Objects"]![0]!["VarOverrides"] = new JsonObject { [field] = 1 };
        try { _ = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); throw new Exception("Unsupported override accepted."); }
        catch (CompatibilityException ex) {
            Check(ex.Message.Contains(reason) && ex.Message.Contains("/obj/base/child") && ex.Message.Contains(field) && ex.Message.Contains("Number"),
                "Override diagnostic lost type/field/value category: " + ex.Message);
        }
    }));
    foreach (var kind in new[] { 2, 3, 6 })
        tests.Add(($"entity override rejects unsupported compiler value {kind}: {artifact}", () => {
            var json = JsonNode.Parse(File.ReadAllText(artifact))!;
            var raw = new JsonObject { ["type"] = kind };
            if (kind == 2) raw["value"] = 0; else raw["values"] = new JsonArray();
            json["Maps"]![0]!["CellDefinitions"]!["a"]!["Objects"]![0]!["VarOverrides"] = new JsonObject { ["scalar"] = raw };
            Throws(() => new DmRuntime(CompiledProject.Parse(json.ToJsonString())), $"compiler tag {kind}");
        }));
    foreach (var (proc, message) in new[] {
        ("write_name", "Mutation of map atom.name"), ("write_state", "Mutation of map atom.icon_state"),
        ("output_object", "Map atom stringification"), ("interpolate_object", "Object/article string interpolation"),
        ("read_other_native", "Map atom.plane"), ("read_turf_state", "Map atom.icon_state")
    }) tests.Add(($"entity appearance remains read-only: {proc}/{artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        Throws(() => runtime.InvokeGlobal(proc, new DmValue(runtime.MapCells[0].Entities[0])), message);
    }));
    foreach (var type in new[] { "/obj/bad_init", "/obj/bad_state_init" })
        tests.Add(($"entity overrides do not permit native initializer writes: {type}/{artifact}", () => {
            var json = JsonNode.Parse(File.ReadAllText(artifact))!;
            var entity = json["Maps"]![0]!["CellDefinitions"]!["a"]!["Objects"]![0]!;
            entity["Type"] = TypeId(json, type); entity["VarOverrides"] = new JsonObject { ["name"] = "mapped", ["icon_state"] = "mapped" };
            Throws(() => new DmRuntime(CompiledProject.Parse(json.ToJsonString())), "native/metadata assignment");
        }));
    tests.Add(($"const metadata remains optional but rejects malformed names: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        json["Types"]![TypeId(json, "/obj/base")]!.AsObject().Remove("ConstVariables");
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        json["Types"]![TypeId(json, "/obj/base")]!["ConstVariables"] = new JsonArray((JsonNode?)null);
        Throws(() => CompiledProject.Parse(json.ToJsonString()), "const variable name");
    }));
}


foreach (var artifact in new[] { entityOverridePath, entityOverrideOptimizedPath })
    tests.Add(($"initial ignores mapped prototype overrides and current dictionary mutation: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        var first = runtime.MapCells[0].Entities[0];
        Check(first.Variables["scalar"].Number == 11, "Fixture lost its raw map override.");
        runtime.InvokeGlobal("test_entity_initial", new DmValue(first));
        Check(runtime.GetGlobal("entity_initial_result").Number == 1, "Initial read cloned map definition instead of original type.");
        first.Variables.Clear();
        runtime.InvokeGlobal("test_entity_initial", new DmValue(first));
        Check(runtime.GetGlobal("entity_initial_result").Number == 1, "Initial consulted the current public dictionary.");
    }));


foreach (var artifact in new[] { semanticsPath, optimizedPath }) {
    tests.Add(($"file snapshot exact presence, paths and defensive ownership: {artifact}", () => {
        var names = new HashSet<string> { "config/present.txt", "Case.txt", "dir/child" };
        var blocked = new HashSet<string> { "link", "submodule" };
        var inventory = new DmFileInventory(names, blocked);
        names.Clear(); names.Add("ambient.txt"); blocked.Clear();
        var runtime = new DmRuntime(CompiledProject.Load(artifact), inventory); runtime.Boot();
        foreach (var (name, expected) in new[] { ("config/present.txt", 1f), ("Case.txt", 1f),
            ("case.txt", 0f), ("ambient.txt", 0f), ("missing.txt", 0f), ("dir", 1f), ("dir/", 1f), ("", 1f), ("Case.txt/", 0f), ("missing/", 0f) }) {
            runtime.InvokeGlobal("test_file_snapshot", new DmValue(name));
            Check(runtime.GetGlobal("file_snapshot_result").Number == expected, "Snapshot presence changed: " + name);
        }
        runtime.InvokeGlobal("test_file_snapshot", new DmValue(new DmResource("config/present.txt")));
        Check(runtime.GetGlobal("file_snapshot_result").IsNull, "Embedded resource must not query its logical path.");
        runtime.InvokeGlobal("test_file_snapshot", new DmValue(new DmResource("missing.txt")));
        Check(runtime.GetGlobal("file_snapshot_result").IsNull, "Embedded missing resource must remain a non-filesystem resource.");
        foreach (var name in new[] { "link", "link/child", "link/", "submodule/file" })
            Throws(() => runtime.InvokeGlobal("test_file_snapshot", new DmValue(name)), "symlink or submodule");
        foreach (var name in new[] { "/absolute", "C:/file", @"C:\file", @"\\host\share", "../sibling",
            "a/../b", "./file", "a//b", "a/./b", ".git/config", "a/.GIT/config", "a\0b", "a\nb", "*.txt", @"a\b" })
            Throws(() => runtime.InvokeGlobal("test_file_snapshot", new DmValue(name)), "file snapshot path");
        runtime.InvokeGlobal("test_file_snapshot", new DmValue(new DmResource("../vendor/file")));
        Check(runtime.GetGlobal("file_snapshot_result").IsNull, "Embedded resource unexpectedly exercised path capability.");
        Throws(() => runtime.InvokeGlobal("test_file_snapshot_read", new DmValue("config/present.txt")), "file2text");
    }));
    tests.Add(($"file snapshot default denial, empty capability and invalid arguments: {artifact}", () => {
        var project = CompiledProject.Load(artifact);
        var runtime = new DmRuntime(project); runtime.Boot();
        foreach (var value in new[] { DmValue.Null, new DmValue(1f), new DmValue(new DmList()),
            new DmValue(new DmAssocList()), new DmValue(runtime.World), new DmValue(new DmTypeReference(0, "/")),
            new DmValue(new DmResource(null!)), new DmValue(new DmResource("config/present.txt")) }) {
            runtime.InvokeGlobal("test_file_snapshot", value);
            Check(runtime.GetGlobal("file_snapshot_result").IsNull, "Non-path argument must return null without capability.");
        }
        Throws(() => runtime.InvokeGlobal("test_file_snapshot", new DmValue("")), "explicitly configured");
        Throws(() => runtime.InvokeGlobal("test_file_snapshot", new DmValue("file")), "explicitly configured");
        var empty = new DmRuntime(project, new DmFileInventory([])); empty.Boot();
        empty.InvokeGlobal("test_file_snapshot", new DmValue("file"));
        Check(empty.GetGlobal("file_snapshot_result").Number == 0, "Configured empty must differ from missing capability.");
        empty.InvokeGlobal("test_file_snapshot", new DmValue(""));
        Check(empty.GetGlobal("file_snapshot_result").Number == 1, "Configured root must exist even without regular files.");
        var bounded = new DmRuntime(project, new DmFileInventory([])) { InstructionBudget = 32 }; bounded.Boot();
        Throws(() => bounded.InvokeGlobal("test_file_snapshot", new DmValue(new string('x', 20))), "path work budget");
        Throws(() => empty.InvokeGlobal("test_file_snapshot", new DmValue(new string('x', 4097))), "path length");
    }));
    tests.Add(($"fexists charges each ordinal comparison for an exact inventory file: {artifact}", () => {
        var prefix = new string('x', 48);
        var first = prefix + "a";
        var inventory = new DmFileInventory([first, prefix + "b", prefix + "c"]);
        var project = CompiledProject.Load(artifact);
        var query = new DmValue(new string(first.AsSpan()));
        // The query compares against the middle file, then the first. Each comparison is charged before it runs.
        const int throughCall = 2, afterCall = 3;
        var lookupWork = 2 * (1 + first.Length);
        var exact = new DmRuntime(project, inventory) { InstructionBudget = throughCall + lookupWork + afterCall };
        exact.Boot();
        exact.InvokeGlobal("test_file_snapshot", query);
        Check(exact.GetGlobal("file_snapshot_result").Number == 1, "Exact-budget file lookup failed.");

        var oneShort = new DmRuntime(project, inventory) { InstructionBudget = throughCall + lookupWork - 1 };
        oneShort.Boot();
        oneShort.InvokeGlobal("test_file_snapshot", new DmValue("missing"));
        Throws(() => oneShort.InvokeGlobal("test_file_snapshot", query), "fexists path work budget");
        Check(oneShort.GetGlobal("file_snapshot_result").Value is 0f, "Failed lookup replaced the prior result.");
    }));
    tests.Add(($"fexists uses an exact text grant and charges misses before the inventory fallback: {artifact}", () => {
        var project = CompiledProject.Load(artifact);
        var prefix = "dir/" + new string('x', 48);
        var names = Enumerable.Range(0, 31).Select(i => prefix + i.ToString("D2")).ToArray();
        var inventory = new DmFileInventory(names, ["link"]);
        var texts = new DmTextFileSnapshot(inventory, new Dictionary<string, byte[]> { [names[0]] = [] });
        DmRuntime Runtime(int budget, DmTextFileSnapshot? snapshot) {
            var runtime = new DmRuntime(project, inventory, snapshot) { InstructionBudget = budget };
            runtime.Boot();
            return runtime;
        }
        void Query(DmRuntime runtime, string name) => runtime.InvokeGlobal("test_file_snapshot", new DmValue(name));
        const int throughCall = 2, afterCall = 3;
        var comparison = 1 + names[0].Length;
        var exact = Runtime(throughCall + comparison + afterCall, texts);
        Query(exact, new string(names[0].AsSpan()));
        Check(exact.GetGlobal("file_snapshot_result").Number == 1, "An empty granted file must exist.");

        var oneShort = Runtime(throughCall + comparison - 1, texts);
        Query(oneShort, "z");
        Throws(() => Query(oneShort, names[0]), "fexists path work budget");
        Check(oneShort.GetGlobal("file_snapshot_result").Value is 0f, "Failed grant lookup replaced the prior result.");
        Throws(() => Query(Runtime(throughCall + comparison + afterCall, null), names[0]), "fexists path work budget");

        // The middle inventory file takes one comparison, after the grant miss when a snapshot is supplied.
        Query(Runtime(throughCall + comparison + afterCall, null), names[15]);
        Throws(() => Query(Runtime(throughCall + 2 * comparison - 1, texts), names[15]), "fexists path work budget");
        var fallback = Runtime(throughCall + 2 * comparison + afterCall, texts);
        Query(fallback, names[15]);
        Check(fallback.GetGlobal("file_snapshot_result").Number == 1, "Names-only file must still exist.");

        var normal = Runtime(DmRuntime.DefaultInstructionBudget, texts);
        Throws(() => normal.InvokeGlobal("test_file_snapshot_read", new DmValue(names[15])), "content capability excludes");
        foreach (var (path, expected) in new[] { ("", 1f), ("dir", 1f), ("dir/", 1f), (names[0] + "/", 0f), ("z", 0f) }) {
            Query(normal, path);
            Check(normal.GetGlobal("file_snapshot_result").Value is float actual && actual == expected, "Text grants changed presence for " + path);
        }
        Throws(() => Query(normal, "link/child"), "symlink or submodule");
        Throws(() => Query(normal, "dir/../file"), "file snapshot path");
        Throws(() => Query(normal, new string('x', DmFileInventory.MaximumPathLength + 1)), "path length");
    }));
    tests.Add(($"file snapshot bounded shared-prefix lookup preserves prior results: {artifact}", () => {
        var prefix = new string('n', 128);
        var inventory = new DmFileInventory(Enumerable.Range(0, 32).Select(i => prefix + i.ToString("D2") + "/entry.txt"));
        var project = CompiledProject.Load(artifact);
        var limited = new DmRuntime(project, inventory) { InstructionBudget = 64 }; limited.Boot();
        limited.InvokeGlobal("test_file_snapshot", new DmValue(""));
        Throws(() => limited.InvokeGlobal("test_file_snapshot", new DmValue(prefix + "31/entry.txt")), "path work budget");
        Check(limited.GetGlobal("file_snapshot_result").Number == 1, "Failed lookup overwrote prior root result.");
        var normal = new DmRuntime(project, inventory); normal.Boot();
        foreach (var path in new[] { prefix + "31/entry.txt", prefix + "31", prefix + "31/" }) {
            normal.InvokeGlobal("test_file_snapshot", new DmValue(path));
            Check(normal.GetGlobal("file_snapshot_result").Number == 1, "Adequate-budget exact file/directory lookup failed.");
        }
        normal.InvokeGlobal("test_file_snapshot", new DmValue(prefix + "32"));
        Check(normal.GetGlobal("file_snapshot_result").Number == 0, "Shared prefix was confused with a directory.");
    }));
    tests.Add(($"file snapshot compiled resource provenance and names-only capability: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact), new DmFileInventory(["semantics.dm", "config/empty.txt", "config/names/list.txt"])); runtime.Boot();
        runtime.InvokeGlobal("test_file_snapshot", new DmValue("config/empty.txt"));
        Check(runtime.GetGlobal("file_snapshot_result").Number == 1, "Presence must not depend on file contents or size.");
        runtime.InvokeGlobal("test_file_snapshot_literal");
        Check(runtime.GetGlobal("file_snapshot_result").IsNull, "Compiled embedded resource was treated as a filesystem reference.");
        runtime.InvokeGlobal("test_file_snapshot_omitted");
        Check(runtime.GetGlobal("file_snapshot_result").IsNull, "Omitted fexists argument must return null.");
        runtime.InvokeGlobal("test_file_snapshot", new DmValue("config/names/list.txt"));
        Throws(() => runtime.InvokeGlobal("test_file_snapshot_read", new DmValue("config/names/list.txt")), "file2text");
        Check(runtime.GetGlobal("file_snapshot_result").Number == 1, "Names-only content refusal overwrote previous output.");
        Throws(() => runtime.InvokeGlobal("test_file_snapshot_file", new DmValue("config/names/list.txt")), "file");
        Check(runtime.GetGlobal("file_snapshot_result").Number == 1, "Unsupported file reference construction overwrote previous output.");
    }));
    tests.Add(($"executable fexists body is not replaced by native interception: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var proc = json["Procs"]!.AsArray().First(p => p!["Name"]!.GetValue<string>() == "fexists")!;
        var bytes = new List<byte> { (byte)DreamProcOpcode.ReturnFloat };
        bytes.AddRange(BitConverter.GetBytes(7f)); proc["Bytecode"] = Convert.ToBase64String(bytes.ToArray());
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        runtime.InvokeGlobal("test_file_snapshot", new DmValue("../rejected-by-native"));
        Check(runtime.GetGlobal("file_snapshot_result").Number == 7, "Executable native-name body intercepted.");
    }));
}
tests.Add(("file inventory ingestion rejects duplicates, unsafe entries and bounded growth", () => {
    Throws(() => new DmFileInventory(["x", "x"]), "Duplicate");
    var prefix = string.Concat(Enumerable.Repeat("a/", 500));
    Throws(() => new DmFileInventory(Enumerable.Range(0, 1000).Select(i => prefix + i), ["blocked"]), "prefix work");
    Throws(() => new DmFileInventory([""]), "Empty");
    Throws(() => new DmFileInventory(["dir/"]), "path component");
    Throws(() => new DmFileInventory(["x/file"], ["x"]), "Contradictory");
    Throws(() => new DmFileInventory(["x", "x/file"]), "Contradictory");
    Throws(() => new DmFileInventory(["x"], ["x/file"]), "Contradictory");
    Throws(() => new DmFileInventory([], ["x", "x/file"]), "Contradictory");
    Throws(() => new DmFileInventory(["x"], ["x"]), "Duplicate");
    Throws(() => new DmFileInventory(Enumerable.Range(0, 100001).Select(i => "f" + i)), "count limit");
    Throws(() => new DmFileInventory(Enumerable.Range(0, 5000).Select(i => new string('x', 4000) + i)), "byte limit");
}));


tests.Add(("file snapshot never falls back to a real current-directory file", () => {
    var project = CompiledProject.Load(semanticsPath);
    var originalDirectory = Directory.GetCurrentDirectory();
    var fixtureDirectory = Path.Combine(Path.GetTempPath(), "dm-file-snapshot-" + Guid.NewGuid());
    Directory.CreateDirectory(fixtureDirectory);
    try {
        File.WriteAllText(Path.Combine(fixtureDirectory, "decoy.txt"), "isolated test fixture");
        Directory.SetCurrentDirectory(fixtureDirectory);
        var configured = new DmRuntime(project, new DmFileInventory([])); configured.Boot();
        configured.InvokeGlobal("test_file_snapshot", new DmValue("decoy.txt"));
        Check(configured.GetGlobal("file_snapshot_result").Number == 0, "Snapshot consulted ambient cwd.");
        var inventory = new DmFileInventory([]);
        var content = new DmRuntime(project, inventory, new DmTextFileSnapshot(inventory, new Dictionary<string, byte[]>()));
        content.Boot(); content.InvokeGlobal("test_file_snapshot_read", new DmValue("decoy.txt"));
        Check(content.GetGlobal("file_snapshot_result").IsNull, "Text snapshot read ambient cwd contents.");
        var unconfigured = new DmRuntime(project); unconfigured.Boot();
        Throws(() => unconfigured.InvokeGlobal("test_file_snapshot", new DmValue("decoy.txt")), "explicitly configured");
    } finally {
        Directory.SetCurrentDirectory(originalDirectory);
        Directory.Delete(fixtureDirectory, recursive: true);
    }
}));


foreach (var artifact in new[] { semanticsPath, optimizedPath }) {
    tests.Add(($"allowlisted text preserves measured UTF8 decoding and owns immutable values: {artifact}", () => {
        var raw = new byte[] { 0xef, 0xbb, 0xbf, 65, 13, 10, 66, 13, 67, 10, 0, 68 };
        var contents = new Dictionary<string, byte[]> { ["text"] = raw, ["empty"] = [] };
        var inventory = new DmFileInventory(["text", "empty", "excluded", "dir/child"], ["link"]);
        var text = new DmTextFileSnapshot(inventory, contents);
        Array.Fill(raw, (byte)88); contents.Clear();
        var runtime = new DmRuntime(CompiledProject.Load(artifact), inventory, text); runtime.Boot();
        runtime.InvokeGlobal("test_file_snapshot_read", new DmValue("text"));
        var result = runtime.GetGlobal("file_snapshot_result");
        Check((string)result.Value! == "A\nBC\n", "Measured UTF8/BOM/CR-removal/NUL-truncation decoding changed.");
        runtime.InvokeGlobal("test_file_snapshot_read", new DmValue("text"));
        Check(ReferenceEquals(result.Value, runtime.GetGlobal("file_snapshot_result").Value), "Text was not reused as an immutable snapshot.");
        runtime.InvokeGlobal("test_file_snapshot_read", new DmValue("empty"));
        Check(runtime.GetGlobal("file_snapshot_result").Value is string value && value.Length == 0, "Empty file became null.");
        foreach (var name in new[] { "missing", "Text", "text/" }) {
            runtime.InvokeGlobal("test_file_snapshot_read", new DmValue(name));
            Check(runtime.GetGlobal("file_snapshot_result").IsNull, "Absent path must return null.");
        }
        Throws(() => runtime.InvokeGlobal("test_file_snapshot_read",
            new DmValue(new string('a', DmFileInventory.MaximumPathLength + 1))), "path length limit");
        foreach (var name in new[] { "dir", "dir/", "" }) {
            runtime.InvokeGlobal("test_file_snapshot_read", new DmValue(name));
            Check(runtime.GetGlobal("file_snapshot_result").Value is string directoryText && directoryText.Length == 0, "Logical root/directory must return empty text.");
        }
        Throws(() => runtime.InvokeGlobal("test_file_snapshot_read", new DmValue("excluded")), "content capability excludes");
        Throws(() => runtime.InvokeGlobal("test_file_snapshot_read", new DmValue("link/file")), "symlink or submodule");
        foreach (var name in new[] { "../file", "/file", "C:/file", ".git/config" })
            Throws(() => runtime.InvokeGlobal("test_file_snapshot_read", new DmValue(name)), "path");
        Throws(() => runtime.InvokeGlobal("test_file_snapshot_read", new DmValue(new DmResource(null!))), "embedded resource bytes");
    }));
    tests.Add(($"file2text charges one exact grant comparison and the decoded result: {artifact}", () => {
        var project = CompiledProject.Load(artifact);
        var inventory = new DmFileInventory(["a"]);
        var prefix = new string('x', 128);
        var expected = prefix + "😀\n";
        var texts = new DmTextFileSnapshot(inventory, new Dictionary<string, byte[]> {
            ["a"] = System.Text.Encoding.UTF8.GetBytes(prefix + "😀\r\n") });
        // One argument load and the call precede the native work. Assignment, pop and return follow it.
        const int throughCall = 2, afterCall = 3;
        var nativeWork = 1 + "a".Length + expected.Length;
        var exact = new DmRuntime(project, inventory, texts) { InstructionBudget = throughCall + nativeWork + afterCall };
        exact.Boot();
        exact.InvokeGlobal("test_file_snapshot_read", new DmValue(new string('a', 1)));
        Check((string)exact.GetGlobal("file_snapshot_result").Value! == expected, "Exact-budget text read changed its result.");

        var oneShort = new DmRuntime(project, inventory, texts) { InstructionBudget = throughCall + nativeWork - 1 };
        oneShort.Boot();
        oneShort.InvokeGlobal("test_file_snapshot", new DmValue("a"));
        Throws(() => oneShort.InvokeGlobal("test_file_snapshot_read", new DmValue("a")), "file2text work budget");
        Check(oneShort.GetGlobal("file_snapshot_result").Number == 1, "A failed text read replaced the prior result.");
    }));
    tests.Add(($"file2text reuses a single checked grant and charges its full decoded text: {artifact}", () => {
        var project = CompiledProject.Load(artifact);
        var key = new string('a', 48);
        var path = new string(key.AsSpan());
        var text = new string('b', 96) + "😀\n";
        var inventory = new DmFileInventory([key, "empty", "excluded"]);
        var snapshot = new DmTextFileSnapshot(inventory, new Dictionary<string, byte[]> {
            [key] = System.Text.Encoding.UTF8.GetBytes(text), ["empty"] = [] });
        DmRuntime Runtime(int budget) {
            var runtime = new DmRuntime(project, inventory, snapshot) { InstructionBudget = budget };
            runtime.Boot();
            return runtime;
        }
        void Exists(DmRuntime runtime, string name) => runtime.InvokeGlobal("test_file_snapshot", name);
        void Read(DmRuntime runtime, string name) => runtime.InvokeGlobal("test_file_snapshot_read", name);

        // Check "empty", then the long key. Leave room for fixture dispatches and the identity check,
        // but less than a second search. The exact return budget is tested separately below.
        var pair = Runtime(16 + (1 + "empty".Length) + (1 + key.Length) + text.Length);
        pair.InvokeGlobal("test_file_snapshot_checked_read", "empty", "empty");
        Check(Equals(pair.GetGlobal("file_snapshot_result").Value, ""), "A checked empty file lost its text.");
        pair.InvokeGlobal("test_file_snapshot_checked_read", path, path);
        Check(Equals(pair.GetGlobal("file_snapshot_result").Value, text), "Checked read lost the decoded text.");
        Throws(() => pair.InvokeGlobal("test_file_snapshot_checked_read", path, new string(path.AsSpan())), "file2text work budget");
        Check(pair.GetGlobal("file_snapshot_result").Value is 1f, "A failed equal-string read replaced the presence result.");

        // The single-read fixture loads its argument and calls, then assigns, pops and returns.
        const int throughCall = 2, afterCall = 3;
        var exact = Runtime(throughCall + 1 + text.Length + afterCall);
        Exists(exact, path);
        Read(exact, path);
        Check(Equals(exact.GetGlobal("file_snapshot_result").Value, text), "Exact-budget read failed.");
        Throws(() => Read(exact, path), "file2text work budget");
        var oneShort = Runtime(throughCall + 1 + text.Length - 1);
        Exists(oneShort, path);
        Throws(() => Read(oneShort, path), "file2text work budget");
        Check(oneShort.GetGlobal("file_snapshot_result").Value is 1f, "A failed text return replaced the prior result.");

        Exists(exact, path);
        Read(exact, "missing");
        Check(exact.GetGlobal("file_snapshot_result").IsNull, "A missed path received a prior grant.");
        Throws(() => Read(exact, path), "file2text work budget");
        Exists(exact, path);
        Throws(() => Read(exact, "excluded"), "content capability excludes");
        Throws(() => Read(exact, path), "file2text work budget");
        Exists(exact, path);
        Exists(exact, "empty");
        Throws(() => Read(exact, path), "file2text work budget");
        Exists(exact, path);
        Exists(exact, "missing");
        Throws(() => Read(exact, path), "file2text work budget");

        var cold = Runtime(throughCall + 1 + text.Length + afterCall);
        Exists(exact, path);
        Throws(() => Read(cold, path), "file2text work budget");
        Read(exact, path);
    }));
    tests.Add(($"text default denial, identity binding and atomic work guards: {artifact}", () => {
        var project = CompiledProject.Load(artifact);
        var bare = new DmRuntime(project); bare.Boot();
        foreach (var value in new[] { DmValue.Null, new DmValue(1f), new DmValue(new DmList()),
            new DmValue(new DmAssocList()), new DmValue(bare.World), new DmValue(new DmTypeReference(0, "/")) }) {
            bare.InvokeGlobal("test_file_snapshot_read", value);
            Check(bare.GetGlobal("file_snapshot_result").IsNull, "Nonpath must not require capability.");
        }
        Throws(() => bare.InvokeGlobal("test_file_snapshot_read", new DmValue("missing")), "explicitly configured");
        Throws(() => bare.InvokeGlobal("test_file_snapshot_read", new DmValue("")), "explicitly configured");
        var inventory = new DmFileInventory(["seed", "large"]);
        var texts = new DmTextFileSnapshot(inventory, new Dictionary<string, byte[]> {
            ["seed"] = System.Text.Encoding.UTF8.GetBytes("seed"), ["large"] = Enumerable.Repeat((byte)65, 60000).ToArray() });
        Throws(() => new DmRuntime(project, new DmFileInventory(["seed", "large"]), texts), "inventory identity");
        var bounded = new DmRuntime(project, inventory, texts) { InstructionBudget = 100 }; bounded.Boot();
        bounded.InvokeGlobal("test_file_snapshot_read", new DmValue("seed"));
        Throws(() => bounded.InvokeGlobal("test_file_snapshot_read", new DmValue("large")), "file2text work budget");
        Check(bounded.GetGlobal("file_snapshot_result").Value is string seed && seed == "seed", "Failed read replaced prior result.");
        var repeated = new DmRuntime(project, inventory, texts); repeated.Boot();
        Throws(() => repeated.InvokeGlobal("test_text_snapshot_twice", new DmValue("large")), "file2text work budget");
        Check(((string)repeated.GetGlobal("file_snapshot_result").Value!).Length == 60000, "First successful result was lost.");
        repeated.InvokeGlobal("test_file_snapshot_read", new DmValue("large"));
        Check(((string)repeated.GetGlobal("file_snapshot_result").Value!).Length == 60000, "Public execution boundary did not reset work.");
    }));
    tests.Add(($"text embedded resources cannot substitute loose-name content authority: {artifact}", () => {
        var project = CompiledProject.Load(artifact);
        var inventory = new DmFileInventory(["semantics.dm", "excluded"]);
        var texts = new DmTextFileSnapshot(inventory, new Dictionary<string, byte[]> { ["semantics.dm"] = System.Text.Encoding.UTF8.GetBytes("controlled é😀") });
        var runtime = new DmRuntime(project, inventory, texts); runtime.Boot();
        runtime.InvokeGlobal("test_file_snapshot_read", new DmValue("semantics.dm"));
        Check(runtime.GetGlobal("file_snapshot_result").Value is string value && value == "controlled é😀", "String path did not use explicit snapshot contents.");
        Throws(() => runtime.InvokeGlobal("test_text_snapshot_literal"), "embedded resource bytes");
        foreach (var path in new[] { "semantics.dm", "excluded", "missing", "../unsafe" })
            Throws(() => runtime.InvokeGlobal("test_file_snapshot_read", new DmValue(new DmResource(path))), "embedded resource bytes");
        Check(runtime.GetGlobal("file_snapshot_result").Value is string prior && prior == "controlled é😀", "Unsupported packed resource changed prior string result.");
        runtime.InvokeGlobal("test_text_snapshot_omitted");
        Check(runtime.GetGlobal("file_snapshot_result").IsNull, "Omitted file2text argument did not return null.");
        var namesOnly = new DmRuntime(project, inventory); namesOnly.Boot();
        Throws(() => namesOnly.InvokeGlobal("test_file_snapshot_read", new DmValue("semantics.dm")), "explicitly configured");
        Throws(() => namesOnly.InvokeGlobal("test_file_snapshot_read", new DmValue("")), "explicitly configured");
        var emptyCapability = new DmRuntime(project, inventory, new DmTextFileSnapshot(inventory, new Dictionary<string, byte[]>())); emptyCapability.Boot();
        Throws(() => emptyCapability.InvokeGlobal("test_file_snapshot_read", new DmValue("semantics.dm")), "content capability excludes");
        var noLooseFile = new DmFileInventory([]);
        var absent = new DmRuntime(project, noLooseFile, new DmTextFileSnapshot(noLooseFile, new Dictionary<string, byte[]>())); absent.Boot();
        Throws(() => absent.InvokeGlobal("test_text_snapshot_literal"), "embedded resource bytes");
    }));
    tests.Add(($"executable file2text body is not replaced: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var proc = json["Procs"]!.AsArray().First(p => p!["Name"]!.GetValue<string>() == "file2text")!;
        var bytes = new List<byte> { (byte)DreamProcOpcode.ReturnFloat };
        bytes.AddRange(BitConverter.GetBytes(7f)); proc["Bytecode"] = Convert.ToBase64String(bytes.ToArray());
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        runtime.InvokeGlobal("test_file_snapshot_read", new DmValue("../native-would-reject"));
        Check(runtime.GetGlobal("file_snapshot_result").Number == 7, "Executable file2text body intercepted.");
    }));
}
tests.Add(("text normalization handles valid Unicode and measured byte boundaries", () => {
    var inventory = new DmFileInventory(["value"]);
    foreach (var (bytes, expected) in new[] {
        (System.Text.Encoding.UTF8.GetBytes("é😀e\u0301"), "é😀e\u0301"),
        (new byte[] { 0xef, 0xbb, 0xbf, 65 }, "A"),
        (new byte[] { 65, 13, 10, 66, 13, 67, 13, 13, 10, 68 }, "A\nBC\nD"),
        (new byte[] { 0xc3, 0xa9, 0, 0xff }, "é"),
        (new byte[] { 0, 0xff }, "")
    }) {
        var text = new DmTextFileSnapshot(inventory, new Dictionary<string, byte[]> { ["value"] = bytes });
        Check(text.ReadText("value") == expected, "Measured decoding boundary changed.");
    }
    var isolatedHighBytes = Enumerable.Range(128, 128).SelectMany(b => new[] { (byte)'x', (byte)b, (byte)'y' }).Concat(System.Text.Encoding.ASCII.GetBytes("tail")).ToArray();
    var latin = new DmTextFileSnapshot(inventory, new Dictionary<string, byte[]> { ["value"] = isolatedHighBytes });
    var actual = latin.ReadText("value")!;
    Check(actual == System.Text.Encoding.Latin1.GetString(isolatedHighBytes), "ASCII-letter-flanked high bytes did not preserve Latin1 code points.");
    Check(System.Text.Encoding.UTF8.GetByteCount(actual) == 516 &&
        Convert.ToHexString(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(actual))).Equals("47a81fbb6e88a0c87a7bf0fdeece6d91", StringComparison.OrdinalIgnoreCase),
        "All-128-high-byte fixture differs from measured native length/digest.");
    foreach (var bytes in new[] {
        new byte[] { 0xc3, 0xa9, 124, 0xff }, new byte[] { 0xff, 124, 0xc3, 0xa9 },
        new byte[] { 0xff, 0, 65 }, new byte[] { 0xff, 0xfe, 104, 0 },
        new byte[] { 0xef, 0xbb, 0xbf, 120, 0xe9, 121 }
    }) Throws(() => new DmTextFileSnapshot(inventory, new Dictionary<string, byte[]> { ["value"] = bytes }), "encoding is not supported");
}));
tests.Add(("file2text decodes isolated Latin-1 bytes at LF-terminated word endings", () => {
    var inventory = new DmFileInventory(["value"]);
    string Decode(byte[] bytes) => new DmTextFileSnapshot(inventory,
        new Dictionary<string, byte[]> { ["value"] = bytes }).ReadText("value")!;
    Check(Decode([(byte)'o', 0xeb, 10]) == "oë\n", "Line-final ë differs from BYOND.");
    Check(Decode([0x6f, 0xc3, 0xab, 10]) == "oë\n", "Valid UTF-8 must use the strict UTF-8 path.");
    Check(Decode([0x6f, 0xeb, 10, 0, 0xff, 0xff]) == "oë\n", "Data following NUL affected decoding.");

    // DreamDaemon 516.1688 file2text length and MD5 for these 6,604 lines.
    var endings = new List<byte>();
    foreach (var letter in "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz")
        for (var high = 0x80; high < 0xff; high++)
            endings.AddRange([(byte)letter, (byte)high, (byte)'\n']);
    var decoded = System.Text.Encoding.UTF8.GetBytes(Decode(endings.ToArray()));
    Check(decoded.Length == 26416 && Convert.ToHexString(System.Security.Cryptography.MD5.HashData(decoded))
        .Equals("6fbb80cffec8513a187b207c52cfa554", StringComparison.OrdinalIgnoreCase),
        "Line-ending text differs from the native length or digest.");
    foreach (var bytes in new byte[][] {
        [65, 0xff, 10], [65, 0xeb, 0xff, 10],
        [0xef, 0xbb, 0xbf, 65, 0xeb, 10], [0xc3, 0xab, 10, 65, 0xeb, 10]
    }) Throws(() => Decode(bytes), "encoding is not supported");
    var limit = DmTextFileSnapshot.MaximumFileBytes;
    var atLimit = Enumerable.Repeat((byte)'a', limit).ToArray();
    atLimit[^2] = 0xeb; atLimit[^1] = 10;
    Check(Decode(atLimit).Length == limit, "Exact per-file boundary rejected.");
    Throws(() => Decode([.. atLimit, 10]), "per-file");
}));
tests.Add(("file2text decodes measured Latin-1 word endings at EOF or NUL", () => {
    var inventory = new DmFileInventory(["value"]);
    string Decode(byte[] bytes) => new DmTextFileSnapshot(inventory,
        new Dictionary<string, byte[]> { ["value"] = bytes }).ReadText("value")!;
    for (var high = 0x80; high <= 0xfe; high++) {
        Check(Decode([(byte)'A', (byte)high]) == "A" + (char)high, $"Physical EOF changed byte {high:X2}.");
        Check(Decode([(byte)'z', (byte)high, 0, 0xff]) == "z" + (char)high, $"NUL boundary changed byte {high:X2}.");
    }
    Check(Decode([65, 0xc3, 0xab]) == "Aë", "Valid terminal UTF-8 must retain its decoded value.");
    foreach (var bytes in new byte[][] {
        [65, 0xff], [65, 0xff, 0, 65],
        [65, 0x80, 0xeb], [0xef, 0xbb, 0xbf, 65, 0xeb], [65, 0xc3, 0xab, 65, 0xeb]
    }) Throws(() => Decode(bytes), "encoding is not supported");
    var atLimit = Enumerable.Repeat((byte)'a', DmTextFileSnapshot.MaximumFileBytes).ToArray();
    atLimit[^1] = 0xeb;
    var text = Decode(atLimit);
    Check(text.Length == atLimit.Length && text[^1] == 'ë', "Terminal byte at the raw input limit was lost.");
    Throws(() => Decode([.. atLimit, 0]), "per-file");
}));
tests.Add(("file2text decodes bounded legacy text with spaces, punctuation and adjacent letters", () => {
    var inventory = new DmFileInventory(["value"]);
    string Decode(byte[] bytes) => new DmTextFileSnapshot(inventory,
        new Dictionary<string, byte[]> { ["value"] = bytes }).ReadText("value")!;
    // Pinned BYOND 516.1688 file2text results, including both rejected contexts in the Chinese name list.
    foreach (var (bytes, expected) in new (byte[], string)[] {
        ([0x4c, 0xec, 0x20, 0x2d, 0xe8, 10], "Lì -è\n"),
        ([65, 0xea, 0xfa, 122], "Aêúz"),
        ([0xc1, 101, 10, 0xc1, 101], "Áe\nÁe"),
        ([65, 0xec, 13, 10, 99], "Aì\nc"),
        ([0xeb], "ë"), ([32, 0xeb], " ë"), ([49, 0xeb, 0, 0xff], "1ë")
    }) Check(Decode(bytes) == expected, "Legacy text differs from BYOND for " + Convert.ToHexString(bytes));

    // The native pair grid includes every adjacent pair in this byte range.
    for (var high = 0xc0; high <= 0xfe; high++)
        Check(Decode([65, (byte)high, (byte)high, 90, 10]) == "A" + (char)high + (char)high + "Z\n",
            $"Adjacent legacy bytes changed at {high:X2}.");
    foreach (var bytes in new byte[][] {
        [0x2d, 0xbf, 32], [0x2d, 0xff, 32],
        [65, 0x91, 66, 0x2d, 0xec, 32], // No single supported fallback covers this entire input.
        [65, 2, 0xec, 32], [0xed, 0xa0, 0x80], [0xf4, 0x90, 0x80, 0x80]
    }) Throws(() => Decode(bytes), "encoding is not supported");
}));
tests.Add(("text snapshot ingress limits cover raw, decoded and entry bounds", () => {
    var directoryInventory = new DmFileInventory(["dir/child"]);
    foreach (var name in new[] { "dir", "" })
        Throws(() => new DmTextFileSnapshot(directoryInventory, new Dictionary<string, byte[]> { [name] = [] }), "not a regular");
    Throws(() => new DmTextFileSnapshot(directoryInventory, new[] {
        new KeyValuePair<string, byte[]>("dir/child", []), new KeyValuePair<string, byte[]>("dir/child", []) }), "Duplicate");
    var names = Enumerable.Range(0, 257).Select(i => "f" + i).ToArray();
    var inventory = new DmFileInventory(names);
    Throws(() => new DmTextFileSnapshot(inventory, new Dictionary<string, byte[]> { ["missing"] = [] }), "not a regular");
    Throws(() => new DmTextFileSnapshot(inventory, new Dictionary<string, byte[]> { ["f0"] = new byte[65537] }), "per-file");
    Throws(() => new DmTextFileSnapshot(inventory, names.Select(name => new KeyValuePair<string, byte[]>(name, []))), "count limit");
    var ascii = Enumerable.Repeat((byte)65, 65536).ToArray();
    _ = new DmTextFileSnapshot(inventory, names.Take(8).Select(name => new KeyValuePair<string, byte[]>(name, ascii)));
    Throws(() => new DmTextFileSnapshot(inventory, names.Take(9).Select(name => new KeyValuePair<string, byte[]>(name, ascii))), "decoded byte");
    var compact = System.Text.Encoding.UTF8.GetBytes(new string('\u0800', 21845) + "a");
    _ = new DmTextFileSnapshot(inventory, names.Take(16).Select(name => new KeyValuePair<string, byte[]>(name, compact)));
    Throws(() => new DmTextFileSnapshot(inventory, names.Take(17).Select(name => new KeyValuePair<string, byte[]>(name, compact))), "raw byte");
}));

foreach (var artifact in new[] { semanticsPath, optimizedPath }) {
    tests.Add(($"splittext measured literal delimiters preserve fields and fresh list identity: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        foreach (var (text, delimiter, expected) in new (string, string, string[])[] {
            ("a,,b,", ",", ["a", "", "b", ""]), (",a", ",", ["", "a"]), (",", ",", ["", ""]),
            ("ab--cd----", "--", ["ab", "cd", "", ""]), ("aaa", "aa", ["", "a"]),
            ("aAa", "A", ["a", "a"]), ("aaa", "A", ["aaa"]),
            ("é,😀,e\u0301", ",", ["é", "😀", "e\u0301"]), ("left😀right😀", "😀", ["left", "right", ""]),
            ("short", "long delimiter", ["short"])
        }) {
            runtime.InvokeGlobal("test_split_default", new DmValue(text), new DmValue(delimiter));
            var first = (DmList)runtime.GetGlobal("split_result").Value!;
            Check(first.Associations.Count == 0 && first.Values.Select(v => v.Value as string).SequenceEqual(expected), "Literal split fields changed.");
            runtime.InvokeGlobal("test_split_default", new DmValue(text), new DmValue(delimiter));
            Check(!ReferenceEquals(first, runtime.GetGlobal("split_result").Value), "Split reused mutable list identity.");
        }
        runtime.InvokeGlobal("test_split_arguments", new DmValue("a,,b,"), new DmValue(","), new DmValue(1f), new DmValue(0f), new DmValue(1f));
        Check(((DmList)runtime.GetGlobal("split_result").Value!).Values.Select(v => v.Value as string).SequenceEqual(new[] { "a", ",", "", ",", "b", ",", "" }), "Included delimiters lost empty fields.");
        runtime.InvokeGlobal("test_split_arguments", new DmValue("a,b"), new DmValue(","), DmValue.Null, DmValue.Null, DmValue.Null);
        Check(((DmList)runtime.GetGlobal("split_result").Value!).Values.Select(v => v.Value as string).SequenceEqual(new[] { "a", "b" }), "Null bounds did not use full-range defaults.");
    }));
    tests.Add(($"splittext empty and invalid text precede unsupported argument guards: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        foreach (var text in new[] { new DmValue(""), DmValue.Null, new DmValue(1f), new DmValue(new DmList()), new DmValue(new DmAssocList()), new DmValue(runtime.World), new DmValue(new DmResource("resource")), new DmValue(new DmTypeReference(0, "/")) }) {
            runtime.InvokeGlobal("test_split_arguments", text, new DmValue(""), new DmValue(-10f), new DmValue(-20f), new DmValue(float.NaN));
            var first = (DmList)runtime.GetGlobal("split_result").Value!;
            Check(first.Values.Count == 0 && first.Associations.Count == 0, "Empty/nontext source did not yield an empty list.");
            runtime.InvokeGlobal("test_split_default", text, DmValue.Null);
            Check(!ReferenceEquals(first, runtime.GetGlobal("split_result").Value), "Empty result reused mutable list identity.");
        }
    }));
    tests.Add(($"splittext ASCII empty delimiter matches native entry boundaries: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact)); runtime.Boot();
        foreach (var (text, flag, expected) in new (string, float, string[])[] {
            ("", 1, []), ("a", 0, ["a"]), ("a", 1, ["a"]), ("abc", 0, ["a", "b", "c"]), ("abc", 1, ["a", "", "b", "", "c"])
        }) {
            runtime.InvokeGlobal("test_split_arguments", new DmValue(text), new DmValue(""), new DmValue(1f), new DmValue(0f), new DmValue(flag));
            Check(((DmList)runtime.GetGlobal("split_result").Value!).Values.Select(v => v.Value as string).SequenceEqual(expected), "ASCII byte split boundary changed.");
        }
        Throws(() => runtime.InvokeGlobal("test_split_default", new DmValue("é😀"), new DmValue("")), "ASCII input only");
    }));
    tests.Add(($"splittext unsupported forms fail without replacing prior results: {artifact}", () => {
        var project = CompiledProject.Load(artifact); var runtime = new DmRuntime(project); runtime.Boot();
        runtime.InvokeGlobal("test_split_default", new DmValue("seed"), new DmValue(",")); var prior = runtime.GetGlobal("split_result").Value;
        foreach (var delimiter in new[] { DmValue.Null, new DmValue(1f), new DmValue(new DmList()), new DmValue(new DmAssocList()), new DmValue(runtime.World), new DmValue(new DmResource("file")) })
            Throws(() => runtime.InvokeGlobal("test_split_default", new DmValue("abc"), delimiter), "non-string delimiter");
        foreach (var start in new[] { -1f, 0f, 1.5f, 2f, float.NaN, float.PositiveInfinity })
            Throws(() => runtime.InvokeGlobal("test_split_arguments", new DmValue("é,a,b"), new DmValue(","), new DmValue(start), new DmValue(0f), new DmValue(0f)), "indexed search bounds");
        foreach (var end in new[] { -1f, 1f, 2f, 0.5f, float.NaN, float.NegativeInfinity })
            Throws(() => runtime.InvokeGlobal("test_split_arguments", new DmValue("é,a,b"), new DmValue(","), new DmValue(1f), new DmValue(end), new DmValue(0f)), "indexed search bounds");
        foreach (var flag in new[] { new DmValue(-1f), new DmValue(0.5f), new DmValue(2f), new DmValue(float.NaN), new DmValue(float.PositiveInfinity), new DmValue("1") })
            Throws(() => runtime.InvokeGlobal("test_split_arguments", new DmValue("a,b"), new DmValue(","), new DmValue(1f), new DmValue(0f), flag), "include_delimiters supports only");
        foreach (var malformed in new[] { new string((char)0xd800, 1), new string((char)0xdc00, 1), new string(new[] { (char)0xd800, 'x' }) }) {
            Throws(() => runtime.InvokeGlobal("test_split_default", new DmValue(malformed), new DmValue(",")), "malformed UTF-16");
            Throws(() => runtime.InvokeGlobal("test_split_default", new DmValue("abc"), new DmValue(malformed)), "malformed UTF-16");
        }
        Check(ReferenceEquals(prior, runtime.GetGlobal("split_result").Value), "Unsupported split published a partial result.");
    }));
    tests.Add(($"splittext reuses validation only for the owning snapshot string: {artifact}", () => {
        var project = CompiledProject.Load(artifact);
        var prefix = new string('x', 32);
        var files = new Dictionary<string, byte[]> {
            ["a"] = System.Text.Encoding.UTF8.GetBytes(prefix + "😀\r,tail"),
            ["b"] = System.Text.Encoding.UTF8.GetBytes(prefix + "😀,tail"),
            ["c"] = [.. System.Text.Encoding.ASCII.GetBytes(prefix), 0xe9, (byte)'a', (byte)',', 13, 10]
        };
        var inventory = new DmFileInventory(files.Keys.Append("tracked-without-text"));
        var snapshot = new DmTextFileSnapshot(inventory, files);
        var other = new DmTextFileSnapshot(inventory, files);
        DmRuntime Runtime(int fuel, DmTextFileSnapshot? texts) {
            var runtime = new DmRuntime(project, inventory, texts) { InstructionBudget = fuel };
            runtime.Boot();
            return runtime;
        }
        void Split(DmRuntime runtime, string text, string delimiter = ",") =>
            runtime.InvokeGlobal("test_split_default", new DmValue(text), new DmValue(delimiter));
        DmList Result(DmRuntime runtime) => (DmList)runtime.GetGlobal("split_result").Value!;

        // The fixture loads two arguments, calls splittext, assigns, pops and implicitly returns.
        // For one comma, validation of the delimiter, the search and emission cost 1 + n + (n - 1).
        const int dispatches = 6;
        foreach (var path in files.Keys) {
            var owned = snapshot.ReadText(path)!;
            var expected = path == "c" ? new[] { prefix + "éa", "\n" } : new[] { prefix + "😀", "tail" };
            var nativeWork = files.Count + 2 * owned.Length;
            var exact = Runtime(dispatches + nativeWork, snapshot);
            exact.InvokeGlobal("test_file_snapshot_read", new DmValue(path));
            var fromDm = (string)exact.GetGlobal("file_snapshot_result").Value!;
            Check(ReferenceEquals(owned, fromDm), "file2text did not return the immutable snapshot entry.");
            Split(exact, fromDm);
            var first = Result(exact);
            Check(first.Values.Select(v => v.Value).SequenceEqual(expected), "Decoded split fields changed.");
            first.Values.Clear();
            Split(exact, owned);
            Check(!ReferenceEquals(first, Result(exact)) && Result(exact).Values.Select(v => v.Value).SequenceEqual(expected),
                "Result mutation crossed a successful split boundary.");
            Throws(() => Split(Runtime(dispatches + nativeWork - 1, snapshot), owned), "Instruction budget exhausted");
            var oneShortInNative = Runtime(3 + nativeWork - 1, snapshot);
            Split(oneShortInNative, "");
            var prior = Result(oneShortInNative);
            Throws(() => Split(oneShortInNative, owned), "splittext work budget");
            Check(ReferenceEquals(prior, Result(oneShortInNative)), "A failed split published its partially emitted list.");
        }

        var source = snapshot.ReadText("a")!;
        var hitBudget = dispatches + files.Count + 2 * source.Length;
        var hit = Runtime(hitBudget, snapshot);
        Split(hit, source);
        var saved = Result(hit);
        foreach (var copy in new[] { new string(source.AsSpan()), other.ReadText("a")! }) {
            Check(copy == source && !ReferenceEquals(copy, source), "Negative control must use a distinct equal string.");
            Throws(() => Split(hit, copy), "splittext work budget");
            Check(ReferenceEquals(saved, Result(hit)), "Foreign text replaced the last completed split.");
            // A miss pays the whole membership check AND the original source scan.
            Split(Runtime(hitBudget + source.Length, snapshot), copy);
            Throws(() => Split(Runtime(hitBudget + source.Length - 1, snapshot), copy), "Instruction budget exhausted");
        }
        Split(Runtime(dispatches + 3 * source.Length, null), source);
        foreach (var shortText in new[] { "a,", "a,b" })
            Split(Runtime(dispatches + 3 * shortText.Length, snapshot), shortText);
        var malformed = source + '\ud800';
        var normal = Runtime(1000, snapshot);
        Split(normal, source);
        var priorResult = Result(normal);
        Throws(() => Split(normal, malformed), "malformed UTF-16");
        Throws(() => Split(normal, source, malformed), "malformed UTF-16");
        Check(ReferenceEquals(priorResult, Result(normal)), "Malformed text replaced the last completed split.");
    }));
    tests.Add(($"splittext work and allocation limits remain distinct and atomic: {artifact}", () => {
        var project = CompiledProject.Load(artifact);
        var limited = new DmRuntime(project) { InstructionBudget = 2000 }; limited.Boot();
        limited.InvokeGlobal("test_split_default", new DmValue("seed"), new DmValue(",")); var prior = limited.GetGlobal("split_result").Value;
        Throws(() => limited.InvokeGlobal("test_split_default", new DmValue(new string('a', 128)), new DmValue(new string('a', 64) + "b")), "splittext work budget");
        Check(ReferenceEquals(prior, limited.GetGlobal("split_result").Value), "Work failure published partial split.");
        var normal = new DmRuntime(project); normal.Boot();
        normal.InvokeGlobal("test_split_default", new DmValue(new string('a', 128)), new DmValue(new string('a', 64) + "b"));
        Check(((DmList)normal.GetGlobal("split_result").Value!).Values.Count == 1, "Adequate-budget no-match control failed.");
        var allocations = new DmRuntime(project) { InstructionBudget = 5_000_000 }; allocations.Boot();
        allocations.InvokeGlobal("test_split_default", new DmValue("seed"), new DmValue(",")); prior = allocations.GetGlobal("split_result").Value;
        Throws(() => allocations.InvokeGlobal("test_split_default", new DmValue(new string(',', 100_000)), new DmValue(",")), "list allocation budget");
        Check(ReferenceEquals(prior, allocations.GetGlobal("split_result").Value), "List allocation failure replaced prior output.");
        Throws(() => allocations.InvokeGlobal("test_split_default", new DmValue(new string('x', 524_289)), new DmValue(",")), "splittext output allocation budget");
        Check(ReferenceEquals(prior, allocations.GetGlobal("split_result").Value), "Output byte failure replaced prior output.");
        Throws(() => allocations.InvokeGlobal("test_split_twice", new DmValue(new string('x', 300_000)), new DmValue(",")), "splittext output allocation budget");
        var first = (DmList)allocations.GetGlobal("split_result").Value!;
        Check(first.Values.Count == 1 && ((string)first.Values[0].Value!).Length == 300_000, "Second split failure lost the first completed result.");
        allocations.InvokeGlobal("test_split_default", new DmValue(new string('x', 300_000)), new DmValue(","));
        Check(!ReferenceEquals(first, allocations.GetGlobal("split_result").Value), "Public execution did not reset output budget.");
    }));
    tests.Add(($"splittext Boot output budget survives deferred drain: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var strings = json["Strings"]!.AsArray();
        var placeholder = strings.Select((value, index) => (value, index)).Single(item => item.value!.GetValue<string>() == "split-boot-placeholder").index;
        strings[placeholder] = new string('x', 300_000);
        var helper = json["Procs"]!.AsArray().Single(p => p!["Name"]!.GetValue<string>() == "test_split_boot_budget")!;
        var worldId = TypeId(json, "/world");
        var worldNew = json["Procs"]!.AsArray().Last(p => p!["Name"]!.GetValue<string>() == "New" && p["OwningTypeId"]!.GetValue<int>() == worldId)!;
        worldNew["Bytecode"] = helper["Bytecode"]!.DeepClone();
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())) { InstructionBudget = 5_000_000 };
        Throws(runtime.Boot, "splittext output allocation budget");
        Check(((string)((DmList)runtime.GetGlobal("split_result").Value!).Values[0].Value!).Length == 300_000, "Deferred failure lost completed Boot result.");
        runtime.InvokeGlobal("test_split_default", new DmValue("ok"), new DmValue(","));
        Check(((DmList)runtime.GetGlobal("split_result").Value!).Values[0].Value is string value && value == "ok", "Next public execution did not reset split budget.");

        json["GlobalInitProc"] = helper.DeepClone();
        using var session = new DmStartupSession(CompiledProject.Parse(json.ToJsonString()));
        Throws(() => session.Advance(), "splittext work budget");
        Check(session.GlobalWork is { StepSpent: > 0, Remaining: > 0 } work &&
            work.Remaining + work.StepSpent == DmRuntime.DefaultInstructionBudget,
            "Rejecting the oversized source scan must preserve both prior dispatch charges and unspent work.");
    }));
    tests.Add(($"splittext malformed native call arity fails before empty-input handling: {artifact}", () => {
        foreach (var count in new[] { 0, 1, 6 }) {
            var json = JsonNode.Parse(File.ReadAllText(artifact))!;
            var procs = json["Procs"]!.AsArray();
            var native = procs.Select((value, index) => (value, index)).Single(p => p.value!["Name"]!.GetValue<string>() == "splittext" && (p.value["OwningTypeId"]?.GetValue<int>() ?? 0) == 0).index;
            var helper = procs.Single(p => p!["Name"]!.GetValue<string>() == "test_split_default")!;
            var bytes = new List<byte>();
            for (var i = 0; i < count; i++) bytes.Add((byte)DreamProcOpcode.PushNull);
            bytes.Add((byte)DreamProcOpcode.Call); bytes.Add(11); bytes.AddRange(BitConverter.GetBytes(native));
            bytes.Add(count == 0 ? (byte)0 : (byte)1); bytes.AddRange(BitConverter.GetBytes(count)); bytes.Add((byte)DreamProcOpcode.Return);
            helper["Bytecode"] = Convert.ToBase64String(bytes.ToArray());
            var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
            Throws(() => runtime.InvokeGlobal("test_split_default"), "requires two to five arguments");
        }
    }));
    tests.Add(($"splittext executable native-name body remains executable: {artifact}", () => {
        var json = JsonNode.Parse(File.ReadAllText(artifact))!;
        var proc = json["Procs"]!.AsArray().First(p => p!["Name"]!.GetValue<string>() == "splittext")!;
        var bytes = new List<byte> { (byte)DreamProcOpcode.ReturnFloat }; bytes.AddRange(BitConverter.GetBytes(7f)); proc["Bytecode"] = Convert.ToBase64String(bytes.ToArray());
        var runtime = new DmRuntime(CompiledProject.Parse(json.ToJsonString())); runtime.Boot();
        runtime.InvokeGlobal("test_split_default", new DmValue("text"), new DmValue(""));
        Check(runtime.GetGlobal("split_result").Number == 7, "Executable splittext body intercepted by native implementation.");
    }));
}


foreach (var artifact in new[] { semanticsPath, optimizedPath }) {
    tests.Add(($"owned global startup constructs separate null-location mobs before and through New: {artifact}", () => {
        var project = StartupProject(artifact, globalInitializer: "test_offmap_startup", worldInitializer: "test_dispatch_world");
        using var session = new DmStartupSession(project);
        for (var i = 0; !session.AdvanceGlobals(1); i++)
            Check(i < 2000, "Null-location initialization failed to complete within the fixture bound.");
        Check(session.LogCount == 4 && session.PendingThreads == 0, "Global construction ran callbacks out of order.");
        var runtime = session.Advance() ?? throw new Exception("Successful startup lost its world.");
        var first = runtime.GetGlobal("first_offmap_mob");
        var second = runtime.GetGlobal("second_offmap_mob");
        Check(first.Value is DmObject && second.Value is DmObject && !ReferenceEquals(first.Value, second.Value) &&
            runtime.MapEntities.Count == 0, "Null-location mobs must have independent off-map identities.");
        runtime.InvokeGlobal("test_offmap_after");
        string Row(string phase, int opacity, int marker) => $"{phase} 1 0 0 0 1 1 {opacity} {marker}";
        var expected = new[] { Row("child", 1, 0), Row("parent", 1, 0), Row("returned", 1, 0), Row("parent", 0, 0),
            "world-started", Row("first", 1, 7), Row("second", 0, 0) };
        Check(runtime.Logs.Select(l => l.Text).SequenceEqual(expected),
            "Wrong initializer, membership, coordinates, inherited opacity or New order: " + string.Join(", ", runtime.Logs.Select(l => l.Text)));

        foreach (var value in new[] { 0f, -0.5f, 2f }) {
            runtime.InvokeGlobal("test_offmap_set_opacity", value);
            runtime.InvokeGlobal("test_offmap_after");
            Check(runtime.Logs[^2].Text == Row("first", value == 0 ? 0 : 1, 7) && runtime.Logs[^1].Text == Row("second", 0, 0),
                "A numeric opacity write changed identity or normalization.");
        }
        foreach (var invalid in new DmValue[] { "unsupported", float.NaN, float.PositiveInfinity })
            Throws(() => runtime.InvokeGlobal("test_offmap_set_opacity", invalid), "finite number");
        Throws(() => runtime.InvokeGlobal("test_offmap_write_const", first), "const null-location mob.stable");
        Throws(() => runtime.InvokeGlobal("test_offmap_set_loc"), "null-location mob.loc");
        Throws(() => runtime.InvokeGlobal("test_offmap_read_contents"), "null-location mob.contents");
        runtime.InvokeGlobal("test_offmap_after");
        Check(runtime.Logs[^2].Text == Row("first", 1, 7), "A rejected native write changed the instance.");
        Throws(() => runtime.InvokeGlobal("test_offmap_startup"), "native/atom type");
        Check(ReferenceEquals(runtime.GetGlobal("first_offmap_mob").Value, first.Value),
            "Post-startup allocation replaced the retained mob.");

        using var otherSession = new DmStartupSession(StartupProject(artifact, globalInitializer: "test_offmap_dynamic",
            worldInitializer: "test_dispatch_world"));
        Check(otherSession.Advance() is null, "A second session published during globals.");
        var other = otherSession.Advance() ?? throw new Exception("Second world did not publish.");
        var owned = (DmObject)other.GetGlobal("first_offmap_mob").Value!;
        void Membership(DmValue value, float expectedValue) {
            other.InvokeGlobal("test_offmap_membership", value);
            var pair = (DmList)other.GetGlobal("offmap_membership_result").Value!;
            Check(pair.Values.Count == 2 && pair.Values.All(v => v.Value is float n && n == expectedValue),
                "World and world.contents membership must produce the same numeric boolean.");
        }
        Membership(new DmValue(owned), 1);
        other.InvokeGlobal("test_istype_allocate");
        foreach (var value in new DmValue[] { DmValue.Null, 1, "text", new(new DmList()), new(new DmResource("semantics.dm")),
            owned.Variables["type"], new(other.World), other.GetGlobal("istype_result") })
            Membership(value, 0);
        var lastResult = other.GetGlobal("offmap_membership_result");
        Throws(() => other.InvokeGlobal("test_offmap_membership", first), "does not belong to this world");
        foreach (var invalid in new DmValue[] { new(new DmAssocList()), new(new DmObject(owned.TypeId, owned.TypePath)),
            new(new DmTypeReference(int.MaxValue, owned.TypePath)), new(new object()) })
            Throws(() => other.InvokeGlobal("test_offmap_membership", invalid), "membership");
        Check(ReferenceEquals(other.GetGlobal("offmap_membership_result").Value, lastResult.Value),
            "A rejected membership test assigned a result.");
    }));
    tests.Add(($"synthetic initializer observes registered null-location mob before New: {artifact}", () => {
        var project = StartupProject(artifact, globalInitializer: "test_offmap_one_opaque_mob", worldInitializer: "test_dispatch_world",
            configure: json => {
                // DreamMaker rejects src in a declared variable initializer. Instrument the compiler-owned
                // slot with a same-owner DM method that observes src, then initializes the ordinary marker.
                var owner = TypeId(json, "/mob/nullspace_probe");
                var procs = json["Procs"]!.AsArray();
                var initializer = procs[json["Types"]![owner]!["InitProc"]!.GetValue<int>()]!;
                var witness = procs.Single(p => p!["Name"]!.GetValue<string>() == "observe_offmap_initializer" &&
                    p["OwningTypeId"]!.GetValue<int>() == owner)!;
                foreach (var field in new[] { "Bytecode", "SourceInfo", "MaxStackSize" })
                    initializer[field] = witness[field]!.DeepClone();
            });
        using var session = new DmStartupSession(project);
        Check(session.Advance() is null, "Global initialization published a partial mob.");
        var runtime = session.Advance() ?? throw new Exception("Successful startup lost its world.");
        var mob = (DmObject)runtime.GetGlobal("first_offmap_mob").Value!;
        var observed = (DmList)runtime.GetGlobal("offmap_initializer_observation").Value!;
        Check(observed.Values.Count == 9 && ReferenceEquals(observed.Values[0].Value, mob) &&
            observed.Values.Skip(1).SequenceEqual(new DmValue[] { 1, 1, 1, DmValue.Null, 0, 0, 0, DmValue.Null }),
            "Initializer did not observe the returned mob with inherited opacity, membership, null loc and zero coordinates before marker assignment.");
        Check(runtime.Logs[0].Text == "child 1 0 0 0 1 1 1 0",
            "New did not observe the marker written by the instrumented initializer.");
    }));
    tests.Add(($"null-location construction faults and exhaustion close the owned startup session: {artifact}", () => {
        foreach (var (proc, diagnostic, logs) in new[] {
            ("test_offmap_abort", "world.tick_usage", 3),
            ("test_offmap_budget", "Instruction budget exhausted", 3),
            ("test_offmap_spawn", "spawn", 3),
            ("test_offmap_immediate_spawn", "spawn", 3),
            ("test_offmap_sleep", "yield", 3),
            ("test_offmap_nested", "nested", 3),
            ("test_offmap_placed", "one positional null", 1),
            ("test_offmap_extra_args", "one positional null", 0)
        }) {
            using var session = new DmStartupSession(StartupProject(artifact, globalInitializer: proc));
            var error = StartupError<CompatibilityException>(() => session.Advance());
            Check(error.Message.Contains(diagnostic, StringComparison.OrdinalIgnoreCase) &&
                session.LogCount == logs && session.PendingThreads == 0, $"{proc}: {error.Message} (logs={session.LogCount}, pending={session.PendingThreads})");
            if (proc == "test_offmap_budget")
                Check(session.GlobalWork is { Remaining: 0 }, "Constructor spin escaped its cumulative budget.");
            StartupError<InvalidOperationException>(() => session.Advance());
        }
    }));
    tests.Add(($"null-location construction rejects unverified defaults and empty hooks before New: {artifact}", () => {
        foreach (var invalidHook in new[] { false, true }) {
            var project = StartupProject(artifact, globalInitializer: "test_offmap_startup", configure: json => {
                if (invalidHook) {
                    var owner = TypeId(json, "/mob/nullspace_probe/opaque/child");
                    var hook = json["Procs"]!.AsArray().Single(p => p!["Name"]!.GetValue<string>() == "New" &&
                        p["OwningTypeId"]?.GetValue<int>() == owner)!;
                    hook["Bytecode"] = "";
                } else {
                    var owner = TypeId(json, "/mob/nullspace_probe/opaque");
                    json["Types"]![owner]!["Variables"]!["opacity"] = 2;
                }
            });
            using var session = new DmStartupSession(project);
            Throws(() => session.Advance(), invalidHook ? "unverified empty" : "zero or one opacity");
            Check(session.LogCount == 0 && session.PendingThreads == 0, "Invalid construction ran a gameplay callback.");
            StartupError<InvalidOperationException>(() => session.Advance());
        }
    }));
    tests.Add(($"cancelling a parked mob constructor closes its world before publication: {artifact}", () => {
        var project = StartupProject(artifact, globalInitializer: "test_offmap_startup", worldInitializer: "test_dispatch_world");
        using var token = new CancellationTokenSource();
        using var session = new DmStartupSession(project, cancellationToken: token.Token);
        for (var i = 0; session.LogCount == 0; i++)
            Check(i < 1000 && !session.AdvanceGlobals(1), "Constructor did not reach its cancellable prefix.");
        token.Cancel();
        StartupError<OperationCanceledException>(() => session.Advance());
        StartupError<InvalidOperationException>(() => session.Advance());
        Check(session.LogCount == 1 && session.PendingThreads == 0, "Cancelled constructor resumed after its observed prefix.");

        var direct = new DmRuntime(project);
        Throws(direct.Boot, "native/atom type");
        Check(direct.Logs.Count == 0 && direct.GetGlobal("first_offmap_mob").IsNull,
            "Direct Boot allowed a partial null-location constructor.");
        using var wrongPhase = new DmStartupSession(StartupProject(artifact, globalInitializer: "test_dispatch_world",
            worldInitializer: "test_offmap_startup"));
        Check(wrongPhase.Advance() is null, "Successful globals published before world.New.");
        Throws(() => wrongPhase.Advance(), "native/atom type");
        StartupError<InvalidOperationException>(() => wrongPhase.Advance());
    }));
}


foreach (var artifact in new[] { semanticsPath, optimizedPath }) {
    var parentPath = "/mob/offmap_deferred";
    CompiledProject DeferredProject(string globals = "test_offmap_deferred_startup", Action<JsonNode>? configure = null) =>
        StartupProject(artifact, globalInitializer: globals, worldInitializer: "test_dispatch_world", configure: configure);

    tests.Add(($"positive constructor spawn runs once after its inherited New returns: {artifact}", () => {
        foreach (var increments in new double[][] { [9, 1], [10] }) {
            using var session = new DmStartupSession(DeferredProject());
            Check(session.Advance() is null && session.PendingThreads == 1 && session.LogCount == 4,
                "Positive spawn suspended New or published a world before boot completed.");
            var runtime = session.Advance() ?? throw new Exception("Completed startup did not publish.");
            var prefix = new[] { "child entered", "parent returned", "child returned", "caller returned", "world-started" };
            Check(runtime.Logs.Select(log => log.Text).SequenceEqual(prefix) && runtime.Logs.All(log => log.Time == 0) &&
                runtime.GetGlobal("deferred_capture").IsNull, "Deferred callback ran during construction or world.New.");
            foreach (var elapsed in increments) {
                runtime.AdvanceBy(elapsed);
                if (runtime.Time < 10)
                    Check(runtime.PendingThreads == 1 && runtime.GetGlobal("deferred_capture").IsNull && runtime.Logs.Count == prefix.Length,
                        "Constructor callback ran before its due time.");
            }
            var mob = (DmObject)runtime.GetGlobal("deferred_mob").Value!;
            var captured = (DmList)runtime.GetGlobal("deferred_capture").Value!;
            Check(captured.Values.SequenceEqual(new DmValue[] { new(mob), DmValue.Null, DmValue.Null, "argument at spawn",
                "local at spawn", mob.Variables["shared_values"], "shared edit", "result at spawn", 10 }),
                "Deferred callback lost its receiver, client guard, copied bindings, shared list, result or due time.");
            runtime.AdvanceBy(10);
            Check(runtime.PendingThreads == 0 && runtime.Logs.Count == prefix.Length + 1 &&
                runtime.Logs[^1] == new RuntimeLog(10, "callback"), "Deferred callback was lost, repeated or ran late.");
        }
    }));

    tests.Add(($"fault or cancellation after constructor enqueue discards the startup candidate: {artifact}", () => {
        using var failedSession = new DmStartupSession(DeferredProject("test_offmap_deferred_fault"));
        Throws(() => failedSession.Advance(), "world.tick_usage");
        Check(failedSession.PendingThreads == 1 && failedSession.LogCount == 4,
            "Initializer fault did not occur between queuing the child and running it.");
        StartupError<InvalidOperationException>(() => failedSession.Advance());

        var project = DeferredProject();
        using var token = new CancellationTokenSource();
        using var cancelled = new DmStartupSession(project, cancellationToken: token.Token);
        for (var i = 0; cancelled.PendingThreads == 0; i++)
            Check(i < 1000 && !cancelled.AdvanceGlobals(1), "Spawn did not enqueue during constructor stepping.");
        token.Cancel();
        StartupError<OperationCanceledException>(() => cancelled.Advance());
        StartupError<InvalidOperationException>(() => cancelled.Advance());
        Check(cancelled.PendingThreads == 1 && cancelled.LogCount == 1, "Cancellation resumed the constructor or callback.");
        using var fresh = new DmStartupSession(project);
        Check(fresh.Advance() is null && fresh.PendingThreads == 1, "A discarded callback escaped into a fresh world.");
        var runtime = fresh.Advance() ?? throw new Exception("Fresh startup did not publish.");
        runtime.AdvanceBy(10);
        Check(runtime.PendingThreads == 0 && runtime.Logs.Count(l => l.Text == "callback") == 1,
            "Fresh runtime ran a callback owned by a discarded session.");
    }));

    tests.Add(($"constructor spawn reserves frame and queue work before enqueue: {artifact}", () => {
        var project = DeferredProject(configure: json => {
            var owner = TypeId(json, parentPath);
            var parentNew = json["Procs"]!.AsArray().Single(p => p!["Name"]!.GetValue<string>() == "New" &&
                p["OwningTypeId"]?.GetValue<int>() == owner)!;
            // Price a large but supported frame twice, on entry to New and at the spawn capture.
            parentNew["MaxVariableId"] = 38_000;
        });
        using var standard = new DmStartupSession(project);
        Throws(() => standard.Advance(), "budget exhausted during null-location mob spawn");
        Check(standard.PendingThreads == 0 && standard.LogCount == 1, "Rejected spawn queued a child or resumed its parent.");
        StartupError<InvalidOperationException>(() => standard.Advance());
        using var extended = new DmStartupSession(project, null, null, default, null, DmGlobalInitializationProfile.Extended);
        Check(extended.Advance() is null && extended.PendingThreads == 1, "Same finite capture failed with sufficient cumulative work.");
        var runtime = extended.Advance() ?? throw new Exception("Extended fixture did not publish.");
        runtime.AdvanceBy(10);
        Check(runtime.PendingThreads == 0 && runtime.Logs[^1] == new RuntimeLog(10, "callback"),
            "The sufficiently funded callback did not complete.");
    }));

    tests.Add(($"constructor spawn requires a New frame, supported timing and delay: {artifact}", () => {
        void Denied(CompiledProject project, int logs) {
            using var session = new DmStartupSession(project);
            Throws(() => session.Advance(), "spawn");
            Check(session.LogCount == logs && session.PendingThreads == 0, "A denied context or delay enqueued work.");
            StartupError<InvalidOperationException>(() => session.Advance());
        }
        Denied(DeferredProject("test_offmap_deferred_helper"), 1);
        Denied(DeferredProject(configure: json => {
            // Install the actual helper body in this synthetic initializer to test frame-role admission.
            var owner = TypeId(json, parentPath);
            var procs = json["Procs"]!.AsArray();
            var init = procs[json["Types"]![owner]!["InitProc"]!.GetValue<int>()]!;
            var helper = procs.Single(p => p!["Name"]!.GetValue<string>() == "queue_outside_new" &&
                p["OwningTypeId"]?.GetValue<int>() == owner)!;
            foreach (var field in new[] { "Bytecode", "SourceInfo", "MaxStackSize" })
                init[field] = helper[field]!.DeepClone();
        }), 0);
        foreach (var (field, value) in new[] { ("tick_lag", 2), ("fps", 20) })
            Denied(DeferredProject(configure: json => json["Types"]![TypeId(json, "/world")]!["Variables"]![field] = value), 1);
        foreach (var delay in new[] { 0.5f, 2_147_483_648f })
            Denied(DeferredProject("test_offmap_spawn", json => {
                var index = json["Globals"]!["Names"]!.AsArray().Select(n => n!.GetValue<string>()).ToList().IndexOf("offmap_probe_delay");
                json["Globals"]!["Globals"]![index.ToString()] = delay;
            }), 3);
    }));
}


foreach (var artifact in new[] { semanticsPath, optimizedPath }) {
    CompiledProject ScreenProject(string globals = "test_screen_globals", string? mode = null, Action<JsonNode>? configure = null) =>
        StartupProject(artifact, globalInitializer: globals, worldInitializer: "test_dispatch_world", configure: json => {
            if (mode is not null) {
                var index = json["Globals"]!["Names"]!.AsArray().Select(n => n!.GetValue<string>()).ToList().IndexOf("screen_mode");
                json["Globals"]!["Globals"]![index.ToString()] = mode;
            }
            configure?.Invoke(json);
        });

    const string maskPath = "/obj/screen/fixture_mask";
    CompiledProject MaskKind(string path, string? mode = null, Action<JsonNode>? configure = null) =>
        ScreenProject("test_mask_kind", mode, json => {
            configure?.Invoke(json);
            var names = json["Globals"]!["Names"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();
            json["Globals"]!["Globals"]![names.IndexOf("mask_kind").ToString()] =
                new JsonObject { ["type"] = 1, ["value"] = TypeId(json, path) };
        });

    JsonNode ForwardSlots(JsonNode json, string ownerPath, string method) {
        var owner = TypeId(json, ownerPath);
        var procs = json["Procs"]!.AsArray();
        var target = procs.Single(p => p!["OwningTypeId"]?.GetValue<int>() == owner && p["Name"]!.GetValue<string>() == method)!;
        var split = procs.Select((p, id) => (p, id)).Single(item => item.p!["Name"]!.GetValue<string>() == "splittext" &&
            (item.p["OwningTypeId"]?.GetValue<int>() ?? 0) == 0).id;
        target["Bytecode"] = Convert.ToBase64String([(byte)DreamProcOpcode.Call, 11,
            .. BitConverter.GetBytes(split), 4, 0, 0, 0, 0, (byte)DreamProcOpcode.Return]);
        target["SourceInfo"] = new JsonArray();
        return target;
    }

    tests.Add(($"HUD datum creates and retains independent null-location screen objects: {artifact}", () => {
        var project = ScreenProject();
        using var session = new DmStartupSession(project);
        Check(session.Advance() is null && session.LogCount == 5 && session.PendingThreads == 0,
            "HUD globals published early or changed constructor order.");
        var runtime = session.Advance() ?? throw new Exception("Successful HUD startup did not publish.");
        var hud = (DmObject)runtime.GetGlobal("fixture_hud").Value!;
        var first = (DmObject)hud.Variables["first"].Value!; var second = (DmObject)hud.Variables["second"].Value!;
        var mob = (DmObject)runtime.GetGlobal("hud_mob").Value!;
        Check(ReferenceEquals(hud.Variables["first_alias"].Value, first) && ReferenceEquals(runtime.GetGlobal("last_screen").Value, second) &&
            !ReferenceEquals(first, second) && runtime.MapEntities.Count == 0,
            "A constructor alias lost its screen or a null-location object entered the map.");
        Check(runtime.Logs.Select(l => l.Text).SequenceEqual(new[] {
            "screen New", "first returned", "screen New", "second returned", "parent 1 0 0 0 1 1 0 0", "world-started"
        }), "Nested HUD constructor order changed.");

        foreach (var screen in new[] { first, second }) {
            var seen = (DmList)screen.Variables["new_seen"].Value!;
            DmValue[] expected = [new(screen), DmValue.Null, 0, 0, 0, 1, 1, 0, "screen initial", DmValue.Null,
                DmValue.Null, DmValue.Null, DmValue.Null, DmValue.Null];
            Check(seen.Values.SequenceEqual(expected), "Screen New lost its src, null location/arguments, membership or field initializer.");
            runtime.InvokeGlobal("test_screen_after", new DmValue(screen));
            var after = (DmList)runtime.GetGlobal("after_screen_new").Value!;
            Check(after.Values.SequenceEqual(new DmValue[] { new(screen), DmValue.Null, 0, 0, 0, 1, 1, 0,
                ReferenceEquals(screen, first) ? "first edit" : "screen initial" }), "Published screen fields differ from New or share state.");
        }
        var mobMarker = (DmList)mob.Variables["marker"].Value!;
        runtime.InvokeGlobal("test_offmap_membership", new DmValue(mob));
        var memberships = (DmList)runtime.GetGlobal("offmap_membership_result").Value!;
        Check(memberships.Values.SequenceEqual(new DmValue[] { 1, 1 }) && mobMarker.Values.Single().Value is 0f &&
            !ReferenceEquals(first.Variables["marker"].Value, second.Variables["marker"].Value) &&
            !ReferenceEquals(first.Variables["marker"].Value, mobMarker),
            "Creating a screen affected mob membership or shared a per-instance list.");
        foreach (var value in new[] { -0.5f, 0f, 2f }) {
            runtime.InvokeGlobal("test_screen_set_opacity", new DmValue(first), value);
            runtime.InvokeGlobal("test_screen_after", new DmValue(first));
            var row = (DmList)runtime.GetGlobal("after_screen_new").Value!;
            Check(row.Values[7].Value is float opacity && opacity == (value == 0 ? 0 : 1),
                "Screen opacity did not reflect the normalized finite value.");
        }
        Throws(() => runtime.InvokeGlobal("test_screen_set_opacity", new DmValue(first), float.NaN), "finite number");
        runtime.InvokeGlobal("test_screen_after", new DmValue(second));
        Check(((DmList)runtime.GetGlobal("after_screen_new").Value!).Values[7].Value is 0f,
            "Writing opacity to one screen changed its sibling.");
        using var other = new DmStartupSession(project);
        Check(other.Advance() is null, "A second HUD world published during global initialization.");
        var foreign = other.Advance() ?? throw new Exception("Second HUD world did not publish.");
        Throws(() => foreign.InvokeGlobal("test_offmap_membership", new DmValue(first)), "does not belong to this world");
        Throws(() => foreign.InvokeGlobal("test_screen_set_opacity", new DmValue(first), 0), "does not belong to this world");
        runtime.InvokeGlobal("test_screen_after", new DmValue(first));
        Check(((DmList)runtime.GetGlobal("after_screen_new").Value!).Values[7].Value is 1f,
            "A rejected write changed screen opacity.");

        Throws(() => runtime.InvokeGlobal("test_screen_appearance"), "approved");
        Throws(() => runtime.InvokeGlobal("test_screen_loc_write"), ".loc");
        Throws(() => runtime.InvokeGlobal("test_screen_globals"), "native/atom type");
        Check(ReferenceEquals(runtime.GetGlobal("last_screen").Value, second) &&
            ReferenceEquals(runtime.GetGlobal("fixture_hud").Value, hud), "A rejected creation replaced a published screen.");
    }));

    tests.Add(($"screen HUD stores only approved DMI identity and its own ordinary appearance fields: {artifact}", () => {
        const string asset = "icons/sign.dmi";
        var resources = JsonNode.Parse(File.ReadAllText(artifact))!["Resources"]!.AsArray()
            .Select(node => node!.GetValue<string>()).ToArray();
        var token = resources.Single(name => name.EndsWith("/" + asset, StringComparison.Ordinal));
        var binding = new DmMapIconBinding(Array.IndexOf(resources, token), token, asset);
        var files = new DmFileInventory([asset]);
        var project = ScreenProject(globals: "test_screen_hud_startup");
        DmMapIconInventory Inventory(params DmMapIconBinding[] bindings) => new(project, files, bindings);
        using (var denied = new DmStartupSession(project, mapIcons: Inventory())) {
            Throws(() => denied.Advance(), "approved");
            Check(denied.LogCount == 5 && denied.PendingThreads == 0, "Unbound screen icon published an incomplete HUD.");
            StartupError<InvalidOperationException>(() => denied.Advance());
        }
        using var session = new DmStartupSession(project, mapIcons: Inventory(binding));
        Check(session.Advance() is null, "A screen icon write exposed an incomplete world.");
        var runtime = session.Advance() ?? throw new Exception("Approved screen appearance failed to publish.");
        var hud = (DmObject)runtime.GetGlobal("fixture_hud").Value!;
        var first = hud.Variables["first"];
        var second = hud.Variables["second"];
        DmValue[] View(DmValue subject) {
            runtime.InvokeGlobal("test_screen_view", subject);
            return ((DmList)runtime.GetGlobal("after_screen_new").Value!).Values.ToArray();
        }
        DmValue[] expected = [new(new DmResource(token)), "WEST,SOUTH to EAST,NORTH", "druggy", 17, 15, 0];
        DmValue[] defaults = [DmValue.Null, DmValue.Null, DmValue.Null, 20, 15, 1];
        Check(View(hud.Variables["first_alias"]).SequenceEqual(expected) && View(second).SequenceEqual(defaults),
            "An alias or untouched sibling observed the wrong screen appearance.");
        Throws(() => runtime.InvokeGlobal("test_screen_set_icon", first, new DmValue(new DmResource("unapproved.dmi"))), "approved");
        Throws(() => runtime.InvokeGlobal("test_screen_set_icon", first, token), "screen object.icon");
        Check(View(first).SequenceEqual(expected), "A rejected icon write replaced the authorized DMI.");
        void Set(string name, DmValue value) => runtime.InvokeGlobal("test_screen_appearance_field", first, name, value);
        foreach (var (name, value) in new (string, DmValue)[] {
            ("screen_loc", 7), ("screen_loc", "bad\nlocation"), ("screen_loc", "4-1"),
            ("screen_loc", new string('x', 28)), ("screen_loc", "4,1 "), ("icon_state", "é"),
            ("icon_state", "bad,state"), ("icon_state", " leading"), ("icon_state", new string('x', 16)),
            ("plane", 0.5f), ("layer", -1.5f), ("layer", 32), ("plane", -2), ("mouse_opacity", 3)
        }) Throws(() => Set(name, value), "screen object." + name);
        Check(View(hud.Variables["first_alias"]).SequenceEqual(expected), "A rejected field write changed the HUD.");
        Set("screen_loc", "ordinary invalid coordinate"); Set("icon_state", "arbitrary-state");
        var longest = View(first);
        Check(longest[1].Value is "ordinary invalid coordinate" && longest[2].Value is "arbitrary-state",
            "The measured upper text boundaries changed.");
        Set("layer", -1); Set("plane", 31); Set("mouse_opacity", 2); Set("screen_loc", "");
        var edges = View(first);
        Check(edges[1].IsNull && edges[3].Value is -1f && edges[4].Value is 31f && edges[5].Value is 2f,
            "Screen field boundaries or empty screen_loc normalization changed.");
        Set("icon_state", "");
        Check(View(first)[2].Value is "", "Empty state collapsed into null.");
        Set("icon_state", DmValue.Null);
        runtime.InvokeGlobal("test_screen_set_icon", first, DmValue.Null);
        var cleared = View(first);
        Check(cleared[0].IsNull && cleared[2].IsNull && View(second).SequenceEqual(defaults),
            "Clearing a screen icon or state changed a sibling or failed to clear its own field.");

        var inherited = ScreenProject(configure: json => {
            var parent = json["Types"]![TypeId(json, "/obj")]!;
            parent["Variables"]!["icon"] = new JsonObject { ["type"] = 0, ["resourcePath"] = token };
            json["Types"]![TypeId(json, "/obj/screen")]!["ConstVariables"] = new JsonArray("layer");
        });
        foreach (var granted in new[] { false, true }) {
            using var phase = new DmStartupSession(inherited, mapIcons: new DmMapIconInventory(inherited, files,
                granted ? [binding] : []));
            Check(phase.Advance() is null, "An inherited default published a partial screen.");
            var next = phase.Advance() ?? throw new Exception("Screen with an unread inherited icon failed to publish.");
            var screen = next.GetGlobal("last_screen");
            if (granted) {
                next.InvokeGlobal("test_screen_view", screen);
                Check(((DmList)next.GetGlobal("after_screen_new").Value!).Values[0] == new DmValue(new DmResource(token)),
                    "An approved inherited icon lost its compiler identity.");
                Throws(() => next.InvokeGlobal("test_screen_appearance_field", screen, "layer", 17), "const");
                next.InvokeGlobal("test_screen_view", screen);
                Check(((DmList)next.GetGlobal("after_screen_new").Value!).Values[3].Value is 20f, "Const layer mutated.");
            } else {
                Throws(() => next.InvokeGlobal("test_screen_view", screen), "approved");
                Check(next.GetGlobal("after_screen_new").IsNull, "An unbound inherited icon escaped its read guard.");
            }
        }
    }));

    const string maskRectangle = "WEST+2,SOUTH+2 to WEST+4,NORTH-2";
    DmRuntime RangeRuntime(string initializer = "test_screen_range_pair") {
        using var session = new DmStartupSession(ScreenProject(initializer));
        Check(session.Advance() is null, "A screen range escaped global initialization.");
        return session.Advance() ?? throw new Exception("Completed screen initialization did not publish.");
    }
    DmValue ReadRange(DmRuntime runtime, DmValue screen) {
        runtime.InvokeGlobal("test_screen_range_read", screen);
        return runtime.GetGlobal("after_screen_new");
    }

    tests.Add(($"screen_loc preserves inherited rectangles and independent HUD writes: {artifact}", () => {
        var runtime = RangeRuntime();
        var first = runtime.GetGlobal("mask_first");
        var twin = runtime.GetGlobal("mask_twin");
        var alias = runtime.GetGlobal("mask_alias");
        Check(ReferenceEquals(first.Value, alias.Value) && !ReferenceEquals(first.Value, twin.Value), "Screen aliases changed.");
        foreach (var screen in new[] { first, twin })
            Check(((DmObject)screen.Value!).Variables["constructor_location"].Value is maskRectangle &&
                ReadRange(runtime, screen).Value is maskRectangle, "New and the caller differ on an inherited range.");

        // The eight darkMask and four vimpaired assignments in pinned Civ13 hud.dm.
        foreach (var location in new[] {
            maskRectangle, "WEST+4,SOUTH+2 to EAST-5,SOUTH+4", "WEST+5,NORTH-4 to EAST-5,NORTH-2",
            "EAST-4,SOUTH+2 to EAST-2,NORTH-2", "WEST,SOUTH to EAST,SOUTH+1", "WEST,SOUTH+2 to WEST+1,NORTH",
            "EAST-1,SOUTH+2 to EAST,NORTH", "WEST+2,NORTH-1 to EAST-2,NORTH",
            "1,1 to 5,15", "5,1 to 10,5", "6,11 to 10,15", "11,1 to 15,15",
            "WEST-9,NORTH+9 to EAST+9,SOUTH-9", "WEST-0,NORTH+0 to EAST+0,SOUTH-0",
            "4,1", "WEST,SOUTH to EAST,NORTH", "ordinary invalid coordinate"
        }) {
            runtime.InvokeGlobal("test_screen_appearance_field", first, "screen_loc", location);
            Check(ReadRange(runtime, alias).Value as string == location && ReadRange(runtime, twin).Value is maskRectangle,
                $"The range '{location}' lost text or changed an independent instance.");
        }
        foreach (var empty in new[] { DmValue.Null, new DmValue("") }) {
            runtime.InvokeGlobal("test_screen_appearance_field", first, "screen_loc", empty);
            Check(ReadRange(runtime, alias).IsNull && ReadRange(runtime, twin).Value is maskRectangle,
                "Clearing screen_loc lost its null normalization or cleared another instance.");
        }
    }));

    tests.Add(($"screen range admission stays bounded and field-specific: {artifact}", () => {
        var runtime = RangeRuntime("test_screen_globals");
        var hud = (DmObject)runtime.GetGlobal("fixture_hud").Value!;
        var first = hud.Variables["first"];
        runtime.InvokeGlobal("test_screen_appearance_field", first, "screen_loc", maskRectangle);
        // Some of these values are retained by BYOND. The engine only admits a bounded subset.
        foreach (var rejected in new[] { "WEST,SOUTH to EAST,SOUTH+10", "west,SOUTH to EAST,SOUTH+1",
            "WEST,SOUTH TO EAST,SOUTH+1", "WEST,SOUTH  to EAST,SOUTH+1", "WEST+1,SOUTH to EAST,SOUTH\n",
            "NORTH+1,WEST to EAST,SOUTH", "WEST+١,SOUTH to EAST,SOUTH", "WEST,SOUTH to EAST,SOUTH+",
            maskRectangle + "X", new string('X', 28), "4-1" })
            Throws(() => runtime.InvokeGlobal("test_screen_appearance_field", first, "screen_loc", rejected), "screen object.screen_loc");
        Throws(() => runtime.InvokeGlobal("test_screen_appearance_field", first, "icon_state", maskRectangle), "screen object.icon_state");
        Throws(() => runtime.InvokeGlobal("test_mask_set_name", first, maskRectangle), "screen object.name");
        Check(ReadRange(runtime, hud.Variables["first_alias"]).Value is maskRectangle, "A denied write replaced screen_loc.");

        var invalid = ScreenProject("test_screen_range_pair", configure: json =>
            json["Types"]![TypeId(json, "/obj/screen/fixture_range")]!["Variables"]!["screen_loc"] = maskRectangle + "X");
        using var failed = new DmStartupSession(invalid);
        Throws(() => failed.Advance(), "screen object.screen_loc");
        StartupError<InvalidOperationException>(() => failed.Advance());
    }));

    tests.Add(($"screen range validation charges work before replacing the prior location: {artifact}", () => {
        var runtime = RangeRuntime("test_screen_globals");
        var hud = (DmObject)runtime.GetGlobal("fixture_hud").Value!;
        var first = hud.Variables["first"];
        // Each additional character of padding consumes three splittext work units.
        // Find the ordinary frame's boundary for a one-character write in this compiler mode.
        void Assign(int padding, string value) =>
            runtime.InvokeGlobal("test_screen_range_budget", first, new string('x', padding), value);
        var funded = 0;
        var denied = DmRuntime.DefaultInstructionBudget / 3 + 1;
        Assign(funded, "A");
        while (denied - funded > 1) {
            var middle = (funded + denied) / 2;
            try { Assign(middle, "A"); funded = middle; }
            catch (CompatibilityException ex) when (ex.Message.Contains("budget exhausted", StringComparison.OrdinalIgnoreCase)) {
                denied = middle;
            }
        }
        Assign(funded, "A");
        Throws(() => Assign(funded, maskRectangle), "budget exhausted during");
        Check(ReadRange(runtime, hud.Variables["first_alias"]).Value is "A", "Work exhaustion partially applied a range.");
        Assign(0, maskRectangle);
        Check(ReadRange(runtime, first).Value is maskRectangle, "The funded range did not commit.");
    }));

    tests.Add(($"screen New forwards the padded formal argument slots: {artifact}", () => {
        // The five-formal source constructor must have five actual slots even
        // when called with zero or one null. Named reads alone cannot prove it.
        // Forward the frame to splittext: null input is accepted with 2..5
        // arguments, and a sixth synthetic formal crosses its arity limit.
        foreach (var extra in new[] { false, true }) {
            var project = ScreenProject(configure: json => {
                var args = ForwardSlots(json, "/obj/screen", "New")["Arguments"]!.AsArray();
                Check(args.Count == 5, "Expected Civ13-shaped screen constructor.");
                if (extra) args.Add(new JsonObject { ["Name"] = "sixth" });
            });
            using var session = new DmStartupSession(project);
            if (extra) {
                Throws(() => session.Advance(), "splittext requires two to five arguments");
                Check(session.LogCount == 0, "A rejected six-slot constructor returned to the HUD.");
            } else {
                Check(session.Advance() is null && session.LogCount == 3 && session.Advance() is not null,
                    "Forwarding from the zero/null screen constructions failed.");
            }
        }
    }));

    tests.Add(($"synthetic screen initializer observes its registered identity before New: {artifact}", () => {
        // DreamMaker's passive world.contents snapshot sees the screen before New.
        // Observe that phase without granting a general native list view to DM.
        var project = ScreenProject(mode: "super", configure: json => {
            var owner = TypeId(json, "/obj/screen");
            var procs = json["Procs"]!.AsArray();
            var init = procs[json["Types"]![owner]!["InitProc"]!.GetValue<int>()]!;
            var witness = procs.Single(p => p!["Name"]!.GetValue<string>() == "observe_screen_initializer" &&
                p["OwningTypeId"]?.GetValue<int>() == owner)!;
            foreach (var field in new[] { "Bytecode", "SourceInfo", "MaxStackSize" }) init[field] = witness[field]!.DeepClone();
        });
        using var session = new DmStartupSession(project);
        Check(session.Advance() is null, "Screen initialization published a partial world.");
        var runtime = session.Advance() ?? throw new Exception("Completed HUD world did not publish.");
        var hud = (DmObject)runtime.GetGlobal("fixture_hud").Value!;
        foreach (var name in new[] { "first", "second" }) {
            var screen = (DmObject)hud.Variables[name].Value!;
            var observed = (DmList)screen.Variables["init_seen"].Value!;
            Check(observed.Values.SequenceEqual(new DmValue[] { new(screen), DmValue.Null, 0, 0, 0, 1, 1, 0, DmValue.Null }) &&
                ((DmList)screen.Variables["new_seen"].Value!).Values[8].Value is "screen initial",
                "Initializer did not see the returned screen before its marker assignment and New.");
        }
    }));

    tests.Add(($"screen constructor faults and cancellation close the owned world before publication: {artifact}", () => {
        foreach (var (mode, diagnostic) in new[] { ("fault", "world.tick_usage"), ("spin", "Instruction budget exhausted"),
            ("spawn", "spawn"), ("sleep", "yield"), ("nested", "nested") }) {
            using var session = new DmStartupSession(ScreenProject(mode: mode));
            Throws(() => session.Advance(), diagnostic);
            Check(session.LogCount == 1 && session.PendingThreads == 0, "Faulting screen escaped its constructor prefix.");
            if (mode == "spin") Check(session.GlobalWork is { Remaining: 0 }, "Looping screen constructor escaped the global budget.");
            StartupError<InvalidOperationException>(() => session.Advance());
        }
        var project = ScreenProject();
        using var token = new CancellationTokenSource();
        using var cancelled = new DmStartupSession(project, cancellationToken: token.Token);
        for (var i = 0; cancelled.LogCount == 0; i++)
            Check(i < 1000 && !cancelled.AdvanceGlobals(1), "Screen New did not produce a cancellable prefix.");
        token.Cancel();
        StartupError<OperationCanceledException>(() => cancelled.Advance());
        StartupError<InvalidOperationException>(() => cancelled.Advance());
        Check(cancelled.LogCount == 1 && cancelled.PendingThreads == 0, "Cancelled screen constructor resumed.");
        using var fresh = new DmStartupSession(project);
        Check(fresh.Advance() is null && fresh.LogCount == 5 && fresh.Advance() is { } runtime && runtime.MapEntities.Count == 0,
            "Fresh startup inherited a partial screen world.");
    }));

    tests.Add(($"inherited screen New sees the effective child defaults and distinct nullspace objects: {artifact}", () => {
        const string file = "icons/sign.dmi";
        var resources = JsonNode.Parse(File.ReadAllText(artifact))!["Resources"]!.AsArray().Select(node => node!.GetValue<string>()).ToArray();
        var token = resources.Single(name => name.EndsWith("/" + file, StringComparison.Ordinal));
        var project = ScreenProject("test_mask_pair", "observe mask");
        var binding = new DmMapIconBinding(Array.IndexOf(resources, token), token, file);
        using var denied = new DmStartupSession(project);
        Throws(() => denied.Advance(), "approved DMI");
        Check(denied.LogCount == 0 && denied.PendingThreads == 0, "Unapproved inherited icon escaped its first New read.");
        StartupError<InvalidOperationException>(() => denied.Advance());
        using var session = new DmStartupSession(project, mapIcons: new DmMapIconInventory(project, new DmFileInventory([file]), [binding]));
        Check(session.Advance() is null && session.LogCount == 3, "Mask globals did not finish privately.");
        var runtime = session.Advance() ?? throw new Exception("Completed mask startup did not publish.");
        var first = runtime.GetGlobal("mask_first"); var twin = runtime.GetGlobal("mask_twin"); var alias = runtime.GetGlobal("mask_alias");
        Check(!ReferenceEquals(first.Value, twin.Value) && !ReferenceEquals(twin.Value, alias.Value) &&
            ReferenceEquals(alias.Value, runtime.GetGlobal("last_screen").Value) && runtime.MapEntities.Count == 0,
            "Zero-loc masks or a dynamically constructed alias lost identity.");
        foreach (var (value, path, parent, state) in new[] { (first, maskPath, "/obj/screen", "blank"),
            (twin, maskPath, "/obj/screen", "blank"), (alias, "/datum/mask_alias", maskPath + "/deep", "deep") }) {
            var obj = (DmObject)value.Value!;
            var seen = (DmList)obj.Variables["appearance_in_new"].Value!;
            Check(seen.Values[0] == value && seen.Values[1].Value is DmTypeReference type && type.Path == path &&
                seen.Values[2].Value is DmTypeReference parentType && parentType.Path == parent &&
                seen.Values.Skip(3).SequenceEqual(new DmValue[] { new(new DmResource(token)), state,
                    "WEST,SOUTH to EAST,NORTH", 17.1f, 15, 0, "gas mask" }), "Inherited New saw wrong child metadata or defaults.");
            var entry = (DmList)obj.Variables["new_seen"].Value!;
            Check(entry.Values.Take(9).SequenceEqual(new DmValue[] { value, DmValue.Null, 0, 0, 0, 1, 1, 0, "screen initial" }),
                "Mask initializer, loc, coordinates or world membership differed from native at New.");
            runtime.InvokeGlobal("test_screen_view", value);
            var after = (DmList)runtime.GetGlobal("after_screen_new").Value!;
            Check(after.Values[2].Value as string == (value == first ? "gasmask" : state) &&
                after.Values[3].Value is float layer && layer == (value == first ? 17f : 17.1f),
                "Instance rewrite lost native layer precision or mutated a sibling.");
        }
        foreach (var n in new[] { -0.5f, 17.1f, 30.75f }) {
            runtime.InvokeGlobal("test_screen_appearance_field", first, "layer", n);
            runtime.InvokeGlobal("test_screen_view", first);
            Check(((DmList)runtime.GetGlobal("after_screen_new").Value!).Values[3].Value is float actual && actual == n, "Fractional layer changed.");
        }
        foreach (var name in new DmValue[] { "", " ", " Middle A2 ", new string('n', 27), DmValue.Null }) {
            runtime.InvokeGlobal("test_mask_set_name", first, name);
            runtime.InvokeGlobal("test_mask_name", first);
            Check(runtime.GetGlobal("after_screen_new") == name, "A screen name lost padding, empty text, or an explicit null.");
        }
        foreach (var invalid in new DmValue[] { "a-b", "bad\nname", "é", new string('n', 28), 1 })
            Throws(() => runtime.InvokeGlobal("test_mask_set_name", first, invalid), "screen object.name");
        runtime.InvokeGlobal("test_mask_name", first);
        Check(runtime.GetGlobal("after_screen_new").IsNull, "A rejected screen name changed the instance.");
        runtime.InvokeGlobal("test_mask_name", twin);
        Check(runtime.GetGlobal("after_screen_new").Value is "gas mask", "A name write changed an untouched sibling.");
        Throws(() => runtime.InvokeGlobal("test_mask_kind"), "outside owned global initialization");
    }));

    tests.Add(($"screen subtype New follows actual super calls and pads constructor frames only: {artifact}", () => {
        foreach (var (suffix, trace) in new[] {
            ("/middle/child", new[] { "child enter", "middle enter", "screen New", "middle exit", "child exit" }),
            ("/middle/inherited", new[] { "middle enter", "screen New", "middle exit" }), ("/middle/skip", new[] { "skip" })
        }) {
            using var session = new DmStartupSession(MaskKind(maskPath + suffix));
            Check(session.Advance() is null, "Constructor published early.");
            var runtime = session.Advance() ?? throw new Exception("Screen subtype startup failed to publish.");
            Check(runtime.Logs.Select(log => log.Text).SequenceEqual(trace.Append("world-started")) &&
                runtime.GetGlobal("mask_first").Value is DmObject { TypePath: var path } && path == maskPath + suffix,
                "Wrong src or constructor order for " + suffix);
        }
        foreach (var mode in new[] { "five", "six", "plain method" }) {
            var target = maskPath + "/middle/child";
            var project = MaskKind(target, mode, json => {
                var proc = mode == "plain method" ? ForwardSlots(json, target, "ordinary_slots") : ForwardSlots(json, "/obj/screen", "New");
                if (mode == "six") proc["Arguments"]!.AsArray().Add(new JsonObject { ["Name"] = "sixth" });
            });
            using var session = new DmStartupSession(project);
            if (mode == "five") Check(session.Advance() is null && session.Advance() is not null, "Super lost the five base slots.");
            else Throws(() => session.Advance(), "splittext requires two to five arguments");
        }
    }));

    tests.Add(($"layered screen initializers precede New and isolate each nested list: {artifact}", () => {
        using var session = new DmStartupSession(ScreenProject("test_mask_lists"));
        Check(session.Advance() is null, "Partial list defaults escaped during initialization.");
        var runtime = session.Advance() ?? throw new Exception("Completed screen initializers did not publish.");
        var a = (DmObject)runtime.GetGlobal("mask_first").Value!; var b = (DmObject)runtime.GetGlobal("mask_twin").Value!;
        foreach (var obj in new[] { a, b }) Check(((DmList)obj.Variables["new_seen"].Value!).Values[8].Value is "leaf",
            "The effective leaf marker was missing at inherited New.");
        foreach (var (field, original) in new[] { ("middle_marks", "middle"), ("leaf_marks", "leaf") }) {
            var outerA = (DmList)a.Variables[field].Value!; var outerB = (DmList)b.Variables[field].Value!;
            var innerA = (DmList)outerA.Values.Single().Value!; var innerB = (DmList)outerB.Values.Single().Value!;
            Check(!ReferenceEquals(outerA, outerB) && !ReferenceEquals(innerA, innerB) &&
                innerA.Values.Single().Value as string == "edited " + original && innerB.Values.Single().Value as string == original,
                "Initializer shared or failed to populate " + field);
        }
        Check(((DmList)b.Variables["marker"].Value!).Values.Single().Value is "leaf", "Writing the first marker changed the second.");
    }));

    tests.Add(($"screen subtype admission follows canonical ancestry and retains bounded failures: {artifact}", () => {
        // Use an existing earlier type ID to exercise a parent link pointing
        // forward past the canonical screen ID, as allowed by the wire format.
        const string alias = "/datum/storage_only";
        using var early = new DmStartupSession(MaskKind(alias, configure: json => {
            int id = TypeId(json, alias); Check(id < TypeId(json, "/obj/screen"), "Expected an earlier wire slot.");
            json["Types"]![id]!["Parent"] = TypeId(json, maskPath);
        }));
        Check(early.Advance() is null && early.Advance() is { } published &&
            ReferenceEquals(published.GetGlobal("last_screen").Value, published.GetGlobal("mask_first").Value),
            "True screen ancestry depended on type ID ordering.");
        using var implicitName = new DmStartupSession(MaskKind(maskPath + "/null_name"));
        Check(implicitName.Advance() is null, "Unread implicit name blocked construction.");
        var namedWorld = implicitName.Advance() ?? throw new Exception("Screen with unread implicit name did not publish.");
        var named = namedWorld.GetGlobal("mask_first");
        Throws(() => namedWorld.InvokeGlobal("test_mask_name", named), "implicit screen name");
        namedWorld.InvokeGlobal("test_mask_set_name", named, "override");
        Throws(() => namedWorld.InvokeGlobal("test_mask_set_name", named, DmValue.Null), "implicit screen name");
        namedWorld.InvokeGlobal("test_mask_name", named);
        Check(namedWorld.GetGlobal("after_screen_new").Value is "override", "Rejected implicit name restored a fabricated value.");

        using var nativeList = new DmStartupSession(MaskKind("/list", configure: json => {
            json["Types"]![TypeId(json, "/list")]!["Parent"] = TypeId(json, maskPath);
        }));
        Throws(() => nativeList.Advance(), "native/atom type");
        var expensive = MaskKind(maskPath, configure: json => {
            json["Types"]![TypeId(json, maskPath)]!["Variables"]!["large_default"] = new string('v', DmRuntime.DefaultInstructionBudget);
        });
        foreach (var (project, reason) in new[] { (expensive, "budget exhausted"),
            (MaskKind(maskPath + "/invalid_init"), "Nested object construction"), (MaskKind(maskPath, "spawn"), "mob's New") }) {
            using var failed = new DmStartupSession(project);
            Throws(() => failed.Advance(), reason);
            Check(failed.PendingThreads == 0 && failed.LogCount == (reason == "mob's New" ? 1 : 0), "Failed constructor escaped its prefix.");
            StartupError<InvalidOperationException>(() => failed.Advance());
        }
    }));

    tests.Add(($"a reparented /obj/screen retains the existing constructor of its actual type: {artifact}", () => {
        var mobProject = ScreenProject(globals: "test_screen_one", mode: "spawn", configure: json => {
            json["Types"]![TypeId(json, "/obj/screen")]!["Parent"] = TypeId(json, "/mob");
        });
        using var mobSession = new DmStartupSession(mobProject);
        Check(mobSession.Advance() is null && mobSession.PendingThreads == 1, "A reparented mob lost its constructor spawn.");
        var mobWorld = mobSession.Advance() ?? throw new Exception("Reparented mob startup did not publish.");
        var mob = mobWorld.GetGlobal("last_screen");
        mobWorld.InvokeGlobal("test_screen_as_mob", mob);
        var row = (DmList)mobWorld.GetGlobal("after_screen_new").Value!;
        Check(row.Values.SequenceEqual(new DmValue[] { DmValue.Null, 1, 1 }), "Reparented mob lost its client or membership semantics.");
        mobWorld.AdvanceBy(10);
        Check(mobWorld.PendingThreads == 0 && mobWorld.Logs[^1].Text == "screen callback", "Reparented mob callback did not run.");

        var datumProject = ScreenProject(globals: "test_screen_one", configure: json => {
            var id = TypeId(json, "/obj/screen");
            var type = json["Types"]![id]!;
            type["Parent"] = TypeId(json, "/datum");
            type["Variables"]!.AsObject().Remove("layer");
            type["Variables"]!.AsObject().Remove("plane");
            // The ordinary datum's New uses only world output, without atom fields.
            var procs = json["Procs"]!.AsArray();
            var ctor = procs.Single(p => p!["OwningTypeId"]?.GetValue<int>() == id && p["Name"]!.GetValue<string>() == "New")!;
            var body = procs.Single(p => p!["Name"]!.GetValue<string>() == "test_dispatch_world")!;
            foreach (var field in new[] { "Bytecode", "SourceInfo", "MaxStackSize" }) ctor[field] = body[field]!.DeepClone();
        });
        var datumWorld = new DmRuntime(datumProject);
        datumWorld.Boot();
        var first = (DmObject)datumWorld.GetGlobal("last_screen").Value!;
        datumWorld.InvokeGlobal("test_screen_one");
        var second = (DmObject)datumWorld.GetGlobal("last_screen").Value!;
        Check(!ReferenceEquals(first, second) && first.TypePath == "/obj/screen" &&
            !ReferenceEquals(first.Variables["marker"].Value, second.Variables["marker"].Value) &&
            datumWorld.Logs.Select(log => log.Text).SequenceEqual(new[] { "world-started", "world-started", "world-started" }),
            "Reparented datum did not retain ordinary construction in direct Boot and after startup.");
    }));

    tests.Add(($"screen creation requires owned global initialization and the supported type and location: {artifact}", () => {
        foreach (var (proc, diagnostic, logs) in new[] {
            ("test_screen_place", "no arguments or one positional null", 1),
            ("test_screen_extra_arg", "no arguments or one positional null", 0),
            ("test_screen_ordinary_obj", "native/atom type", 0), ("test_native_creation_error", "native/atom type", 0) }) {
            using var session = new DmStartupSession(ScreenProject(proc));
            Throws(() => session.Advance(), diagnostic);
            Check(session.LogCount == logs && session.PendingThreads == 0, "Unsupported form ran another constructor.");
            StartupError<InvalidOperationException>(() => session.Advance());
        }
        using var unverified = new DmStartupSession(ScreenProject(configure: json => {
            json["Types"]![TypeId(json, "/obj/screen")]!["Parent"] = TypeId(json, "/atom/movable");
        }));
        Throws(() => unverified.Advance(), "native/atom type");
        using var malformed = new DmStartupSession(ScreenProject(configure: json => {
            json["Types"]![TypeId(json, "/obj")]!["Parent"] = TypeId(json, "/atom");
        }));
        Throws(() => malformed.Advance(), "native/atom type");
        Check(malformed.LogCount == 0 && malformed.PendingThreads == 0, "A malformed screen hierarchy entered New.");
        var direct = new DmRuntime(ScreenProject());
        Throws(direct.Boot, "native/atom type");
        Check(direct.Logs.Count == 0 && direct.GetGlobal("fixture_hud").IsNull && direct.GetGlobal("last_screen").IsNull,
            "Direct Boot published a partial HUD.");
    }));
}

foreach (var artifact in new[] { semanticsPath, optimizedPath }) {
    CompiledProject RandomProject(Action<JsonNode>? configure = null) => StartupProject(artifact,
        globalInitializer: "test_dispatch_world", worldInitializer: "test_dispatch_world", configure: configure);

    DmRuntime RandomRuntime(CompiledProject project, int budget = DmRuntime.DefaultInstructionBudget) {
        var runtime = new DmRuntime(project) { InstructionBudget = budget };
        runtime.Boot();
        return runtime;
    }

    float Draw(DmRuntime runtime, int low, int high) {
        runtime.InvokeGlobal("test_rand_bounds", low, high);
        var result = runtime.GetGlobal("rand_result").Value;
        Check(result is float n && n >= low && n <= high && n == MathF.Truncate(n),
            $"rand({low},{high}) returned an out-of-range or nonintegral result: {result}");
        return (float)result!;
    }

    void Seed(DmRuntime runtime, int seed) => runtime.InvokeGlobal("test_rand_seed", seed);

    tests.Add(($"seeded HUD draws match the reference and retain separate runtime streams: {artifact}", () => {
        var project = RandomProject();
        var first = RandomRuntime(project);
        var second = RandomRuntime(project);
        // Unseeded startup can validate only shape and range.
        first.InvokeGlobal("test_rand_hud");
        Check(first.GetGlobal("rand_result").Value is string { Length: 10 } text &&
            text[0] is >= '1' and <= '9' && text[1..] == " moderate", "Unexpected unseeded HUD state.");

        // Values come from isolated DreamMaker/DreamDaemon 516.1688 fixtures.
        Seed(first, 42);
        Seed(second, -17);
        first.InvokeGlobal("test_rand_hud");
        Check(first.GetGlobal("rand_result").Value is "4 moderate", "Seeded HUD state missed the native literal.");
        Check(Draw(second, 1, 9) == 8 && Draw(first, 1, 9) == 8 && Draw(second, 1, 9) == 1,
            "Interleaving worlds advanced the wrong stream.");
        Seed(first, 17);
        var mixed = new[] { Draw(first, 1, 9), Draw(first, 10, 13), Draw(first, -3, 3),
            Draw(first, 1, 9), Draw(first, -5, -2), Draw(first, 1, 9) };
        Check(mixed.SequenceEqual(new float[] { 3, 10, 0, 8, -5, 8 }) && Draw(second, 1, 9) == 5,
            "Resetting or changing integer ranges lost the reference ordering.");
        Seed(first, 42);
        Check(Draw(first, -32768, -32768) == -32768 && Draw(first, 32767, 32767) == 32767 && Draw(first, 1, 9) == 9,
            "A singleton at a signed bound failed to consume one draw.");
        Seed(first, 42);
        var values = Enumerable.Range(0, 20).Select(_ => Draw(first, 1, 9)).ToArray();
        Check(values.Min() == 1 && values.Max() == 9, "The native seeded sample included both endpoints.");
    }));

    tests.Add(($"seeded native rand vectors distinguish scaling and state wraparound: {artifact}", () => {
        var runtime = RandomRuntime(RandomProject());
        Seed(runtime, 42);
        var expected = new Dictionary<int, float> {
            [1] = 4, [2] = 8, [623] = 1, [624] = 3, [625] = 1, [626] = 2,
            [1247] = 5, [1248] = 3, [1249] = 6, [1250] = 7
        };
        for (var i = 1; i <= 1250; i++) {
            var value = Draw(runtime, 1, 9);
            if (expected.TryGetValue(i, out var wanted)) Check(value == wanted, $"Seed-42 d9 draw {i}: {value} instead of {wanted}.");
        }
        // Each expected draw is measured on 516.1688. The d9 and signed
        // holdouts distinguish close integer and floating-point mappings.
        foreach (var (seed, low, high, ordinal, wanted) in new[] {
            (54297, 1, 9, 19, 8), (2036, 1, 9, 163, 2), (10718, 1, 9, 328, 1),
            (42, 0, 32767, 1744, 29406), (42, 0, 32766, 1476, 14808),
            (73, 0, 32766, 568, 5356), (1, -32768, -2, 1740, -30714)
        }) {
            Seed(runtime, seed);
            for (var i = 1; i < ordinal; i++) Draw(runtime, low, high);
            Check(Draw(runtime, low, high) == wanted, $"Native draw {ordinal} differed for seed {seed} and bounds {low},{high}.");
        }
    }));

    tests.Add(($"Civ13 master can draw a wide seed and reseed its stream in DM: {artifact}", () => {
        var runtime = RandomRuntime(RandomProject());
        // Generated seed followed by three post-reset draws on Linux BYOND 516.1688.
        foreach (var (seed, generated, small, wide, next) in new[] {
            (42, 374540096, 5, 313337504, 14429958), (5489, 814723648, 2, 78645944, 9938512),
            (16777218, 252558768, 1, 293779424, 5329140), (-16777218, 107860920, 3, 877098560, 1099112),
            (1000000000, 841727488, 5, 632561920, 5031013), (-1000000000, 966190976, 8, 969728128, 10876692)
        }) {
            Seed(runtime, seed);
            runtime.InvokeGlobal("test_rand_master");
            var observed = ((DmList)runtime.GetGlobal("rand_result").Value!).Values;
            Check(observed.SequenceEqual(new DmValue[] { generated, small, wide, next }),
                $"Native master initialization differed for seed {seed}.");
        }
    }));

    tests.Add(($"wide rand preserves native float rounding and one-word stream position: {artifact}", () => {
        var runtime = RandomRuntime(RandomProject());
        // Ordinals and results are independent native measurements. These cases distinguish
        // width, product and final-sum rounding at large positive and negative offsets.
        foreach (var (low, high, ordinal, wanted) in new[] {
            (1, 1000000000, 625, 25350692), (0, 1000000000, 625, 25350690),
            (16777212, 16777220, 1, 16777214), (999999936, 1000000000, 83, 999999936),
            (-1000000000, 1000000000, 1, -250919808), (-33, 1000000000, 4, 183434768)
        }) {
            Seed(runtime, 42);
            for (var i = 1; i < ordinal; i++) Draw(runtime, 1, 9);
            Check(Draw(runtime, low, high) == wanted, $"Unexpected draw {ordinal} for bounds {low},{high}.");
        }
        foreach (var (seed, ordinal, wanted, following) in new[] {
            (1308, 6565, 1, 1309551), (293, 8198, 999999936, 12130025)
        }) {
            Seed(runtime, seed);
            for (var i = 1; i < ordinal; i++) Draw(runtime, 1, 9);
            Check(Draw(runtime, 1, 1000000000) == wanted && Draw(runtime, 0, 16777215) == following,
                $"Native minimum/maximum 24-bit fraction changed at seed {seed}, draw {ordinal}.");
        }

        // At this precision the second result lies outside the two identical arguments.
        // Read the raw DM value so the ordinary small-range invariant cannot hide it.
        foreach (var (bound, observedSecond) in new[] { (16777218, 16777220), (-16777218, -16777216) }) {
            Seed(runtime, 42);
            runtime.InvokeGlobal("test_rand_bounds", bound, bound);
            Check(runtime.GetGlobal("rand_result").Value is float first && first == bound, "First wide singleton differed.");
            runtime.InvokeGlobal("test_rand_bounds", bound, bound);
            Check(runtime.GetGlobal("rand_result").Value is float second && second == observedSecond &&
                Draw(runtime, 1, 9) == 9, "Rounded singleton result or subsequent stream position changed.");
        }
    }));

    foreach (var native in new[] { "rand", "rand_seed" }) {
        tests.Add(($"only the native {native} declaration selects random handling: {artifact}", () => {
            foreach (var alteration in new[] { "exact", "source", "formals", "typed", "owner", "attributes", "unlisted", "duplicate", "executable" }) {
                var project = RandomProject(json => {
                    var procs = json["Procs"]!.AsArray();
                    var stub = procs.Single(proc => proc!["Name"]!.GetValue<string>() == native)!;
                    var id = procs.IndexOf(stub);
                    var globals = json["GlobalProcs"]!.AsArray();
                    switch (alteration) {
                        case "exact":
                            foreach (var formal in stub["Arguments"]!.AsArray()) formal!["Type"] = 0;
                            break;
                        case "source": stub["SourceInfo"] = new JsonArray(new JsonObject { ["Offset"] = 0, ["Line"] = 1 }); break;
                        case "formals": stub["Arguments"]![0]!["Name"] = "different"; break;
                        case "typed": stub["Arguments"]![0]!["Type"] = 8; break;
                        case "owner": stub["OwningTypeId"] = TypeId(json, "/datum/storage_only"); break;
                        case "attributes": stub["Attributes"] = 32; break;
                        case "unlisted": globals.RemoveAt(globals.Select(node => node!.GetValue<int>()).ToList().IndexOf(id)); break;
                        case "duplicate": globals.Add(procs.Count); procs.Add(stub.DeepClone()); break;
                        case "executable":
                            var body = procs.Single(proc => proc!["Name"]!.GetValue<string>() == "test_rand_override")!;
                            foreach (var field in new[] { "Bytecode", "SourceInfo", "MaxStackSize" })
                                stub[field] = body[field]!.DeepClone();
                            break;
                    }
                });
                var runtime = RandomRuntime(project);
                void Call() {
                    if (native == "rand") runtime.InvokeGlobal("test_rand_bounds", 1, 1);
                    else Seed(runtime, 42);
                }
                if (alteration == "exact") {
                    Call();
                    Check(native == "rand" ? runtime.GetGlobal("rand_result").Value is 1f : Draw(runtime, 1, 9) == 4,
                        "The pinned native declaration with zero type flags did not bind.");
                } else if (alteration == "executable") {
                    Call();
                    Check(runtime.GetGlobal("rand_result").Value is 37f, "Native handling intercepted an executable override.");
                } else {
                    Throws(Call, "not implemented");
                    Check(runtime.GetGlobal("rand_result").Value is "untouched", "An unbound stub silently assigned a result.");
                }
            }
        }));
    }

    tests.Add(($"rand rejects unsupported bounds and seeds before advancing its stream: {artifact}", () => {
        var runtime = RandomRuntime(RandomProject());
        Seed(runtime, 42);
        foreach (var (low, high) in new (DmValue, DmValue)[] {
            (MathF.BitDecrement(-1e9f), 0), (0, MathF.BitIncrement(1e9f)), (9, 1), (1.5f, 9), (1, float.NaN),
            (float.NegativeInfinity, 9), (DmValue.Null, 9), (1, "9")
        }) {
            var error = StartupError<CompatibilityException>(() => runtime.InvokeGlobal("test_rand_bounds", low, high));
            Check(error.Message.StartsWith("rand", StringComparison.OrdinalIgnoreCase), "Expected a rand operand diagnostic.");
        }
        foreach (var invalid in new DmValue[] { DmValue.Null, "42", 1.5f, float.PositiveInfinity,
            MathF.BitIncrement(1e9f), MathF.BitDecrement(-1e9f) }) {
            var error = StartupError<CompatibilityException>(() => runtime.InvokeGlobal("test_rand_seed", invalid));
            Check(error.Message.StartsWith("rand", StringComparison.OrdinalIgnoreCase), "Expected a seed operand diagnostic.");
        }
        Check(runtime.GetGlobal("rand_result").Value is "untouched" && Draw(runtime, 1, 9) == 4,
            "An invalid operand changed the previous result or the next native draw.");
        foreach (var (edge, expected) in new[] { (-16777216, new float[] { 9, 1, 8, 9 }), (16777216, new float[] { 8, 9, 5, 8 }) }) {
            Seed(runtime, edge);
            Check(Enumerable.Range(0, 4).Select(_ => Draw(runtime, 1, 9)).SequenceEqual(expected),
                "A seed boundary did not match the measured native sequence.");
        }
        Seed(runtime, 42);
        var first = Draw(runtime, -32768, 32767);
        Seed(runtime, 42);
        Check(Draw(runtime, -32768, 32767) == first, "The full signed-width range did not repeat.");
    }));

    tests.Add(($"exhausted native RNG work preserves the next draw and a cold stream: {artifact}", () => {
        const int budget = 2048;
        var project = RandomProject(json => {
            var procs = json["Procs"]!.AsArray();
            JsonNode Proc(string name) => procs.Single(proc => proc!["Name"]!.GetValue<string>() == name)!;
            // Keep the real Call/assignment encodings. Spend all but four
            // dispatches on stack-neutral work before entering each wrapper.
            foreach (var (source, target) in new[] { ("test_rand_bounds", "test_rand_named"), ("test_rand_seed", "test_rand_one") }) {
                var copy = Proc(target);
                var body = Convert.FromBase64String(Proc(source)["Bytecode"]!.GetValue<string>());
                var code = new List<byte>();
                for (var i = 0; i < (budget - 4) / 2; i++) {
                    code.Add((byte)DreamProcOpcode.PushNull);
                    code.Add((byte)DreamProcOpcode.Pop);
                }
                code.AddRange(body);
                copy["Bytecode"] = Convert.ToBase64String(code.ToArray());
                copy["SourceInfo"] = new JsonArray();
            }
        });
        var warm = RandomRuntime(project, budget);
        Seed(warm, 42);
        Throws(() => warm.InvokeGlobal("test_rand_named", 1, 9), "budget exhausted during rand");
        Throws(() => warm.InvokeGlobal("test_rand_one", 17), "budget exhausted during rand_seed");
        Throws(() => warm.InvokeGlobal("test_rand_named", 1, 1e9f), "budget exhausted during rand");
        Throws(() => warm.InvokeGlobal("test_rand_one", 374540096), "budget exhausted during rand_seed");
        Check(warm.GetGlobal("rand_result").Value is "untouched" && Draw(warm, 1, 9) == 4 && Draw(warm, 1, 9) == 8,
            "A rejected draw or reseed changed the result or original sequence.");

        // Enough for an already allocated seed buffer, too little for a new
        // buffer plus initialization. A failed reservation must stay cold.
        var cold = RandomRuntime(project, 1024);
        Throws(() => cold.InvokeGlobal("test_rand_bounds", 1, 9), "budget exhausted during rand");
        Throws(() => Seed(cold, 17), "budget exhausted during rand_seed");
        Throws(() => cold.InvokeGlobal("test_rand_bounds", 1, 9), "budget exhausted during rand");
        Check(cold.GetGlobal("rand_result").Value is "untouched", "A failed first draw assigned a result.");
    }));

    tests.Add(($"rand requires the verified two-positional call encoding: {artifact}", () => {
        var runtime = RandomRuntime(RandomProject());
        Seed(runtime, 42);
        Throws(() => runtime.InvokeGlobal("test_rand_zero"), "two positional");
        Throws(() => runtime.InvokeGlobal("test_rand_one", 9), "two positional");
        Throws(() => runtime.InvokeGlobal("test_rand_named", 1, 9), "two positional");
        Throws(() => runtime.InvokeGlobal("test_rand_seed_named", 17), "one positional");
        Check(runtime.GetGlobal("rand_result").Value is "untouched" && Draw(runtime, 1, 9) == 4,
            "An unsupported source call shape assigned a value or changed the seeded stream.");

        foreach (var (mode, count) in new[] { (1, 3), (1, int.MaxValue), (4, 0) }) {
            var project = RandomProject(json => {
                var procs = json["Procs"]!.AsArray();
                var caller = procs.Single(proc => proc!["Name"]!.GetValue<string>() == "test_rand_bounds")!;
                var code = Convert.FromBase64String(caller["Bytecode"]!.GetValue<string>());
                // Two three-byte argument references precede the compiled global Call.
                Check(code[6] == (byte)DreamProcOpcode.Call && code[7] == 11 &&
                    procs[BitConverter.ToInt32(code, 8)]!["Name"]!.GetValue<string>() == "rand" &&
                    code[12] == 1 && BitConverter.ToInt32(code, 13) == 2,
                    "The pinned compiler emitted a different two-bound rand call.");
                code[12] = (byte)mode;
                BitConverter.GetBytes(count).CopyTo(code, 13);
                caller["Bytecode"] = Convert.ToBase64String(code);
            });
            var invalid = RandomRuntime(project);
            Throws(() => invalid.InvokeGlobal("test_rand_bounds", 1, 9), "two positional");
            Check(invalid.GetGlobal("rand_result").Value is "untouched", "An invalid rand wire shape assigned its destination.");
        }
    }));
}

foreach (var artifact in new[] { semanticsPath, optimizedPath }) {
    const string updateType = "/obj/screen/fixture_update";
    CompiledProject UpdateProject(string global = "test_update_screens", string? mode = null, float? delay = null,
        float? otherDelay = null, int? rounds = null, Action<JsonNode>? configure = null) =>
        StartupProject(artifact, globalInitializer: global, worldInitializer: "test_dispatch_world", configure: json => {
            var names = json["Globals"]!["Names"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();
            var values = json["Globals"]!["Globals"]!;
            if (mode is not null) values[names.IndexOf("update_mode").ToString()] = mode;
            if (delay.HasValue) values[names.IndexOf("update_delay").ToString()] = delay.Value;
            if (otherDelay.HasValue) values[names.IndexOf("second_update_delay").ToString()] = otherDelay.Value;
            if (rounds.HasValue) values[names.IndexOf("update_rounds").ToString()] = rounds.Value;
            configure?.Invoke(json);
        });

    tests.Add(($"constructor helpers defer two screens in order and requeue on later ticks: {artifact}", () => {
        foreach (var (delay, other, split) in new[] { (0.2f, 0.2f, true), (1f, 0.2f, false) }) {
            using var phase = new DmStartupSession(UpdateProject(delay: delay, otherDelay: other));
            Check(phase.Advance() is null && phase.PendingThreads == 2 && phase.LogCount == 5,
                "A screen callback ran before its owned globals completed.");
            var world = phase.Advance() ?? throw new Exception("Completed screen update startup did not publish.");
            var prefix = new[] { "screen New", "New returned A", "screen New", "New returned B", "caller returned", "world-started" };
            Check(world.Logs.Select(log => log.Text).SequenceEqual(prefix) && world.Logs.All(log => log.Time == 0),
                "A screen helper interrupted its constructor, caller, or world.New.");
            void Snapshot(string variable, string label, int remaining, float time) {
                var obj = (DmObject)world.GetGlobal(variable).Value!;
                var captured = (DmList)world.GetGlobal("update_capture").Value!;
                Check(captured.Values.SequenceEqual(new DmValue[] { new(obj), DmValue.Null, label, remaining, "captured",
                    obj.Variables["shared"], "shared edit", "frame result", time }), "Resumed helper lost copied bindings or aliased state.");
            }
            if (split) {
                world.AdvanceBy(0.75);
                Check(world.GetGlobal("update_capture").IsNull && world.PendingThreads == 2, "Fractional spawn ran before the next tick.");
                world.AdvanceBy(0.25);
                Check(world.PendingThreads == 1 && world.Logs.Skip(prefix.Length).SequenceEqual(new[] {
                    new RuntimeLog(1, "wake A 2"), new RuntimeLog(1, "wake B 1")
                }), "Equal-tick callbacks missed FIFO order.");
                Snapshot("update_second", "B", 1, 1);
                world.AdvanceBy(0.75);
                Check(world.PendingThreads == 1 && world.Logs[^1].Time == 1, "A recursive callback lost its tick boundary.");
                world.AdvanceBy(0.25);
            } else world.AdvanceBy(2);
            Check(world.PendingThreads == 0 && world.Logs.Skip(prefix.Length).SequenceEqual(new[] {
                new RuntimeLog(1, "wake A 2"), new RuntimeLog(1, "wake B 1"), new RuntimeLog(2, "wake A 1")
            }), "Advancing over two ticks changed callback order, timing, or count.");
            Snapshot("update_first", "A", 1, 2);
        }
    }));

    tests.Add(($"screen helper authorization stays on the constructing screen and direct implicit call: {artifact}", () => {
        foreach (var mode in new[] { "foreign", "global", "nested helper", "sleep", "nested object" }) {
            using var phase = new DmStartupSession(UpdateProject(mode: mode));
            Throws(() => phase.Advance(), mode switch { "sleep" => "yield", "nested object" => "Nested object", _ => "spawn" });
            Check(phase.PendingThreads == 0, "Ineligible helper enqueued a child.");
            StartupError<InvalidOperationException>(() => phase.Advance());
        }
        foreach (var delay in new[] { -1f, 0f, 1.5f }) {
            using var phase = new DmStartupSession(UpdateProject(delay: delay));
            Throws(() => phase.Advance(), "spawn");
            Check(phase.PendingThreads == 0, "An unsupported screen delay queued a child.");
        }
        using var otherRate = new DmStartupSession(UpdateProject(configure: json => {
            var vars = json["Types"]![TypeId(json, "/world")]!["Variables"]!;
            vars["tick_lag"] = 0.5f;
            vars["fps"] = 20;
        }));
        Throws(() => otherRate.Advance(), "ten ticks per second");
        Check(otherRate.PendingThreads == 0, "A helper under an unsupported tick rate left a callback.");
        using var initializer = new DmStartupSession(UpdateProject(configure: json => {
            var type = json["Types"]![TypeId(json, "/obj/screen")]!;
            var procs = json["Procs"]!.AsArray();
            var init = procs[type["InitProc"]!.GetValue<int>()]!;
            var helper = procs.Single(proc => proc!["OwningTypeId"]?.GetValue<int>() == TypeId(json, updateType) &&
                proc["Name"]!.GetValue<string>() == "indirect_update")!;
            foreach (var key in new[] { "Bytecode", "SourceInfo", "MaxStackSize" }) init[key] = helper[key]!.DeepClone();
        }));
        Throws(() => initializer.Advance(), "spawn");
        Check(initializer.PendingThreads == 0 && initializer.LogCount == 0, "An initializer obtained constructor spawn privileges.");
    }));

    tests.Add(($"screen callback restrictions survive publication and a failed second handoff preserves the first: {artifact}", () => {
        foreach (var mode in new[] { "callback fanout", "callback sleep", "callback nested", "callback global", "callback foreign" }) {
            var foreign = mode == "callback foreign";
            using var phase = new DmStartupSession(UpdateProject(global: foreign ? "test_update_screens" : "test_update_one", mode: mode));
            Check(phase.Advance() is null, "Screen callback escaped global initialization.");
            var world = phase.Advance() ?? throw new Exception("Tagged callback startup did not publish.");
            var error = StartupError<CompatibilityException>(() => world.AdvanceBy(1));
            Check(error.Message.Contains("screen", StringComparison.OrdinalIgnoreCase) &&
                world.Logs[^1] == new RuntimeLog(1, "wake A 2"), "Unexpected callback failure: " + error.Message);
            Check(world.PendingThreads == (mode == "callback fanout" || foreign ? 1 : 0),
                "A denied callback queued extra work or erased previously admitted siblings.");
            if (mode == "callback fanout") {
                world.AdvanceBy(1);
                Check(world.PendingThreads == 0 && world.Logs[^1] == new RuntimeLog(2, "wake allowed 1"),
                    "The original successor was lost or the denied successor ran.");
            }
        }
    }));

    tests.Add(($"screen helper work is reserved before capture and repeated callbacks retain the advance budget: {artifact}", () => {
        var heavy = UpdateProject(global: "test_update_one", configure: json => {
            var helper = json["Procs"]!.AsArray().Single(proc => proc!["Name"]!.GetValue<string>() == "schedule_update" &&
                proc["OwningTypeId"]?.GetValue<int>() == TypeId(json, updateType))!;
            helper["MaxVariableId"] = 38_000;
        });
        using var denied = new DmStartupSession(heavy);
        Throws(() => denied.Advance(), "budget exhausted");
        Check(denied.PendingThreads == 0 && denied.LogCount == 1, "Unfunded helper capture left a queued frame.");
        using var funded = new DmStartupSession(heavy, null, null, default, null, DmGlobalInitializationProfile.Extended);
        Check(funded.Advance() is null && funded.PendingThreads == 1, "The extended profile failed to reserve an initial capture.");
        var fundedWorld = funded.Advance() ?? throw new Exception("Bounded helper capture did not publish.");
        Throws(() => fundedWorld.AdvanceBy(1), "budget exhausted");
        Check(fundedWorld.PendingThreads == 0 && fundedWorld.Logs[^1] == new RuntimeLog(1, "wake A 2"),
            "The published helper queued its unfunded successor.");

        using var recurring = new DmStartupSession(UpdateProject(global: "test_update_one", rounds: 20000));
        Check(recurring.Advance() is null, "Recurring callback ran in global initialization.");
        var active = recurring.Advance() ?? throw new Exception("Recurring startup failed.");
        Throws(() => active.AdvanceBy(20000), "budget exhausted");
        Check(active.Time > 0 && active.Time < 20000 && active.PendingThreads <= 1 && active.Logs.Count < 1000,
            "Recurrence escaped the per-advance work or single-successor bound.");
    }));

    tests.Add(($"startup cancellation or fault discards already queued screen updates: {artifact}", () => {
        using var failure = new DmStartupSession(UpdateProject("test_update_screen_fault"));
        Throws(() => failure.Advance(), "world.tick_usage");
        Check(failure.PendingThreads == 2 && failure.LogCount == 5, "Fixture did not fail between enqueue and publication.");
        StartupError<InvalidOperationException>(() => failure.Advance());

        var project = UpdateProject();
        using var token = new CancellationTokenSource();
        using var cancelled = new DmStartupSession(project, cancellationToken: token.Token);
        for (var i = 0; cancelled.PendingThreads == 0; i++)
            Check(i < 1000 && !cancelled.AdvanceGlobals(1), "No stepped startup prefix reached the helper enqueue.");
        token.Cancel();
        StartupError<OperationCanceledException>(() => cancelled.Advance());
        StartupError<InvalidOperationException>(() => cancelled.Advance());
        Check(cancelled.PendingThreads == 1 && cancelled.LogCount == 1, "Cancellation resumed the helper or its constructor.");
        using var fresh = new DmStartupSession(project);
        Check(fresh.Advance() is null && fresh.PendingThreads == 2, "A failed or cancelled screen queue escaped to another session.");
        var world = fresh.Advance() ?? throw new Exception("Fresh runtime failed to publish.");
        world.AdvanceBy(2);
        Check(world.PendingThreads == 0 && world.Logs.Count(log => log.Text.StartsWith("wake ", StringComparison.Ordinal)) == 3,
            "New runtime ran callbacks from a discarded world.");
    }));
}

foreach (var artifact in new[] { semanticsPath, optimizedPath }) {
    tests.Add(($"local increment stores the binary32 sum and returns the old or new value: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact));
        runtime.Boot();
        foreach (var (original, next) in new (DmValue, float)[] {
            (DmValue.Null, 1), (0, 1), (-0f, 1), (-2, -1), (-0.5f, 0.5f), (0.25f, 1.25f),
            (16_777_215, 16_777_216), (16_777_216, 16_777_216), (16_777_218, 16_777_220),
            (-16_777_218, -16_777_216), (-16_777_220, -16_777_220), (float.MaxValue, float.MaxValue)
        }) {
            runtime.InvokeGlobal("test_increment_values", original);
            var values = ((DmList)runtime.GetGlobal("increment_result").Value!).Values;
            Check(values.SequenceEqual(new DmValue[] { original, next, next, next }),
                "Postfix/prefix expression results differ from the stored local values.");
            if (original.Value is float number)
                Check(BitConverter.SingleToInt32Bits(values[0].Number) == BitConverter.SingleToInt32Bits(number),
                    "Postfix changed the original number's bits.");
        }
        runtime.InvokeGlobal("test_increment_order", 2);
        Check(((DmList)runtime.GetGlobal("increment_result").Value!).Values.SequenceEqual(new DmValue[] { 3, 3, 3, 4 }),
            "A prefix or postfix effect was reordered relative to an adjacent read of the same local.");
    }));

    tests.Add(($"increment rejects unsupported values, lvalues and undeclared local slots before writing: {artifact}", () => {
        var runtime = new DmRuntime(CompiledProject.Load(artifact));
        runtime.Boot();
        runtime.InvokeGlobal("test_storage_allocate");
        var subject = (DmObject)runtime.GetGlobal("storage_last").Value!;
        var list = new DmList();
        list.Values.Add(3);
        foreach (var invalid in new DmValue[] { float.PositiveInfinity, float.NegativeInfinity, float.NaN, "3",
            new(new DmResource("fixture")), new(list), new(new DmAssocList()), new(subject), new(new object()) })
            foreach (var proc in new[] { "test_increment_values", "test_increment_order" })
                Throws(() => runtime.InvokeGlobal(proc, invalid), "finite number or null");
        Throws(() => runtime.InvokeGlobal("test_increment_argument", 1), "requires a local variable");
        Throws(() => runtime.InvokeGlobal("test_increment_global"), "requires a local variable");
        Throws(() => runtime.InvokeGlobal("test_increment_field", new DmValue(subject)), "requires a local variable");
        Throws(() => runtime.InvokeGlobal("test_increment_index", new DmValue(list)), "requires a local variable");
        Check(runtime.GetGlobal("increment_result").Value is "untouched" && runtime.GetGlobal("increment_source").Value is 1f &&
            subject.Variables["scalar"].Value is 7f && list.Values.Single().Value is 3f,
            "A rejected operand changed a destination or a referenced value.");

        foreach (var (opcode, local) in new[] { (DreamProcOpcode.Increment, 0), (DreamProcOpcode.PreIncrement, 1) }) {
            var json = JsonNode.Parse(File.ReadAllText(artifact))!;
            var proc = json["Procs"]!.AsArray().Single(n => n!["Name"]!.GetValue<string>() == "test_increment_values")!;
            var bytes = Convert.FromBase64String(proc["Bytecode"]!.GetValue<string>());
            var offset = bytes.AsSpan().IndexOf(new byte[] { (byte)opcode, 9, (byte)local });
            Check(offset >= 0, $"The fixture no longer emits {opcode} on local {local}.");
            // The exclusive declared-local count can still be a physically addressable byte slot.
            bytes[offset + 2] = checked((byte)proc["MaxVariableId"]!.GetValue<int>());
            proc["Bytecode"] = Convert.ToBase64String(bytes);
            var broken = new DmRuntime(CompiledProject.Parse(json.ToJsonString()));
            broken.Boot();
            Throws(() => broken.InvokeGlobal("test_increment_values", 1), "invalid local slot");
            Check(broken.GetGlobal("increment_result").Value is "untouched", "An undeclared local completed the expression.");
        }
    }));

    tests.Add(($"postfix loops preserve stepped execution and exhaust the cumulative budget: {artifact}", () => {
        CompiledProject LoopProject(float start, float limit) => StartupProject(artifact,
            globalInitializer: "test_increment_globals", worldInitializer: "test_dispatch_world", configure: json => {
                var names = json["Globals"]!["Names"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
                var values = json["Globals"]!["Globals"]!;
                values[names.IndexOf("increment_source").ToString()] = start;
                values[names.IndexOf("increment_limit").ToString()] = limit;
            });
        var finite = LoopProject(1, 4);
        int Run(int chunk) {
            using var phase = new DmStartupSession(finite);
            var steps = 0;
            while (!phase.AdvanceGlobals(chunk))
                Check(++steps < 1000, "A finite four-iteration loop failed to complete.");
            var work = phase.GlobalWork!.Value.Remaining;
            var world = phase.Advance() ?? throw new Exception("Completed loop did not publish.");
            Check(world.GetGlobal("increment_last").Value is 4f && world.GetGlobal("increment_result").Value is 5f,
                "A discarded postfix result changed the loop body or terminal counter.");
            return work;
        }
        Check(Run(1) == Run(1024), "Changing the dispatch slice changed the cumulative cost of the loop.");

        using var stuck = new DmStartupSession(LoopProject(16_777_216, 16_777_216));
        var previous = DmRuntime.DefaultInstructionBudget;
        Throws(() => {
            while (!stuck.AdvanceGlobals(512)) {
                var work = stuck.GlobalWork!.Value;
                Check(work.StepSpent > 0 && work.Remaining == previous - work.StepSpent, "A resumed loop received more work.");
                previous = work.Remaining;
            }
        }, "budget exhausted");
        Check(stuck.GlobalWork!.Value.Remaining == 0 && stuck.PendingThreads == 0, "A stalled float counter escaped the startup meter.");
        StartupError<InvalidOperationException>(() => stuck.Advance());

        var bounded = new DmRuntime(CompiledProject.Load(artifact)) { InstructionBudget = 256 };
        bounded.Boot();
        Throws(() => bounded.InvokeGlobal("test_increment_loop", 0, float.PositiveInfinity), "budget exhausted");
        Check(bounded.GetGlobal("increment_last").Number > 1 && bounded.GetGlobal("increment_result").Value is "untouched",
            "An unbounded loop failed to run its prefix or published a terminal value.");
    }));
}

foreach (var artifact in new[] { semanticsPath, optimizedPath }) {
    const string comparator = "proc_value_cmp";
    const string comparatorPath = "/proc/proc_value_cmp";
    JsonNode RootProc(JsonArray procs, string name) =>
        procs.Single(p => p!["Name"]!.GetValue<string>() == name && (p["OwningTypeId"]?.GetValue<int>() ?? 0) == 0)!;
    DmRuntime ProcRuntime(CompiledProject project) {
        var runtime = new DmRuntime(project);
        runtime.Boot();
        return runtime;
    }
    void ChangePush(JsonNode json, int id) {
        var proc = RootProc(json["Procs"]!.AsArray(), "test_proc_value_push");
        var bytes = Convert.FromBase64String(proc["Bytecode"]!.GetValue<string>());
        Check(bytes[0] == (byte)DreamProcOpcode.PushProc, "The compiler no longer emits a proc literal at entry.");
        BitConverter.GetBytes(id).CopyTo(bytes, 1);
        proc["Bytecode"] = Convert.ToBase64String(bytes);
    }

    tests.Add(($"compiler proc literals retain identity in fields, arguments, return values and lists: {artifact}", () => {
        var project = CompiledProject.Load(artifact);
        var runtime = ProcRuntime(project);
        runtime.InvokeGlobal("test_storage_allocate");
        var subject = (DmObject)runtime.GetGlobal("storage_last").Value!;
        runtime.InvokeGlobal("test_proc_value_push");
        var literal = runtime.GetGlobal("proc_value_saved");
        runtime.InvokeGlobal("test_proc_value_storage", new DmValue(subject));
        Check(!literal.IsNull && literal.Value is not string && literal == subject.Variables["nullable"] &&
            literal == runtime.GetGlobal("proc_value_saved"), "Storage, a list, a call or a return changed the proc reference.");
        runtime.InvokeGlobal("test_proc_value_compare", literal);
        Check(((DmList)runtime.GetGlobal("proc_value_result").Value!).Values.SequenceEqual(new DmValue[] { 1, 0, 0, 0, 1 }),
            "A proc lost its identity/truth or compared equal to text, null or another declaration.");
        runtime.InvokeGlobal("test_proc_value_format");
        Check(runtime.GetGlobal("proc_value_result").Value is comparatorPath, "Interpolation lost the canonical path.");
        runtime.InvokeGlobal("test_proc_value_keys");
        Check(((DmList)runtime.GetGlobal("proc_value_result").Value!).Values.SequenceEqual(new DmValue[] { 3, "global", "text", "other" }),
            "Ordinary list keys conflated pointer, path text and a second procedure.");
        runtime.InvokeGlobal("test_proc_value_foreach");
        Check(((DmList)runtime.GetGlobal("proc_value_result").Value!).Values.SequenceEqual(new DmValue[] { literal, "between", literal }),
            "List enumeration lost the order or identity of repeated proc values.");
        var previous = runtime.GetGlobal("proc_value_result");
        Throws(() => runtime.InvokeGlobal("test_proc_value_call"), "Opcode CallStatement");
        Throws(() => runtime.InvokeGlobal("test_proc_value_member"), "unambiguous executable global DM procedure");
        Check(runtime.GetGlobal("proc_value_calls").Value is 0f && runtime.GetGlobal("proc_value_result") == previous,
            "An unsupported call/reference executed its target or assigned a result.");

        var sameProject = ProcRuntime(project);
        sameProject.InvokeGlobal("test_proc_value_push");
        var otherProject = ProcRuntime(CompiledProject.Load(artifact));
        otherProject.InvokeGlobal("test_proc_value_push");
        Check(literal == sameProject.GetGlobal("proc_value_saved") && literal != otherProject.GetGlobal("proc_value_saved"),
            "Proc identity failed to use the owning compiled project.");
    }));

    tests.Add(($"proc literal binding excludes native, member, ambiguous and invalid IDs: {artifact}", () => {
        foreach (var alteration in new[] { "first", "native", "verb", "unlisted", "duplicate id", "duplicate name",
            "no body", "no source", "method table", "initializer", "invalid name", "long name", "negative", "past end", "last" }) {
            var json = JsonNode.Parse(File.ReadAllText(artifact))!;
            var procs = json["Procs"]!.AsArray();
            var declaration = RootProc(procs, comparator);
            var target = procs.IndexOf(declaration);
            var globals = json["GlobalProcs"]!.AsArray();
            switch (alteration) {
                case "first": target = 0; break; // The real first table slot is a native member.
                case "native": target = procs.IndexOf(RootProc(procs, "rand")); break;
                case "verb": declaration["IsVerb"] = true; break;
                case "unlisted": globals.RemoveAt(globals.Select(n => n!.GetValue<int>()).ToList().IndexOf(target)); break;
                case "duplicate id": globals.Add(target); break;
                case "duplicate name": procs.Add(declaration.DeepClone()); globals.Add(procs.Count - 1); break;
                case "no body": declaration["Bytecode"] = ""; break;
                case "no source": declaration["SourceInfo"] = new JsonArray(); break;
                case "method table": json["Types"]![TypeId(json, "/datum/storage_only")]!["Procs"]!.AsArray().Add(new JsonArray(target)); break;
                case "initializer": json["Types"]![TypeId(json, "/datum/storage_only")]!["InitProc"] = target; break;
                case "invalid name": declaration["Name"] = "invalid/proc"; break;
                case "long name": declaration["Name"] = new string('a', 129); break;
                case "negative": target = -1; break;
                case "past end": target = procs.Count; break;
                case "last":
                    var added = declaration.DeepClone();
                    added["Name"] = "Mixed_" + new string('A', 122); // Exactly 128 ASCII characters.
                    target = procs.Count;
                    procs.Add(added);
                    globals.Add(target);
                    break;
            }
            ChangePush(json, target);
            var runtime = ProcRuntime(CompiledProject.Parse(json.ToJsonString()));
            if (alteration == "last") {
                runtime.InvokeGlobal("test_proc_value_push");
                runtime.InvokeGlobal("test_proc_value_format");
                Check((string?)runtime.GetGlobal("proc_value_result").Value == "/proc/Mixed_" + new string('A', 122),
                    "The final in-range ID or case-sensitive bounded name was lost.");
            } else {
                Throws(() => runtime.InvokeGlobal("test_proc_value_push"), alteration is "negative" or "past end"
                    ? $"Invalid procedure index {target}." : "unambiguous executable global DM procedure");
                Check(runtime.GetGlobal("proc_value_saved").IsNull, "A failed reference load assigned its destination.");
            }
            Check(runtime.GetGlobal("proc_value_calls").Value is 0f, "Loading a proc value ran DM code.");
        }

        var truncated = JsonNode.Parse(File.ReadAllText(artifact))!;
        RootProc(truncated["Procs"]!.AsArray(), "test_proc_value_push")["Bytecode"] =
            Convert.ToBase64String([(byte)DreamProcOpcode.PushProc, 0, 0]);
        Throws(() => CompiledProject.Parse(truncated.ToJsonString()), "Truncated bytecode operand");
        var tagged = JsonNode.Parse(File.ReadAllText(artifact))!;
        var procedures = tagged["Procs"]!.AsArray();
        var slot = tagged["Globals"]!["Names"]!.AsArray().Select(n => n!.GetValue<string>()).ToList().IndexOf("proc_value_saved");
        tagged["Globals"]!["Globals"]![slot.ToString()] = new JsonObject { ["type"] = 2, ["value"] = procedures.IndexOf(RootProc(procedures, comparator)) };
        Throws(() => ProcRuntime(CompiledProject.Parse(tagged.ToJsonString())), "Compiler value kind 2 is not implemented.");
    }));

    tests.Add(($"a proc literal dispatch has bounded work independent of the global table size: {artifact}", () => {
        int PushCost(int additions) {
            var project = StartupProject(artifact, globalInitializer: "test_proc_value_push", worldInitializer: "test_dispatch_world",
                configure: json => {
                    var procs = json["Procs"]!.AsArray();
                    var globals = json["GlobalProcs"]!.AsArray();
                    var declaration = RootProc(procs, comparator);
                    for (var i = 0; i < additions; i++) {
                        var added = declaration.DeepClone();
                        added["Name"] = $"fixture_extra_{i}";
                        globals.Add(procs.Count);
                        procs.Add(added);
                    }
                });
            using var phase = new DmStartupSession(project);
            Check(!phase.AdvanceGlobals(1), "Pushing a proc path completed the initializer before assignment.");
            var cost = phase.GlobalWork!.Value.StepSpent;
            Check(phase.AdvanceGlobals(32), "Saving a proc path started the target.");
            var world = phase.Advance() ?? throw new Exception("Completed proc literal initializer did not publish.");
            Check(world.GetGlobal("proc_value_saved").ToString() == comparatorPath && world.GetGlobal("proc_value_calls").Value is 0f,
                "Stepping a proc literal changed its value or ran it.");
            return cost;
        }
        var cost = PushCost(0);
        Check(cost > 0 && PushCost(256) == cost, "A PushProc dispatch consumed unbounded or unmetered work.");
    }));

    if (artifact == semanticsPath)
        tests.Add(("the Civ13-shaped sort guard returns the original short list without calling its comparator", () => {
            var runtime = ProcRuntime(CompiledProject.Load(artifact));
            foreach (var items in new[] { new DmList(), new DmList { Values = { 42 } } }) {
                runtime.InvokeGlobal("test_proc_value_sort", new DmValue(items));
                Check(ReferenceEquals(runtime.GetGlobal("proc_value_result").Value, items) &&
                    runtime.GetGlobal("proc_value_calls").Value is 0f, "Short sort replaced the list or entered its comparator.");
            }
        }));
}

var failed = 0;
foreach (var (name, run) in tests) {
    try { run(); Console.WriteLine($"PASS {name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"FAIL {name}: {ex}"); }
}
Console.WriteLine($"{tests.Count - failed}/{tests.Count} runtime tests passed.");
return failed == 0 ? 0 : 1;

delegate ReadOnlySpan<byte> ReadIconBytes();

sealed class SubtractionHostValue {
    public int EqualityCalls;
    public int HashCalls;
    public override bool Equals(object? other) { EqualityCalls++; return ReferenceEquals(this, other); }
    public override int GetHashCode() { HashCalls++; return 17; }
}
