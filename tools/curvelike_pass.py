#!/usr/bin/env python3
"""One-off: evaluate the ABL profile once per frame in a 1x1 pass (texCurveLike) instead of per output pixel,
so the cost no longer grows with the number of profile points."""
import re, sys, glob, os
for f in sorted(glob.glob(os.path.join(sys.argv[1], 'ABL_DTM*.fx'))):
    t = open(f, newline='').read()
    suf = re.search(r'texture2D texState(\w*)', t).group(1)
    if 'texCurveLike' in t: continue
    tex = ('texture2D texCurveLike%s { Width = 1; Height = 1; Format = R32F; };\n'
           'sampler2D sCurveLike%s   { Texture = texCurveLike%s; MinFilter = POINT; MagFilter = POINT; MipFilter = POINT; };\n') % (suf, suf, suf)
    m = re.search(r'sampler2D sState%s[^\n]*\n' % suf, t)
    t = t[:m.end()] + tex + t[m.end():]
    ps = ('// the allowed peak (profile lookup) is evaluated once per frame here, not per output pixel\n'
          'float4 PS_CurveLike(float4 vpos : SV_Position, float2 uv : TEXCOORD) : SV_Target\n{\n'
          '    return float4(GetCurveLike(tex2Dlod(sState%s, float4(0.5, 0.5, 0, 0))), 0.0, 0.0, 1.0);\n}\n\n') % suf
    i = t.index('float4 PS_Copy')
    t = t[:i] + ps + t[i:]
    t, n1 = re.subn(r'(    pass Smooth \{[^\n]*\n)', r'\1    pass CurveLike { VertexShader = PostProcessVS; PixelShader = PS_CurveLike; RenderTarget = texCurveLike%s; }\n' % suf, t)
    t, n2 = re.subn(r'float curveLike = GetCurveLike\(st\);', 'float curveLike = tex2Dlod(sCurveLike%s, float4(0.5, 0.5, 0, 0)).x;' % suf, t)
    t, n3 = re.subn(r'float  clPrev = GetCurveLike\(stPrev\);', 'float  clPrev = max(tex2Dlod(sCurveLike%s, float4(0.5, 0.5, 0, 0)).x, 1.0);   // last frame\'s value' % suf, t)
    open(f, 'w', newline='').write(t)
    print(os.path.basename(f), suf, n1, n2, n3)
