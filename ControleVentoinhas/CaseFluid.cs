using System.Numerics;

namespace ControleVentoinhas;

// Arquivo compartilhado com o aplicativo do celular. Sem WinForms nem MAUI.

/// <summary>
/// Simulação do ar dentro do gabinete (dinâmica dos fluidos): equações de Navier-Stokes incompressíveis
/// numa grade 3D (grade deslocada "MAC"), com o método "Stable Fluids" (advecção semi-Lagrangiana +
/// projeção de pressão, que garante conservação de massa) e a equação da energia para a temperatura
/// (advecção + fontes de calor + empuxo de Boussinesq: ar quente sobe).
///
/// Condições de contorno:
/// - Ventoinhas do gabinete e frestas: vazão imposta nas faces da chapa. A vazão de cada uma vem do ponto
///   de operação da curva pressão × vazão (<see cref="AirflowModel"/>), que equilibra o ar que entra e sai.
/// - Ventoinha do cooler e da placa de vídeo: vazão imposta dentro do gabinete (empurram o ar, não criam ar).
/// - Peças sólidas (fonte, HD, placa de vídeo, memórias): parede (ar não atravessa).
/// - Aletas do cooler e dissipador da placa de vídeo: meio poroso (freiam o ar de lado, deixam passar
///   na direção das aletas) e recebem o calor (watts) da CPU e da GPU.
///
/// Aproximações (para rodar ao vivo): grade de ~1,5 cm (redemoinhos menores que isso não aparecem),
/// aletas como meio poroso, viscosidade só a numérica, e o tempo da animação em câmera lenta.
/// Unidades: mm, mm/s, °C, Pa.
/// </summary>
public sealed class CaseFluid
{
    public const float LX = 420, LY = 440, LZ = 200;
    const float Rho = 1.12f, Cp = 1005f;                 // ar a ~30 °C e ~750 m
    const float MmPerCfm = 471947.4f;                     // 1 CFM = 471 947 mm³/s
    const float G = 9810f;                                // mm/s²

    public readonly int NX, NY, NZ;
    public readonly float HX, HY, HZ;
    readonly float[] _u, _v, _w, _u0, _v0, _w0;
    readonly bool[] _fu, _fv, _fw;                         // face com velocidade imposta
    readonly float[] _t, _t0, _q, _heat;                  // temperatura, pressão (escalada), W/célula
    readonly byte[] _solid;                               // 1 = peça sólida
    readonly Vector3[] _drag;                             // meio poroso: freio por direção (1/s)
    readonly bool[] _inflowCell;
    readonly List<(Vector3 pos, float flux, bool leak)> _inlets = new();
    float _qScale = 1;

    public float Ambient { get; private set; } = 26;
    /// <summary>Pressão média dentro do gabinete em relação ao quarto (Pa), do equilíbrio das ventoinhas.</summary>
    public float MeanPa { get; private set; }
    public bool Ready { get; private set; }
    /// <summary>Temperatura média do ar de dentro e a do ar que sai (média pela vazão), °C.</summary>
    public float InteriorC { get; private set; }
    public float ExhaustC { get; private set; }
    /// <summary>Maior divergência que sobrou depois da projeção (1/s): mostra que a massa está sendo conservada.</summary>
    public float MaxDivergence { get; private set; }
    public float SimTime { get; private set; }
    /// <summary>Entradas de ar (posição, vazão em mm³/s, se é fresta) para soltar partículas.</summary>
    public IReadOnlyList<(Vector3 pos, float flux, bool leak)> Inlets => _inlets;
    string _key = "", _geo = "";

    public CaseFluid(float cellMm = 15)
    {
        NX = (int)MathF.Ceiling(LX / cellMm); NY = (int)MathF.Ceiling(LY / cellMm); NZ = (int)MathF.Ceiling(LZ / cellMm);
        HX = LX / NX; HY = LY / NY; HZ = LZ / NZ;
        int nc = NX * NY * NZ;
        _u = new float[(NX + 1) * NY * NZ]; _u0 = new float[_u.Length]; _fu = new bool[_u.Length];
        _v = new float[NX * (NY + 1) * NZ]; _v0 = new float[_v.Length]; _fv = new bool[_v.Length];
        _w = new float[NX * NY * (NZ + 1)]; _w0 = new float[_w.Length]; _fw = new bool[_w.Length];
        _t = new float[nc]; _t0 = new float[nc]; _q = new float[nc]; _heat = new float[nc];
        _solid = new byte[nc]; _drag = new Vector3[nc]; _inflowCell = new bool[nc];
    }

    int C(int i, int j, int k) => (k * NY + j) * NX + i;
    int IU(int i, int j, int k) => (k * NY + j) * (NX + 1) + i;
    int IV(int i, int j, int k) => (k * (NY + 1) + j) * NX + i;
    int IW(int i, int j, int k) => (k * NY + j) * NX + i;

    // ---------------- Montagem ----------------

    /// <summary>
    /// Monta o gabinete com o resultado do equilíbrio (vazões) e as potências. Só remonta quando algo muda.
    /// cpuFanRpm/gpuFanRpm: rotação das ventoinhas do cooler e da placa de vídeo (vazão estimada).
    /// </summary>
    public void Configure(AirflowResult air, float cpuW, float gpuW, float otherW, float? cpuFanRpm, float? gpuFanRpm, bool hasGpu)
    {
        string key = string.Join(";", air.Fans.Select(f => $"{f.Fan.Side}{f.Fan.Pos:0.00}{f.Fan.Intake}{f.Cfm:0.0}{f.Fan.SizeMm}"))
            + $"|{air.LeakCfm:0.0}|{MathF.Round(cpuW / 5)}|{MathF.Round(gpuW / 5)}|{MathF.Round(otherW / 5)}|{MathF.Round((cpuFanRpm ?? 0) / 50)}|{MathF.Round((gpuFanRpm ?? 0) / 50)}|{hasGpu}|{air.AmbientC:0.0}";
        if (key == _key) return;
        string geo = string.Join(";", air.Fans.Select(f => $"{f.Fan.Side}{f.Fan.Pos:0.00}{f.Fan.Intake}{f.Fan.SizeMm}")) + $"|{hasGpu}";
        bool first = geo != _geo;      // mudou o gabinete: começa do zero; senão só troca vazões e calor (o ar continua andando)
        _key = key; _geo = geo;
        Ambient = air.AmbientC;
        MeanPa = air.PressurePa;
        Array.Clear(_fu); Array.Clear(_fv); Array.Clear(_fw);
        Array.Clear(_solid); Array.Clear(_heat); Array.Clear(_inflowCell);
        Array.Fill(_drag, Vector3.Zero);
        _inlets.Clear();

        // Peças sólidas (mesmas medidas do desenho 3D)
        Solid(8, 4, 26, 168, 90, 178);          // fonte PK-550
        Solid(196, 4, 42, 300, 30, 150);        // HD 3,5"
        Solid(212, 270, 0, 233, 398, 34);       // memórias
        Solid(21, 330, 0, 58, 418, 40);         // tampa do I/O
        Solid(60, 398, 0, 172, 414, 22);        // dissipador do VRM
        if (hasGpu)
        {
            Solid(21, 222, 6, 252, 236, 112);   // PCB + backplate da placa de vídeo
            Porous(21, 194, 6, 252, 222, 112, new Vector3(20, 60, 20));   // dissipador (aletas)
        }
        // Torre do cooler: aletas horizontais (o ar passa de frente para trás e de lado, não para cima)
        Porous(92, 264, 14, 176, 396, 124, new Vector3(25, 400, 60));

        // Paredes: toda face da borda e toda face encostada numa peça sólida fica parada (0)
        for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i <= NX; i++)
            _fu[IU(i, j, k)] = i == 0 || i == NX || _solid[C(i - 1, j, k)] != 0 || _solid[C(i, j, k)] != 0;
        for (int k = 0; k < NZ; k++) for (int j = 0; j <= NY; j++) for (int i = 0; i < NX; i++)
            _fv[IV(i, j, k)] = j == 0 || j == NY || _solid[C(i, j - 1, k)] != 0 || _solid[C(i, j, k)] != 0;
        for (int k = 0; k <= NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i < NX; i++)
            _fw[IW(i, j, k)] = k == 0 || k == NZ || _solid[C(i, j, k - 1)] != 0 || _solid[C(i, j, k)] != 0;
        if (first) { Array.Clear(_u); Array.Clear(_v); Array.Clear(_w); Array.Fill(_t, Ambient); }
        else
        {
            // Faces que deixaram de ser impostas voltam a ser livres com o valor que tinham; as paredes ficam em 0
            for (int f = 0; f < _u.Length; f++) if (_fu[f]) _u[f] = 0;
            for (int f = 0; f < _v.Length; f++) if (_fv[f]) _v[f] = 0;
            for (int f = 0; f < _w.Length; f++) if (_fw[f]) _w[f] = 0;
        }

        // Ventoinhas do gabinete (na chapa) com a vazão do ponto de operação
        var outlets = new List<(int comp, int idx, float sign)>();
        float inFlux = 0, outFlux = 0;
        foreach (var ff in air.Fans)
        {
            if (ff.Cfm < 0.05f) continue;
            var f = ff.Fan;
            float r = Math.Min(f.SizeMm, 140) * 0.47f, hub = Math.Min(f.SizeMm, 140) * 0.14f;
            float flux = ff.Cfm * MmPerCfm;
            var faces = f.Side switch
            {
                CaseSide.Frente => DiskX(NX, (1 - f.Pos) * LY, LZ / 2, hub, r),
                CaseSide.Tras => DiskX(0, (1 - f.Pos) * LY, LZ / 2, hub, r),
                CaseSide.Fundo => DiskY(0, f.Pos * LX, LZ / 2, hub, r),
                _ => DiskY(NY, f.Pos * LX, LZ / 2, hub, r),
            };
            bool atMax = f.Side is CaseSide.Frente or CaseSide.Topo;      // face no lado "+" da grade
            // Entrando: velocidade para dentro. Saindo: para fora.
            float sign = f.Intake ? (atMax ? -1 : 1) : (atMax ? 1 : -1);
            SetFaces(faces, flux, sign, f.Intake, false, f.Intake ? null : outlets);
            if (f.Intake) inFlux += flux; else outFlux += flux;
        }
        // Frestas (sem filtro): o que falta para fechar a conta entra (ou sai) por elas
        if (Math.Abs(air.LeakCfm) >= 0.05f)
        {
            bool inward = air.LeakCfm > 0;
            float total = Math.Abs(air.LeakCfm) * MmPerCfm;
            var g = ChassisScene.Gaps;
            var regions = new[]
            {
                RectX(0, 120, 204, 18, 120),     // slots PCI
                RectX(0, 92, 116, 20, 180),      // grade traseira
                RectY(NY, 360, 415, 10, 190),    // topo aberto na frente
                RectY(0, 300, 345, 40, 160),     // fundo
            };
            for (int n = 0; n < regions.Length; n++)
            {
                bool atMax = n == 2;
                float sign = inward ? (atMax ? -1 : 1) : (atMax ? 1 : -1);
                SetFaces(regions[n], total * g[n].share, sign, inward, true, inward ? null : outlets);
            }
            if (inward) inFlux += total; else outFlux += total;
        }
        // Massa: o que entra tem que sair (acerta a sobra de arredondamento nas saídas)
        _qScale = outFlux > 0 ? inFlux / outFlux : 1;
        foreach (var (comp, idx, _) in outlets)
            if (comp == 0) _u[idx] *= _qScale; else _v[idx] *= _qScale;

        // Ventoinhas internas: cooler (empurra para trás, através das aletas) e placa de vídeo (sopra para cima, no dissipador)
        if (cpuFanRpm is float cr && cr > 50)
        {
            float flux = Math.Clamp(62f * cr / 1500f, 0, 90) * MmPerCfm;          // ventoinha de 120 mm de cooler: ~62 CFM a 1500 RPM
            int iPlane = (int)MathF.Round(196 / HX);
            SetFaces(DiskX(iPlane, 330, 69, 15, 56), flux, -1, false, false, null, internalFan: true);
        }
        if (hasGpu && gpuFanRpm is float gr && gr > 50)
        {
            float flux = Math.Clamp(18f * gr / 2000f, 0, 30) * MmPerCfm;          // cada ventoinha de ~80 mm: ~18 CFM a 2000 RPM
            int jPlane = (int)MathF.Round(194 / HY);
            SetFaces(DiskY(jPlane, 90, 59, 10, 38), flux, 1, false, false, null, internalFan: true);
            SetFaces(DiskY(jPlane, 187, 59, 10, 38), flux, 1, false, false, null, internalFan: true);
        }

        // Calor: CPU no cooler, GPU no dissipador, placa/VRM/SSD perto da bandeja
        Heat(92, 264, 14, 176, 396, 124, cpuW);
        if (hasGpu) Heat(21, 194, 6, 252, 222, 112, gpuW);
        Heat(60, 370, 0, 172, 398, 30, otherW * 0.4f);
        Heat(21, 114, 0, 277, 418, 20, otherW * 0.6f);

        // Começa já perto do regime (a câmera lenta levaria muito tempo para "esquentar")
        if (first) for (int n = 0; n < 140; n++) Step(0.015f);
        Ready = true;
    }

    void Solid(float x0, float y0, float z0, float x1, float y1, float z1)
    {
        ForCells(x0, y0, z0, x1, y1, z1, c => _solid[c] = 1);
    }

    void Porous(float x0, float y0, float z0, float x1, float y1, float z1, Vector3 drag) => ForCells(x0, y0, z0, x1, y1, z1, c => { if (_solid[c] == 0) _drag[c] = drag; });

    void Heat(float x0, float y0, float z0, float x1, float y1, float z1, float watts)
    {
        if (watts <= 0) return;
        var cells = new List<int>();
        ForCells(x0, y0, z0, x1, y1, z1, c => { if (_solid[c] == 0) cells.Add(c); });
        if (cells.Count == 0) return;
        foreach (var c in cells) _heat[c] += watts / cells.Count;
    }

    void ForCells(float x0, float y0, float z0, float x1, float y1, float z1, Action<int> a)
    {
        for (int k = 0; k < NZ; k++)
        {
            float z = (k + 0.5f) * HZ; if (z < z0 || z > z1) continue;
            for (int j = 0; j < NY; j++)
            {
                float y = (j + 0.5f) * HY; if (y < y0 || y > y1) continue;
                for (int i = 0; i < NX; i++)
                {
                    float x = (i + 0.5f) * HX; if (x < x0 || x > x1) continue;
                    a(C(i, j, k));
                }
            }
        }
    }

    // Faces (componente 0 = u, 1 = v), índice, área (mm²) e centro
    List<(int comp, int idx, float area, Vector3 at)> DiskX(int i, float cy, float cz, float r0, float r1)
    {
        var l = new List<(int, int, float, Vector3)>();
        for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++)
        {
            float y = (j + 0.5f) * HY, z = (k + 0.5f) * HZ, d = MathF.Sqrt((y - cy) * (y - cy) + (z - cz) * (z - cz));
            if (d >= r0 && d <= r1) l.Add((0, IU(i, j, k), HY * HZ, new Vector3(i * HX, y, z)));
        }
        return l;
    }

    List<(int comp, int idx, float area, Vector3 at)> DiskY(int j, float cx, float cz, float r0, float r1)
    {
        var l = new List<(int, int, float, Vector3)>();
        for (int k = 0; k < NZ; k++) for (int i = 0; i < NX; i++)
        {
            float x = (i + 0.5f) * HX, z = (k + 0.5f) * HZ, d = MathF.Sqrt((x - cx) * (x - cx) + (z - cz) * (z - cz));
            if (d >= r0 && d <= r1) l.Add((1, IV(i, j, k), HX * HZ, new Vector3(x, j * HY, z)));
        }
        return l;
    }

    List<(int comp, int idx, float area, Vector3 at)> RectX(int i, float y0, float y1, float z0, float z1)
    {
        var l = new List<(int, int, float, Vector3)>();
        for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++)
        {
            float y = (j + 0.5f) * HY, z = (k + 0.5f) * HZ;
            if (y >= y0 && y <= y1 && z >= z0 && z <= z1) l.Add((0, IU(i, j, k), HY * HZ, new Vector3(i * HX, y, z)));
        }
        return l;
    }

    List<(int comp, int idx, float area, Vector3 at)> RectY(int j, float x0, float x1, float z0, float z1)
    {
        var l = new List<(int, int, float, Vector3)>();
        for (int k = 0; k < NZ; k++) for (int i = 0; i < NX; i++)
        {
            float x = (i + 0.5f) * HX, z = (k + 0.5f) * HZ;
            if (x >= x0 && x <= x1 && z >= z0 && z <= z1) l.Add((1, IV(i, j, k), HX * HZ, new Vector3(x, j * HY, z)));
        }
        return l;
    }

    /// <summary>Impõe a vazão (mm³/s) dividida igualmente pelas faces livres do disco.</summary>
    void SetFaces(List<(int comp, int idx, float area, Vector3 at)> faces, float flux, float sign, bool inlet, bool leak,
        List<(int comp, int idx, float sign)>? outlets, bool internalFan = false)
    {
        // Numa face de borda encostada numa peça sólida o ar não passa
        var ok = faces.Where(f => internalFan || !TouchesSolid(f.comp, f.idx)).ToList();
        if (ok.Count == 0) return;
        float area = ok.Sum(f => f.area);
        float vel = flux / area * sign;
        foreach (var f in ok)
        {
            if (f.comp == 0) { _u[f.idx] = vel; _fu[f.idx] = true; } else { _v[f.idx] = vel; _fv[f.idx] = true; }
            outlets?.Add((f.comp, f.idx, sign));
            if (inlet)
            {
                _inlets.Add((f.at, flux * f.area / area, leak));
                int cell = FaceCell(f.comp, f.idx, sign);
                if (cell >= 0) _inflowCell[cell] = true;
            }
        }
    }

    bool TouchesSolid(int comp, int idx)
    {
        int c1 = FaceCell(comp, idx, 1), c2 = FaceCell(comp, idx, -1);
        return (c1 >= 0 && _solid[c1] != 0) || (c2 >= 0 && _solid[c2] != 0);
    }

    /// <summary>Célula do lado para onde a velocidade aponta (sign &gt; 0 = lado "+").</summary>
    int FaceCell(int comp, int idx, float sign)
    {
        if (comp == 0)
        {
            int i = idx % (NX + 1), rest = idx / (NX + 1), j = rest % NY, k = rest / NY;
            int ci = sign > 0 ? i : i - 1;
            return ci >= 0 && ci < NX ? C(ci, j, k) : -1;
        }
        else
        {
            int i = idx % NX, rest = idx / NX, j = rest % (NY + 1), k = rest / (NY + 1);
            int cj = sign > 0 ? j : j - 1;
            return cj >= 0 && cj < NY ? C(i, cj, k) : -1;
        }
    }

    // ---------------- Passo da simulação ----------------

    public void Step(float dt)
    {
        if (dt <= 0) return;
        SimTime += dt;
        // 1) Forças: empuxo (Boussinesq) e freio das aletas (meio poroso)
        float beta = 1f / (273.15f + Ambient);
        for (int k = 0; k < NZ; k++) for (int j = 1; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int f = IV(i, j, k); if (_fv[f]) continue;
            int a = C(i, j - 1, k), b = C(i, j, k);
            float dT = (_t[a] + _t[b]) * 0.5f - Ambient;
            _v[f] += dt * G * beta * dT;
            float kd = (_drag[a].Y + _drag[b].Y) * 0.5f;
            if (kd > 0) _v[f] /= 1 + dt * kd;
        }
        for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 1; i < NX; i++)
        {
            int f = IU(i, j, k); if (_fu[f]) continue;
            float kd = (_drag[C(i - 1, j, k)].X + _drag[C(i, j, k)].X) * 0.5f;
            if (kd > 0) _u[f] /= 1 + dt * kd;
        }
        for (int k = 1; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int f = IW(i, j, k); if (_fw[f]) continue;
            float kd = (_drag[C(i, j, k - 1)].Z + _drag[C(i, j, k)].Z) * 0.5f;
            if (kd > 0) _w[f] /= 1 + dt * kd;
        }

        // 2) Advecção da velocidade (semi-Lagrangiana: volta pelo caminho do ar e pega o valor de lá)
        Array.Copy(_u, _u0, _u.Length); Array.Copy(_v, _v0, _v.Length); Array.Copy(_w, _w0, _w.Length);
        for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 1; i < NX; i++)
        {
            int f = IU(i, j, k); if (_fu[f]) continue;
            var p = new Vector3(i * HX, (j + 0.5f) * HY, (k + 0.5f) * HZ);
            _u[f] = SampleU(_u0, p - Vel0(p) * dt);
        }
        for (int k = 0; k < NZ; k++) for (int j = 1; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int f = IV(i, j, k); if (_fv[f]) continue;
            var p = new Vector3((i + 0.5f) * HX, j * HY, (k + 0.5f) * HZ);
            _v[f] = SampleV(_v0, p - Vel0(p) * dt);
        }
        for (int k = 1; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int f = IW(i, j, k); if (_fw[f]) continue;
            var p = new Vector3((i + 0.5f) * HX, (j + 0.5f) * HY, k * HZ);
            _w[f] = SampleW(_w0, p - Vel0(p) * dt);
        }

        // 3) Projeção: acha a pressão que deixa o fluxo sem divergência (massa conservada)
        Project(dt);

        // 4) Energia (volumes finitos, "upwind"): o calor que sai de uma célula entra exatamente na vizinha,
        //    então a conta fecha: no regime, ar que sai = ambiente + W / (ρ·cp·vazão). Peças somam o calor delas.
        float vmax = 1;
        for (int f = 0; f < _u.Length; f++) vmax = Math.Max(vmax, Math.Abs(_u[f]));
        for (int f = 0; f < _v.Length; f++) vmax = Math.Max(vmax, Math.Abs(_v[f]));
        for (int f = 0; f < _w.Length; f++) vmax = Math.Max(vmax, Math.Abs(_w[f]));
        int sub = Math.Max(1, (int)MathF.Ceiling(vmax * dt / Math.Min(HX, Math.Min(HY, HZ)) / 0.45f));
        float h = dt / sub;
        float k0 = h / (Rho * Cp * HX * HY * HZ * 1e-9f);   // °C por W·s numa célula
        float ax = h / HX, ay = h / HY, az = h / HZ;
        for (int n = 0; n < sub; n++)
        {
            Array.Copy(_t, _t0, _t.Length);
            for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i < NX; i++)
            {
                int c = C(i, j, k);
                if (_solid[c] != 0) { _t[c] = Ambient; continue; }
                float tc = _t0[c];
                // Fluxo em cada face: velocidade × temperatura de quem está "antes" (fora do gabinete = quarto)
                float ul = _u[IU(i, j, k)], ur = _u[IU(i + 1, j, k)];
                float vd = _v[IV(i, j, k)], vu = _v[IV(i, j + 1, k)];
                float wb = _w[IW(i, j, k)], wf = _w[IW(i, j, k + 1)];
                float tl = i > 0 ? _t0[C(i - 1, j, k)] : Ambient, tr = i < NX - 1 ? _t0[C(i + 1, j, k)] : Ambient;
                float td = j > 0 ? _t0[C(i, j - 1, k)] : Ambient, tu = j < NY - 1 ? _t0[C(i, j + 1, k)] : Ambient;
                float tb = k > 0 ? _t0[C(i, j, k - 1)] : Ambient, tf = k < NZ - 1 ? _t0[C(i, j, k + 1)] : Ambient;
                float inX = (ul > 0 ? ul * tl : ul * tc) - (ur > 0 ? ur * tc : ur * tr);
                float inY = (vd > 0 ? vd * td : vd * tc) - (vu > 0 ? vu * tc : vu * tu);
                float inZ = (wb > 0 ? wb * tb : wb * tc) - (wf > 0 ? wf * tc : wf * tf);
                // Corrige a sobra de divergência (para não criar nem sumir calor com o resto da projeção)
                float div = (ur - ul) * ax + (vu - vd) * ay + (wf - wb) * az;
                _t[c] = tc + inX * ax + inY * ay + inZ * az + div * tc + _heat[c] * k0;
            }
        }
        double tSum = 0; int tN = 0;
        for (int c = 0; c < _t.Length; c++)
        {
            if (_solid[c] != 0) continue;
            _t[c] = Math.Clamp(_t[c], Ambient - 1, Ambient + 70);
            tSum += _t[c]; tN++;
        }
        InteriorC = tN > 0 ? (float)(tSum / tN) : Ambient;
        // Temperatura do ar que sai (média pela vazão nas faces de saída)
        double fl = 0, ft = 0;
        for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++)
        {
            float u0 = _u[IU(0, j, k)], u1 = _u[IU(NX, j, k)];
            if (u0 < 0) { fl += -u0; ft += -u0 * _t[C(0, j, k)]; }
            if (u1 > 0) { fl += u1; ft += u1 * _t[C(NX - 1, j, k)]; }
        }
        for (int k = 0; k < NZ; k++) for (int i = 0; i < NX; i++)
        {
            float v0 = _v[IV(i, 0, k)], v1 = _v[IV(i, NY, k)];
            if (v0 < 0) { fl += -v0; ft += -v0 * _t[C(i, 0, k)]; }
            if (v1 > 0) { fl += v1; ft += v1 * _t[C(i, NY - 1, k)]; }
        }
        ExhaustC = fl > 0 ? (float)(ft / fl) : InteriorC;
    }

    void Project(float dt)
    {
        float ix2 = 1 / (HX * HX), iy2 = 1 / (HY * HY), iz2 = 1 / (HZ * HZ);
        const float omega = 1.7f;
        Array.Clear(_q);
        for (int it = 0; it < Iterations; it++)
        {
            for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i < NX; i++)
            {
                int c = C(i, j, k);
                if (_solid[c] != 0) continue;
                int fl = IU(i, j, k), fr = IU(i + 1, j, k), fd = IV(i, j, k), fu = IV(i, j + 1, k), fb = IW(i, j, k), ff = IW(i, j, k + 1);
                float div = (_u[fr] - _u[fl]) / HX + (_v[fu] - _v[fd]) / HY + (_w[ff] - _w[fb]) / HZ;
                // Correção da pressão nesta célula (Gauss-Seidel com sobre-relaxação), mexendo só nas faces livres
                float diag = 0;
                if (!_fu[fl]) diag += ix2; if (!_fu[fr]) diag += ix2;
                if (!_fv[fd]) diag += iy2; if (!_fv[fu]) diag += iy2;
                if (!_fw[fb]) diag += iz2; if (!_fw[ff]) diag += iz2;
                if (diag <= 0) continue;
                float dq = -omega * div / diag;
                _q[c] += dq;
                if (!_fu[fl]) _u[fl] -= dq / HX; if (!_fu[fr]) _u[fr] += dq / HX;
                if (!_fv[fd]) _v[fd] -= dq / HY; if (!_fv[fu]) _v[fu] += dq / HY;
                if (!_fw[fb]) _w[fb] -= dq / HZ; if (!_fw[ff]) _w[ff] += dq / HZ;
            }
        }
        // Resto da divergência (deve ficar perto de zero)
        float maxDiv = 0;
        for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int c = C(i, j, k); if (_solid[c] != 0) continue;
            float div = (_u[IU(i + 1, j, k)] - _u[IU(i, j, k)]) / HX + (_v[IV(i, j + 1, k)] - _v[IV(i, j, k)]) / HY + (_w[IW(i, j, k + 1)] - _w[IW(i, j, k)]) / HZ;
            maxDiv = Math.Max(maxDiv, Math.Abs(div));
        }
        MaxDivergence = maxDiv;
        _pScale = Rho * 1e-6f / dt;   // q (mm²/s) → Pa
    }
    float _pScale = 1;
    /// <summary>Voltas do cálculo da pressão por passo (mais = mais exato e mais lento).</summary>
    public int Iterations { get; set; } = 30;

    Vector3 Back(Vector3 p, float dt)
    {
        // Volta pelo caminho (Runge-Kutta de 2ª ordem)
        var v1 = Velocity(p);
        var mid = p - v1 * (dt * 0.5f);
        return p - Velocity(mid) * dt;
    }

    // ---------------- Leitura do campo ----------------

    Vector3 Vel0(Vector3 p) => new(SampleU(_u0, p), SampleV(_v0, p), SampleW(_w0, p));
    public Vector3 Velocity(Vector3 p) => new(SampleU(_u, p), SampleV(_v, p), SampleW(_w, p));

    float SampleU(float[] a, Vector3 p) => Tri(a, p.X / HX, p.Y / HY - 0.5f, p.Z / HZ - 0.5f, NX + 1, NY, NZ);
    float SampleV(float[] a, Vector3 p) => Tri(a, p.X / HX - 0.5f, p.Y / HY, p.Z / HZ - 0.5f, NX, NY + 1, NZ);
    float SampleW(float[] a, Vector3 p) => Tri(a, p.X / HX - 0.5f, p.Y / HY - 0.5f, p.Z / HZ, NX, NY, NZ + 1);
    float SampleC(float[] a, Vector3 p) => Tri(a, p.X / HX - 0.5f, p.Y / HY - 0.5f, p.Z / HZ - 0.5f, NX, NY, NZ);

    static float Tri(float[] a, float x, float y, float z, int nx, int ny, int nz)
    {
        x = Math.Clamp(x, 0, nx - 1.001f); y = Math.Clamp(y, 0, ny - 1.001f); z = Math.Clamp(z, 0, nz - 1.001f);
        int i = (int)x, j = (int)y, k = (int)z;
        float fx = x - i, fy = y - j, fz = z - k;
        int Ix(int ii, int jj, int kk) => (kk * ny + jj) * nx + ii;
        int i1 = Math.Min(i + 1, nx - 1), j1 = Math.Min(j + 1, ny - 1), k1 = Math.Min(k + 1, nz - 1);
        float c00 = a[Ix(i, j, k)] * (1 - fx) + a[Ix(i1, j, k)] * fx;
        float c10 = a[Ix(i, j1, k)] * (1 - fx) + a[Ix(i1, j1, k)] * fx;
        float c01 = a[Ix(i, j, k1)] * (1 - fx) + a[Ix(i1, j, k1)] * fx;
        float c11 = a[Ix(i, j1, k1)] * (1 - fx) + a[Ix(i1, j1, k1)] * fx;
        return (c00 * (1 - fy) + c10 * fy) * (1 - fz) + (c01 * (1 - fy) + c11 * fy) * fz;
    }

    public float Temperature(Vector3 p) => SampleC(_t, p);
    public float TempAt(int i, int j, int k) => _t[C(i, j, k)];
    public bool IsSolid(int i, int j, int k) => _solid[C(i, j, k)] != 0;
    public bool IsSolidAt(Vector3 p)
    {
        int i = (int)(p.X / HX), j = (int)(p.Y / HY), k = (int)(p.Z / HZ);
        return i < 0 || j < 0 || k < 0 || i >= NX || j >= NY || k >= NZ || _solid[C(i, j, k)] != 0;
    }

    /// <summary>Pressão em relação ao quarto (Pa): a média do equilíbrio + a variação local da simulação.</summary>
    public float PressureAt(int i, int j, int k) => MeanPa + (_q[C(i, j, k)] - _qMean) * _pScale;
    float _qMean;
    /// <summary>Atualiza a média da pressão (chamar antes de ler várias vezes).</summary>
    public void RefreshPressureMean()
    {
        double s = 0; int n = 0;
        for (int c = 0; c < _q.Length; c++) if (_solid[c] == 0) { s += _q[c]; n++; }
        _qMean = n > 0 ? (float)(s / n) : 0;
    }
}
