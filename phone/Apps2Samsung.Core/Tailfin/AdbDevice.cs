using System.Buffers.Binary;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Tailfin;

/// <summary>
/// Installs apps on a Fire TV over ADB, the debugging connection of Android, without the adb
/// program: https://android.googlesource.com/platform/packages/modules/adb/+/main/protocol.txt
/// The TV asks its user once whether this phone may connect.
/// </summary>
public sealed class AdbDevice : IDisposable
{
    public const int Port = 5555;

    private const uint Cnxn = 0x4e584e43, Auth = 0x48545541, Open = 0x4e45504f, Okay = 0x59414b4f, Clse = 0x45534c43, Wrte = 0x45545257;
    private const uint AuthToken = 1, AuthSignature = 2, AuthPublicKey = 3;
    // The version without payload checksums is newer than some Fire TVs, so this sends them.
    private const uint Version = 0x01000000;
    private const uint MaxPayload = 256 * 1024;

    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private uint _maxPayload = 4096;
    private uint _lastId;

    /// <summary>What the TV says about itself: "device::ro.product.name=…;…".</summary>
    public string Banner { get; private set; } = "";

    private AdbDevice(TcpClient tcp)
    {
        _tcp = tcp;
        _stream = tcp.GetStream();
    }

    /// <param name="key">This phone's key (RSA, 2048 bit), the same one every time.</param>
    /// <param name="askingOnTv">Called when the TV shows its question.</param>
    public static async Task<AdbDevice> ConnectAsync(string ip, RSA key, Action? askingOnTv, CancellationToken ct = default, int port = Port)
    {
        var tcp = new TcpClient { NoDelay = true };
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(5));
            await tcp.ConnectAsync(ip, port, limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            tcp.Dispose();
            throw new TvException(TvProblem.AdbOff, ex.Message, ex);
        }
        var device = new AdbDevice(tcp);
        try
        {
            await device.Handshake(key, askingOnTv, ct).ConfigureAwait(false);
            return device;
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }

    private async Task Handshake(RSA key, Action? askingOnTv, CancellationToken ct)
    {
        await Send(Cnxn, Version, MaxPayload, "host::\0"u8.ToArray(), ct).ConfigureAwait(false);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var signed = false;
        try
        {
            while (true)
            {
                var (command, arg0, arg1, data) = await Receive(limit.Token).ConfigureAwait(false);
                if (command == Cnxn)
                {
                    _maxPayload = Math.Min(arg1, MaxPayload);
                    Banner = Encoding.UTF8.GetString(data).TrimEnd('\0');
                    return;
                }
                if (command != Auth || arg0 != AuthToken)
                    continue;
                if (!signed)
                {
                    // Accepted if the user allowed this key for good earlier.
                    signed = true;
                    await Send(Auth, AuthSignature, 0,
                        key.SignHash(data, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1), ct).ConfigureAwait(false);
                    continue;
                }
                askingOnTv?.Invoke();
                limit.CancelAfter(TimeSpan.FromMinutes(2));
                await Send(Auth, AuthPublicKey, 0, Encoding.ASCII.GetBytes(PublicKey(key) + " Tailfin\0"), ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new TvException(signed ? TvProblem.NotAllowed : TvProblem.AdbOff, ex.Message, ex);
        }
    }

    /// <summary>Installs or updates an app from its .apk.</summary>
    public async Task InstallAsync(Stream apk, long length, Action<double>? progress, CancellationToken ct = default)
    {
        var answer = await Run($"exec:cmd package install -r -S {length}", apk, length, progress, ct).ConfigureAwait(false);
        if (!answer.Contains("Success", StringComparison.Ordinal))
            throw new TvException(TvProblem.InstallFailed, answer.Trim());
    }

    /// <summary>Runs a command and returns what it wrote.</summary>
    public Task<string> ShellAsync(string command, CancellationToken ct = default) =>
        Run("exec:" + command, Stream.Null, 0, null, ct);

    private async Task<string> Run(string service, Stream input, long length, Action<double>? progress, CancellationToken ct)
    {
        var id = ++_lastId;
        await Send(Open, id, 0, Encoding.UTF8.GetBytes(service + "\0"), ct).ConfigureAwait(false);
        var output = new MemoryStream();
        var buffer = new byte[Math.Min(_maxPayload, 64 * 1024)];
        long sent = 0;
        while (true)
        {
            var (command, remote, local, data) = await Receive(ct).ConfigureAwait(false);
            if (local != id)
                continue; // of an earlier command
            switch (command)
            {
                case Okay: // to opening, or to the last piece: send the next one
                    var n = await input.ReadAsync(buffer, ct).ConfigureAwait(false);
                    if (n == 0)
                        break;
                    await Send(Wrte, id, remote, buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    sent += n;
                    progress?.Invoke((double)sent / length);
                    break;
                case Wrte:
                    output.Write(data);
                    await Send(Okay, id, remote, default, ct).ConfigureAwait(false);
                    break;
                case Clse:
                    if (remote != 0)
                        await Send(Clse, id, remote, default, ct).ConfigureAwait(false);
                    return Encoding.UTF8.GetString(output.ToArray());
            }
        }
    }

    private async Task Send(uint command, uint arg0, uint arg1, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        var message = new byte[24 + data.Length];
        uint sum = 0;
        foreach (var b in data.Span) sum += b;
        uint[] header = [command, arg0, arg1, (uint)data.Length, sum, command ^ 0xFFFFFFFF];
        for (var i = 0; i < header.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(i * 4), header[i]);
        data.CopyTo(message.AsMemory(24));
        await _stream.WriteAsync(message, ct).ConfigureAwait(false);
    }

    private async Task<(uint Command, uint Arg0, uint Arg1, byte[] Data)> Receive(CancellationToken ct)
    {
        var header = new byte[24];
        await _stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        uint Field(int i) => BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(i * 4));
        if (Field(5) != (Field(0) ^ 0xFFFFFFFF) || Field(3) > 16 * 1024 * 1024)
            throw new IOException("this is not an ADB connection");
        var data = new byte[Field(3)];
        await _stream.ReadExactlyAsync(data, ct).ConfigureAwait(false);
        return (Field(0), Field(1), Field(2), data);
    }

    /// <summary>The key in the format of adb's adbkey.pub.</summary>
    // struct { u32 words; u32 n0inv = -1/n mod 2^32; u32 n[64]; u32 rr[64] = 2^4096 mod n; u32 e; }, all little-endian
    internal static string PublicKey(RSA key)
    {
        var parameters = key.ExportParameters(false);
        var n = new BigInteger(parameters.Modulus!, isUnsigned: true, isBigEndian: true);
        var size = parameters.Modulus!.Length;
        var word = BigInteger.One << 32;
        // Newton's method for 1/n mod 2^32: every round doubles the correct bits, of which 3 are at the start.
        var inverse = n % word;
        for (var i = 0; i < 4; i++)
            inverse = inverse * (2 * word + 2 - n % word * inverse % word) % word;
        var blob = new byte[4 + 4 + size + size + 4];
        BinaryPrimitives.WriteUInt32LittleEndian(blob, (uint)size / 4);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(4), (uint)(word - inverse));
        n.TryWriteBytes(blob.AsSpan(8, size), out _, isUnsigned: true);
        ((BigInteger.One << (size * 16)) % n).TryWriteBytes(blob.AsSpan(8 + size, size), out _, isUnsigned: true);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(8 + 2 * size), 65537);
        return Convert.ToBase64String(blob);
    }

    public void Dispose() => _tcp.Dispose();
}
