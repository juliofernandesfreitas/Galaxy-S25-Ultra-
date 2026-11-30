using System.Numerics;

namespace ControleVentoinhas;

// Arquivo compartilhado com o aplicativo do celular. Sem WinForms nem MAUI.

/// <summary>
/// Simulação do ar dentro do gabinete (dinâmica dos fluidos): equações de Navier-Stokes incompressíveis
/// numa grade 3D (grade deslocada "MAC"): advecção MacCormack (2ª ordem, com limitador), projeção de pressão
/// (conservação de massa), turbulência por LES (modelo de Smagorinsky: os redemoinhos menores que a grade
/// viram viscosidade turbulenta) e a equação da energia para a temperatura (advecção + fontes de calor +
/// empuxo de Boussinesq: ar quente sobe). As ventoinhas também giram o ar (redemoinho na saída).
///
/// Condições de contorno:
/// - Ventoinhas do gabinete e frestas: vazão imposta nas faces da chapa. A vazão de cada uma vem do ponto
///   de operação da curva pressão × vazão (<see cref="AirflowModel"/>), que equilibra o ar que entra e sai.
/// - Ventoinha do cooler e da placa de vídeo: vazão imposta dentro do gabinete (empurram o ar, não criam ar).
/// - Peças sólidas (fonte, HD, placa de vídeo, memórias): parede (ar não atravessa).
/// - Aletas do cooler e dissipador da placa de vídeo: meio poroso (freiam o ar de lado, deixam passar
///   na direção das aletas) e recebem o calor (watts) da CPU e da GPU.
///
/// Aproximações (para rodar ao vivo): grade de 1,5 a 2,5 cm (o que é menor entra pelo modelo de turbulência),
/// aletas como meio poroso e o tempo da animação em câmera lenta.
/// Unidades: mm, mm/s, °C, Pa.
/// </summary>
public sealed class CaseFluid
{
    public const float LX = 420, LY = 440, LZ = 200;
    const float Rho = 1.12f, Cp = 1005f;                 // ar a ~30 °C e ~750 m
    const float MmPerCfm = 471947.4f;                     // 1 CFM = 471 947 mm³/s
    const float G = 9810f;                                // mm/s²
    const float NuAir = 16f;                              // viscosidade cinemática do ar (mm²/s)
    const float Cs = 0.17f;                               // constante de Smagorinsky
    const float SwirlRatio = 0.35f;                       // velocidade de giro / velocidade axial na saída de uma ventoinha

    public readonly int NX, NY, NZ;
    public readonly float HX, HY, HZ;
    readonly float[] _u, _v, _w, _u0, _v0, _w0, _uh, _vh, _wh;
    readonly float[] _nut;                                // viscosidade turbulenta (Smagorinsky) por célula, mm²/s
    readonly List<(int comp, int idx, float target)> _swirl = new();   // giro do ar na saída das ventoinhas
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
    /// <summary>Maior velocidade do ar na grade no último passo (mm/s): limita o tamanho do passo (CFL).</summary>
    public float MaxSpeed { get; private set; } = 1;
    /// <summary>Menor lado de célula (mm).</summary>
    public float MinCell => Math.Min(HX, Math.Min(HY, HZ));
    /// <summary>Entradas de ar (posição, vazão em mm³/s, se é fresta) para soltar partículas.</summary>
    public IReadOnlyList<(Vector3 pos, float flux, bool leak)> Inlets => _inlets;
    string _key = "", _geo = "";

    public CaseFluid(float cellMm = 15)
    {
        NX = (int)MathF.Ceiling(LX / cellMm); NY = (int)MathF.Ceiling(LY / cellMm); NZ = (int)MathF.Ceiling(LZ / cellMm);
        HX = LX / NX; HY = LY / NY; HZ = LZ / NZ;
        int nc = NX * NY * NZ;
        _u = new float[(NX + 1) * NY * NZ]; _u0 = new float[_u.Length]; _uh = new float[_u.Length]; _fu = new bool[_u.Length];
        _v = new float[NX * (NY + 1) * NZ]; _v0 = new float[_v.Length]; _vh = new float[_v.Length]; _fv = new bool[_v.Length];
        _w = new float[NX * NY * (NZ + 1)]; _w0 = new float[_w.Length]; _wh = new float[_w.Length]; _fw = new bool[_w.Length];
        _nut = new float[NX * NY * NZ];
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
        _swirl.Clear();
        _assigned.Clear();
        Array.Fill(_drag, Vector3.Zero);
        _inlets.Clear();

        // Peças sólidas (mesmas medidas do desenho 3D)
        Solid(6, 3, 26, 156, 89, 176);          // fonte PK-550
        Solid(170, 3, 50, 317, 29, 152);        // HD 3,5"
        Solid(204, 29, 72, 304, 36, 142);       // SSD 2,5" em cima do HD
        SolidPrism(new (float, float)[] { (318, 0), (396, 0), (396, 112), (364, 112) }, 28, 199);   // tampa inclinada do HD
        Solid(200, 272, 0, 230, 404, 40);       // memórias
        Solid(28, 322, 0, 64, 421, 36);         // tampa do I/O
        Solid(64, 402, 0, 188, 418, 28);        // dissipador do VRM (em cima)
        Solid(30, 296, 0, 50, 400, 28);         // dissipador do VRM (do lado)
        if (hasGpu)
        {
            Solid(4, 232, 8, 244, 237, 118);    // PCB da placa de vídeo
            // Dissipador: aletas em pé, uma atrás da outra ao longo da placa (o ar sobe e sai de lado)
            Porous(4, 197, 10, 244, 231, 116, new Vector3(300, 40, 30));
        }
        // Torre do cooler: aletas paralelas à placa-mãe (empilhadas na direção do vidro):
        // o ar passa de frente para trás (e um pouco para cima/baixo), mas não atravessa as aletas
        Porous(124, 255, 12, 174, 405, 131, new Vector3(25, 40, 400));

        // Paredes: toda face da borda e toda face encostada numa peça sólida fica parada (0)
        for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i <= NX; i++)
            _fu[IU(i, j, k)] = i == 0 || i == NX || _solid[C(i - 1, j, k)] != 0 || _solid[C(i, j, k)] != 0;
        for (int k = 0; k < NZ; k++) for (int j = 0; j <= NY; j++) for (int i = 0; i < NX; i++)
            _fv[IV(i, j, k)] = j == 0 || j == NY || _solid[C(i, j - 1, k)] != 0 || _solid[C(i, j, k)] != 0;
        for (int k = 0; k <= NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i < NX; i++)
            _fw[IW(i, j, k)] = k == 0 || k == NZ || _solid[C(i, j, k - 1)] != 0 || _solid[C(i, j, k)] != 0;
        if (first) { Array.Clear(_u); Array.Clear(_v); Array.Clear(_w); Array.Clear(_q); Array.Fill(_t, Ambient); }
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
            float applied = SetFaces(faces, flux, sign, f.Intake, false, f.Intake ? null : outlets);
            if (f.Intake) inFlux += applied; else outFlux += applied;
            if (f.Intake)
            {
                float vAx = flux / (MathF.PI * (r * r - hub * hub));
                switch (f.Side)
                {
                    case CaseSide.Frente: AddSwirl(0, NX - 1, (1 - f.Pos) * LY, LZ / 2, r, vAx); break;
                    case CaseSide.Tras: AddSwirl(0, 0, (1 - f.Pos) * LY, LZ / 2, r, vAx); break;
                    case CaseSide.Fundo: AddSwirl(1, 0, f.Pos * LX, LZ / 2, r, vAx); break;
                    default: AddSwirl(1, NY - 1, f.Pos * LX, LZ / 2, r, vAx); break;
                }
            }
        }
        // Frestas (sem filtro): o que falta para fechar a conta entra (ou sai) por elas
        if (Math.Abs(air.LeakCfm) >= 0.05f)
        {
            bool inward = air.LeakCfm > 0;
            float total = Math.Abs(air.LeakCfm) * MmPerCfm;
            var g = ChassisScene.Gaps;
            var regions = new[]
            {
                RectX(0, 104, 199, 16, 124),     // 7 tampas de slot PCI
                RectX(0, 89, 104, 20, 180),      // grade traseira (entre a fonte e os slots)
                RectY(NY, 360, 415, 10, 190),    // topo aberto na frente
                RectY(0, 240, 316, 152, 196),    // furos do chão
            };
            float applied = 0;
            for (int n = 0; n < regions.Length; n++)
            {
                bool atMax = n == 2;
                float sign = inward ? (atMax ? -1 : 1) : (atMax ? 1 : -1);
                applied += SetFaces(regions[n], total * g[n].share, sign, inward, true, inward ? null : outlets);
            }
            if (inward) inFlux += applied; else outFlux += applied;
        }
        // Massa: o que entra tem que sair (acerta a sobra de arredondamento nas saídas). Conta só o que foi
        // de fato colocado na grade (face encostada em peça ou já usada por outra entrada não conta).
        _qScale = outFlux > 0 && inFlux > 0 ? inFlux / outFlux : 1;
        foreach (var (comp, idx, _) in outlets)
            if (comp == 0) _u[idx] *= _qScale; else _v[idx] *= _qScale;

        // Ventoinhas internas: cooler (empurra para trás, através das aletas) e placa de vídeo (sopra para cima, no dissipador)
        if (cpuFanRpm is float cr && cr > 50)
        {
            float flux = Math.Clamp(62f * cr / 1500f, 0, 90) * MmPerCfm;          // ventoinha de 120 mm de cooler: ~62 CFM a 1500 RPM
            int iPlane = (int)MathF.Round(186.5f / HX);
            SetFaces(DiskX(iPlane, 330, 71, 15, 56), flux, -1, false, false, null);
            AddSwirl(0, iPlane - 1, 330, 71, 56, flux / (MathF.PI * (56 * 56 - 15 * 15)));
        }
        if (hasGpu && gpuFanRpm is float gr && gr > 50)
        {
            float flux = Math.Clamp(18f * gr / 2000f, 0, 30) * MmPerCfm;          // cada ventoinha de ~80 mm: ~18 CFM a 2000 RPM
            int jPlane = (int)MathF.Round(197 / HY);
            foreach (var gx in new[] { 70f, 175f })
            {
                SetFaces(DiskY(jPlane, gx, 63, 10, 38), flux, 1, false, false, null);
                AddSwirl(1, jPlane, gx, 63, 38, flux / (MathF.PI * (38 * 38 - 10 * 10)));
            }
        }

        // Matriz da pressão só depois de marcar todas as faces impostas (paredes, ventoinhas, frestas)
        BuildPressureMatrix();

        // Calor: CPU no cooler, GPU no dissipador; o resto (placa, VRM, memórias, HD) perto de cada peça
        Heat(124, 255, 12, 174, 405, 131, cpuW);
        if (hasGpu) Heat(4, 197, 10, 244, 231, 116, gpuW);
        Heat(28, 296, 0, 188, 421, 34, otherW * 0.3f);
        Heat(28, 116, 0, 272, 421, 20, otherW * 0.45f);
        Heat(196, 268, 0, 236, 408, 44, otherW * 0.1f);
        Heat(170, 29, 50, 317, 50, 152, otherW * 0.15f);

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

    void SolidPrism((float x, float y)[] prof, float z0, float z1)
    {
        float x0 = prof.Min(q => q.x), x1 = prof.Max(q => q.x), y0 = prof.Min(q => q.y), y1 = prof.Max(q => q.y);
        ForCells(x0, y0, z0, x1, y1, z1, c =>
        {
            int i = c % NX, j = c / NX % NY;
            float x = (i + 0.5f) * HX, y = (j + 0.5f) * HY;
            bool inside = false;
            for (int a = 0, b = prof.Length - 1; a < prof.Length; b = a++)
                if ((prof[a].y > y) != (prof[b].y > y) && x < (prof[b].x - prof[a].x) * (y - prof[a].y) / (prof[b].y - prof[a].y) + prof[a].x) inside = !inside;
            if (inside) _solid[c] = 1;
        });
    }

    /// <summary>
    /// Giro do ar logo depois de uma ventoinha (as pás empurram o ar para a frente e também de lado).
    /// axis 0 = ventoinha em pé (eixo X), 1 = deitada (eixo Y); plane = camada de células logo depois dela.
    /// </summary>
    void AddSwirl(int axis, int plane, float c1, float c2, float r, float vAxial)
    {
        float vt = vAxial * SwirlRatio;
        if (axis == 0)
        {
            int i = Math.Clamp(plane, 0, NX - 1);
            for (int k = 1; k < NZ; k++) for (int j = 1; j < NY; j++)
            {
                // Face v (de baixo da célula) e face w (de trás da célula)
                float yv = j * HY, zv = (k + 0.5f) * HZ, yw = (j + 0.5f) * HY, zw = k * HZ;
                float dv = MathF.Sqrt((yv - c1) * (yv - c1) + (zv - c2) * (zv - c2));
                float dw = MathF.Sqrt((yw - c1) * (yw - c1) + (zw - c2) * (zw - c2));
                // tangente (eixo X): t = (−dz, dy)/d → v = −dz, w = +dy
                if (dv > 8 && dv < r && !_fv[IV(i, j, k)]) _swirl.Add((1, IV(i, j, k), -vt * (zv - c2) / r));
                if (dw > 8 && dw < r && !_fw[IW(i, j, k)]) _swirl.Add((2, IW(i, j, k), vt * (yw - c1) / r));
            }
        }
        else
        {
            int j = Math.Clamp(plane, 0, NY - 1);
            for (int k = 1; k < NZ; k++) for (int i = 1; i < NX; i++)
            {
                float xu = i * HX, zu = (k + 0.5f) * HZ, xw = (i + 0.5f) * HX, zw = k * HZ;
                float du = MathF.Sqrt((xu - c1) * (xu - c1) + (zu - c2) * (zu - c2));
                float dw = MathF.Sqrt((xw - c1) * (xw - c1) + (zw - c2) * (zw - c2));
                if (du > 8 && du < r && !_fu[IU(i, j, k)]) _swirl.Add((0, IU(i, j, k), vt * (zu - c2) / r));
                if (dw > 8 && dw < r && !_fw[IW(i, j, k)]) _swirl.Add((2, IW(i, j, k), -vt * (xw - c1) / r));
            }
        }
    }

    void ForCells(float x0, float y0, float z0, float x1, float y1, float z1, Action<int> a)
    {
        // Peça mais fina que uma célula: pega a célula do meio dela (senão ela "some" da grade)
        if (x1 - x0 < HX) { float m = (x0 + x1) / 2; x0 = x1 = (MathF.Floor(m / HX) + 0.5f) * HX; }
        if (y1 - y0 < HY) { float m = (y0 + y1) / 2; y0 = y1 = (MathF.Floor(m / HY) + 0.5f) * HY; }
        if (z1 - z0 < HZ) { float m = (z0 + z1) / 2; z0 = z1 = (MathF.Floor(m / HZ) + 0.5f) * HZ; }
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

    readonly HashSet<long> _assigned = new();

    /// <summary>Impõe a vazão (mm³/s) dividida igualmente pelas faces livres do disco. Devolve a vazão colocada.</summary>
    float SetFaces(List<(int comp, int idx, float area, Vector3 at)> faces, float flux, float sign, bool inlet, bool leak,
        List<(int comp, int idx, float sign)>? outlets)
    {
        // Numa face encostada numa peça sólida o ar não passa (uma ventoinha não tira ar de dentro de uma peça:
        // isso criaria ar do nada e a pressão não fecharia). Face já usada por outra entrada/saída também não.
        // A vazão total fica nas faces que sobram.
        var ok = faces.Where(f => !TouchesSolid(f.comp, f.idx) && !_assigned.Contains(((long)f.comp << 32) | (uint)f.idx)).ToList();
        if (ok.Count == 0) return 0;
        float area = ok.Sum(f => f.area);
        float vel = flux / area * sign;
        foreach (var f in ok)
        {
            _assigned.Add(((long)f.comp << 32) | (uint)f.idx);
            if (f.comp == 0) { _u[f.idx] = vel; _fu[f.idx] = true; } else { _v[f.idx] = vel; _fv[f.idx] = true; }
            outlets?.Add((f.comp, f.idx, sign));
            if (inlet)
            {
                _inlets.Add((f.at, flux * f.area / area, leak));
                int cell = FaceCell(f.comp, f.idx, sign);
                if (cell >= 0) _inflowCell[cell] = true;
            }
        }
        return flux;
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

        // 2) Advecção da velocidade (MacCormack: vai e volta pelo caminho do ar e corrige o erro; com limitador)
        Array.Copy(_u, _u0, _u.Length); Array.Copy(_v, _v0, _v.Length); Array.Copy(_w, _w0, _w.Length);
        Array.Copy(_u, _uh, _u.Length); Array.Copy(_v, _vh, _v.Length); Array.Copy(_w, _wh, _w.Length);
        for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 1; i < NX; i++)
        {
            int f = IU(i, j, k); if (_fu[f]) continue;
            var p = new Vector3(i * HX, (j + 0.5f) * HY, (k + 0.5f) * HZ);
            _uh[f] = SampleU(_u0, p - Vel0(p) * dt);
        }
        for (int k = 0; k < NZ; k++) for (int j = 1; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int f = IV(i, j, k); if (_fv[f]) continue;
            var p = new Vector3((i + 0.5f) * HX, j * HY, (k + 0.5f) * HZ);
            _vh[f] = SampleV(_v0, p - Vel0(p) * dt);
        }
        for (int k = 1; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int f = IW(i, j, k); if (_fw[f]) continue;
            var p = new Vector3((i + 0.5f) * HX, (j + 0.5f) * HY, k * HZ);
            _wh[f] = SampleW(_w0, p - Vel0(p) * dt);
        }
        for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 1; i < NX; i++)
        {
            int f = IU(i, j, k); if (_fu[f]) continue;
            var p = new Vector3(i * HX, (j + 0.5f) * HY, (k + 0.5f) * HZ);
            var vel = Vel0(p);
            float back = SampleU(_uh, p + vel * dt);
            var (lo, hi) = MinMax(_u0, (p.X - vel.X * dt) / HX, (p.Y - vel.Y * dt) / HY - 0.5f, (p.Z - vel.Z * dt) / HZ - 0.5f, NX + 1, NY, NZ);
            _u[f] = Math.Clamp(_uh[f] + 0.5f * (_u0[f] - back), lo, hi);
        }
        for (int k = 0; k < NZ; k++) for (int j = 1; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int f = IV(i, j, k); if (_fv[f]) continue;
            var p = new Vector3((i + 0.5f) * HX, j * HY, (k + 0.5f) * HZ);
            var vel = Vel0(p);
            float back = SampleV(_vh, p + vel * dt);
            var (lo, hi) = MinMax(_v0, (p.X - vel.X * dt) / HX - 0.5f, (p.Y - vel.Y * dt) / HY, (p.Z - vel.Z * dt) / HZ - 0.5f, NX, NY + 1, NZ);
            _v[f] = Math.Clamp(_vh[f] + 0.5f * (_v0[f] - back), lo, hi);
        }
        for (int k = 1; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int f = IW(i, j, k); if (_fw[f]) continue;
            var p = new Vector3((i + 0.5f) * HX, (j + 0.5f) * HY, k * HZ);
            var vel = Vel0(p);
            float back = SampleW(_wh, p + vel * dt);
            var (lo, hi) = MinMax(_w0, (p.X - vel.X * dt) / HX - 0.5f, (p.Y - vel.Y * dt) / HY - 0.5f, (p.Z - vel.Z * dt) / HZ, NX, NY, NZ + 1);
            _w[f] = Math.Clamp(_wh[f] + 0.5f * (_w0[f] - back), lo, hi);
        }

        // 2b) Viscosidade: a do ar + a turbulenta (LES, Smagorinsky: νt = (Cs·Δ)²·|S|)
        Viscosity(dt);

        // 2c) Giro do ar na saída das ventoinhas (as pás empurram de lado também)
        float relax = Math.Min(1, dt * 40);
        foreach (var (comp, idx, target) in _swirl)
        {
            var a = comp == 0 ? _u : comp == 1 ? _v : _w;
            a[idx] += (target - a[idx]) * relax;
        }

        // 3) Projeção: acha a pressão que deixa o fluxo sem divergência (massa conservada)
        Project(dt);

        // 4) Energia (volumes finitos, "upwind"): o calor que sai de uma célula entra exatamente na vizinha,
        //    então a conta fecha: no regime, ar que sai = ambiente + W / (ρ·cp·vazão). Peças somam o calor delas.
        float vmax = 1;
        for (int f = 0; f < _u.Length; f++) vmax = Math.Max(vmax, Math.Abs(_u[f]));
        for (int f = 0; f < _v.Length; f++) vmax = Math.Max(vmax, Math.Abs(_v[f]));
        for (int f = 0; f < _w.Length; f++) vmax = Math.Max(vmax, Math.Abs(_w[f]));
        MaxSpeed = vmax;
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

    void Viscosity(float dt)
    {
        float delta = MathF.Cbrt(HX * HY * HZ), l2 = (Cs * delta) * (Cs * delta);
        float nuMax = 0;
        for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int c = C(i, j, k);
            if (_solid[c] != 0) { _nut[c] = 0; continue; }
            // Tensor da taxa de deformação S (derivadas da velocidade no centro da célula)
            float dudx = (_u[IU(i + 1, j, k)] - _u[IU(i, j, k)]) / HX;
            float dvdy = (_v[IV(i, j + 1, k)] - _v[IV(i, j, k)]) / HY;
            float dwdz = (_w[IW(i, j, k + 1)] - _w[IW(i, j, k)]) / HZ;
            int im = Math.Max(i - 1, 0), ip = Math.Min(i + 1, NX - 1), jm = Math.Max(j - 1, 0), jp = Math.Min(j + 1, NY - 1), km = Math.Max(k - 1, 0), kp = Math.Min(k + 1, NZ - 1);
            float dx2 = (ip - im) * HX, dy2 = (jp - jm) * HY, dz2 = (kp - km) * HZ;
            float dudy = dy2 > 0 ? (UC(i, jp, k) - UC(i, jm, k)) / dy2 : 0, dudz = dz2 > 0 ? (UC(i, j, kp) - UC(i, j, km)) / dz2 : 0;
            float dvdx = dx2 > 0 ? (VC(ip, j, k) - VC(im, j, k)) / dx2 : 0, dvdz = dz2 > 0 ? (VC(i, j, kp) - VC(i, j, km)) / dz2 : 0;
            float dwdx = dx2 > 0 ? (WC(ip, j, k) - WC(im, j, k)) / dx2 : 0, dwdy = dy2 > 0 ? (WC(i, jp, k) - WC(i, jm, k)) / dy2 : 0;
            float sxy = 0.5f * (dudy + dvdx), sxz = 0.5f * (dudz + dwdx), syz = 0.5f * (dvdz + dwdy);
            float s2 = dudx * dudx + dvdy * dvdy + dwdz * dwdz + 2 * (sxy * sxy + sxz * sxz + syz * syz);
            _nut[c] = l2 * MathF.Sqrt(2 * s2);
            nuMax = Math.Max(nuMax, _nut[c]);
        }
        NuTurbMax = nuMax;
        // Difusão explícita (estável: ν·dt·(2/hx²+2/hy²+2/hz²) fica bem abaixo de 1)
        float ix2 = 1 / (HX * HX), iy2 = 1 / (HY * HY), iz2 = 1 / (HZ * HZ);
        float lim = 0.9f / (dt * 2 * (ix2 + iy2 + iz2));
        Array.Copy(_u, _u0, _u.Length); Array.Copy(_v, _v0, _v.Length); Array.Copy(_w, _w0, _w.Length);
        for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 1; i < NX; i++)
        {
            int f = IU(i, j, k); if (_fu[f]) continue;
            float nu = Math.Min(lim, NuAir + 0.5f * (_nut[C(i - 1, j, k)] + _nut[C(i, j, k)]));
            float c0 = _u0[f];
            float lap = (_u0[IU(i - 1, j, k)] + _u0[IU(i + 1, j, k)] - 2 * c0) * ix2
                      + ((j > 0 ? _u0[IU(i, j - 1, k)] : c0) + (j < NY - 1 ? _u0[IU(i, j + 1, k)] : c0) - 2 * c0) * iy2
                      + ((k > 0 ? _u0[IU(i, j, k - 1)] : c0) + (k < NZ - 1 ? _u0[IU(i, j, k + 1)] : c0) - 2 * c0) * iz2;
            _u[f] = c0 + dt * nu * lap;
        }
        for (int k = 0; k < NZ; k++) for (int j = 1; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int f = IV(i, j, k); if (_fv[f]) continue;
            float nu = Math.Min(lim, NuAir + 0.5f * (_nut[C(i, j - 1, k)] + _nut[C(i, j, k)]));
            float c0 = _v0[f];
            float lap = ((i > 0 ? _v0[IV(i - 1, j, k)] : c0) + (i < NX - 1 ? _v0[IV(i + 1, j, k)] : c0) - 2 * c0) * ix2
                      + (_v0[IV(i, j - 1, k)] + _v0[IV(i, j + 1, k)] - 2 * c0) * iy2
                      + ((k > 0 ? _v0[IV(i, j, k - 1)] : c0) + (k < NZ - 1 ? _v0[IV(i, j, k + 1)] : c0) - 2 * c0) * iz2;
            _v[f] = c0 + dt * nu * lap;
        }
        for (int k = 1; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int f = IW(i, j, k); if (_fw[f]) continue;
            float nu = Math.Min(lim, NuAir + 0.5f * (_nut[C(i, j, k - 1)] + _nut[C(i, j, k)]));
            float c0 = _w0[f];
            float lap = ((i > 0 ? _w0[IW(i - 1, j, k)] : c0) + (i < NX - 1 ? _w0[IW(i + 1, j, k)] : c0) - 2 * c0) * ix2
                      + ((j > 0 ? _w0[IW(i, j - 1, k)] : c0) + (j < NY - 1 ? _w0[IW(i, j + 1, k)] : c0) - 2 * c0) * iy2
                      + (_w0[IW(i, j, k - 1)] + _w0[IW(i, j, k + 1)] - 2 * c0) * iz2;
            _w[f] = c0 + dt * nu * lap;
        }
    }

    // Velocidade no centro da célula (média das duas faces)
    float UC(int i, int j, int k) => 0.5f * (_u[IU(i, j, k)] + _u[IU(i + 1, j, k)]);
    float VC(int i, int j, int k) => 0.5f * (_v[IV(i, j, k)] + _v[IV(i, j + 1, k)]);
    float WC(int i, int j, int k) => 0.5f * (_w[IW(i, j, k)] + _w[IW(i, j, k + 1)]);

    /// <summary>Maior viscosidade turbulenta do último passo (mm²/s).</summary>
    public float NuTurbMax { get; private set; }

    /// <summary>Vorticidade (rotação do ar, 1/s) num ponto: mostra onde estão os redemoinhos.</summary>
    public Vector3 Vorticity(Vector3 p)
    {
        const float e = 6;
        var dx = new Vector3(e, 0, 0); var dy = new Vector3(0, e, 0); var dz = new Vector3(0, 0, e);
        var vxp = Velocity(p + dx); var vxm = Velocity(p - dx);
        var vyp = Velocity(p + dy); var vym = Velocity(p - dy);
        var vzp = Velocity(p + dz); var vzm = Velocity(p - dz);
        float i2 = 1 / (2 * e);
        return new((vyp.Z - vym.Z - (vzp.Y - vzm.Y)) * i2, (vzp.X - vzm.X - (vxp.Z - vxm.Z)) * i2, (vxp.Y - vxm.Y - (vyp.X - vym.X)) * i2);
    }

    /// <summary>Pressão (Pa, em relação ao quarto) num ponto qualquer.</summary>
    public float PressureAtPoint(Vector3 p) => MeanPa + (SampleC(_q, p) - _qMean) * _pScale;

    static (float lo, float hi) MinMax(float[] a, float x, float y, float z, int nx, int ny, int nz)
    {
        x = Math.Clamp(x, 0, nx - 1.001f); y = Math.Clamp(y, 0, ny - 1.001f); z = Math.Clamp(z, 0, nz - 1.001f);
        int i = (int)x, j = (int)y, k = (int)z;
        int i1 = Math.Min(i + 1, nx - 1), j1 = Math.Min(j + 1, ny - 1), k1 = Math.Min(k + 1, nz - 1);
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var kk in stackalloc[] { k, k1 })
            foreach (var jj in stackalloc[] { j, j1 })
                foreach (var ii in stackalloc[] { i, i1 })
                {
                    float v = a[(kk * ny + jj) * nx + ii];
                    if (v < lo) lo = v; if (v > hi) hi = v;
                }
        return (lo, hi);
    }

    // ---------------- Pressão (projeção) ----------------
    // Sistema A·q = −div(u*): A = laplaciano só pelas faces livres (paredes e peças não deixam o ar passar).
    // Resolvido por gradiente conjugado com pré-condicionador MIC(0) até a divergência ficar ~0 (massa conservada
    // de verdade em todo passo), começando da pressão do passo anterior (converge em poucas voltas).
    float[] _adiag = Array.Empty<float>(), _ax = Array.Empty<float>(), _ay = Array.Empty<float>(), _az = Array.Empty<float>(), _prec = Array.Empty<float>();
    float[] _pr = Array.Empty<float>(), _pz = Array.Empty<float>(), _ps = Array.Empty<float>(), _pb = Array.Empty<float>();
    /// <summary>Voltas do gradiente conjugado no último passo.</summary>
    public int PressureIterations { get; private set; }

    void BuildPressureMatrix()
    {
        int n = NX * NY * NZ;
        if (_adiag.Length != n)
        {
            _adiag = new float[n]; _ax = new float[n]; _ay = new float[n]; _az = new float[n]; _prec = new float[n];
            _pr = new float[n]; _pz = new float[n]; _ps = new float[n]; _pb = new float[n];
        }
        float ix2 = 1 / (HX * HX), iy2 = 1 / (HY * HY), iz2 = 1 / (HZ * HZ);
        for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int c = C(i, j, k);
            _adiag[c] = _ax[c] = _ay[c] = _az[c] = 0;
            if (_solid[c] != 0) continue;
            float d = 0;
            if (!_fu[IU(i, j, k)]) d += ix2; if (!_fu[IU(i + 1, j, k)]) d += ix2;
            if (!_fv[IV(i, j, k)]) d += iy2; if (!_fv[IV(i, j + 1, k)]) d += iy2;
            if (!_fw[IW(i, j, k)]) d += iz2; if (!_fw[IW(i, j, k + 1)]) d += iz2;
            _adiag[c] = d;
            if (i < NX - 1 && !_fu[IU(i + 1, j, k)]) _ax[c] = -ix2;
            if (j < NY - 1 && !_fv[IV(i, j + 1, k)]) _ay[c] = -iy2;
            if (k < NZ - 1 && !_fw[IW(i, j, k + 1)]) _az[c] = -iz2;
        }
        // MIC(0) (Bridson): fatoração incompleta modificada
        const float tau = 0.97f, safety = 0.25f;
        int sx = 1, sy = NX, sz = NX * NY;
        for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int c = C(i, j, k);
            _prec[c] = 0;
            float ad = _adiag[c];
            if (ad <= 0) continue;
            float e = ad;
            if (i > 0) { int m = c - sx; float a = _ax[m] * _prec[m]; e -= a * a + tau * _ax[m] * (_ay[m] + _az[m]) * _prec[m] * _prec[m]; }
            if (j > 0) { int m = c - sy; float a = _ay[m] * _prec[m]; e -= a * a + tau * _ay[m] * (_ax[m] + _az[m]) * _prec[m] * _prec[m]; }
            if (k > 0) { int m = c - sz; float a = _az[m] * _prec[m]; e -= a * a + tau * _az[m] * (_ax[m] + _ay[m]) * _prec[m] * _prec[m]; }
            if (e < safety * ad) e = ad;
            _prec[c] = 1 / MathF.Sqrt(e);
        }
    }

    void ApplyA(float[] x, float[] y)
    {
        int sx = 1, sy = NX, sz = NX * NY;
        for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int c = C(i, j, k);
            if (_adiag[c] <= 0) { y[c] = 0; continue; }
            float v = _adiag[c] * x[c];
            if (i < NX - 1) v += _ax[c] * x[c + sx]; if (i > 0) v += _ax[c - sx] * x[c - sx];
            if (j < NY - 1) v += _ay[c] * x[c + sy]; if (j > 0) v += _ay[c - sy] * x[c - sy];
            if (k < NZ - 1) v += _az[c] * x[c + sz]; if (k > 0) v += _az[c - sz] * x[c - sz];
            y[c] = v;
        }
    }

    void ApplyPrecon(float[] r, float[] z)
    {
        int sx = 1, sy = NX, sz = NX * NY, n = _adiag.Length;
        // L·q = r (q guardado em z)
        for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int c = C(i, j, k);
            if (_adiag[c] <= 0) { z[c] = 0; continue; }
            float t = r[c];
            if (i > 0) { int m = c - sx; t -= _ax[m] * _prec[m] * z[m]; }
            if (j > 0) { int m = c - sy; t -= _ay[m] * _prec[m] * z[m]; }
            if (k > 0) { int m = c - sz; t -= _az[m] * _prec[m] * z[m]; }
            z[c] = t * _prec[c];
        }
        // Lᵀ·z = q
        for (int k = NZ - 1; k >= 0; k--) for (int j = NY - 1; j >= 0; j--) for (int i = NX - 1; i >= 0; i--)
        {
            int c = C(i, j, k);
            if (_adiag[c] <= 0) continue;
            float t = z[c];
            if (i < NX - 1) t -= _ax[c] * _prec[c] * z[c + sx];
            if (j < NY - 1) t -= _ay[c] * _prec[c] * z[c + sy];
            if (k < NZ - 1) t -= _az[c] * _prec[c] * z[c + sz];
            z[c] = t * _prec[c];
        }
    }

    double Dot(float[] a, float[] b)
    {
        double s = 0;
        for (int c = 0; c < a.Length; c++) s += a[c] * b[c];
        return s;
    }

    static float MaxAbs(float[] a)
    {
        float m = 0;
        for (int c = 0; c < a.Length; c++) { float v = MathF.Abs(a[c]); if (v > m) m = v; }
        return m;
    }

    /// <summary>Divergência que pode sobrar depois da projeção (1/s). Abaixo disso o ar é considerado incompressível.</summary>
    public float Tolerance { get; set; } = 0.004f;

    void Project(float dt)
    {
        if (_adiag.Length != _t.Length) BuildPressureMatrix();
        // b = −div(u*) nas células de ar (média tirada: o sistema só tem solução se o que entra = o que sai)
        double mean = 0; int nf = 0;
        for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int c = C(i, j, k);
            if (_adiag[c] <= 0) { _pb[c] = 0; continue; }
            float div = (_u[IU(i + 1, j, k)] - _u[IU(i, j, k)]) / HX + (_v[IV(i, j + 1, k)] - _v[IV(i, j, k)]) / HY + (_w[IW(i, j, k + 1)] - _w[IW(i, j, k)]) / HZ;
            _pb[c] = -div; mean += -div; nf++;
        }
        if (nf > 0)
        {
            float m = (float)(mean / nf);
            for (int c = 0; c < _pb.Length; c++) if (_adiag[c] > 0) _pb[c] -= m;
        }
        // r = b − A·q (q do passo anterior)
        ApplyA(_q, _pz);
        for (int c = 0; c < _pr.Length; c++) _pr[c] = _pb[c] - _pz[c];
        int it = 0;
        if (MaxAbs(_pr) > Tolerance)
        {
            ApplyPrecon(_pr, _pz);
            Array.Copy(_pz, _ps, _ps.Length);
            double sigma = Dot(_pz, _pr);
            for (it = 1; it <= Iterations; it++)
            {
                ApplyA(_ps, _pz);
                double den = Dot(_pz, _ps);
                if (Math.Abs(den) < 1e-30) break;
                float alpha = (float)(sigma / den);
                for (int c = 0; c < _q.Length; c++) { _q[c] += alpha * _ps[c]; _pr[c] -= alpha * _pz[c]; }
                if (MaxAbs(_pr) <= Tolerance) break;
                ApplyPrecon(_pr, _pz);
                double sNew = Dot(_pz, _pr);
                float beta = (float)(sNew / sigma);
                sigma = sNew;
                for (int c = 0; c < _ps.Length; c++) _ps[c] = _pz[c] + beta * _ps[c];
            }
        }
        PressureIterations = it;
        // u = u* − ∇q nas faces livres (entre duas células de ar)
        for (int k = 0; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 1; i < NX; i++)
        {
            int f = IU(i, j, k); if (_fu[f]) continue;
            _u[f] -= (_q[C(i, j, k)] - _q[C(i - 1, j, k)]) / HX;
        }
        for (int k = 0; k < NZ; k++) for (int j = 1; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int f = IV(i, j, k); if (_fv[f]) continue;
            _v[f] -= (_q[C(i, j, k)] - _q[C(i, j - 1, k)]) / HY;
        }
        for (int k = 1; k < NZ; k++) for (int j = 0; j < NY; j++) for (int i = 0; i < NX; i++)
        {
            int f = IW(i, j, k); if (_fw[f]) continue;
            _w[f] -= (_q[C(i, j, k)] - _q[C(i, j, k - 1)]) / HZ;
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
    /// <summary>Máximo de voltas do gradiente conjugado por passo.</summary>
    public int Iterations { get; set; } = 120;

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
