using Godot;
using static Countryside;

internal static class Farm
{
    private static readonly string[] CowPaths =
    [
        "res://visual_packs/cartoon_2/Cow0.res",
        "res://visual_packs/cartoon_2/Cow1.res",
        "res://visual_packs/cartoon_2/Cow2.res"
    ];

    private static readonly ArrayMesh?[] Herd = new ArrayMesh?[CowPaths.Length];

    internal static bool Ready => CowPaths.All(path => ResourceLoader.Exists(path, "ArrayMesh"));

    internal static Mesh Cow(int variant)
    {
        if (Herd[variant] is { } ready) return ready;
        var mesh = GD.Load<ArrayMesh>(CowPaths[variant]);
        mesh.SurfaceSetMaterial(0, Paint);
        return Herd[variant] = mesh;
    }

    private const float SoilHeight = .035f;
    private static readonly Vector3 Up = Vector3.Up;
    private static Vector3 Direction(float angle) => new(Mathf.Cos(angle), 0, Mathf.Sin(angle));

    // Кэш целой клетки ведёт Countryside. При смене запаса сохраняем места посадки
    // и направления побегов, меняем только их вид и оставляем следы уборки.
    internal static Mesh Crop(string item, int stage, int variant)
    {
        var p = new Shape();
        bool grain = item == "grain";
        int rows = grain ? 5 : 4;
        int count = grain ? 9 : 4;
        for (int i = 0; i < rows; i++)
        {
            float x = (i + .5f) / rows - .5f;
            Bed(p, x, .5f / rows, i + 17 * variant, grain);
            for (int j = 0; j < count; j++)
            {
                int n = 1 + (variant * 41 + i * count + j) * 29;
                float z = (j / (count - 1f) - .5f) * (grain ? .861f : .748f);
                var at = new Vector3(x + Noise(n) * .009f, SoilHeight, z + Noise(n + 1) * .009f);
                bool cut = stage == 0 || stage == 4 && (i == variant || i == variant + 1 && j < count / 2);
                if (grain)
                    Grain(p, at, n, cut ? 0 : stage, variant == 2);
                else
                    Beet(p, at, n, cut ? 0 : stage);
            }
        }
        return p.Build();
    }

    private static void Bed(Shape p, float x, float halfWidth, int seed, bool grain)
    {
        Color earth = new(grain ? "b27949" : "a56845");
        var furrow = earth.Darkened(.32f);
        for (int j = 0; j < 8; j++)
        {
            // По границе клеток совпадают высота, ширина, цвет и наклон.
            bool edge = j is 0 or 7;
            float z = (j - 3.5f) / 7;
            float w = halfWidth * (.635f + (edge ? 0 : .057f * Noise(seed + j)));
            var tint = edge ? earth : earth.Lightened(.042f * Noise(seed + j));
            var top = new Vector3(x, SoilHeight, z);
            var left = top - Vector3.Right * w;
            var right = top + Vector3.Right * w;
            var a = new Vector3(x - halfWidth, 0, z);
            var b = new Vector3(x + halfWidth, 0, z);
            if (j == 0) p.Quad(a, left, right, b, earth.Darkened(.14f), Vector3.Forward);
            int first = p.Vertex(a, (Vector3.Left + Up).Normalized(), furrow);
            p.Vertex(left, Up, tint);
            p.Vertex(right, Up, tint);
            p.Vertex(b, (Vector3.Right + Up).Normalized(), furrow);
            if (j == 0) continue;
            for (int i = first; i < first + 3; i++)
            {
                p.Connect(i - 4, i - 3, i);
                p.Connect(i - 3, i, i + 1);
            }
            if (j == 7) p.Quad(a, left, right, b, earth.Darkened(.14f), Vector3.Back);
        }
        // Небольшие комья между растениями. На дальнем плане исчезают.
        p.Detail = true;
        for (int j = 0; j < 17; j++)
        {
            int k = seed * 107 + j * 7;
            var center = new Vector3(x + Noise(k) * halfWidth * .55f, SoilHeight - .003f, Noise(k + 1) * .441f);
            float radius = .013f + .006f * Noise(k + 2);
            var tint = earth.Lerp(furrow, .22f - .627f * Noise(k + 3));
            int top = p.Vertex(center + Up * (radius * .72f), Up, tint);
            for (int i = 0; i < 5; i++)
            {
                var outwards = Direction(i * Mathf.Tau / 5 + k);
                p.Vertex(center + outwards * radius, outwards, tint.Darkened(.16f));
            }
            for (int i = 0; i < 5; i++) p.Connect(top, top + 1 + i, top + 1 + (i + 1) % 5);
        }
        p.Detail = false;
    }

    // Узкие стебли с разной толщиной и цветом на концах.
    private static void Stem(Shape p, Vector3 bottom, Vector3 top, float radius, Color color)
    {
        int first = 0;
        for (int i = 0; i < 3; i++)
        {
            var n = Direction(i * Mathf.Tau / 3);
            int k = p.Vertex(bottom + n * radius, n, color.Darkened(.2f));
            if (i == 0) first = k;
            p.Vertex(top + n * (.7f * radius), (n + Up * .15f).Normalized(), color);
        }
        for (int i = 0; i < 3; i++)
        {
            int a = first + i * 2, b = first + (i + 1) % 3 * 2;
            p.Connect(a, a + 1, b);
            p.Connect(b, b + 1, a + 1);
        }
        p.Connect(first + 1, first + 3, first + 5);
    }

    private static void Grain(Shape p, Vector3 at, int n, int stage, bool rye)
    {
        if (stage == 0)
        {
            for (int i = 0; i < 4; i++)
            {
                var d = Direction(i * 2.4f + Noise(n));
                var start = at + d * .033f;
                p.Detail = i >= 2;
                Stem(p, start - Up * .004f, start + d * .011f + Up * (.034f + .015f * Noise(n + i)), .006f, new("e3b058"));
            }
            p.Detail = false;
            return;
        }
        bool young = stage == 1, green = stage == 2;
        Color leaf = new(young ? "77b33a" : green ? "94ac36" : rye ? "b7a743" : "d99d29");
        for (int i = 0; i < 2; i++)
        {
            int key = n + i * 11;
            float size = (i == 0 ? 1f : .853f) * (1 + Noise(key + 2) * .097f);
            float angle = 3.1f * Noise(key + 3);
            var straw = leaf.Lightened(.121f + .095f * Noise(key + 10));
            var start = at + new Vector3(.026f, 0, .013f) * (i == 0 ? -1 : 1);
            var lean = new Vector3(.006f + Noise(key + 4) * .019f, 0, Noise(key + 5) * .022f);
            var stem = Up * (young ? .041f : green ? .111f : .142f) + lean;
            var top = start + stem * size;
            Stem(p, start - Up * .004f, top, .007f, straw);
            for (int k = 0; k < (young ? 3 : 2); k++)
            {
                var joint = start + stem * ((.143f + k * .38f) * size);
                Leaf(p, joint, angle + k * 2.95f, (young ? .062f : .084f) * size,
                    (young ? .071f : .096f) * size, k == 1 ? .014f : .043f, .024f * size, straw, false);
            }
            if (young) continue;
            Color ear = new(green ? "bbca4d" : rye ? "ecc770" : "ffbf32");
            ear = ear.Lightened(.072f * (1 + Noise(key + 9)));
            float length = size * (green ? .069f : rye ? .111f : .098f);
            var bottom = top - stem * .059f;
            var tip = bottom + (Up + lean * 8).Normalized() * length;
            Spike(p, bottom, tip, angle, ear, rye);
        }
    }

    private static void Spike(Shape p, Vector3 start, Vector3 tip, float angle, Color color, bool rye)
    {
        var axis = tip - start;
        var across = axis.Cross(Direction(angle)).Normalized();
        var side = across.Cross(axis).Normalized();
        float width = axis.Length() * (rye ? .213f : .291f);
        p.Detail = true;
        Seed(p, start, tip, across, width * .515f, color.Darkened(.081f));
        // Два ряда колосков на общем стержне. Верхние чешуйки заканчиваются остями.
        for (int i = 0; i < 8; i++)
        {
            var outward = i % 2 == 0 ? side : -side;
            var bottom = start + axis * (i * .098f);
            var end = bottom + axis * .39f + outward * width * (1 - i * .052f);
            var hull = (i % 2 == 0 ? color : color.Darkened(.055f)).Lightened(i * .019f);
            Seed(p, bottom, end, across, width * .491f, hull);
            if (i < 4) continue;
            var point = end + axis * (rye ? .399f : .262f) + outward * width * .30f;
            var basePoint = end - axis * .094f;
            p.Face(basePoint + across * .0035f, basePoint - across * .0035f, point, hull, outward);
            p.Face(basePoint + across * .0035f, basePoint - across * .0035f, point, hull, -outward);
        }
        Seed(p, start + axis * .697f, tip + axis * .139f, across, width * .434f, color.Lightened(.147f));
        // С дальнего плана оставляем только огибающую зерновок.
        p.Detail = false;
        p.Distant = true;
        Seed(p, start, tip + axis * .15f, across, width, color);
        p.Distant = false;
    }

    private static void Seed(Shape p, Vector3 start, Vector3 tip, Vector3 across, float width, Color color)
    {
        var axis = (tip - start).Normalized();
        var side = across.Cross(axis);
        int a = p.Vertex(start, -axis, color.Darkened(.31f));
        int b = p.Vertex(tip, axis, color.Lightened(.2f));
        var center = start.Lerp(tip, .48f);
        for (int i = 0; i < 4; i++)
        {
            var normal = i switch { 0 => across, 1 => side, 2 => -across, _ => -side };
            p.Vertex(center + normal * width, normal, color);
        }
        for (int i = 0; i < 4; i++)
        {
            int c = b + 1 + i, d = b + 1 + (i + 1) % 4;
            p.Connect(a, c, d);
            p.Connect(b, c, d);
        }
    }

    private static void Beet(Shape p, Vector3 at, int n, int stage)
    {
        if (stage == 0)
        {
            p.Patch(at + Up * .001f, .046f, .055f, new("623c2a"), n);
            if (Noise(n + 2) > .3f)
                Leaf(p, at + Up * .004f, Noise(n + 7) * 3, .083f, .013f, .01f, .024f, new("739548"), true);
            return;
        }
        float size = (stage == 1 ? .49f : stage == 2 ? .77f : 1) * (1 + .115f * Noise(n + 2));
        Color root = new Color("ae325c").Lerp(new("86214c"), .32f + .32f * Noise(n + 3));
        // Под землёй корень сужается. Над грядкой остаются плечики и чашечка.
        int last = -1;
        void Ring(float y, float radius, float slope, Color tint)
        {
            int first = 0;
            for (int i = 0; i < 9; i++)
            {
                var normal = Direction(i * Mathf.Tau / 9 + Noise(n));
                var point = at + (Up * y + normal * (radius * (1 + .074f * Noise(n + i)))) * size;
                int index = p.Vertex(point, (normal + Up * slope).Normalized(), tint);
                if (i == 0) first = index;
            }
            if (last >= 0)
                for (int i = 0; i < 9; i++)
                {
                    int j = (i + 1) % 9;
                    p.Connect(last + i, last + j, first + i);
                    p.Connect(first + i, last + j, first + j);
                }
            last = first;
        }
        Ring(-.027f, .035f, -.61f, root.Darkened(.39f));
        Ring(.003f, .067f, -.38f, root.Darkened(.29f));
        Ring(.021f, .069f, .18f, root);
        Ring(.047f, .054f, .81f, root.Lightened(.055f));
        Ring(.057f, .028f, 1.49f, root.Lightened(.091f));
        int core = p.Vertex(at + Up * (.046f * size), Up, root.Darkened(.25f));
        for (int i = 0; i < 9; i++) p.Connect(core, last + i, last + (i + 1) % 9);

        for (int i = 0; i < (stage == 1 ? 3 : 5); i++)
        {
            float angle = i * 2.40f + Noise(n + 4) * Mathf.Pi;
            var origin = at + (Up * .045f + Direction(angle) * .009f) * size;
            bool tall = i % 2 == 0;
            var stem = (Up * (tall ? .052f : .043f) + Direction(angle) * .019f) * size;
            Stem(p, origin, origin + stem, .009f * size, new("c14453"));
            float height = (tall ? .128f : .083f) * (1 + Noise(n + i + 6) * .142f);
            Color leaf = new Color(tall ? "578f3e" : "397636").Lightened(.075f * (1 + Noise(n + i + 13)));
            float width = .048f * (1 + Noise(n + i + 19) * .129f);
            Leaf(p, origin + .835f * stem, angle, (tall ? .071f : .096f) * size, height * size,
                (tall ? .003f : .044f) * size, width * size, leaf, true);
        }
    }

    // Лист с заломом вдоль жилки. Боковые части поднимаются у основания,
    // к кончику разворачиваются наружу. Обе стороны видны при облёте.
    private static void Leaf(Shape p, Vector3 start, float angle, float reach, float height, float droop,
        float width, Color color, bool broad)
    {
        var d = Direction(angle);
        var side = d.Cross(Up);
        var end = start + d * reach + Up * (height - droop) + side * (.31f * width);
        int columns = broad ? 5 : 3, rows = broad ? 5 : 3;
        for (int face = 1; face >= -1; face -= 2)
        {
            var baseNormal = (Up * reach - d * height).Normalized();
            Color vein = broad ? new("dc8264") : color;
            int origin = p.Vertex(start, face * baseNormal, vein.Darkened(.18f));
            int tip = p.Vertex(end, face * Up, color.Lightened(.12f));
            int first = tip + 1;
            for (int j = 0; j < rows; j++)
            {
                float t = (j + 1f) / (rows + 1);
                var center = start + d * (reach * t * (.58f + .42f * t)) + side * (.31f * width * t * t)
                    + Up * (height * t * (1.7f - .7f * t) - droop * t * t * t);
                float rise = height * (1.7f - 1.4f * t) - 3 * droop * t * t;
                var normal = (Up * (reach * (.58f + .84f * t)) - d * rise).Normalized();
                float w = width * Mathf.Sin(Mathf.Pi * t);
                for (int i = 0; i < columns; i++)
                {
                    float x = i == 0 ? -1 : i == columns - 1 ? 1 : (i - columns / 2) * .18f;
                    float ruffle = broad ? Mathf.Sin(angle + j * 2.85f + x * 1.5f) * .157f : 0;
                    var point = center + side * (x * w * (1 + ruffle)) + normal * ((.153f + ruffle) * w * x * x);
                    var tint = color.Lightened(.086f * t).Darkened(.107f * x * x);
                    if (i == columns / 2)
                        tint = vein.Lerp(color.Lightened(broad ? .36f : .16f), Mathf.Min(1, t * 1.52f));
                    p.Vertex(point, (normal - side * (.354f * x)).Normalized() * face, tint);
                }
            }
            p.Detail = true;
            for (int i = 0; i < columns - 1; i++)
            {
                p.Connect(origin, first + i, first + i + 1);
                int last = first + (rows - 1) * columns + i;
                p.Connect(tip, last, last + 1);
                for (int j = first + i; j < last; j += columns)
                {
                    p.Connect(j, j + 1, j + columns);
                    p.Connect(j + 1, j + columns, j + columns + 1);
                }
            }
            p.Detail = false;
            p.Distant = true;
            int middle = first + rows / 2 * columns;
            p.Connect(origin, middle, middle + columns - 1);
            p.Connect(tip, middle, middle + columns - 1);
            p.Distant = false;
        }
    }
}
