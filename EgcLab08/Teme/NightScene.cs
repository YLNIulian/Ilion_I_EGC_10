// Varianta A: o scenă de noapte (piațetă cu lună, felinare și lanternă)
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace Egc;

/// <summary>
/// Tema 8, varianta A: o piațetă noaptea, luminată în fragment shader (piata.frag), în world space, de:
///   - LUNĂ: lumină direcțională, slabă și albăstruie; cu K luna se mișcă încet pe cer;
///   - 4 FELINARE: lumini punctiforme cu atenuare; pozițiile și intensitățile sunt tablouri de uniforme
///     (uLampPos[i], uLampPower[i]); tasta J le aprinde / stinge lin, pe rând (Tween pe intensitate);
///     pâlpâie ușor, fiecare în alt ritm; becurile sunt sfere neluminate, cu luminozitatea felinarului;
///   - LANTERNĂ: lumină spot din Camera.Position spre Camera.Target, cu marginea conului netedă (tasta C).
/// Ferestrele caselor au emisie proprie (tasta X, Tween pe uEmission). Obiecte scalate neuniform: zidurile, stâlpii,
/// băncile, coroana copacului; acoperișurile sunt o formă construită aici, cu normalele din ComputeNormals.
/// Toate animațiile folosesc timpul de JOC (P = pauză, [ ] = viteza).
/// </summary>
public sealed class NightScene : Scene
{
    private const string ToggleLamps = "felinarele: aprinse / stinse (pe rând)";
    private const string ToggleFlashlight = "lanterna: pornită / oprită";
    private const string ToggleWindows = "ferestrele: luminate / stinse";

    private const int LampCount = 4;
    private const float LampDelay = 0.45f;      // secunde între două felinare
    private const float LampFade = 1.2f;        // durata aprinderii / stingerii

    private static readonly Vector3 LampColor = new(1.0f, 0.72f, 0.38f);       // sodiu, cald
    private static readonly Vector3 MoonColor = new(0.55f, 0.65f, 1.0f);       // albăstruie
    private static readonly Vector3 AmbientColor = new(0.35f, 0.42f, 0.65f);   // cerul nopții

    // Materialele luminate (toate cu același program, valori diferite).
    private readonly List<Material> _lit = new();
    private Material _lights = null!;     // parametrii luminilor (reglabili cu săgețile)
    private Material _windows = null!;

    // Felinarele.
    private readonly Vector3[] _lampPos = new Vector3[LampCount];
    private readonly Tween[] _lampTween = new Tween[LampCount];
    private readonly float[] _lampWait = new float[LampCount];   // < 0 = nicio comandă în așteptare
    private readonly float[] _lampPower = new float[LampCount];  // intensitatea curentă (cu pâlpâire)
    private readonly SceneObject[] _bulbs = new SceneObject[LampCount];
    private bool _lampsOn = true;

    // Lanterna și ferestrele.
    private Tween _spot = null!;
    private bool _spotOn;
    private Tween _windowGlow = null!;
    private bool _windowsOn = true;

    // Luna.
    private float _moonAngle = 35.0f;    // grade, pe cer
    private Vector3 _moonDir;
    private SceneObject _moon = null!;

    private float _time;                 // timpul de joc al scenei (pentru pâlpâire)

    public override string Name => "tema: piațeta noaptea";

    public override IEnumerable<string> ActionNames => new[] { ToggleLamps, ToggleFlashlight, ToggleWindows };

    public override string Status =>
        $"felinare {(_lampsOn ? "aprinse" : "stinse")} | lanternă {(_spotOn ? "pornită" : "oprită")} | ferestre {(_windowsOn ? "luminate" : "stinse")}";

    protected override void Load(Input input)
    {
        CameraPosition = new Vector3(0.0f, 5.5f, 15.0f);
        CameraTarget = new Vector3(0.0f, 1.2f, 0.0f);

        input.Bind(ToggleLamps, Keys.J);
        input.Bind(ToggleFlashlight, Keys.C);
        input.Bind(ToggleWindows, Keys.X);

        // Lumina din Scene (punctiformă) nu se folosește aici; K rotește luna.
        Light.Orbiting = true;

        // --- Materialele -------------------------------------------------------------------
        // "lumini" nu are obiecte: ține parametrii reglabili ai luminilor; valorile lor se copiază
        // în fiecare material luminat, la fiecare cadru (SetLightUniforms).
        _lights = AddMaterial("lumini", "phong.vert", "piata.frag")
            .Param("uMoonStrength", 0.0f, 1.0f, 0.35f)
            .Param("uAmbientStrength", 0.0f, 0.5f, 0.12f)
            .Param("uSpotAngle", 5.0f, 45.0f, 18.0f)
            .Param("uLampStrength", 0.0f, 4.0f, 2.2f)
            .Param("uWindowGlow", 0.0f, 1.5f, 0.85f);

        Material paving = Lit("pavaj", kd: 0.9f, ks: 0.45f, shininess: 24.0f)   // piatră udă
            .Param("uKs", 0.0f, 1.5f, 0.45f)
            .Param("uShininess", 1.0f, 128.0f, 24.0f);
        Material wall = Lit("zid", kd: 0.9f, ks: 0.05f, shininess: 4.0f);
        Material roof = Lit("acoperiș", kd: 0.85f, ks: 0.15f, shininess: 8.0f);
        Material metal = Lit("metal", kd: 0.4f, ks: 1.0f, shininess: 64.0f);
        Material wood = Lit("lemn", kd: 0.85f, ks: 0.1f, shininess: 8.0f);
        Material leaves = Lit("frunze", kd: 0.8f, ks: 0.05f, shininess: 4.0f);
        Material water = Lit("apă", kd: 0.35f, ks: 1.2f, shininess: 96.0f);
        _windows = Lit("ferestre", kd: 0.3f, ks: 0.9f, shininess: 64.0f);

        // --- Formele -----------------------------------------------------------------------
        Mesh quad = AddMesh(Shapes.Quad());
        Mesh cube = AddMesh(Shapes.Cube());
        Mesh cylinder = AddMesh(Shapes.Cylinder(0.5f, 1.0f, 24));
        Mesh sphere = AddMesh(Shapes.Sphere(0.5f, 32, 16));
        Mesh bulbMesh = AddMesh(Shapes.Sphere(0.18f, 16, 8));
        Mesh torus = AddMesh(Shapes.Torus(2.0f, 0.25f, 64, 16));
        Mesh roofMesh = AddMesh(RoofPrism());
        Mesh skyMesh = AddMesh(SkyDome(90.0f));

        // --- Cerul și luna (fără lumină) ---------------------------------------------------
        SceneObject sky = AddObject("cer", skyMesh);
        sky.ShowNormals = false;
        _moon = AddObject("lună", sphere);
        _moon.Transform.Scale = new Vector3(8.0f);
        _moon.Tint = new Color4(0.85f, 0.9f, 1.0f, 1.0f);
        _moon.ShowNormals = false;

        // --- Pavajul -----------------------------------------------------------------------
        SceneObject ground = AddObject("pavaj", quad, paving);
        ground.Transform.Rotation = new Vector3(-90, 0, 0);
        ground.Transform.Scale = new Vector3(40.0f, 40.0f, 1.0f);
        ground.Tint = new Color4(0.45f, 0.44f, 0.42f, 1.0f);
        ground.ShowNormals = false;

        // --- Casele: trei în spate, câte una pe laterale ------------------------------------
        AddHouse(cube, roofMesh, quad, wall, roof, new Vector3(-6.0f, 0, -10.0f), 0, new Vector3(5.0f, 4.5f, 4.0f), new Color4(0.85f, 0.75f, 0.6f, 1));
        AddHouse(cube, roofMesh, quad, wall, roof, new Vector3(0.0f, 0, -10.5f), 0, new Vector3(5.5f, 6.0f, 4.0f), new Color4(0.7f, 0.72f, 0.78f, 1));
        AddHouse(cube, roofMesh, quad, wall, roof, new Vector3(6.2f, 0, -10.0f), 0, new Vector3(4.5f, 5.0f, 4.0f), new Color4(0.8f, 0.6f, 0.55f, 1));
        AddHouse(cube, roofMesh, quad, wall, roof, new Vector3(-11.0f, 0, -1.0f), 90, new Vector3(6.0f, 5.0f, 4.0f), new Color4(0.75f, 0.8f, 0.65f, 1));
        AddHouse(cube, roofMesh, quad, wall, roof, new Vector3(11.0f, 0, -1.0f), -90, new Vector3(6.0f, 4.5f, 4.0f), new Color4(0.88f, 0.82f, 0.7f, 1));

        // --- Fântâna din centru ------------------------------------------------------------
        SceneObject basin = AddObject("bazin", cylinder, wall);
        basin.Transform.Position = new Vector3(0, 0.25f, 0);
        basin.Transform.Scale = new Vector3(4.4f, 0.5f, 4.4f);
        basin.Tint = new Color4(0.6f, 0.6f, 0.62f, 1);
        SceneObject rim = AddObject("margine", torus, metal);
        rim.Transform.Position = new Vector3(0, 0.5f, 0);
        rim.Tint = new Color4(0.55f, 0.58f, 0.62f, 1);
        SceneObject pool = AddObject("apă", cylinder, water);
        pool.Transform.Position = new Vector3(0, 0.51f, 0);
        pool.Transform.Scale = new Vector3(4.0f, 0.02f, 4.0f);
        pool.Tint = new Color4(0.12f, 0.22f, 0.35f, 1);
        SceneObject column = AddObject("coloană", cylinder, wall);
        column.Transform.Position = new Vector3(0, 1.2f, 0);
        column.Transform.Scale = new Vector3(0.5f, 2.4f, 0.5f);
        column.Tint = new Color4(0.65f, 0.65f, 0.68f, 1);
        SceneObject top = AddObject("cupă", sphere, metal);
        top.Transform.Position = new Vector3(0, 2.5f, 0);
        top.Transform.Scale = new Vector3(1.3f, 0.45f, 1.3f);     // "lentilă", ca în laborator
        top.Tint = new Color4(0.75f, 0.6f, 0.35f, 1);

        // --- Felinarele (colțurile piațetei) -----------------------------------------------
        var corners = new[] { new Vector2(-5.5f, 4.5f), new Vector2(5.5f, 4.5f), new Vector2(5.5f, -5.0f), new Vector2(-5.5f, -5.0f) };
        for (int i = 0; i < LampCount; i++)
        {
            var at = new Vector3(corners[i].X, 0, corners[i].Y);
            SceneObject post = AddObject($"stâlp {i + 1}", cylinder, metal);
            post.Transform.Position = at + new Vector3(0, 1.6f, 0);
            post.Transform.Scale = new Vector3(0.14f, 3.2f, 0.14f);
            post.Tint = new Color4(0.15f, 0.16f, 0.18f, 1);
            SceneObject cap = AddObject($"capac {i + 1}", cylinder, metal);
            cap.Transform.Position = at + new Vector3(0, 3.62f, 0);
            cap.Transform.Scale = new Vector3(0.55f, 0.06f, 0.55f);
            cap.Tint = new Color4(0.15f, 0.16f, 0.18f, 1);

            _lampPos[i] = at + new Vector3(0, 3.38f, 0);
            _bulbs[i] = AddObject($"bec {i + 1}", bulbMesh);   // fără material: shaderul de bază, fără lumină
            _bulbs[i].Transform.Position = _lampPos[i];
            _bulbs[i].ShowNormals = false;

            _lampTween[i] = Tween.Float(1.0f, 1.0f, LampFade, Easing.EaseInOut);
            _lampWait[i] = -1.0f;
        }

        // --- Bănci și un copac -------------------------------------------------------------
        AddBench(cube, wood, new Vector3(-3.6f, 0, 0), 90);
        AddBench(cube, wood, new Vector3(3.6f, 0, 0), -90);

        SceneObject trunk = AddObject("trunchi", cylinder, wood);
        trunk.Transform.Position = new Vector3(-8.5f, 1.2f, 6.0f);
        trunk.Transform.Scale = new Vector3(0.35f, 2.4f, 0.35f);
        trunk.Tint = new Color4(0.35f, 0.25f, 0.18f, 1);
        SceneObject crown = AddObject("coroană", sphere, leaves);
        crown.Transform.Position = new Vector3(-8.5f, 3.4f, 6.0f);
        crown.Transform.Scale = new Vector3(2.6f, 3.2f, 2.6f);
        crown.Tint = new Color4(0.2f, 0.42f, 0.22f, 1);

        // --- Tween-urile lanternei și ale ferestrelor --------------------------------------
        _spot = Tween.Float(0.0f, 0.0f, 0.6f, Easing.EaseOut);
        _windowGlow = Tween.Float(1.0f, 1.0f, 1.5f, Easing.EaseInOut);

        UpdateMoon();
    }

    /// <summary>Creează un material luminat (piata.frag) cu toate uniformele materialului setate.</summary>
    private Material Lit(string name, float kd, float ks, float shininess)
    {
        // Același program pentru toate materialele: fiecare trebuie să-și trimită TOATE uniformele,
        // altfel ar rămâne valorile materialului desenat înainte.
        Material m = AddMaterial(name, "phong.vert", "piata.frag");
        m.Uniforms.Set("uKd", kd);
        m.Uniforms.Set("uKs", ks);
        m.Uniforms.Set("uShininess", shininess);
        m.Uniforms.Set("uEmission", 0.0f);
        _lit.Add(m);
        return m;
    }

    /// <summary>O casă: zidurile (cub scalat neuniform), acoperișul (prisma) și două ferestre pe fațadă.</summary>
    private void AddHouse(Mesh cube, Mesh roofMesh, Mesh quad, Material wall, Material roof,
                          Vector3 at, float yaw, Vector3 size, Color4 color)
    {
        // Pentru yaw ≠ 0 lățimea casei este de-a lungul lui Z (casa e rotită spre piațetă).
        SceneObject house = AddObject("casă", cube, wall);
        house.Transform.Position = at + new Vector3(0, size.Y / 2, 0);
        house.Transform.Rotation = new Vector3(0, yaw, 0);
        house.Transform.Scale = size;
        house.Tint = color;

        SceneObject r = AddObject("acoperiș", roofMesh, roof);
        r.Transform.Position = at + new Vector3(0, size.Y, 0);
        r.Transform.Rotation = new Vector3(0, yaw, 0);
        r.Transform.Scale = new Vector3(size.X + 0.4f, 1.8f, size.Z + 0.4f);
        r.Tint = new Color4(0.45f, 0.18f, 0.14f, 1);

        // Fațada privește spre +Z (rotită cu yaw); ferestrele stau puțin în fața ei.
        float a = MathHelper.DegreesToRadians(yaw);
        var front = new Vector3(MathF.Sin(a), 0, MathF.Cos(a));
        var side = new Vector3(MathF.Cos(a), 0, -MathF.Sin(a));
        for (int k = -1; k <= 1; k += 2)
        {
            SceneObject w = AddObject("fereastră", quad, _windows);
            w.Transform.Position = at + front * (size.Z / 2 + 0.02f) + side * (k * size.X * 0.25f) + new Vector3(0, size.Y * 0.6f, 0);
            w.Transform.Rotation = new Vector3(0, yaw, 0);
            w.Transform.Scale = new Vector3(0.9f, 1.2f, 1.0f);
            w.Tint = new Color4(1.0f, 0.78f, 0.42f, 1);
        }
    }

    private void AddBench(Mesh cube, Material wood, Vector3 at, float yaw)
    {
        float a = MathHelper.DegreesToRadians(yaw);
        var back = -new Vector3(MathF.Sin(a), 0, MathF.Cos(a));
        SceneObject seat = AddObject("bancă", cube, wood);
        seat.Transform.Position = at + new Vector3(0, 0.45f, 0);
        seat.Transform.Rotation = new Vector3(0, yaw, 0);
        seat.Transform.Scale = new Vector3(1.8f, 0.1f, 0.5f);
        seat.Tint = new Color4(0.5f, 0.32f, 0.18f, 1);
        SceneObject rest = AddObject("spătar", cube, wood);
        rest.Transform.Position = at + back * 0.22f + new Vector3(0, 0.75f, 0);
        rest.Transform.Rotation = new Vector3(-10, yaw, 0);
        rest.Transform.Scale = new Vector3(1.8f, 0.5f, 0.08f);
        rest.Tint = seat.Tint;
        for (int k = -1; k <= 1; k += 2)
        {
            SceneObject leg = AddObject("picior", cube, wood);
            leg.Transform.Position = at + new Vector3(0, 0.2f, 0) + new Vector3(MathF.Cos(a), 0, -MathF.Sin(a)) * (k * 0.75f);
            leg.Transform.Rotation = new Vector3(0, yaw, 0);
            leg.Transform.Scale = new Vector3(0.1f, 0.4f, 0.45f);
            leg.Tint = new Color4(0.15f, 0.16f, 0.18f, 1);
        }
    }

    // --- Forme construite în temă ----------------------------------------------------------

    /// <summary>
    /// Acoperișul: o prismă triunghiulară cu axa pe X, baza 1 × 1 la y = 0 și creasta la y = 1.
    /// Vârfurile se scriu o singură dată (6), apoi Shapes.Faceted dă fiecărui triunghi vârfurile lui
    /// și calculează normalele cu ComputeNormals: muchii dure (secțiunea 2.4). Triunghiurile sunt în
    /// sens trigonometric privite din afară, deci normalele arată spre exterior (verificare cu V).
    /// </summary>
    private static Mesh RoofPrism()
    {
        Vector3[] p =
        {
            new(-0.5f, 0, -0.5f), new(-0.5f, 0, 0.5f), new(-0.5f, 1, 0),   // A0, B0, C0 (capătul x = −0.5)
            new(0.5f, 0, -0.5f), new(0.5f, 0, 0.5f), new(0.5f, 1, 0),      // A1, B1, C1 (capătul x = +0.5)
        };
        uint[] indices =
        {
            0, 1, 2,          // capătul −X
            3, 5, 4,          // capătul +X
            1, 4, 5, 5, 2, 1, // panta din față (+Z)
            3, 0, 2, 2, 5, 3, // panta din spate (−Z)
            0, 3, 4, 4, 1, 0, // baza (−Y)
        };
        var vertices = new float[p.Length * Mesh.FloatsPerVertex];
        for (int v = 0; v < p.Length; v++)
        {
            int i = v * Mesh.FloatsPerVertex;
            vertices[i] = p[v].X; vertices[i + 1] = p[v].Y; vertices[i + 2] = p[v].Z;
            vertices[i + 3] = 1; vertices[i + 4] = 1; vertices[i + 5] = 1;   // alb: culoarea vine din Tint
        }
        using var shared = new Mesh(vertices, indices);
        return Shapes.Faceted(shared);   // copiază vârfurile pe triunghiuri și apelează ComputeNormals
    }

    /// <summary>Bolta cerului: o sferă mare, privită din interior, cu degrade de la orizont spre zenit.</summary>
    private static Mesh SkyDome(float radius)
    {
        Mesh mesh = Shapes.Sphere(radius, 32, 16);
        for (int v = 0; v < mesh.VertexCount; v++)
        {
            float h = Math.Clamp(mesh.GetPosition(v).Y / radius, 0.0f, 1.0f);
            float t = MathF.Sqrt(h);
            mesh.SetColor(v, Easing.Lerp(0.09f, 0.01f, t), Easing.Lerp(0.11f, 0.02f, t), Easing.Lerp(0.2f, 0.06f, t));
        }
        mesh.UpdateVertices();
        return mesh;
    }

    // --- Animația ------------------------------------------------------------------------

    public override void Update(float dt, Input input)
    {
        base.Update(dt, input);   // Spin (și lumina punctiformă din Scene, nefolosită)
        _time += dt;

        if (input.WasPressed(ToggleLamps))
        {
            _lampsOn = !_lampsOn;
            for (int i = 0; i < LampCount; i++) _lampWait[i] = i * LampDelay;   // pe rând
            ConsolePanel.PrintMessage($"felinarele se {(_lampsOn ? "aprind" : "sting")}");
        }
        if (input.WasPressed(ToggleFlashlight))
        {
            _spotOn = !_spotOn;
            _spot.GoTo(_spotOn ? 1.0f : 0.0f, 0.6f);
            ConsolePanel.PrintMessage($"lanterna: {(_spotOn ? "pornită" : "oprită")}");
        }
        if (input.WasPressed(ToggleWindows))
        {
            _windowsOn = !_windowsOn;
            _windowGlow.GoTo(_windowsOn ? 1.0f : 0.0f, 1.5f);
            ConsolePanel.PrintMessage($"ferestrele: {(_windowsOn ? "luminate" : "stinse")}");
        }

        // Felinarele: comanda pornește după întârzierea fiecăruia, apoi Tween-ul o face lin.
        for (int i = 0; i < LampCount; i++)
        {
            if (_lampWait[i] >= 0.0f)
            {
                _lampWait[i] -= dt;
                if (_lampWait[i] < 0.0f) _lampTween[i].GoTo(_lampsOn ? 1.0f : 0.0f, LampFade);
            }
            _lampTween[i].Update(dt);
            _lampPower[i] = _lampTween[i].Scalar * Flicker(i);

            // Becul: fără lumină, luminozitatea urmează felinarul (stins = sticlă întunecată).
            float b = 0.12f + 0.88f * _lampPower[i];
            _bulbs[i].Tint = new Color4(Math.Min(LampColor.X * 0.3f + b, 1.0f), Math.Min(LampColor.Y * b + 0.08f, 1.0f), Math.Min(LampColor.Z * b + 0.08f, 1.0f), 1.0f);
        }

        _spot.Update(dt);
        _windowGlow.Update(dt);

        if (Light.Orbiting) _moonAngle += 2.0f * dt;   // K: luna se mișcă încet pe cer
        UpdateMoon();
        SetLightUniforms();
    }

    /// <summary>Pâlpâirea: două sinusoide cu frecvențe diferite pentru fiecare felinar (între ~0.9 și 1).</summary>
    private float Flicker(int i)
    {
        float slow = MathF.Sin(_time * (2.1f + 0.7f * i) + 1.3f * i);
        float fast = MathF.Sin(_time * (13.0f + 3.1f * i) + 2.7f * i);
        return 0.95f + 0.03f * slow + 0.02f * fast;
    }

    private void UpdateMoon()
    {
        float a = MathHelper.DegreesToRadians(_moonAngle);
        // Luna urcă pe un arc din est spre vest, în fața privitorului (z negativ).
        Vector3 toMoon = new Vector3(MathF.Cos(a), 0.55f + 0.35f * MathF.Sin(a), -0.8f).Normalized();
        _moonDir = -toMoon;                                   // direcția în care merge lumina
        _moon.Transform.Position = toMoon * 75.0f;
    }

    /// <summary>Trimite uniformele luminilor fiecărui material luminat (și valorile reglabile din "lumini").</summary>
    private void SetLightUniforms()
    {
        float moon = _lights.Uniforms.Get<float>("uMoonStrength");
        float ambient = _lights.Uniforms.Get<float>("uAmbientStrength");
        float spotAngle = _lights.Uniforms.Get<float>("uSpotAngle");
        float lampStrength = _lights.Uniforms.Get<float>("uLampStrength");
        Vector3 spotDir = (Camera.Target - Camera.Position).Normalized();
        // Ferestrele: intensitatea reglabilă (lumini.uWindowGlow) × Tween-ul de aprindere (tasta X).
        _windowEmission = _lights.Uniforms.Get<float>("uWindowGlow") * _windowGlow.Scalar;

        foreach (Material m in _lit)
        {
            UniformSet u = m.Uniforms;
            u.Set("uAmbient", AmbientColor * ambient);
            u.Set("uMoonDir", _moonDir);
            u.Set("uMoonColor", MoonColor * moon);
            u.Set("uLampColor", LampColor * lampStrength);
            u.Set("uLampAtt", new Vector3(1.0f, 0.22f, 0.09f));
            for (int i = 0; i < LampCount; i++)
            {
                u.Set($"uLampPos[{i}]", _lampPos[i]);
                u.Set($"uLampPower[{i}]", _lampPower[i]);
            }
            u.Set("uSpotPos", Camera.Position);
            u.Set("uSpotDir", spotDir);
            u.Set("uSpotColor", new Vector3(1.0f, 0.97f, 0.9f) * (3.0f * _spot.Scalar));
            u.Set("uSpotAngle", spotAngle);
            u.Set("uSpotSoftness", 0.3f);
        }
        _windows.Uniforms.Set("uEmission", _windowEmission);   // celelalte materiale au uEmission = 0
    }

    private float _windowEmission;

    public override IEnumerable<string> Describe()
    {
        yield return $"Obiecte        : {Objects.Count}   materiale: {Materials.Count}";
        yield return $"Luna           : direcția ({_moonDir.X:0.00}, {_moonDir.Y:0.00}, {_moonDir.Z:0.00}), " +
                     $"mișcare {(Light.Orbiting ? "pornită" : "oprită")} (K)";
        yield return $"Felinare       : {(_lampsOn ? "aprinse" : "stinse")}, intensități " +
                     string.Join(" ", _lampPower.Select(p => p.ToString("0.00")));
        yield return $"Lanterna       : {(_spotOn ? "pornită" : "oprită")} ({_spot.Scalar:0.00}), con {_lights.Uniforms.Get<float>("uSpotAngle"):0}°";
        yield return $"Ferestre       : {(_windowsOn ? "luminate" : "stinse")}, emisie {_windowEmission:0.00}";
    }
}
