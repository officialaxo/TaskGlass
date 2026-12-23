namespace TaskGlass;

enum Pose { Swim, Walk, Sleep, Happy }

/// <summary>Draws the axolotl pixel by pixel. It faces right and stands on the bottom row; the free rows above hold hearts and Zs.</summary>
static class AxolotlArt
{
    public const int W = 34, H = 24, BodyTop = 8; // rows above BodyTop are free
    public const int Frames = 4;

    const uint Line = 0xFF6B2F55, Skin = 0xFFF9BDD0, Light = 0xFFFFE3EB, Blush = 0xFFF587A9, Gill = 0xFFD63C78, GillTip = 0xFFF47BA6, Eye = 0xFF2A1226, White = 0xFFFFFFFF;

    static readonly string[] Head =
    {
        "..lllllll..",
        ".plllllllp.",
        "ppppppppppp",
        "ppppppppppp",
        "ppppppppppp",
        "pbbpppppbbp",
        ".ppppppppp.",
        "..ppppppp..",
    };
    // Three feathery gills, as they sit on the right of the head. The left side is the mirror image.
    static readonly string[] Gills =
    {
        "..tt.",
        ".ggt.",
        "gg...",
        "...tt",
        "ggggt",
        "gg...",
        "ggt..",
        ".ggt.",
    };
    static readonly string[] Z = { "wwww", "..w.", ".w..", "wwww" };
    static readonly string[] Body =
    {
        "..pppppppppp",
        "pppppppppppp",
        "pppppppppppp",
        "pppppppppppp",
        ".lllllllllll",
    };
    // The tail sweeps up, level and down.
    static readonly string[][] Tails =
    {
        new[] { "bb.......", "bppb.....", ".bpppb...", "..bpppppp", "...bppppp", ".....pppp", "........." },
        new[] { ".........", ".bbbb....", "bppppbb..", "bpppppppp", ".bppppppp", "...bbpppp", "........." },
        new[] { ".........", ".....bbbb", "...bppppp", "..bpppppp", ".bpppbppp", "bppb.....", "bb......." },
    };

    /// <summary>One frame as BGRA pixels, W by H.</summary>
    public static uint[] Draw(Pose pose, int frame, bool left, bool upsideDown)
    {
        var a = new uint[W * H];
        bool lying = pose == Pose.Sleep;
        int breath = lying && frame >= 2 ? 1 : 0, y = BodyTop + (lying ? 2 : 0);

        int wave = pose == Pose.Swim ? new[] { 0, 1, 2, 1 }[frame] : pose == Pose.Happy ? (frame % 2) * 2 : pose == Pose.Walk ? new[] { 0, 1, 1, 0 }[frame] : 1;
        Stamp(a, Tails[wave], 1, y + 5);
        if (!lying) Legs(a, pose, frame, y);
        Stamp(a, Body, 8, y + 7 - breath);

        int sway = pose is Pose.Swim or Pose.Happy && frame % 2 == 1 ? 1 : 0, hx = 17, hy = y + 4 + (lying ? 1 : 0);
        for (int r = 0; r < Gills.Length; r++)
            for (int c = 0; c < Gills[r].Length; c++)
                if (Gills[r][c] is var g && g != '.')
                    foreach (int x in new[] { hx + 11 + c, hx - 1 - c }) Put(a, x, hy - 2 - sway + r, g == 't' ? GillTip : Gill);
        Stamp(a, Head, hx, hy);
        // Clicked while it hangs under the bar, it turns its face the right way up: an upside-down :3 is a frown.
        Face(a, pose, hx, hy, pose == Pose.Happy && upsideDown);

        // Turning it around is done on the pixels, so hearts and Zs always stay readable.
        if (left) Flip(a, true);
        if (upsideDown) Flip(a, false);
        int Up(int row, int height) => upsideDown ? H - row - height : row;
        int Side(int col, int width) => left ? W - col - width : col;
        if (pose == Pose.Happy) Stamp(a, new[] { "g.g", "ggg", ".g." }, Side(22, 3), Up(frame % 2 == 0 ? 3 : 2, 3));
        if (lying)
        {
            if (frame >= 1) Stamp(a, Z, Side(23, 4), Up(6, 4));
            if (frame >= 2) Stamp(a, Z, Side(29, 4), Up(1, 4));
        }
        return a;
    }

    static void Face(uint[] a, Pose pose, int x, int y, bool turned)
    {
        void Dot(int c, int r, uint color) => Put(a, x + c, y + (turned ? Head.Length - 1 - r : r), color);
        foreach (int e in new[] { 2, 8 })
        {
            if (pose == Pose.Sleep) for (int i = -1; i < 2; i++) Dot(e + i, 3, Eye);
            else { Dot(e, 2, Eye); Dot(e, 3, Eye); }
        }
        if (pose == Pose.Happy)
        {
            // The 3 of ":3", lying on its side.
            foreach (int m in new[] { 3, 5, 7 }) Dot(m, 5, Eye);
            foreach (int m in new[] { 4, 6 }) Dot(m, 6, Eye);
        }
        else foreach (int m in new[] { 4, 5, 6 }) Dot(m, 5, Line);
    }

    static void Legs(uint[] a, Pose pose, int frame, int y)
    {
        if (pose == Pose.Swim)
        {
            // Tucked back, paddling a little.
            int kick = frame / 2;
            Stamp(a, new[] { ".pp", "pp." }, 9 - kick, y + 12); Stamp(a, new[] { ".pp", "pp." }, 15 + kick, y + 12);
            return;
        }
        int step = pose == Pose.Walk ? new[] { 0, 1, 0, -1 }[frame] : 0;
        foreach (var (x, d) in new[] { (9, step), (13, -step), (18, -step), (22, step) })
            Stamp(a, new[] { "pp", "pp", "pp" }, x + d, y + 12 - (d > 0 ? 1 : 0));
    }

    /// <summary>Paints a shape with a dark line around it.</summary>
    static void Stamp(uint[] a, string[] rows, int x, int y)
    {
        for (int pass = 0; pass < 2; pass++)
            for (int r = 0; r < rows.Length; r++)
                for (int c = 0; c < rows[r].Length; c++)
                {
                    if (rows[r][c] == '.') continue;
                    if (pass == 1) { Put(a, x + c, y + r, Tone(rows[r][c])); continue; }
                    Put(a, x + c - 1, y + r, Line); Put(a, x + c + 1, y + r, Line); Put(a, x + c, y + r - 1, Line); Put(a, x + c, y + r + 1, Line);
                }
    }

    static uint Tone(char c) => c switch { 'l' => Light, 'b' => Blush, 'g' => Gill, 'w' => White, _ => Skin };

    static void Put(uint[] a, int x, int y, uint c) { if (x >= 0 && x < W && y >= 0 && y < H) a[y * W + x] = c; }

    static void Flip(uint[] a, bool sideways)
    {
        var b = (uint[])a.Clone();
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) a[y * W + x] = sideways ? b[y * W + W - 1 - x] : b[(H - 1 - y) * W + x];
    }
}
