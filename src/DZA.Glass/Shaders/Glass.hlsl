// DZA WinMac - Liquid Glass shader (Direct3D 11, shader model 5.0).
//
// Draws one glass panel (a rounded-rectangle signed-distance field) plus nested glass tiles into a
// premultiplied-alpha swap chain. The glass is computed per pixel:
//   * optical refraction: pixels in the curved "bezel" sample the backdrop at a displaced position,
//     pushed along the shape's outward normal by a lens profile (strongest at the rim);
//   * chromatic dispersion: red/green/blue use slightly different displacement strengths;
//   * adaptive blur: mip-level sampling of the backdrop, sharper toward the rim;
//   * specular rim lighting: a key light and a bounce light, with the key light steered by the cursor;
//   * soft contact shadow and a thin edge line.
// Nothing here reads or writes any other application's pixels; the backdrop is either our own procedural
// wallpaper, our own wallpaper layer, or an opt-in GPU copy of the desktop (never CPU-readable).

cbuffer GlassParams : register(b0)
{
    float2 viewSize;        // window size in pixels
    float2 monitorSize;     // backdrop texture size in pixels
    float2 windowOrigin;    // window top-left within the monitor, pixels
    float  timeSeconds;
    float  dark;            // 0 = light appearance, 1 = dark appearance
    float4 panel;           // x, y, width, height of the glass panel in window pixels
    float  cornerRadius;
    float  refraction;      // 0..2
    float  dispersion;      // 0..1 relative colour separation
    float  blurLod;         // mip level used for the frosted interior
    float2 cursor;          // cursor position in window pixels
    float  cursorInfluence; // 0..1, how strongly the cursor steers highlights
    float  backdropMode;    // 0 = procedural wallpaper, 1 = sampled texture, 2 = reduced (tint only)
    float  tileCount;
    float  bezel;           // width of the refracting rim in pixels
    float  shadowSize;      // shadow blur radius in pixels
    float  transparency;    // 0..1.5 scales how see-through the glass is
    float4 tiles[16];       // x = centre x, y = centre y, z = half size, w = hover amount 0..1
    float4 tileState[16];   // x = has icon, y = running, z = active, w = icon atlas slot
    float  complexity;      // 0 = performance, 1 = standard, 2 = maximum
    float  dpiScale;
    float2 _pad;
    float4 overlayRect;       // x, y, width, height of the premultiplied overlay texture (text, glyphs) in window pixels; width 0 = none
    float4 highlights[4];     // x, y, width, height of hover / selection pills
    float4 highlightStyle[4]; // x = corner radius, y = opacity (0 = off)
};

Texture2D    backdropTex  : register(t0);
Texture2D    iconAtlas    : register(t1);   // 4 x 4 slots of 128 x 128 premultiplied icons (512 x 512)
Texture2D    overlayTex   : register(t2);   // premultiplied BGRA UI text and glyphs, drawn 1:1 over everything
SamplerState linearClamp  : register(s0);

struct VSOut { float4 pos : SV_Position; };

VSOut VSMain(uint id : SV_VertexID)
{
    float2 uv = float2((id << 1) & 2, id & 2);
    VSOut o;
    o.pos = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return o;
}

static const float3 kPalette[8] = {
    float3(0.20, 0.52, 0.98), float3(0.98, 0.36, 0.38), float3(0.30, 0.78, 0.45), float3(0.99, 0.74, 0.22),
    float3(0.62, 0.40, 0.92), float3(0.25, 0.75, 0.85), float3(0.97, 0.52, 0.28), float3(0.55, 0.60, 0.68)
};

float sdRoundRect(float2 p, float2 centre, float2 halfSize, float r)
{
    float2 q = abs(p - centre) - halfSize + r;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

float panelSD(float2 p)
{
    return sdRoundRect(p, panel.xy + panel.zw * 0.5, panel.zw * 0.5, cornerRadius);
}

// A soft, colourful stand-in wallpaper used when we are not sampling the real desktop. The thin bright
// ribbon exists so refraction is easy to see during testing.
float3 proceduralWallpaper(float2 uv)
{
    float3 a = lerp(float3(0.10, 0.30, 0.62), float3(0.50, 0.32, 0.78), uv.x);
    float3 b = lerp(float3(0.98, 0.62, 0.46), float3(0.22, 0.10, 0.36), uv.y);
    float3 c = lerp(a, b, smoothstep(0.10, 0.95, uv.y * 0.85 + uv.x * 0.25));
    float2 d1 = uv - float2(0.24, 0.34);
    float2 d2 = uv - float2(0.80, 0.64);
    c += exp(-dot(d1, d1) * 14.0) * float3(0.30, 0.20, 0.10);
    c += exp(-dot(d2, d2) * 10.0) * float3(0.05, 0.25, 0.35);
    float ribbon = smoothstep(0.014, 0.0, abs(uv.y - (0.90 + 0.04 * sin(uv.x * 11.0))));
    c += ribbon * 0.30;
    float grid = step(0.985, frac(uv.x * 40.0)) + step(0.985, frac(uv.y * 22.5));
    c += grid * 0.035;
    return saturate(c);
}

float3 blurredWallpaper(float2 screenPx, float lod)
{
    float2 uv = screenPx / monitorSize;
    if (complexity < 0.5)
    {
        return proceduralWallpaper(uv);   // performance tier: one tap, no blur
    }
    float r = lod * 3.0;
    float3 acc = 0.0;
    [unroll] for (int y = -1; y <= 1; ++y)
    {
        [unroll] for (int x = -1; x <= 1; ++x)
        {
            acc += proceduralWallpaper(uv + float2(x, y) * r / monitorSize);
        }
    }
    return acc / 9.0;
}

float3 sampleBackdrop(float2 screenPx, float lod)
{
    if (backdropMode > 0.5 && backdropMode < 1.5)
    {
        return backdropTex.SampleLevel(linearClamp, screenPx / monitorSize, lod).rgb;
    }
    return blurredWallpaper(screenPx, lod);
}

float4 glassPanel(float2 p)
{
    float2 panelCentre = panel.xy + panel.zw * 0.5;
    float d = panelSD(p);
    float coverage = saturate(0.5 - d);

    // Soft drop shadow, offset downward.
    float ds = panelSD(p - float2(0.0, shadowSize * 0.45));
    float shadow = exp(-max(ds, 0.0) / max(shadowSize * 0.5, 1.0)) * (dark > 0.5 ? 0.42 : 0.30);

    if (d > 0.75)
    {
        return float4(0.0, 0.0, 0.0, shadow);
    }

    // Outward 2D normal from the SDF gradient.
    float2 e = float2(1.0, 0.0);
    float2 g = float2(panelSD(p + e.xy) - panelSD(p - e.xy), panelSD(p + e.yx) - panelSD(p - e.yx));
    float2 n = g / max(length(g), 1e-4);

    float depthIn = -d;                                   // pixels inside the edge
    float x = saturate(depthIn / max(bezel, 1.0));        // 0 at the rim .. 1 at the inner bezel edge
    float lens = pow(1.0 - x, 1.5);                       // lens profile: strongest at the rim, wide enough to read as a curved surface

    float3 col;
    float glassAlpha = 1.0;

    if (backdropMode > 1.5)
    {
        // Reduced mode: no backdrop access at all, tinted translucency only.
        col = dark > 0.5 ? float3(0.10, 0.11, 0.14) : float3(0.93, 0.94, 0.96);
        glassAlpha = saturate(0.58 * transparency);
    }
    else
    {
        float2 screen = windowOrigin + p;
        float disp = refraction * bezel * 1.45 * lens;
        float lod = blurLod * lerp(0.30, 1.0, x);
        float2 off = n * disp;
        if (complexity < 0.5)
        {
            col = sampleBackdrop(screen + off, lod);          // performance tier: no chromatic dispersion
        }
        else
        {
            col.r = sampleBackdrop(screen + off * (1.0 + dispersion), lod).r;
            col.g = sampleBackdrop(screen + off,                       lod).g;
            col.b = sampleBackdrop(screen + off * (1.0 - dispersion), lod).b;
        }
        if (complexity > 1.5)
        {
            // Maximum tier: a faint reflection of the surroundings near the rim (what the curved edge mirrors).
            float3 refl = sampleBackdrop(screen - n * (bezel * 2.2 + 14.0), lod * 1.6);
            col = lerp(col, refl, pow(1.0 - x, 3.0) * 0.28);
        }

        // Adaptive tint: darker backdrops get a lighter veil and vice versa so contrast stays readable.
        float luma = dot(col, float3(0.299, 0.587, 0.114));
        float3 tint = dark > 0.5 ? float3(0.05, 0.06, 0.09) : float3(1.0, 1.0, 1.0);
        float tintAmt = (dark > 0.5 ? 0.22 : 0.09) * (1.5 - transparency * 0.5);
        tintAmt += (dark > 0.5 ? 0.0 : 0.06) * saturate(0.4 - luma);
        col = lerp(col, tint, saturate(tintAmt));
        // Liquid glass keeps (and slightly enriches) the colour of what is behind it.
        float keep = dot(col, float3(0.299, 0.587, 0.114));
        col = saturate(lerp(float3(keep, keep, keep), col, 1.30));
    }

    // Vertical sheen across the pane.
    float vy = saturate((p.y - panel.y) / max(panel.w, 1.0));
    col += (dark > 0.5 ? 0.02 : 0.03) * (1.0 - vy);

    // Lighting: key light from the upper left, steered by the cursor; weaker bounce from the opposite side.
    float2 toCursor = cursor - panelCentre;
    float2 steer = length(toCursor) > 1.0 ? normalize(toCursor) : float2(0.0, 0.0);
    float2 L = normalize(float2(-0.55, -0.83) + steer * 0.95 * cursorInfluence);
    float rimMask = exp(-depthIn / max(bezel * 0.12, 1.0));
    float key = pow(saturate(dot(n, L)), 4.0) * rimMask;
    float bounce = pow(saturate(dot(n, -L)), 5.0) * rimMask * 0.55;
    float fresnel = pow(1.0 - x, 3.0) * 0.035;
    float edgeLine = smoothstep(1.2, 0.0, depthIn) * (dark > 0.5 ? 0.14 : 0.26);
    // Volume: the side facing away from the light is a touch darker just inside the rim, the lit side catches a crisp specular.
    float inner = pow(1.0 - x, 2.0) * saturate(dot(n, -L));
    col *= 1.0 - 0.10 * inner;
    col += key * 0.55 + bounce * 0.40 + fresnel + edgeLine;

    // Cursor-following soft highlight inside the glass.
    float2 dc = p - cursor;
    col += exp(-dot(dc, dc) / (2.0 * 70.0 * 70.0)) * cursorInfluence * (dark > 0.5 ? 0.04 : 0.05);

    col = saturate(col);
    float a = coverage * glassAlpha;
    float outAlpha = a + shadow * (1.0 - coverage);
    return float4(col * a, outAlpha);
}

// A nested glass tile (for example a Dock icon). Returns premultiplied colour; alpha is coverage.
// A real application icon from the atlas, drawn with a soft contact shadow. Premultiplied output.
float4 iconTile(float2 p, float4 T, float4 S)
{
    float r = T.z * 0.235;
    float dt = sdRoundRect(p, T.xy, T.zz, r);
    float shadow = exp(-max(dt, 0.0) / 5.0) * 0.18;
    if (dt > 8.0)
    {
        return 0.0;
    }
    float2 local = (p - (T.xy - T.zz)) / (2.0 * T.z);
    float4 icon = 0.0;
    if (local.x >= 0.0 && local.x <= 1.0 && local.y >= 0.0 && local.y <= 1.0)
    {
        float slot = S.w;
        float2 cell = float2(fmod(slot, 4.0), floor(slot / 4.0));
        float2 lo = cell / 4.0 + 0.5 / 512.0;
        float2 hi = (cell + 1.0) / 4.0 - 0.5 / 512.0;
        float d = 0.25 / (2.0 * T.z) / 4.0;   // quarter of a destination pixel, in atlas uv: 2x2 supersampling when shrinking
        float2 uv = (cell + local) / 4.0;
        icon  = iconAtlas.SampleLevel(linearClamp, clamp(uv + float2(-d, -d), lo, hi), 0);
        icon += iconAtlas.SampleLevel(linearClamp, clamp(uv + float2( d, -d), lo, hi), 0);
        icon += iconAtlas.SampleLevel(linearClamp, clamp(uv + float2(-d,  d), lo, hi), 0);
        icon += iconAtlas.SampleLevel(linearClamp, clamp(uv + float2( d,  d), lo, hi), 0);
        icon *= 0.25;
        icon.rgb += T.w * 0.04 * icon.a;       // a touch brighter while hovered
    }
    float a = saturate(icon.a + shadow * (1.0 - icon.a));
    return float4(icon.rgb, a);
}

float4 glassTile(float2 p, float4 T, int index, float2 L)
{
    float r = T.z * 0.235;
    float dt = sdRoundRect(p, T.xy, T.zz, r);
    if (dt > 6.0)
    {
        return 0.0;
    }
    float cov = saturate(0.5 - dt);
    float2 e = float2(1.0, 0.0);
    float2 tn = normalize(float2(sdRoundRect(p + e.xy, T.xy, T.zz, r) - sdRoundRect(p - e.xy, T.xy, T.zz, r),
                                 sdRoundRect(p + e.yx, T.xy, T.zz, r) - sdRoundRect(p - e.yx, T.xy, T.zz, r)) + 1e-5);
    float v = saturate((p.y - (T.y - T.z)) / (2.0 * T.z));
    float3 baseCol = kPalette[index & 7];
    float3 c = lerp(baseCol * 1.18, baseCol * 0.72, v);
    c += T.w * 0.10;
    c += pow(saturate(dot(tn, L)), 4.0) * smoothstep(3.5, 0.0, -dt) * 0.55;
    c += smoothstep(1.5, 0.0, -dt) * 0.14;
    c = saturate(c);

    float contactShadow = exp(-max(dt, 0.0) / 5.0) * 0.20 * (1.0 - cov);
    return float4(c * cov, saturate(cov + contactShadow));
}

float4 PSMain(VSOut input) : SV_Target
{
    float2 p = input.pos.xy;
    float4 outc = glassPanel(p);

    float2 panelCentre = panel.xy + panel.zw * 0.5;
    float2 toCursor = cursor - panelCentre;
    float2 steer = length(toCursor) > 1.0 ? normalize(toCursor) : float2(0.0, 0.0);
    float2 L = normalize(float2(-0.55, -0.83) + steer * 0.95 * cursorInfluence);

    // Tiles are composited with the standard premultiplied "over" operator, independent of the panel,
    // so magnified tiles may rise above the glass shelf without being clipped.
    [loop] for (int t = 0; t < 16; ++t)
    {
        if (t >= (int)tileCount) break;
        float4 tile = tileState[t].x > 0.5 ? iconTile(p, tiles[t], tileState[t]) : glassTile(p, tiles[t], t, L);
        outc = tile + outc * (1.0 - tile.a);
    }

    // Running-application indicators: a small dot under the tile (larger and brighter for the active application).
    [loop] for (int k = 0; k < 16; ++k)
    {
        if (k >= (int)tileCount) break;
        if (tileState[k].y < 0.5) continue;
        float rad = (tileState[k].z > 0.5 ? 2.5 : 1.9) * dpiScale;
        float2 centre = float2(tiles[k].x, tiles[k].y + tiles[k].z + 6.0 * dpiScale);
        float cd = length(p - centre) - rad;
        float cover = saturate(0.5 - cd);
        float3 dotCol = dark > 0.5 ? float3(1.0, 1.0, 1.0) : float3(0.12, 0.12, 0.14);
        float dotA = cover * (tileState[k].z > 0.5 ? 0.95 : 0.6);
        float4 dotPix = float4(dotCol * dotA, dotA);
        outc = dotPix + outc * (1.0 - dotPix.a);
    }

    // Hover / selection pills (white veil in dark mode, dark veil in light mode).
    [unroll] for (int h = 0; h < 4; ++h)
    {
        float op = highlightStyle[h].y;
        if (op < 0.002) continue;
        float2 hs = highlights[h].zw * 0.5;
        float hd = sdRoundRect(p, highlights[h].xy + hs, hs, highlightStyle[h].x);
        float hc = saturate(0.5 - hd) * op;
        float3 hcol = dark > 0.5 ? float3(1.0, 1.0, 1.0) : float3(0.0, 0.0, 0.0);
        float hva = hc * (dark > 0.5 ? 0.20 : 0.12);
        outc = float4(hcol * hva, hva) + outc * (1.0 - hva);
    }

    // UI text and glyphs rasterised on the CPU, composited 1:1 (no filtering, so text stays crisp).
    if (overlayRect.z > 0.5)
    {
        int2 q = int2(floor(p - overlayRect.xy));
        if (q.x >= 0 && q.y >= 0 && q.x < (int)overlayRect.z && q.y < (int)overlayRect.w)
        {
            float4 o = overlayTex.Load(int3(q, 0));
            outc = o + outc * (1.0 - o.a);
        }
    }
    return outc;
}
