using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DmGodot.Host.Mesh;

var tests = new List<(string Name, Func<Task> Run)>();

void Check(bool condition, string message) {
    if (!condition) throw new Exception(message);
}

void Throws<T>(Action action, string? contains = null) where T : Exception {
    try {
        action();
    } catch (T ex) {
        if (contains is not null) {
            Check(ex.Message.Contains(contains, StringComparison.OrdinalIgnoreCase),
                $"Expected '{contains}', got '{ex.Message}'.");
        }
        return;
    }
    throw new Exception($"Expected {typeof(T).Name}.");
}

async Task ThrowsAsync<T>(Func<Task> action, string? contains = null) where T : Exception {
    try {
        await action();
    } catch (T ex) {
        if (contains is not null) {
            Check(ex.Message.Contains(contains, StringComparison.OrdinalIgnoreCase),
                $"Expected '{contains}', got '{ex.Message}'.");
        }
        return;
    }
    throw new Exception($"Expected {typeof(T).Name}.");
}

string NewHexToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

string CreateTempStateDir() {
    var path = Path.Combine(Path.GetTempPath(), "dm-godot-mesh-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(path);
    return path;
}

void WriteIpcFiles(string dir, string? infoJson, string? tokenContent, string tokenFile = Rm01IpcInfo.TokenFileName) {
    if (infoJson is not null) File.WriteAllText(Path.Combine(dir, Rm01IpcInfo.InfoFileName), infoJson, new UTF8Encoding(false));
    if (tokenContent is not null) File.WriteAllText(Path.Combine(dir, tokenFile), tokenContent, new UTF8Encoding(false));
}

void WithTempDir(Action<string> action) {
    var dir = CreateTempStateDir();
    try { action(dir); }
    finally {
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }
}

void AddSync(string name, Action run) => tests.Add((name, () => { run(); return Task.CompletedTask; }));
void AddAsync(string name, Func<Task> run) => tests.Add((name, run));

AddSync("RM01 encode/decode matches canonical big-endian wire format", () => {
    var payload = new byte[] { 0x00, 0x01, 0x7f, 0x80, 0xff };
    var frame = Rm01Frame.Create(new { op = "ping", note = "caf\u00e9" }, payload);
    var wire = Rm01TunnelEndpoint.EncodeFrame(frame);

    Check(wire.AsSpan(0, 4).SequenceEqual("RM01"u8), "Missing RM01 magic.");
    var headerLen = BinaryPrimitives.ReadUInt32BigEndian(wire.AsSpan(4, 4));
    var payloadLen = BinaryPrimitives.ReadUInt32BigEndian(wire.AsSpan(8, 4));
    Check(payloadLen == (uint)payload.Length, "Payload length mismatch.");
    Check(wire.Length == Rm01TunnelEndpoint.PrefixBytes + (int)headerLen + payload.Length, "Total wire length mismatch.");

    var decoded = Rm01TunnelEndpoint.DecodeSingleFrame(wire);
    Check(decoded.Header.GetProperty("op").GetString() == "ping", "Header op mismatch.");
    Check(decoded.Header.GetProperty("note").GetString() == "caf\u00e9", "Header UTF-8 mismatch.");
    Check(decoded.Payload.SequenceEqual(payload), "Payload bytes mismatch.");

    // Verify decoding a manually built frame with empty payload.
    var manualHeader = Encoding.UTF8.GetBytes("{\"op\":\"status\"}");
    var manual = new byte[12 + manualHeader.Length];
    "RM01"u8.CopyTo(manual);
    BinaryPrimitives.WriteUInt32BigEndian(manual.AsSpan(4, 4), (uint)manualHeader.Length);
    BinaryPrimitives.WriteUInt32BigEndian(manual.AsSpan(8, 4), 0u);
    manualHeader.CopyTo(manual.AsSpan(12));
    var emptyDecoded = Rm01TunnelEndpoint.DecodeSingleFrame(manual);
    Check(emptyDecoded.Header.GetProperty("op").GetString() == "status", "Manual header op mismatch.");
    Check(emptyDecoded.Payload.Length == 0, "Expected empty payload.");
});

AddSync("RM01 rejects malformed, truncated, trailing, and oversized frames", () => {
    Throws<InvalidDataException>(() => Rm01TunnelEndpoint.DecodeSingleFrame("RM01"u8), "shorter");

    var badMagic = new byte[12];
    "RM02"u8.CopyTo(badMagic);
    BinaryPrimitives.WriteUInt32BigEndian(badMagic.AsSpan(4, 4), 2u);
    Throws<InvalidDataException>(() => Rm01TunnelEndpoint.DecodeSingleFrame(badMagic), "magic");

    var zeroHeader = new byte[12];
    "RM01"u8.CopyTo(zeroHeader);
    Throws<InvalidDataException>(() => Rm01TunnelEndpoint.DecodeSingleFrame(zeroHeader), "header length");

    var bigHeader = new byte[12];
    "RM01"u8.CopyTo(bigHeader);
    BinaryPrimitives.WriteUInt32BigEndian(bigHeader.AsSpan(4, 4), 33u);
    Throws<InvalidDataException>(() => Rm01TunnelEndpoint.DecodeSingleFrame(bigHeader, maxHeaderBytes: 32), "header length");

    var bigPayload = new byte[12];
    "RM01"u8.CopyTo(bigPayload);
    BinaryPrimitives.WriteUInt32BigEndian(bigPayload.AsSpan(4, 4), 2u);
    BinaryPrimitives.WriteUInt32BigEndian(bigPayload.AsSpan(8, 4), 17u);
    Throws<InvalidDataException>(() => Rm01TunnelEndpoint.DecodeSingleFrame(bigPayload, maxPayloadBytes: 16), "payload length");

    var valid = Rm01TunnelEndpoint.EncodeFrame(Rm01Frame.Create(new { op = "ok" }, [1, 2, 3]));
    Throws<InvalidDataException>(() => Rm01TunnelEndpoint.DecodeSingleFrame(valid.AsSpan(0, valid.Length - 1)), "length");
    Throws<InvalidDataException>(() => Rm01TunnelEndpoint.DecodeSingleFrame([.. valid, 0x99]), "length");

    byte[] MakeFrame(byte[] headerBytes) {
        var wire = new byte[12 + headerBytes.Length];
        "RM01"u8.CopyTo(wire);
        BinaryPrimitives.WriteUInt32BigEndian(wire.AsSpan(4, 4), (uint)headerBytes.Length);
        headerBytes.CopyTo(wire.AsSpan(12));
        return wire;
    }

    Throws<InvalidDataException>(() => Rm01TunnelEndpoint.DecodeSingleFrame(MakeFrame([0xff, 0xfe])), "UTF-8");
    Throws<InvalidDataException>(() => Rm01TunnelEndpoint.DecodeSingleFrame(MakeFrame("[]"u8.ToArray())), "JSON object");
    Throws<InvalidDataException>(() => Rm01TunnelEndpoint.DecodeSingleFrame(MakeFrame("123"u8.ToArray())), "JSON object");
    Throws<InvalidDataException>(() => Rm01TunnelEndpoint.DecodeSingleFrame(MakeFrame("{bad"u8.ToArray())), "not valid JSON");

    Throws<InvalidDataException>(() => Rm01TunnelEndpoint.EncodeFrame(Rm01Frame.Create(new { op = "too-long" }), maxHeaderBytes: 8), "header length");
    Throws<InvalidDataException>(() => Rm01TunnelEndpoint.EncodeFrame(Rm01Frame.Create(new { op = "x" }, [1, 2, 3, 4]), maxPayloadBytes: 3), "payload length");
    Throws<ArgumentOutOfRangeException>(() => Rm01TunnelEndpoint.ValidateFrameLimits(0, 10));
    Throws<ArgumentOutOfRangeException>(() => Rm01TunnelEndpoint.ValidateFrameLimits(10, -1));
    Throws<ArgumentOutOfRangeException>(() => Rm01TunnelEndpoint.ValidateFrameLimits(Rm01TunnelEndpoint.DefaultMaxHeaderBytes + 1, 10));
    Throws<ArgumentOutOfRangeException>(() => Rm01TunnelEndpoint.ValidateFrameLimits(10, Rm01TunnelEndpoint.DefaultMaxPayloadBytes + 1));
});

AddAsync("RM01 stream reader handles clean EOF and rejects truncated streams", async () => {
    using (var empty = new MemoryStream()) {
        Check(await Rm01TunnelEndpoint.ReadFrameAsync(empty) is null, "Clean EOF should return null.");
    }
    using (var shortPrefix = new MemoryStream("RM01\x00"u8.ToArray())) {
        await ThrowsAsync<EndOfStreamException>(() => Rm01TunnelEndpoint.ReadFrameAsync(shortPrefix), "prefix");
    }
    var valid = Rm01TunnelEndpoint.EncodeFrame(Rm01Frame.Create(new { op = "cut" }, [1, 2, 3, 4]));
    using (var shortBody = new MemoryStream(valid[..^2])) {
        await ThrowsAsync<EndOfStreamException>(() => Rm01TunnelEndpoint.ReadFrameAsync(shortBody), "declared length");
    }
});

AddSync("strict 127.0.0.1 loopback validation rejects non-loopback hosts and addresses", () => {
    Check(Rm01TunnelEndpoint.ValidateLoopbackHost("127.0.0.1").Equals(IPAddress.Loopback), "127.0.0.1 must be allowed.");
    var ep = Rm01TunnelEndpoint.ParseLoopbackEndpoint("tcp://127.0.0.1:4567");
    Check(ep.Address.Equals(IPAddress.Loopback) && ep.Port == 4567, "Valid loopback endpoint failed to parse.");
    Check(Rm01TunnelEndpoint.ParseLoopbackEndpoint("127.0.0.1:0", allowEphemeralPort: true).Port == 0, "Ephemeral port 0 should parse.");
    Throws<ArgumentException>(() => Rm01TunnelEndpoint.ParseLoopbackEndpoint("127.0.0.1:0", allowEphemeralPort: false));

    var rejectedHosts = new[] {
        "", "0.0.0.0", "::", "::1", "[::1]", "localhost", "127.0.0.2",
        "192.0.2.1", "example.invalid", " 127.0.0.1", "127.0.0.1 ",
    };
    foreach (var host in rejectedHosts) {
        Throws<ArgumentException>(() => Rm01TunnelEndpoint.ValidateLoopbackHost(host), "127.0.0.1");
        Throws<ArgumentException>(() => Rm01TunnelEndpoint.StartLoopbackListener(NewHexToken(), 0, host));
    }
    foreach (var addr in new[] { IPAddress.Any, IPAddress.IPv6Any, IPAddress.IPv6Loopback, IPAddress.Loopback.MapToIPv6(), IPAddress.Parse("192.0.2.1") }) {
        Throws<ArgumentException>(() => Rm01TunnelEndpoint.ValidateLoopbackAddress(addr), "127.0.0.1");
    }
    Throws<ArgumentException>(() => Rm01TunnelEndpoint.ParseLoopbackEndpoint("0.0.0.0:9000"));
    Throws<ArgumentException>(() => Rm01TunnelEndpoint.ParseLoopbackEndpoint("[::1]:9000"));
    Throws<ArgumentException>(() => Rm01TunnelEndpoint.ParseLoopbackEndpoint("127.0.0.1:65536"));
    Throws<ArgumentException>(() => Rm01TunnelEndpoint.ParseLoopbackEndpoint("127.0.0.1:-1"));
    Throws<ArgumentException>(() => Rm01TunnelEndpoint.ParseLoopbackEndpoint("127.0.0.1:abc"));
});

AddSync("ipc.json and 64-hex ipc-token reader validates schema, bounds, and traversal", () => {
    WithTempDir(dir => {
        var token = NewHexToken();
        var validJson = JsonSerializer.Serialize(new {
            schema = "rigmesh.ipc.v1",
            host = "127.0.0.1",
            port = 40001,
            pid = 1234,
            php_version = "8.6.1",
            started_unix = 1700000000L,
            token_file = "ipc-token",
        });
        WriteIpcFiles(dir, validJson, token);
        var (info, readToken) = Rm01TunnelEndpoint.ReadIpcEndpoint(dir);
        Check(info.Schema == "rigmesh.ipc.v1" && info.Host == "127.0.0.1" && info.Port == 40001 && info.Pid == 1234, "ipc.json fields mismatch.");
        Check(info.TokenFile == "ipc-token" && info.PhpVersion == "8.6.1" && info.StartedUnix == 1700000000L, "Optional ipc.json fields mismatch.");
        Check(readToken == token, "ipc-token mismatch.");

        // Trailing LF and CRLF allowed; leading/internal whitespace rejected.
        WriteIpcFiles(dir, null, token + "\n");
        Check(Rm01TunnelEndpoint.ReadIpcToken(dir) == token, "Trailing LF should be accepted.");
        WriteIpcFiles(dir, null, token + "\r\n");
        Check(Rm01TunnelEndpoint.ReadIpcToken(dir) == token, "Trailing CRLF should be accepted.");

        foreach (var badToken in new[] { "", " " + token, token + " ", token[..63], token + "a", new string('z', 64), token[..32] + " " + token[33..], new string('a', 200) }) {
            WriteIpcFiles(dir, null, badToken);
            Throws<InvalidDataException>(() => Rm01TunnelEndpoint.ReadIpcToken(dir));
        }

        var invalidInfos = new[] {
            "[]",
            "{invalid",
            JsonSerializer.Serialize(new { schema = "wrong.v1", host = "127.0.0.1", port = 4000, pid = 10, token_file = "ipc-token" }),
            JsonSerializer.Serialize(new { schema = "rigmesh.ipc.v1", host = "127.0.0.1", port = 0, pid = 10, token_file = "ipc-token" }),
            JsonSerializer.Serialize(new { schema = "rigmesh.ipc.v1", host = "127.0.0.1", port = 65536, pid = 10, token_file = "ipc-token" }),
            JsonSerializer.Serialize(new { schema = "rigmesh.ipc.v1", host = "127.0.0.1", port = 4000, pid = 0, token_file = "ipc-token" }),
            JsonSerializer.Serialize(new { schema = "rigmesh.ipc.v1", host = "127.0.0.1", port = 4000, pid = 10, token_file = "ipc-token", token }),
            JsonSerializer.Serialize(new { schema = "rigmesh.ipc.v1", host = "127.0.0.1", port = 4000, pid = 10, token_file = "../ipc-token" }),
            JsonSerializer.Serialize(new { schema = "rigmesh.ipc.v1", host = "127.0.0.1", port = 4000, pid = 10, token_file = "sub/ipc-token" }),
            JsonSerializer.Serialize(new { schema = "rigmesh.ipc.v1", host = "127.0.0.1", port = 4000, pid = 10, token_file = "sub\\ipc-token" }),
            JsonSerializer.Serialize(new { schema = "rigmesh.ipc.v1", host = "127.0.0.1", port = 4000, pid = 10, token_file = ".." }),
            JsonSerializer.Serialize(new { schema = "rigmesh.ipc.v1", host = "127.0.0.1", port = 4000, pid = 10, token_file = "." }),
            JsonSerializer.Serialize(new { schema = "rigmesh.ipc.v1", host = "127.0.0.1", port = 4000, pid = 10, token_file = "ipc-token", started_unix = -5 }),
            JsonSerializer.Serialize(new { schema = "rigmesh.ipc.v1", host = "127.0.0.1", port = 4000, pid = 10, token_file = "ipc-token", php_version = 86 }),
        };
        foreach (var badInfo in invalidInfos) {
            WriteIpcFiles(dir, badInfo, token);
            Throws<InvalidDataException>(() => Rm01TunnelEndpoint.ReadIpcInfo(dir));
        }

        // Non-loopback host in ipc.json throws ArgumentException.
        foreach (var badHost in new[] { "0.0.0.0", "::1", "localhost", "192.0.2.1" }) {
            WriteIpcFiles(dir, JsonSerializer.Serialize(new {
                schema = "rigmesh.ipc.v1", host = badHost, port = 4000, pid = 10, token_file = "ipc-token",
            }), token);
            Throws<ArgumentException>(() => Rm01TunnelEndpoint.ReadIpcInfo(dir), "127.0.0.1");
        }

        // Oversized ipc.json rejected.
        WriteIpcFiles(dir, new string(' ', Rm01TunnelEndpoint.MaxIpcJsonBytes + 1), token);
        Throws<InvalidDataException>(() => Rm01TunnelEndpoint.ReadIpcInfo(dir), "out of bounds");

        // Invalid UTF-8 rejected.
        File.WriteAllBytes(Path.Combine(dir, Rm01IpcInfo.InfoFileName), [0xff, 0xfe]);
        Throws<InvalidDataException>(() => Rm01TunnelEndpoint.ReadIpcInfo(dir), "UTF-8");
    });
});

AddSync("ipc.json, ipc-token, and state directory symlinks are refused", () => {
    var root = CreateTempStateDir();
    try {
        var realDir = Path.Combine(root, "real");
        var linkTargetDir = Path.Combine(root, "target");
        Directory.CreateDirectory(realDir);
        Directory.CreateDirectory(linkTargetDir);
        var token = NewHexToken();
        var validJson = JsonSerializer.Serialize(new {
            schema = "rigmesh.ipc.v1", host = "127.0.0.1", port = 4001, pid = 42, token_file = "ipc-token",
        });
        var realInfo = Path.Combine(linkTargetDir, "ipc.json");
        var realToken = Path.Combine(linkTargetDir, "ipc-token");
        File.WriteAllText(realInfo, validJson, new UTF8Encoding(false));
        File.WriteAllText(realToken, token, new UTF8Encoding(false));

        var infoLink = Path.Combine(realDir, "ipc.json");
        var tokenLink = Path.Combine(realDir, "ipc-token");
        var dirLink = Path.Combine(root, "state-link");
        var canSymlink = true;
        try {
            File.CreateSymbolicLink(infoLink, realInfo);
        } catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) {
            canSymlink = false;
        }
        if (!canSymlink) {
            Console.WriteLine("SKIP symlink creation not permitted on this host OS/user");
            return;
        }

        File.CreateSymbolicLink(tokenLink, realToken);
        Directory.CreateSymbolicLink(dirLink, linkTargetDir);

        Throws<InvalidDataException>(() => Rm01TunnelEndpoint.ReadIpcInfo(realDir), "symlink");
        Throws<InvalidDataException>(() => Rm01TunnelEndpoint.ReadIpcToken(realDir), "symlink");
        Throws<InvalidDataException>(() => Rm01TunnelEndpoint.ReadIpcInfo(dirLink), "symlink");
        Throws<InvalidDataException>(() => Rm01TunnelEndpoint.ReadIpcToken(dirLink), "symlink");
    } finally {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
});

AddSync("constant-time token verification rejects mismatches and malformed tokens", () => {
    var token = NewHexToken();
    Check(Rm01TunnelEndpoint.VerifyToken(token, token), "Exact token must verify.");
    var flippedLast = token[..^1] + (token[^1] == '0' ? '1' : '0');
    Check(!Rm01TunnelEndpoint.VerifyToken(token, flippedLast), "Single-char mismatch must fail.");
    Check(!Rm01TunnelEndpoint.VerifyToken(token, token.ToUpperInvariant()), "Case mismatch must fail exact comparison.");
    Check(!Rm01TunnelEndpoint.VerifyToken(token, token[..63]), "Truncated token must fail.");
    Check(!Rm01TunnelEndpoint.VerifyToken(token, token + "0"), "Extended token must fail.");
    Check(!Rm01TunnelEndpoint.VerifyToken(token, null), "Null token must fail.");
    Check(!Rm01TunnelEndpoint.VerifyToken(token, ""), "Empty token must fail.");
    Check(!Rm01TunnelEndpoint.VerifyToken("not-a-hex-token", "not-a-hex-token"), "Invalid expected token must fail closed.");
});

AddSync("MeshCapabilityDescriptor serializes honestly and rejects unknown/leaked fields", () => {
    var defaults = MeshCapabilityDescriptor.CreateDefaultHost();
    var defaultJson = defaults.ToJson();
    var parsedDefault = MeshCapabilityDescriptor.FromJson(defaultJson);
    Check(parsedDefault.Schema == "dm-godot.mesh.capabilities.v1", "Schema mismatch.");
    Check(parsedDefault.Role == "host", "Role mismatch.");
    Check(!parsedDefault.SupportsVgpuOffload && !parsedDefault.SupportsStreamView, "Default host must not overclaim offload.");
    Check(parsedDefault.RequiresAuthenticatedTunnel, "Default host must require authenticated tunnel.");
    Check(parsedDefault.ProtocolVersion == 1, "Protocol version mismatch.");
    Check(parsedDefault.Provenance == "untested", "Default provenance must be untested.");
    Check(parsedDefault.Capabilities.Count == 0, "Default capabilities should be empty.");

    using (var doc = JsonDocument.Parse(defaultJson)) {
        var keys = doc.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var expectedKeys = new HashSet<string>(StringComparer.Ordinal) {
            "schema", "role", "supports_vgpu_offload", "supports_stream_view",
            "requires_authenticated_tunnel", "protocol_version", "provenance", "capabilities",
        };
        Check(keys.SetEquals(expectedKeys), "Unexpected keys in MeshCapabilityDescriptor JSON.");
    }

    var offload = MeshCapabilityDescriptor.Create("client", supportsVgpuOffload: true, supportsStreamView: true, provenance: "simulated");
    var offloadJson = offload.ToJson();
    var parsedOffload = MeshCapabilityDescriptor.FromJson(offloadJson);
    Check(parsedOffload.Capabilities.SequenceEqual(["rigmesh-vgpu", "rigmesh-stream"]), "Capability tags mismatch.");
    Check(parsedOffload.Provenance == "simulated", "Provenance mismatch.");
    Check(!offloadJson.Contains("127.0.0.1", StringComparison.Ordinal), "Descriptor JSON must not contain IP addresses.");
    Check(!offloadJson.Contains("/home/", StringComparison.Ordinal), "Descriptor JSON must not contain filesystem paths.");
    Check(!offloadJson.Contains("token", StringComparison.OrdinalIgnoreCase), "Descriptor JSON must not contain token fields.");

    foreach (var validProv in new[] { "measured", "simulated", "untested", "wsl2" }) {
        MeshCapabilityDescriptor.Create("host", false, false, validProv).Validate();
    }

    Throws<ArgumentException>(() => MeshCapabilityDescriptor.Create("host", true, false, "untested", requiresAuthenticatedTunnel: false));
    Throws<ArgumentException>(() => MeshCapabilityDescriptor.Create("host", false, true, "untested", requiresAuthenticatedTunnel: false));
    Throws<ArgumentException>(() => MeshCapabilityDescriptor.Create("host", false, false, "verified"));
    Throws<ArgumentException>(() => MeshCapabilityDescriptor.Create("broker", false, false, "untested"));
    Throws<ArgumentException>(() => MeshCapabilityDescriptor.Create("host", false, false, "untested", protocolVersion: 0));

    Throws<ArgumentException>(() => (defaults with { Schema = "wrong.v1" }).Validate());
    Throws<ArgumentException>(() => (defaults with { Capabilities = ["rigmesh-vgpu"] }).Validate());
    Throws<ArgumentException>(() => (offload with { Capabilities = ["rigmesh-vgpu", "rigmesh-vgpu", "rigmesh-stream"] }).Validate());
    Throws<ArgumentException>(() => (offload with { Capabilities = ["rigmesh-vgpu", "unknown-tag"] }).Validate());

    foreach (var badField in new[] { "token", "secret", "host", "ip", "hostname", "path", "username" }) {
        var injected = $"{{\"schema\":\"dm-godot.mesh.capabilities.v1\",\"role\":\"host\",\"supports_vgpu_offload\":false,\"supports_stream_view\":false,\"requires_authenticated_tunnel\":true,\"protocol_version\":1,\"provenance\":\"untested\",\"capabilities\":[],\"{badField}\":\"leak\"}}";
        Throws<JsonException>(() => MeshCapabilityDescriptor.FromJson(injected));
    }
});

AddAsync("loopback RM01 listener enforces auth, handshake, malformed-frame recovery, and round-trip", async () => {
    var token = NewHexToken();
    var wrongToken = NewHexToken();
    var handlerCalls = 0;
    var hostCaps = MeshCapabilityDescriptor.Create("host", supportsVgpuOffload: true, supportsStreamView: true, provenance: "simulated");

    await using var endpoint = Rm01TunnelEndpoint.StartLoopbackListener(
        token,
        port: 0,
        host: "127.0.0.1",
        handler: (frame, _) => {
            Interlocked.Increment(ref handlerCalls);
            var echoed = frame.Payload.Reverse().ToArray();
            return Task.FromResult(Rm01Frame.Create(new { ok = true, op = "echo-reply", count = echoed.Length }, echoed));
        },
        capabilities: hostCaps
    );

    Check(endpoint.BoundPort > 0, "Expected ephemeral loopback port.");
    var descriptor = endpoint.GetHandshakeDescriptor();
    var descriptorJson = JsonSerializer.Serialize(descriptor);
    Check(descriptor.Host == "127.0.0.1" && descriptor.Port == endpoint.BoundPort && descriptor.LoopbackOnly && descriptor.RequiresAuthenticatedTunnel,
        "Handshake descriptor fields mismatch.");
    Check(!descriptorJson.Contains(token, StringComparison.Ordinal), "Handshake descriptor leaked auth token.");

    // Unauthorized request (wrong token) must fail without calling handler or echoing token.
    var badReq = Rm01Frame.Create(new { op = "echo", token = wrongToken }, [1, 2]);
    var badReply = await Rm01TunnelEndpoint.SendLoopbackRequestAsync("127.0.0.1", endpoint.BoundPort, badReq, TimeSpan.FromSeconds(5));
    Check(!badReply.Header.GetProperty("ok").GetBoolean(), "Wrong token must be rejected.");
    Check(badReply.Header.GetProperty("error").GetString() == "unauthorized", "Expected unauthorized error.");
    Check(!badReply.Header.GetRawText().Contains(token, StringComparison.Ordinal)
        && !badReply.Header.GetRawText().Contains(wrongToken, StringComparison.Ordinal), "Error leaked token.");
    Check(Volatile.Read(ref handlerCalls) == 0, "Handler must not run on unauthorized request.");

    // Missing token and non-string token rejected.
    var noTokenReply = await Rm01TunnelEndpoint.SendLoopbackRequestAsync(
        "127.0.0.1", endpoint.BoundPort, Rm01Frame.Create(new { op = "echo" }), TimeSpan.FromSeconds(5));
    Check(noTokenReply.Header.GetProperty("error").GetString() == "unauthorized", "Missing token must be rejected.");
    var intTokenReply = await Rm01TunnelEndpoint.SendLoopbackRequestAsync(
        "127.0.0.1", endpoint.BoundPort, Rm01Frame.Create(new { op = "echo", token = 42 }), TimeSpan.FromSeconds(5));
    Check(intTokenReply.Header.GetProperty("error").GetString() == "unauthorized", "Non-string token must be rejected.");

    // Malformed raw frame closes that connection without breaking subsequent valid requests.
    using (var rawClient = new TcpClient(AddressFamily.InterNetwork)) {
        await rawClient.ConnectAsync(IPAddress.Loopback, endpoint.BoundPort);
        await using var rawStream = rawClient.GetStream();
        await rawStream.WriteAsync("NOPE00000000"u8.ToArray());
        await rawStream.FlushAsync();
        var buf = new byte[16];
        var read = await rawStream.ReadAsync(buf);
        Check(read == 0, "Malformed frame should close connection.");
    }

    // Authenticated capabilities request.
    var capsReq = Rm01Frame.Create(new { op = Rm01TunnelHandshake.CapabilitiesOp, token });
    var capsReply = await Rm01TunnelEndpoint.SendLoopbackRequestAsync("127.0.0.1", endpoint.BoundPort, capsReq, TimeSpan.FromSeconds(5));
    Check(capsReply.Header.GetProperty("ok").GetBoolean(), "Capabilities request failed.");
    var returnedCaps = MeshCapabilityDescriptor.FromJson(capsReply.Header.GetProperty("capabilities").GetRawText());
    Check(returnedCaps.Capabilities.SequenceEqual(["rigmesh-vgpu", "rigmesh-stream"]), "Returned capabilities mismatch.");

    // Authenticated tunnel-hello handshake.
    var helloReq = Rm01TunnelHandshake.CreateRequest(token, MeshCapabilityDescriptor.Create("client", true, true, "simulated"));
    var helloReply = await Rm01TunnelEndpoint.SendLoopbackRequestAsync("127.0.0.1", endpoint.BoundPort, helloReq, TimeSpan.FromSeconds(5));
    Check(helloReply.Header.GetProperty("ok").GetBoolean(), "Handshake request failed.");
    Check(helloReply.Header.GetProperty("mode").GetString() == Rm01TunnelHandshake.TransportMode, "Handshake mode mismatch.");
    Check(!helloReply.Header.GetRawText().Contains(token, StringComparison.Ordinal), "Handshake reply leaked token.");

    // Handshake validator rejects bad schema/mode/capabilities cleanly.
    Check(!Rm01TunnelHandshake.ValidateRequest(
        Rm01Frame.Create(new { op = Rm01TunnelHandshake.HelloOp, schema = "bad", mode = Rm01TunnelHandshake.TransportMode, token }),
        token, out _, out var schemaErr) && schemaErr == "invalid_schema", "Bad handshake schema should fail.");
    Check(!Rm01TunnelHandshake.ValidateRequest(
        Rm01Frame.Create(new { op = Rm01TunnelHandshake.HelloOp, schema = Rm01TunnelHandshake.ExpectedSchema, mode = "plaintext", token }),
        token, out _, out var modeErr) && modeErr == "invalid_mode", "Bad handshake mode should fail.");
    Check(!Rm01TunnelHandshake.ValidateRequest(
        Rm01Frame.Create(new {
            op = Rm01TunnelHandshake.HelloOp,
            schema = Rm01TunnelHandshake.ExpectedSchema,
            mode = Rm01TunnelHandshake.TransportMode,
            token,
            capabilities = new { bad = true },
        }),
        token, out _, out var capErr) && capErr == "invalid_capabilities", "Bad handshake capabilities should fail.");

    // Persistent connection: valid frame succeeds, second frame with wrong token fails without calling handler.
    using (var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true }) {
        await client.ConnectAsync(IPAddress.Loopback, endpoint.BoundPort);
        await using var stream = client.GetStream();

        byte[] payload = [10, 20, 30, 40];
        await Rm01TunnelEndpoint.WriteFrameAsync(stream, Rm01Frame.Create(new { op = "echo", token }, payload));
        var echoReply = await Rm01TunnelEndpoint.ReadFrameAsync(stream);
        Check(echoReply is not null && echoReply.Header.GetProperty("ok").GetBoolean(), "Authenticated echo failed.");
        Check(echoReply!.Payload.SequenceEqual(new byte[] { 40, 30, 20, 10 }), "Echo payload mismatch.");
        Check(Volatile.Read(ref handlerCalls) == 1, "Expected handler to run once.");

        await Rm01TunnelEndpoint.WriteFrameAsync(stream, Rm01Frame.Create(new { op = "echo", token = wrongToken }, [9]));
        var rejected = await Rm01TunnelEndpoint.ReadFrameAsync(stream);
        Check(rejected is not null && rejected.Header.GetProperty("error").GetString() == "unauthorized",
            "Second frame with wrong token must be rejected.");
        Check(Volatile.Read(ref handlerCalls) == 1, "Handler must not run on unauthenticated follow-up frame.");
    }

    // Non-loopback client connect refused.
    await ThrowsAsync<ArgumentException>(() => Rm01TunnelEndpoint.SendLoopbackRequestAsync("0.0.0.0", endpoint.BoundPort, capsReq), "127.0.0.1");
    await ThrowsAsync<ArgumentOutOfRangeException>(() => Rm01TunnelEndpoint.SendLoopbackRequestAsync("127.0.0.1", 0, capsReq));
});

AddSync("ReadIpcEndpoint tolerates concurrent ReadWrite file handles", () => {
    WithTempDir(dir => {
        var token = NewHexToken();
        var infoJson = JsonSerializer.Serialize(new {
            schema = Rm01IpcInfo.ExpectedSchema,
            host = "127.0.0.1",
            port = 45120,
            pid = 42,
            token_file = Rm01IpcInfo.TokenFileName,
            php_version = "8.6.1",
            started_unix = 1700000000L,
        });
        WriteIpcFiles(dir, infoJson, token + "\n");
        var infoPath = Path.Combine(dir, Rm01IpcInfo.InfoFileName);
        using var hold = new FileStream(infoPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        var (info, readToken) = Rm01TunnelEndpoint.ReadIpcEndpoint(dir);
        Check(info.Port == 45120 && readToken == token, "Expected ReadIpcEndpoint to succeed while another writer holds ReadWrite share.");
    });
});

var failed = 0;
foreach (var (name, run) in tests) {
    try {
        await run();
        Console.WriteLine($"PASS {name}");
    } catch (Exception ex) {
        failed++;
        Console.WriteLine($"FAIL {name}: {ex}");
    }
}
Console.WriteLine($"{tests.Count - failed}/{tests.Count} host mesh tests passed.");
return failed == 0 ? 0 : 1;
