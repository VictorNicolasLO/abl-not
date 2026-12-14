using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace AblOverlay
{
    class Uni
    {
        public string Name, Type, Label, Category = "", UiType = "";
        public double Def, Min, Max = 1, Step; public int Slot; public char Comp; public string[] Items;
        public bool HasRange;
    }
    class Tex { public string Name; public int W, H, Mips = 1; public uint Fmt = 10; public int Reg; public IntPtr Res, Srv, Rtv; }
    class PassInfo { public string Name, Ps, Rt; public IntPtr Shader; public IntPtr[] Srvs; }

    // ---- turns a ReShade .fx into plain HLSL + a pass list ----
    static class Fx
    {
        static string Ann(string a, string key)
        {
            var m = Regex.Match(a, key + @"\s*=\s*""((?:[^""\\]|\\.)*)""");
            return m.Success ? m.Groups[1].Value : null;
        }
        static bool AnnNum(string a, string key, out double v)
        {
            var m = Regex.Match(a, key + @"\s*=\s*(-?[0-9.]+)");
            v = 0; return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }
        static void ParseAnnotations(Uni u, string a)
        {
            u.Label = Ann(a, "ui_label") ?? u.Name;
            u.Category = Ann(a, "ui_category") ?? "";
            u.UiType = Ann(a, "ui_type") ?? "";
            double mn, mx;
            bool h1 = AnnNum(a, "ui_min", out mn), h2 = AnnNum(a, "ui_max", out mx);
            if (h1 && h2) { u.Min = mn; u.Max = mx; u.HasRange = true; }
            double st; if (AnnNum(a, "ui_step", out st)) u.Step = st;
            string items = Ann(a, "ui_items");
            if (items != null)
            {
                var parts = new List<string>();
                foreach (var p in items.Split(new[] { "\\0" }, StringSplitOptions.None)) if (p.Length > 0) parts.Add(p.Trim());
                u.Items = parts.ToArray();
            }
        }
        public static string Transpile(string fx, List<Uni> unis, List<Tex> texs, List<PassInfo> passes)
        {
            fx = fx.Replace("\r\n", "\n").Replace("\r", "\n");   // CRLF checkouts (git autocrlf on Windows) would break the line-anchored regexes below
            fx = Regex.Replace(fx, @"^[ \t]*#include[ \t]+""ReShade\.fxh""[^\n]*\n", "", RegexOptions.Multiline);
            var samplers = new Dictionary<string, string>();

            // technique -> passes
            var tm = Regex.Match(fx, @"technique\s+\w+\s*\{(.*?)\n\}", RegexOptions.Singleline);
            if (!tm.Success) throw new Exception("No technique found in the shader.");
            foreach (Match pm in Regex.Matches(tm.Groups[1].Value, @"pass\s+(\w+)\s*\{(.*?)\}", RegexOptions.Singleline))
            {
                var p = new PassInfo { Name = pm.Groups[1].Value };
                var ps = Regex.Match(pm.Groups[2].Value, @"PixelShader\s*=\s*(\w+)");
                var rt = Regex.Match(pm.Groups[2].Value, @"RenderTarget\s*=\s*(\w+)");
                p.Ps = ps.Groups[1].Value; p.Rt = rt.Success ? rt.Groups[1].Value : null;
                passes.Add(p);
            }
            fx = fx.Remove(tm.Index, tm.Length);

            // uniforms -> #define U[...]
            int n = 0;
            fx = Regex.Replace(fx, @"^[ \t]*uniform[ \t]+(float|int|bool)[ \t]+(\w+)[ \t]*<(.*)>[ \t]*(?:=[ \t]*([^;]*))?;[ \t]*$", m =>
            {
                string type = m.Groups[1].Value, name = m.Groups[2].Value, def = m.Groups[4].Value.Trim();
                if (name == "frametime") return "#define frametime (U[0].x)";
                var u = new Uni { Name = name, Type = type, Slot = 1 + n / 4, Comp = "xyzw"[n % 4] }; n++;
                if (def == "true") u.Def = 1; else if (def == "false" || def == "") u.Def = 0;
                else u.Def = double.Parse(def, CultureInfo.InvariantCulture);
                ParseAnnotations(u, m.Groups[3].Value);
                unis.Add(u);
                string r = "U[" + u.Slot + "]." + u.Comp;
                string expr = type == "int" ? "((int)" + r + ")" : type == "bool" ? "(" + r + " > 0.5)" : r;
                return "#define " + name + " " + expr;
            }, RegexOptions.Multiline);

            // textures
            int reg = 1;
            fx = Regex.Replace(fx, @"^[ \t]*texture2D[ \t]+(\w+)[ \t]*\{(.*)\};[ \t]*$", m =>
            {
                var t = new Tex { Name = m.Groups[1].Value, Reg = reg++ };
                foreach (Match kv in Regex.Matches(m.Groups[2].Value, @"(\w+)\s*=\s*(\w+)"))
                {
                    string k = kv.Groups[1].Value, v = kv.Groups[2].Value;
                    if (k == "Width") t.W = int.Parse(v); else if (k == "Height") t.H = int.Parse(v);
                    else if (k == "MipLevels") t.Mips = int.Parse(v);
                    else if (k == "Format") t.Fmt = v == "RGBA16F" ? 10u : v == "RGBA32F" ? 2u : v == "R32F" ? 41u : v == "R16F" ? 54u : v == "RGBA8" ? 28u : v == "R8" ? 61u : 10u;
                }
                texs.Add(t);
                return "Texture2D " + t.Name + " : register(t" + t.Reg + ");";
            }, RegexOptions.Multiline);
            fx = Regex.Replace(fx, @"^[ \t]*sampler2D[ \t]+(\w+)[ \t]*\{[ \t]*Texture[ \t]*=[ \t]*(\w+)[ \t]*;.*\};[ \t]*$", m =>
                "#define " + m.Groups[1].Value + " " + m.Groups[2].Value, RegexOptions.Multiline);
            fx = fx.Replace("ReShade::BackBuffer", "BackBufferTex");

            string cb = "#define ABL_COLORSPACE 2\n"
                + "cbuffer C : register(b0) { float4 U[" + (2 + n / 4) + "]; };\n"
                + "SamplerState smp : register(s0);\n"
                + "Texture2D BackBufferTex : register(t0);\n"
                + "float4 T2L(Texture2D t, float4 c) { return t.SampleLevel(smp, c.xy, c.w); }\n"
                + "#define tex2Dlod(s, c) T2L(s, c)\n";
            return cb + fx;
        }
    }
}
