using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DmGodot.Host.Mesh;

public sealed record Rm01Frame(JsonElement Header, byte[] Payload) {
    public static Rm01Frame Create(object header, byte[]? payload = null) {
        ArgumentNullException.ThrowIfNull(header);
        var element = header is JsonElement existing
            ? existing.Clone()
            : JsonSerializer.SerializeToElement(header);
        if (element.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("RM01 frame header must be a JSON object.");
        return new Rm01Frame(element, payload is null ? [] : (byte[])payload.Clone());
    }
}

public sealed record Rm01IpcInfo(
    string Schema,
    string Host,
    int Port,
    int Pid,
    string TokenFile,
    string PhpVersion,
    long StartedUnix
) {
    public const string ExpectedSchema = "rigmesh.ipc.v1";
    public const string InfoFileName = "ipc.json";
    public const string TokenFileName = "ipc-token";
}

public sealed record Rm01TunnelHandshakeDescriptor(
    string Schema,
    string Mode,
    string Host,
    int Port,
    int ProtocolVersion,
    bool RequiresAuthenticatedTunnel,
    bool LoopbackOnly,
    MeshCapabilityDescriptor Capabilities
);

public static class Rm01TunnelHandshake {
    public const string ExpectedSchema = "dm-godot.mesh.tunnel-handshake.v1";
    public const string TransportMode = "rigmesh-r6-aead-loopback";
    public const string HelloOp = "tunnel-hello";
    public const string CapabilitiesOp = "capabilities";

    public static Rm01Frame CreateRequest(
        string token,
        MeshCapabilityDescriptor? capabilities = null,
        string op = HelloOp
    ) {
        if (!Rm01TunnelEndpoint.IsValidHexToken(token))
            throw new ArgumentException("Tunnel auth token must be exactly 64 hexadecimal characters.");
        if (string.IsNullOrWhiteSpace(op))
            throw new ArgumentException("Tunnel operation name must not be empty.");

        var caps = capabilities ?? MeshCapabilityDescriptor.CreateDefaultHost();
        caps.Validate();

        var header = new Dictionary<string, object?> {
            ["op"] = op,
            ["schema"] = ExpectedSchema,
            ["mode"] = TransportMode,
            ["token"] = token,
            ["capabilities"] = caps.ToJsonElement(),
        };
        return Rm01Frame.Create(header);
    }

    public static bool ValidateRequest(
        Rm01Frame frame,
        string expectedToken,
        out MeshCapabilityDescriptor? clientCapabilities,
        out string? error
    ) {
        clientCapabilities = null;
        error = null;

        if (frame.Header.ValueKind != JsonValueKind.Object) {
            error = "invalid_header";
            return false;
        }
        if (!frame.Header.TryGetProperty("token", out var tokenProp) || tokenProp.ValueKind != JsonValueKind.String
            || !Rm01TunnelEndpoint.VerifyToken(expectedToken, tokenProp.GetString())) {
            error = "unauthorized";
            return false;
        }
        if (!frame.Header.TryGetProperty("op", out var opProp) || opProp.ValueKind != JsonValueKind.String
            || !string.Equals(opProp.GetString(), HelloOp, StringComparison.Ordinal)) {
            error = "unsupported_op";
            return false;
        }
        if (!frame.Header.TryGetProperty("schema", out var schemaProp) || schemaProp.ValueKind != JsonValueKind.String
            || !string.Equals(schemaProp.GetString(), ExpectedSchema, StringComparison.Ordinal)) {
            error = "invalid_schema";
            return false;
        }
        if (!frame.Header.TryGetProperty("mode", out var modeProp) || modeProp.ValueKind != JsonValueKind.String
            || !string.Equals(modeProp.GetString(), TransportMode, StringComparison.Ordinal)) {
            error = "invalid_mode";
            return false;
        }
        if (frame.Header.TryGetProperty("capabilities", out var capsProp)) {
            try {
                clientCapabilities = MeshCapabilityDescriptor.FromJson(capsProp.GetRawText());
            } catch (Exception ex) when (ex is ArgumentException or JsonException) {
                error = "invalid_capabilities";
                return false;
            }
        }
        return true;
    }

    public static Rm01Frame CreateResponse(
        bool ok,
        MeshCapabilityDescriptor capabilities,
        string? error = null
    ) {
        capabilities.Validate();
        var header = new Dictionary<string, object?> {
            ["ok"] = ok,
            ["schema"] = ExpectedSchema,
            ["mode"] = TransportMode,
            ["capabilities"] = capabilities.ToJsonElement(),
        };
        if (error is not null) header["error"] = error;
        return Rm01Frame.Create(header);
    }
}

/// <summary>
/// Opt-in, strict 127.0.0.1 loopback-only RM01 tunnel adapter for sitting DmGodot.Host behind
/// Rigmesh R6 AEAD loopback tunnels without modifying or exposing diagnostic Protocol v1.
/// </summary>
public sealed class Rm01TunnelEndpoint : IAsyncDisposable {
    public static ReadOnlySpan<byte> Magic => "RM01"u8;
    public const int PrefixBytes = 12;
    public const int DefaultMaxHeaderBytes = 262_144;
    public const int DefaultMaxPayloadBytes = 16_777_216;
    public const string LoopbackHost = "127.0.0.1";
    public const int AuthTokenHexLength = 64;
    public const int MaxIpcJsonBytes = 16_384;
    public const int MaxTokenFileBytes = 128;
    private const int MaxConcurrentConnections = 16;
    private const int AuthReadTimeoutMilliseconds = 5_000;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly JsonDocumentOptions StrictJsonOptions = new() { MaxDepth = 16 };

    private readonly string _expectedToken;
    private readonly MeshCapabilityDescriptor _capabilities;
    private readonly Func<Rm01Frame, CancellationToken, Task<Rm01Frame>>? _handler;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _connectionSlots = new(MaxConcurrentConnections, MaxConcurrentConnections);
    private readonly object _activeGate = new();
    private readonly HashSet<Task> _activeTasks = [];
    private readonly Task _acceptTask;
    private bool _disposed;

    public int MaxHeaderBytes { get; }
    public int MaxPayloadBytes { get; }
    public int BoundPort { get; }

    private Rm01TunnelEndpoint(
        TcpListener listener,
        string expectedToken,
        MeshCapabilityDescriptor capabilities,
        Func<Rm01Frame, CancellationToken, Task<Rm01Frame>>? handler,
        int maxHeaderBytes,
        int maxPayloadBytes
    ) {
        _listener = listener;
        _expectedToken = expectedToken;
        _capabilities = capabilities;
        _handler = handler;
        MaxHeaderBytes = maxHeaderBytes;
        MaxPayloadBytes = maxPayloadBytes;
        BoundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        _acceptTask = Task.Run(() => AcceptLoopAsync(_stop.Token));
    }

    public static void ValidateFrameLimits(int maxHeaderBytes, int maxPayloadBytes) {
        if (maxHeaderBytes <= 0 || maxHeaderBytes > DefaultMaxHeaderBytes)
            throw new ArgumentOutOfRangeException(nameof(maxHeaderBytes), $"Max header bytes must be between 1 and {DefaultMaxHeaderBytes}.");
        if (maxPayloadBytes < 0 || maxPayloadBytes > DefaultMaxPayloadBytes)
            throw new ArgumentOutOfRangeException(nameof(maxPayloadBytes), $"Max payload bytes must be between 0 and {DefaultMaxPayloadBytes}.");
    }

    public static IPAddress ValidateLoopbackHost(string host) {
        if (!string.Equals(host, LoopbackHost, StringComparison.Ordinal))
            throw new ArgumentException($"RM01 tunnel host must be strictly '{LoopbackHost}'.");
        return IPAddress.Loopback;
    }

    public static void ValidateLoopbackAddress(IPAddress address) {
        ArgumentNullException.ThrowIfNull(address);
        if (!address.Equals(IPAddress.Loopback))
            throw new ArgumentException($"RM01 tunnel bind address must be strictly '{LoopbackHost}'.");
    }

    public static IPEndPoint ParseLoopbackEndpoint(string listenAddress, bool allowEphemeralPort = true) {
        ArgumentException.ThrowIfNullOrEmpty(listenAddress);
        var raw = listenAddress.StartsWith("tcp://", StringComparison.Ordinal)
            ? listenAddress[6..]
            : listenAddress;
        var colon = raw.LastIndexOf(':');
        if (colon <= 0 || colon == raw.Length - 1)
            throw new ArgumentException($"RM01 tunnel endpoint must be '{LoopbackHost}:PORT'.");
        var host = raw[..colon];
        var portText = raw[(colon + 1)..];
        var address = ValidateLoopbackHost(host);
        if (portText.Length > 5 || !portText.All(char.IsAsciiDigit)
            || !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out var port))
            throw new ArgumentException("RM01 tunnel port must be a decimal integer between 0 and 65535.");
        var minPort = allowEphemeralPort ? 0 : 1;
        if (port < minPort || port > 65535)
            throw new ArgumentException($"RM01 tunnel port must be between {minPort} and 65535.");
        return new IPEndPoint(address, port);
    }

    public static bool IsValidHexToken(string? token) {
        if (token is null || token.Length != AuthTokenHexLength) return false;
        foreach (var ch in token) {
            if (!char.IsAsciiHexDigit(ch)) return false;
        }
        return true;
    }

    public static bool VerifyToken(string expectedToken, string? presentedToken) {
        if (!IsValidHexToken(expectedToken) || presentedToken is null) return false;
        var expectedBytes = Encoding.UTF8.GetBytes(expectedToken);
        var presentedBytes = Encoding.UTF8.GetBytes(presentedToken);
        return CryptographicOperations.FixedTimeEquals(expectedBytes, presentedBytes);
    }

    public static Rm01TunnelEndpoint StartLoopbackListener(
        string expectedToken,
        int port = 0,
        string host = LoopbackHost,
        Func<Rm01Frame, CancellationToken, Task<Rm01Frame>>? handler = null,
        MeshCapabilityDescriptor? capabilities = null,
        int maxHeaderBytes = DefaultMaxHeaderBytes,
        int maxPayloadBytes = DefaultMaxPayloadBytes
    ) {
        var address = ValidateLoopbackHost(host);
        ValidateFrameLimits(maxHeaderBytes, maxPayloadBytes);
        if (port is < 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), "RM01 tunnel port must be between 0 and 65535.");
        if (!IsValidHexToken(expectedToken))
            throw new ArgumentException("RM01 tunnel auth token must be exactly 64 hexadecimal characters.");

        var caps = capabilities ?? MeshCapabilityDescriptor.CreateDefaultHost();
        caps.Validate();

        var listener = new TcpListener(address, port);
        listener.Start(MaxConcurrentConnections);
        return new Rm01TunnelEndpoint(listener, expectedToken, caps, handler, maxHeaderBytes, maxPayloadBytes);
    }

    public Rm01TunnelHandshakeDescriptor GetHandshakeDescriptor() => new(
        Schema: Rm01TunnelHandshake.ExpectedSchema,
        Mode: Rm01TunnelHandshake.TransportMode,
        Host: LoopbackHost,
        Port: BoundPort,
        ProtocolVersion: _capabilities.ProtocolVersion,
        RequiresAuthenticatedTunnel: true,
        LoopbackOnly: true,
        Capabilities: _capabilities
    );

    public static byte[] EncodeFrame(
        Rm01Frame frame,
        int maxHeaderBytes = DefaultMaxHeaderBytes,
        int maxPayloadBytes = DefaultMaxPayloadBytes
    ) {
        ArgumentNullException.ThrowIfNull(frame);
        return EncodeFrame(frame.Header, frame.Payload, maxHeaderBytes, maxPayloadBytes);
    }

    public static byte[] EncodeFrame(
        JsonElement header,
        ReadOnlySpan<byte> payload,
        int maxHeaderBytes = DefaultMaxHeaderBytes,
        int maxPayloadBytes = DefaultMaxPayloadBytes
    ) {
        ValidateFrameLimits(maxHeaderBytes, maxPayloadBytes);
        if (header.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("RM01 frame header must be a JSON object.");

        var headerBytes = JsonSerializer.SerializeToUtf8Bytes(header);
        if (headerBytes.Length == 0 || headerBytes.Length > maxHeaderBytes)
            throw new InvalidDataException($"RM01 header length out of bounds ({headerBytes.Length} > {maxHeaderBytes}).");
        if (payload.Length > maxPayloadBytes)
            throw new InvalidDataException($"RM01 payload length out of bounds ({payload.Length} > {maxPayloadBytes}).");

        var wire = new byte[PrefixBytes + headerBytes.Length + payload.Length];
        Magic.CopyTo(wire.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32BigEndian(wire.AsSpan(4, 4), (uint)headerBytes.Length);
        BinaryPrimitives.WriteUInt32BigEndian(wire.AsSpan(8, 4), (uint)payload.Length);
        headerBytes.CopyTo(wire.AsSpan(PrefixBytes, headerBytes.Length));
        payload.CopyTo(wire.AsSpan(PrefixBytes + headerBytes.Length, payload.Length));
        return wire;
    }

    public static Rm01Frame DecodeSingleFrame(
        ReadOnlySpan<byte> wire,
        int maxHeaderBytes = DefaultMaxHeaderBytes,
        int maxPayloadBytes = DefaultMaxPayloadBytes
    ) {
        ValidateFrameLimits(maxHeaderBytes, maxPayloadBytes);
        if (wire.Length < PrefixBytes)
            throw new InvalidDataException("RM01 frame is shorter than the 12-byte prefix.");
        var (headerLen, payloadLen) = ParsePrefix(wire[..PrefixBytes], maxHeaderBytes, maxPayloadBytes);
        var expectedLength = PrefixBytes + (long)headerLen + payloadLen;
        if (wire.Length != expectedLength)
            throw new InvalidDataException("RM01 frame length does not match header and payload bounds.");

        var header = ParseHeader(wire.Slice(PrefixBytes, headerLen));
        var payload = wire.Slice(PrefixBytes + headerLen, payloadLen).ToArray();
        return new Rm01Frame(header, payload);
    }

    public static async Task WriteFrameAsync(
        Stream stream,
        Rm01Frame frame,
        int maxHeaderBytes = DefaultMaxHeaderBytes,
        int maxPayloadBytes = DefaultMaxPayloadBytes,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(stream);
        var wire = EncodeFrame(frame, maxHeaderBytes, maxPayloadBytes);
        await stream.WriteAsync(wire, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    public static async Task<Rm01Frame?> ReadFrameAsync(
        Stream stream,
        int maxHeaderBytes = DefaultMaxHeaderBytes,
        int maxPayloadBytes = DefaultMaxPayloadBytes,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(stream);
        ValidateFrameLimits(maxHeaderBytes, maxPayloadBytes);

        var prefix = new byte[PrefixBytes];
        var prefixRead = await ReadPrefixOrEofAsync(stream, prefix, cancellationToken);
        if (!prefixRead) return null;

        var (headerLen, payloadLen) = ParsePrefix(prefix, maxHeaderBytes, maxPayloadBytes);
        var headerBytes = new byte[headerLen];
        await ReadExactAsync(stream, headerBytes, cancellationToken);
        var payload = payloadLen == 0 ? [] : new byte[payloadLen];
        if (payloadLen > 0) await ReadExactAsync(stream, payload, cancellationToken);

        return new Rm01Frame(ParseHeader(headerBytes), payload);
    }

    public static async Task<Rm01Frame> SendLoopbackRequestAsync(
        string host,
        int port,
        Rm01Frame request,
        TimeSpan? timeout = null,
        int maxHeaderBytes = DefaultMaxHeaderBytes,
        int maxPayloadBytes = DefaultMaxPayloadBytes,
        CancellationToken cancellationToken = default
    ) {
        var address = ValidateLoopbackHost(host);
        ValidateFrameLimits(maxHeaderBytes, maxPayloadBytes);
        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), "RM01 tunnel port must be between 1 and 65535.");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (timeout.HasValue) linked.CancelAfter(timeout.Value);

        using var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        await client.ConnectAsync(address, port, linked.Token);
        await using var stream = client.GetStream();
        await WriteFrameAsync(stream, request, maxHeaderBytes, maxPayloadBytes, linked.Token);
        return await ReadFrameAsync(stream, maxHeaderBytes, maxPayloadBytes, linked.Token)
            ?? throw new EndOfStreamException("RM01 loopback endpoint closed before replying.");
    }

    public static Rm01IpcInfo ReadIpcInfo(string stateDir) {
        var resolvedDir = ValidateStateDirectory(stateDir);
        var infoPath = Path.Combine(resolvedDir, Rm01IpcInfo.InfoFileName);
        var raw = ReadRegularBoundedFile(infoPath, resolvedDir, Rm01IpcInfo.InfoFileName, MaxIpcJsonBytes);

        string json;
        try {
            json = StrictUtf8.GetString(raw);
        } catch (DecoderFallbackException ex) {
            throw new InvalidDataException("ipc.json must contain valid UTF-8.", ex);
        }

        JsonDocument doc;
        try {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
        } catch (JsonException ex) {
            throw new InvalidDataException("ipc.json is not valid JSON.", ex);
        }

        using (doc) {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("ipc.json must decode to a JSON object.");
            if (root.TryGetProperty("token", out _))
                throw new InvalidDataException("ipc.json must not embed an auth token.");

            if (!root.TryGetProperty("schema", out var schemaProp) || schemaProp.ValueKind != JsonValueKind.String
                || !string.Equals(schemaProp.GetString(), Rm01IpcInfo.ExpectedSchema, StringComparison.Ordinal))
                throw new InvalidDataException($"ipc.json schema must be '{Rm01IpcInfo.ExpectedSchema}'.");

            if (!root.TryGetProperty("host", out var hostProp) || hostProp.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("ipc.json host must be a string.");
            var host = hostProp.GetString()!;
            ValidateLoopbackHost(host);

            if (!root.TryGetProperty("port", out var portProp) || portProp.ValueKind != JsonValueKind.Number
                || !portProp.TryGetInt32(out var port) || port < 1 || port > 65535)
                throw new InvalidDataException("ipc.json port must be an integer between 1 and 65535.");

            if (!root.TryGetProperty("pid", out var pidProp) || pidProp.ValueKind != JsonValueKind.Number
                || !pidProp.TryGetInt32(out var pid) || pid < 1)
                throw new InvalidDataException("ipc.json pid must be a positive integer.");

            if (!root.TryGetProperty("token_file", out var tokenFileProp) || tokenFileProp.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("ipc.json token_file must be a string.");
            var tokenFile = tokenFileProp.GetString()!;
            ValidateSafeFileName(tokenFile, "token_file");

            var phpVersion = "";
            if (root.TryGetProperty("php_version", out var phpVersionProp) && phpVersionProp.ValueKind != JsonValueKind.Null) {
                if (phpVersionProp.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("ipc.json php_version must be a string.");
                phpVersion = phpVersionProp.GetString()!;
            }

            long startedUnix = 0;
            if (root.TryGetProperty("started_unix", out var startedProp) && startedProp.ValueKind != JsonValueKind.Null) {
                if (startedProp.ValueKind != JsonValueKind.Number || !startedProp.TryGetInt64(out startedUnix) || startedUnix < 0)
                    throw new InvalidDataException("ipc.json started_unix must be a non-negative integer.");
            }

            return new Rm01IpcInfo(Rm01IpcInfo.ExpectedSchema, host, port, pid, tokenFile, phpVersion, startedUnix);
        }
    }

    public static string ReadIpcToken(string stateDir, string tokenFileName = Rm01IpcInfo.TokenFileName) {
        var resolvedDir = ValidateStateDirectory(stateDir);
        ValidateSafeFileName(tokenFileName, "token_file");
        var tokenPath = Path.Combine(resolvedDir, tokenFileName);
        var raw = ReadRegularBoundedFile(tokenPath, resolvedDir, tokenFileName, MaxTokenFileBytes);

        string text;
        try {
            text = StrictUtf8.GetString(raw);
        } catch (DecoderFallbackException ex) {
            throw new InvalidDataException("IPC token file must contain valid UTF-8.", ex);
        }

        // Allow at most a trailing LF or CRLF; reject leading spaces, internal whitespace, or extra text.
        if (text.EndsWith("\r\n", StringComparison.Ordinal)) text = text[..^2];
        else if (text.EndsWith('\n')) text = text[..^1];

        if (!IsValidHexToken(text))
            throw new InvalidDataException("IPC token must be exactly 64 hexadecimal characters.");
        return text;
    }

    public static (Rm01IpcInfo Info, string Token) ReadIpcEndpoint(string stateDir) {
        var info = ReadIpcInfo(stateDir);
        var token = ReadIpcToken(stateDir, info.TokenFile);
        return (info, token);
    }

    public async ValueTask DisposeAsync() {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        _listener.Stop();

        try {
            await _acceptTask;
        } catch (OperationCanceledException) {
        } catch (SocketException) {
        } catch (ObjectDisposedException) {
        }

        Task[] pending;
        lock (_activeGate) {
            pending = _activeTasks.ToArray();
        }
        if (pending.Length > 0) {
            try {
                await Task.WhenAll(pending);
            } catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException) {
            }
        }

        _connectionSlots.Dispose();
        _stop.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken token) {
        while (!token.IsCancellationRequested) {
            TcpClient client;
            try {
                client = await _listener.AcceptTcpClientAsync(token);
            } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                break;
            } catch (SocketException) when (token.IsCancellationRequested) {
                break;
            } catch (ObjectDisposedException) when (token.IsCancellationRequested) {
                break;
            }

            if (!_connectionSlots.Wait(0)) {
                client.Dispose();
                continue;
            }

            var task = Task.Run(() => HandleConnectionAsync(client, token));
            lock (_activeGate) {
                _activeTasks.Add(task);
                // Register removal after Add under the same lock so an early-completing task can never leak.
                _ = task.ContinueWith(completed => {
                    lock (_activeGate) {
                        _activeTasks.Remove(completed);
                    }
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, CancellationToken serverToken) {
        try {
            using (client) {
                client.NoDelay = true;
                await using var stream = client.GetStream();
                using var authTimeout = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
                authTimeout.CancelAfter(AuthReadTimeoutMilliseconds);

                var first = true;
                while (!serverToken.IsCancellationRequested) {
                    var readToken = first ? authTimeout.Token : serverToken;
                    var frame = await ReadFrameAsync(stream, MaxHeaderBytes, MaxPayloadBytes, readToken);
                    if (frame is null) break;
                    first = false;

                    if (!frame.Header.TryGetProperty("token", out var tokenProp)
                        || tokenProp.ValueKind != JsonValueKind.String
                        || !VerifyToken(_expectedToken, tokenProp.GetString())) {
                        var unauthorized = Rm01Frame.Create(new { ok = false, error = "unauthorized" });
                        await WriteFrameAsync(stream, unauthorized, MaxHeaderBytes, MaxPayloadBytes, serverToken);
                        break;
                    }

                    var op = frame.Header.TryGetProperty("op", out var opProp) && opProp.ValueKind == JsonValueKind.String
                        ? opProp.GetString()
                        : null;

                    Rm01Frame reply;
                    if (string.Equals(op, Rm01TunnelHandshake.CapabilitiesOp, StringComparison.Ordinal)) {
                        reply = Rm01Frame.Create(new {
                            ok = true,
                            capabilities = _capabilities.ToJsonElement(),
                        });
                    } else if (string.Equals(op, Rm01TunnelHandshake.HelloOp, StringComparison.Ordinal)) {
                        var valid = Rm01TunnelHandshake.ValidateRequest(frame, _expectedToken, out _, out var error);
                        reply = Rm01TunnelHandshake.CreateResponse(valid, _capabilities, error);
                    } else if (_handler is not null) {
                        reply = await _handler(frame, serverToken);
                    } else {
                        reply = Rm01Frame.Create(new { ok = false, error = "unsupported_op" });
                    }

                    await WriteFrameAsync(stream, reply, MaxHeaderBytes, MaxPayloadBytes, serverToken);
                }
            }
        } catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or OperationCanceledException or SocketException or ObjectDisposedException) {
        } finally {
            _connectionSlots.Release();
        }
    }

    private static (int HeaderLength, int PayloadLength) ParsePrefix(ReadOnlySpan<byte> prefix, int maxHeaderBytes, int maxPayloadBytes) {
        if (!prefix[..4].SequenceEqual(Magic))
            throw new InvalidDataException("Invalid RM01 frame magic.");
        var headerLen = BinaryPrimitives.ReadUInt32BigEndian(prefix.Slice(4, 4));
        var payloadLen = BinaryPrimitives.ReadUInt32BigEndian(prefix.Slice(8, 4));
        if (headerLen == 0 || headerLen > (uint)maxHeaderBytes)
            throw new InvalidDataException($"RM01 frame header length out of bounds: {headerLen}.");
        if (payloadLen > (uint)maxPayloadBytes)
            throw new InvalidDataException($"RM01 frame payload length out of bounds: {payloadLen}.");
        return ((int)headerLen, (int)payloadLen);
    }

    private static JsonElement ParseHeader(ReadOnlySpan<byte> headerBytes) {
        string json;
        try {
            json = StrictUtf8.GetString(headerBytes);
        } catch (DecoderFallbackException ex) {
            throw new InvalidDataException("RM01 frame header must be valid UTF-8.", ex);
        }
        try {
            using var doc = JsonDocument.Parse(json, StrictJsonOptions);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("RM01 frame header must decode to a JSON object.");
            return doc.RootElement.Clone();
        } catch (JsonException ex) {
            throw new InvalidDataException("RM01 frame header is not valid JSON.", ex);
        }
    }

    private static async Task<bool> ReadPrefixOrEofAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken) {
        var offset = 0;
        while (offset < buffer.Length) {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken);
            if (read == 0) {
                if (offset == 0) return false;
                throw new EndOfStreamException("RM01 frame prefix truncated before completion.");
            }
            offset += read;
        }
        return true;
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken) {
        var offset = 0;
        while (offset < buffer.Length) {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken);
            if (read == 0)
                throw new EndOfStreamException("RM01 frame ended before declared length.");
            offset += read;
        }
    }

    private static string ValidateStateDirectory(string stateDir) {
        if (string.IsNullOrWhiteSpace(stateDir))
            throw new ArgumentException("IPC state directory must not be empty.");
        var fullDir = Path.GetFullPath(stateDir);
        var info = new DirectoryInfo(fullDir);
        if (!info.Exists)
            throw new DirectoryNotFoundException("IPC state directory does not exist.");
        if (info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("IPC state directory must not be a symlink or reparse point.");
        return fullDir;
    }

    private static void ValidateSafeFileName(string fileName, string fieldName) {
        if (string.IsNullOrEmpty(fileName)
            || fileName is "." or ".."
            || fileName.Contains('/')
            || fileName.Contains('\\')
            || fileName.Contains('\0')
            || !string.Equals(fileName, Path.GetFileName(fileName), StringComparison.Ordinal))
            throw new InvalidDataException($"IPC {fieldName} must be a single basename.");
    }

    private static byte[] ReadRegularBoundedFile(string path, string stateDir, string label, int maxBytes) {
        var fullPath = Path.GetFullPath(path);
        var dirPrefix = stateDir.EndsWith(Path.DirectorySeparatorChar)
            ? stateDir
            : stateDir + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!fullPath.StartsWith(dirPrefix, comparison))
            throw new InvalidDataException($"IPC file '{label}' escapes the state directory.");

        var info = new FileInfo(fullPath);
        if (!info.Exists)
            throw new FileNotFoundException($"IPC file '{label}' does not exist.");
        if (info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"IPC file '{label}' must not be a symlink or reparse point.");
        if ((info.Attributes & (FileAttributes.Directory | FileAttributes.Device)) != 0)
            throw new InvalidDataException($"IPC file '{label}' must be a regular file.");
        if (info.Length <= 0 || info.Length > maxBytes)
            throw new InvalidDataException($"IPC file '{label}' size is out of bounds.");

        var buffer = new byte[(int)info.Length];
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var offset = 0;
        while (offset < buffer.Length) {
            var read = stream.Read(buffer, offset, buffer.Length - offset);
            if (read == 0) break;
            offset += read;
        }
        if (stream.ReadByte() != -1)
            throw new InvalidDataException($"IPC file '{label}' grew past expected bounds while reading.");
        return offset == buffer.Length ? buffer : buffer[..offset];
    }
}
