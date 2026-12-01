using System.Buffers;
using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace ControleVentoinhas;

// =====================================================================================
//  Cliente do servidor SDK do OpenRGB (TCP 6742), só com o que a Central do PC usa:
//  listar aparelhos, trocar de modo, mandar as cores e mudar o tamanho de uma zona.
//  Protocolo 3 (OpenRGB 0.9 e mais novos falam ele). Tudo com tempo-limite: se o
//  OpenRGB travar ou fechar, a chamada dá erro em vez de prender a linha das luzes.
// =====================================================================================

public sealed class OrgbMode
{
    public const uint FlagPerLed = 1 << 5, FlagModeColor = 1 << 6;
    public const uint ColorsPerLed = 1, ColorsModeSpecific = 2;

    public int Index;
    public string Name = "";
    public int Value;
    public uint Flags, SpeedMin, SpeedMax, BrightMin, BrightMax, ColorsMin, ColorsMax, Speed, Bright, Direction, ColorMode;
    public RgbColor[] Colors = Array.Empty<RgbColor>();

    public bool PerLed => (Flags & FlagPerLed) != 0;
    public bool OneColor => (Flags & FlagModeColor) != 0 && ColorsMax >= 1 && ColorsMin <= 1;
    public bool Is(string name) => Name.Equals(name, StringComparison.OrdinalIgnoreCase);
}

public sealed class OrgbZone
{
    public int Index;
    public string Name = "";
    public int Type;
    public int LedsMin, LedsMax, LedsCount;
    /// <summary>Conector endereçável (ARGB) que dá para dizer quantos LEDs tem.</summary>
    public bool Resizable => LedsMax > LedsMin;
}

public sealed class OrgbDevice
{
    public int Index;
    public int Type;
    public string Name = "", Vendor = "", Description = "", Version = "", Serial = "", Location = "";
    public int ActiveMode;
    public OrgbMode[] Modes = Array.Empty<OrgbMode>();
    public OrgbZone[] Zones = Array.Empty<OrgbZone>();
    public int LedCount;
    public RgbColor[] Colors = Array.Empty<RgbColor>();

    /// <summary>Identifica o aparelho entre uma conexão e outra (o número muda se o OpenRGB achar outro aparelho).</summary>
    public string Key => Name + "|" + Location;

    public OrgbMode? Direct => Modes.FirstOrDefault(m => m.Is("Direct") && m.PerLed) ?? Modes.FirstOrDefault(m => m.PerLed && m.ColorMode == OrgbMode.ColorsPerLed);
    public OrgbMode? Static => Modes.FirstOrDefault(m => m.Is("Static") && m.OneColor);
    public OrgbMode? Off => Modes.FirstOrDefault(m => m.Is("Off"));
    public OrgbMode? Active => ActiveMode >= 0 && ActiveMode < Modes.Length ? Modes[ActiveMode] : null;

    public static string TypeName(int t) => t switch
    {
        0 => "Placa-mãe", 1 => "Memória RAM", 2 => "Placa de vídeo", 3 => "Cooler", 4 => "Fita de LED",
        5 => "Teclado", 6 => "Mouse", 7 => "Mousepad", 8 => "Fone", 9 => "Suporte de fone", 10 => "Controle",
        11 => "Luz", 12 => "Caixa de som", 13 => "Virtual", 14 => "SSD", 15 => "Gabinete", _ => "Outro",
    };
}

public sealed class OpenRgbClient : IDisposable
{
    public const int DefaultPort = 6742;
    /// <summary>Versão do protocolo que este cliente fala (o servidor responde nela).</summary>
    public const uint ClientProtocol = 3;

    const uint IdCount = 0, IdData = 1, IdProtocol = 40, IdName = 50, IdListUpdated = 100,
        IdResize = 1000, IdUpdateLeds = 1050, IdCustomMode = 1100, IdUpdateMode = 1101;

    readonly Socket _s;
    readonly byte[] _hdr = new byte[16];

    /// <summary>Versão que o servidor disse que fala (OpenRGB 0.9 = 4).</summary>
    public uint ServerProtocol { get; private set; }
    /// <summary>Versão usada nesta conexão.</summary>
    public uint Protocol { get; private set; }
    /// <summary>O OpenRGB avisou que a lista de aparelhos mudou (ler de novo).</summary>
    public bool ListChanged { get; set; }

    OpenRgbClient(Socket s) => _s = s;

    public static OpenRgbClient Connect(string host, int port, string clientName, int timeoutMs = 1500)
    {
        var s = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true, ReceiveTimeout = timeoutMs, SendTimeout = timeoutMs };
        try
        {
            using (var cts = new CancellationTokenSource(timeoutMs))
                s.ConnectAsync(host, port, cts.Token).AsTask().GetAwaiter().GetResult();
            var c = new OpenRgbClient(s);
            c.Send(0, IdName, Encoding.UTF8.GetBytes(clientName + "\0"));
            Span<byte> v = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(v, ClientProtocol);
            var reply = c.Request(0, IdProtocol, v);
            c.ServerProtocol = reply.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(reply) : 0;
            c.Protocol = Math.Min(ClientProtocol, c.ServerProtocol);
            return c;
        }
        catch (OperationCanceledException)
        {
            s.Dispose();
            throw new IOException("O OpenRGB não respondeu a tempo.");
        }
        catch
        {
            s.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        try { _s.Shutdown(SocketShutdown.Both); } catch { }
        _s.Dispose();
    }

    // ---------- Pedidos ----------

    public int ControllerCount()
    {
        var r = Request(0, IdCount, ReadOnlySpan<byte>.Empty);
        return r.Length >= 4 ? (int)BinaryPrimitives.ReadUInt32LittleEndian(r) : 0;
    }

    public OrgbDevice Controller(int index)
    {
        Span<byte> v = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(v, Protocol);
        var data = Request((uint)index, IdData, Protocol >= 1 ? v : ReadOnlySpan<byte>.Empty);
        var d = ParseDevice(data, Protocol);
        d.Index = index;
        return d;
    }

    public List<OrgbDevice> Controllers()
    {
        int n = ControllerCount();
        var list = new List<OrgbDevice>(n);
        for (int i = 0; i < n; i++) list.Add(Controller(i));
        ListChanged = false;
        return list;
    }

    /// <summary>Muda o modo do aparelho (e a cor dele, nos modos de uma cor só, como o "Static").</summary>
    public void UpdateMode(OrgbDevice d, OrgbMode m, RgbColor[]? colors = null)
    {
        var cols = colors ?? m.Colors;
        var name = Encoding.UTF8.GetBytes(m.Name + "\0");
        int size = 4 + 4 + 2 + name.Length + 4 * 4 + (Protocol >= 3 ? 8 : 0) + 4 * 3 + (Protocol >= 3 ? 4 : 0) + 4 * 2 + 2 + 4 * cols.Length;
        var buf = new byte[size];
        var w = new Writer(buf);
        w.U32((uint)size); w.I32(m.Index); w.U16((ushort)name.Length); w.Bytes(name);
        w.I32(m.Value); w.U32(m.Flags); w.U32(m.SpeedMin); w.U32(m.SpeedMax);
        if (Protocol >= 3) { w.U32(m.BrightMin); w.U32(m.BrightMax); }
        w.U32(m.ColorsMin); w.U32(m.ColorsMax); w.U32(m.Speed);
        if (Protocol >= 3) w.U32(m.Bright);
        w.U32(m.Direction); w.U32(m.ColorMode); w.U16((ushort)cols.Length);
        foreach (var c in cols) w.Color(c);
        Send((uint)d.Index, IdUpdateMode, buf);
        d.ActiveMode = m.Index;
        if (colors != null) m.Colors = colors;
    }

    /// <summary>Põe o aparelho no modo de cor por LED do próprio OpenRGB ("Direct").</summary>
    public void SetCustomMode(OrgbDevice d) => Send((uint)d.Index, IdCustomMode, ReadOnlySpan<byte>.Empty);

    /// <summary>Cor de cada LED (precisa ter exatamente a quantidade de LEDs do aparelho).</summary>
    public void UpdateLeds(OrgbDevice d, ReadOnlySpan<RgbColor> colors)
    {
        int size = 4 + 2 + 4 * colors.Length;
        byte[] rent = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            var w = new Writer(rent);
            w.U32((uint)size); w.U16((ushort)colors.Length);
            foreach (var c in colors) w.Color(c);
            Send((uint)d.Index, IdUpdateLeds, rent.AsSpan(0, size));
        }
        finally { ArrayPool<byte>.Shared.Return(rent); }
    }

    /// <summary>Quantos LEDs tem um conector endereçável (o OpenRGB guarda isso).</summary>
    public void ResizeZone(OrgbDevice d, int zone, int leds)
    {
        Span<byte> b = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(b, zone);
        BinaryPrimitives.WriteInt32LittleEndian(b[4..], leds);
        Send((uint)d.Index, IdResize, b);
    }

    /// <summary>Lê os avisos que chegaram sem pedido (lista de aparelhos mudou) sem esperar.</summary>
    public void Poll()
    {
        while (_s.Available >= 16)
        {
            var (_, id, len) = ReadHeader();
            var data = ReadData(len);
            if (id == IdListUpdated) ListChanged = true;
            _ = data;
        }
    }

    // ---------- Transporte ----------

    void Send(uint dev, uint id, ReadOnlySpan<byte> data)
    {
        int total = 16 + data.Length;
        byte[] rent = ArrayPool<byte>.Shared.Rent(total);
        try
        {
            var p = rent.AsSpan(0, total);
            p[0] = (byte)'O'; p[1] = (byte)'R'; p[2] = (byte)'G'; p[3] = (byte)'B';
            BinaryPrimitives.WriteUInt32LittleEndian(p[4..], dev);
            BinaryPrimitives.WriteUInt32LittleEndian(p[8..], id);
            BinaryPrimitives.WriteUInt32LittleEndian(p[12..], (uint)data.Length);
            data.CopyTo(p[16..]);
            int sent = 0;
            while (sent < total)
            {
                int n = _s.Send(p[sent..]);
                if (n <= 0) throw new IOException("O OpenRGB fechou a conexão.");
                sent += n;
            }
        }
        catch (SocketException e) { throw new IOException("Conexão com o OpenRGB caiu: " + e.SocketErrorCode, e); }
        finally { ArrayPool<byte>.Shared.Return(rent); }
    }

    byte[] Request(uint dev, uint id, ReadOnlySpan<byte> data)
    {
        Send(dev, id, data);
        // Pode chegar antes o aviso de "lista mudou" (ou outra coisa): guarda e continua esperando a resposta
        for (int guard = 0; guard < 64; guard++)
        {
            var (rdev, rid, len) = ReadHeader();
            var payload = ReadData(len);
            if (rid == IdListUpdated) { ListChanged = true; continue; }
            if (rid == id && rdev == dev) return payload;
        }
        throw new IOException("Resposta inesperada do OpenRGB.");
    }

    (uint dev, uint id, int len) ReadHeader()
    {
        ReadExact(_hdr);
        if (_hdr[0] != 'O' || _hdr[1] != 'R' || _hdr[2] != 'G' || _hdr[3] != 'B') throw new IOException("O servidor na porta não é o OpenRGB.");
        uint dev = BinaryPrimitives.ReadUInt32LittleEndian(_hdr.AsSpan(4));
        uint id = BinaryPrimitives.ReadUInt32LittleEndian(_hdr.AsSpan(8));
        uint len = BinaryPrimitives.ReadUInt32LittleEndian(_hdr.AsSpan(12));
        if (len > 16 * 1024 * 1024) throw new IOException("Pacote grande demais do OpenRGB.");
        return (dev, id, (int)len);
    }

    byte[] ReadData(int len)
    {
        if (len == 0) return Array.Empty<byte>();
        var b = new byte[len];
        ReadExact(b);
        return b;
    }

    void ReadExact(Span<byte> b)
    {
        int got = 0;
        try
        {
            while (got < b.Length)
            {
                int n = _s.Receive(b[got..]);
                if (n <= 0) throw new IOException("O OpenRGB fechou a conexão.");
                got += n;
            }
        }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.TimedOut)
        {
            throw new IOException("O OpenRGB não respondeu a tempo.", e);
        }
        catch (SocketException e)
        {
            throw new IOException("Conexão com o OpenRGB caiu: " + e.SocketErrorCode, e);
        }
    }

    // ---------- Leitura dos dados de um aparelho ----------

    internal static OrgbDevice ParseDevice(ReadOnlySpan<byte> data, uint proto)
    {
        var r = new Reader(data);
        r.U32(); // tamanho
        var d = new OrgbDevice { Type = r.I32(), Name = r.Str() };
        if (proto >= 1) d.Vendor = r.Str();
        d.Description = r.Str(); d.Version = r.Str(); d.Serial = r.Str(); d.Location = r.Str();
        int nModes = r.U16();
        d.ActiveMode = r.I32();
        d.Modes = new OrgbMode[nModes];
        for (int i = 0; i < nModes; i++)
        {
            var m = new OrgbMode { Index = i, Name = r.Str(), Value = r.I32(), Flags = r.U32(), SpeedMin = r.U32(), SpeedMax = r.U32() };
            if (proto >= 3) { m.BrightMin = r.U32(); m.BrightMax = r.U32(); }
            m.ColorsMin = r.U32(); m.ColorsMax = r.U32(); m.Speed = r.U32();
            if (proto >= 3) m.Bright = r.U32();
            m.Direction = r.U32(); m.ColorMode = r.U32();
            m.Colors = r.Colors();
            d.Modes[i] = m;
        }
        int nZones = r.U16();
        d.Zones = new OrgbZone[nZones];
        for (int i = 0; i < nZones; i++)
        {
            var z = new OrgbZone { Index = i, Name = r.Str(), Type = r.I32(), LedsMin = (int)r.U32(), LedsMax = (int)r.U32(), LedsCount = (int)r.U32() };
            r.Skip(r.U16()); // mapa da matriz (teclados)
            if (proto >= 4)
            {
                int nSeg = r.U16();
                for (int s = 0; s < nSeg; s++) { r.Str(); r.I32(); r.U32(); r.U32(); }
            }
            d.Zones[i] = z;
        }
        int nLeds = r.U16();
        for (int i = 0; i < nLeds; i++) { r.Str(); r.U32(); }
        d.LedCount = nLeds;
        d.Colors = r.Colors();
        return d;
    }

    ref struct Reader(ReadOnlySpan<byte> b)
    {
        readonly ReadOnlySpan<byte> _b = b;
        int _p;

        ReadOnlySpan<byte> Take(int n)
        {
            if (n < 0 || _p + n > _b.Length) throw new IOException("Dados do OpenRGB incompletos.");
            var s = _b.Slice(_p, n);
            _p += n;
            return s;
        }

        public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        public int I32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        public void Skip(int n) => Take(n);

        public string Str()
        {
            int n = U16();
            var s = Take(n);
            int z = s.IndexOf((byte)0);
            return Encoding.UTF8.GetString(z >= 0 ? s[..z] : s);
        }

        public RgbColor[] Colors()
        {
            int n = U16();
            var c = new RgbColor[n];
            for (int i = 0; i < n; i++)
            {
                var x = Take(4);
                c[i] = new RgbColor(x[0], x[1], x[2]);
            }
            return c;
        }
    }

    ref struct Writer(Span<byte> b)
    {
        readonly Span<byte> _b = b;
        int _p;
        public void U16(ushort v) { BinaryPrimitives.WriteUInt16LittleEndian(_b[_p..], v); _p += 2; }
        public void U32(uint v) { BinaryPrimitives.WriteUInt32LittleEndian(_b[_p..], v); _p += 4; }
        public void I32(int v) { BinaryPrimitives.WriteInt32LittleEndian(_b[_p..], v); _p += 4; }
        public void Bytes(ReadOnlySpan<byte> v) { v.CopyTo(_b[_p..]); _p += v.Length; }
        public void Color(RgbColor c) { _b[_p] = c.R; _b[_p + 1] = c.G; _b[_p + 2] = c.B; _b[_p + 3] = 0; _p += 4; }
    }
}
