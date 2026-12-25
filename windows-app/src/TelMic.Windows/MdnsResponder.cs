using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TelMic.Core;

namespace TelMic.Windows;

/// <summary>
/// Minimalny responder DNS-SD/mDNS (natywna obsługa UDP 5353, bez dodatkowych bibliotek).
/// Ogłasza usługę _telmic._tcp z rekordami PTR/SRV/TXT/A. Odpowiada na zapytania telefonów
/// (NsdManager). Po zmianie sieci należy wywołać Restart().
/// </summary>
public sealed class MdnsResponder : IDisposable
{
    private readonly string _pcName;
    private readonly string _fingerprint;
    private readonly Func<List<IPAddress>> _addresses;
    private Socket? _socket;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    private static readonly IPAddress Multicast = IPAddress.Parse("224.0.0.251");
    private const int MdnsPort = 5353;

    public MdnsResponder(string pcName, string fingerprint, Func<List<IPAddress>> addresses)
    {
        _pcName = string.IsNullOrWhiteSpace(pcName) ? Environment.MachineName : pcName;
        _fingerprint = fingerprint;
        _addresses = addresses;
    }

    private string ServiceType => Protocol.MdnsType + ".local";            // _telmic._tcp.local
    private string InstanceName => $"TelMic-{Sanitize(Environment.MachineName)}.{ServiceType}";
    private string HostName => $"telmic-{Sanitize(Environment.MachineName)}.local";

    private static string Sanitize(string s) =>
        new string(s.Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray());

    public void Start()
    {
        Stop();
        try
        {
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _socket.ExclusiveAddressUse = false;
            _socket.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));
            _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                new MulticastOption(Multicast, IPAddress.Any));
            _cts = new CancellationTokenSource();
            _loop = Task.Run(() => ReceiveLoopAsync(_cts.Token));
            TelMicLog.Info($"mDNS: ogłaszam {ServiceType} (instancja: {InstanceName}).");
            _ = Task.Run(async () =>
            {
                for (var i = 0; i < 3; i++)
                {
                    await SendAnnouncementAsync();
                    await Task.Delay(400);
                }
            });
        }
        catch (Exception ex)
        {
            TelMicLog.Warn($"mDNS: nie udało się uruchomić respondenta ({ex.Message}). Telefon znajdzie komputer po adresie ręcznym/QR lub ostatnim znanym IP.");
        }
    }

    public void Restart() => Start();

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _socket?.Dispose(); } catch { }
        _socket = null;
        _cts = null;
    }

    public void Dispose() => Stop();

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var buffer = new byte[2048];
        while (!ct.IsCancellationRequested && _socket is not null)
        {
            try
            {
                var result = await _socket.ReceiveFromAsync(new ArraySegment<byte>(buffer), SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), ct);
                if (result.ReceivedBytes < 12) continue;
                var response = BuildResponse(buffer.AsSpan(0, result.ReceivedBytes));
                if (response is null) continue;
                var dest = result.RemoteEndPoint;
                // Odpowiedź multicast, gdy nadawca nie poprosił o unikast (port != 5353 z wyłączonym bitem QU).
                await _socket.SendToAsync(response, SocketFlags.None, new IPEndPoint(Multicast, MdnsPort), ct);
                _ = dest;
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (ct.IsCancellationRequested) break; }
            catch (Exception ex) { TelMicLog.Warn($"mDNS: błąd odbioru ({ex.Message})"); }
        }
    }

    private async Task SendAnnouncementAsync()
    {
        try
        {
            var packet = BuildAnnouncement();
            if (_socket is null) return;
            await _socket.SendToAsync(packet, SocketFlags.None, new IPEndPoint(Multicast, MdnsPort));
        }
        catch { }
    }

    // ---------- Budowa pakietów DNS ----------

    private List<(string Name, ushort Type, byte[] Rdata)> BuildRecords()
    {
        var records = new List<(string, ushort, byte[])>();
        records.Add((ServiceType, 12, EncodeName(InstanceName))); // PTR

        var addresses = _addresses();
        var primary = addresses.FirstOrDefault(IsUsable) ?? IPAddress.Loopback;

        // SRV: priorytet, waga, port, cel
        var srv = new MemoryStream();
        WriteU16(srv, 10); WriteU16(srv, 1); WriteU16(srv, Protocol.ControlPort);
        srv.Write(EncodeName(HostName));
        records.Add((InstanceName, 33, srv.ToArray()));

        // TXT
        var txt = new MemoryStream();
        foreach (var s in new[]
        {
            $"name={_pcName}", "proto=1", $"audio={Protocol.AudioPort}",
            $"fp={_fingerprint}"
        })
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            txt.WriteByte((byte)bytes.Length);
            txt.Write(bytes);
        }
        records.Add((InstanceName, 16, txt.ToArray()));

        // A dla każdego adresu
        foreach (var ip in addresses.Where(IsUsable))
            records.Add((HostName, 1, ip.GetAddressBytes()));
        if (addresses.All(a => !IsUsable(a)))
            records.Add((HostName, 1, primary.GetAddressBytes()));

        return records;
    }

    private static bool IsUsable(IPAddress ip) => !IPAddress.IsLoopback(ip);

    private byte[]? BuildResponse(ReadOnlySpan<byte> query)
    {
        if (query.Length < 12) return null;
        var qdCount = ReadU16(query, 4);
        if (qdCount == 0 || qdCount > 8) return null;

        var pos = 12;
        var questions = new List<(string Name, ushort Type, ushort Class)>();
        for (var i = 0; i < qdCount; i++)
        {
            var name = DecodeName(query, ref pos);
            if (name is null || pos + 4 > query.Length) return null;
            var type = ReadU16(query, pos); pos += 2;
            var cls = (ushort)(ReadU16(query, pos) & 0x7FFF); pos += 2;
            questions.Add((name, type, cls));
        }

        var wantedService = questions.Any(q =>
            string.Equals(q.Name, ServiceType, StringComparison.OrdinalIgnoreCase));
        var wantedInstance = questions.Any(q =>
            string.Equals(q.Name, InstanceName, StringComparison.OrdinalIgnoreCase));
        var wantedHost = questions.Any(q =>
            string.Equals(q.Name, HostName, StringComparison.OrdinalIgnoreCase));
        if (!wantedService && !wantedInstance && !wantedHost) return null;

        var records = BuildRecords().Where(r =>
            (r.Name == InstanceName || r.Name == ServiceType || r.Name == HostName)).ToList();

        return Assemble(query[..12].ToArray(), questions, records, includeQuestions: true);
    }

    private byte[] BuildAnnouncement()
    {
        var header = new byte[12];
        // flags: response + authoritative (0x8400), qd=0
        header[2] = 0x84; header[3] = 0x00;
        return Assemble(header, new List<(string, ushort, ushort)>(), BuildRecords(), includeQuestions: false);
    }

    private static byte[] Assemble(ReadOnlySpan<byte> origHeader,
        List<(string Name, ushort Type, ushort Class)> questions,
        List<(string Name, ushort Type, byte[] Rdata)> answers,
        bool includeQuestions)
    {
        using var ms = new MemoryStream();
        var header = origHeader.ToArray();
        // ID: mDNS używa 0 w odpowiedziach grupowych; zachowamy zapytania dla unicast.
        WriteU16(ms, 0);
        WriteU16(ms, 0x8400);
        WriteU16(ms, includeQuestions ? questions.Count : 0);
        WriteU16(ms, answers.Count);
        WriteU16(ms, 0);
        WriteU16(ms, 0);

        if (includeQuestions)
        {
            foreach (var q in questions)
            {
                ms.Write(EncodeName(q.Name));
                WriteU16(ms, q.Type);
                WriteU16(ms, q.Class);
            }
        }
        foreach (var a in answers)
        {
            ms.Write(EncodeName(a.Name));
            WriteU16(ms, a.Type);
            WriteU16(ms, 0x8001); // IN | cache-flush
            WriteU32(ms, 120);
            WriteU16(ms, a.Rdata.Length);
            ms.Write(a.Rdata);
        }
        return ms.ToArray();
    }

    private static void WriteU16(Stream s, int v) { s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
    private static void WriteU32(Stream s, int v) { s.WriteByte((byte)(v >> 24)); s.WriteByte((byte)(v >> 16)); s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
    private static ushort ReadU16(ReadOnlySpan<byte> data, int pos) => (ushort)((data[pos] << 8) | data[pos + 1]);

    private static byte[] EncodeName(string name)
    {
        using var ms = new MemoryStream();
        foreach (var label in name.TrimEnd('.').Split('.'))
        {
            var bytes = Encoding.UTF8.GetBytes(label);
            ms.WriteByte((byte)bytes.Length);
            ms.Write(bytes);
        }
        ms.WriteByte(0);
        return ms.ToArray();
    }

    private static string? DecodeName(ReadOnlySpan<byte> data, ref int pos)
    {
        var labels = new List<string>();
        var jumped = false;
        var safety = 0;
        while (pos < data.Length)
        {
            var len = data[pos];
            if (len == 0) { pos++; break; }
            if ((len & 0xC0) == 0xC0)
            {
                if (pos + 1 >= data.Length) return null;
                var ptr = ((len & 0x3F) << 8) | data[pos + 1];
                if (!jumped) pos += 2;
                pos = ptr;
                jumped = true;
                if (++safety > 10) return null;
                continue;
            }
            pos++;
            if (pos + len > data.Length) return null;
            labels.Add(Encoding.UTF8.GetString(data.Slice(pos, len)));
            pos += len;
        }
        return string.Join(".", labels);
    }
}
