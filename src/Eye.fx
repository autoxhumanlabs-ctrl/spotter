// The eye: a porcelain ball with a glass iris under a glossy coloured lid, floating over its own shadow.
// Drawn per pixel on the graphics card. Orb.cs feeds it five numbers-of-four and compiles it at start.
float4 A : register(c0);   // gaze x, gaze y (up is +), upper lid edge, lower lid edge (radians above the middle)
float4 B : register(c1);   // pupil size, iris turn, voice level, seconds
float4 C : register(c2);   // colour, box size / ball radius
float4 D : register(c3);   // ball middle in the box (0..1), stretch x, stretch y
float4 E : register(c4);   // distance to the floor in radii, iris swirl, lid tilt, how visible it all is

static const float3 L = float3(-0.42, 0.72, 0.552);        // key light: upper left, towards you
static const float3 LX = float3(0.796, 0.0, 0.605), LY = float3(-0.436, -0.694, 0.573);

// A studio softbox, so the highlight is a crisp window shape and not a blurry dot.
float softbox(float3 r)
{
    float z = dot(r, L);
    float2 q = float2(dot(r, LX), dot(r, LY)) / max(z, 0.05);
    float2 d = abs(q) - float2(0.30, 0.22);
    return smoothstep(0.05, -0.03, length(max(d, 0.0)) - 0.10) * step(0.05, z);
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 p = (uv - D.xy) * C.w; p.y = -p.y;
    float floorY = p.y + E.x;                               // before the stretch: the floor stays put
    float2 sh = float2(p.x * 1.05, floorY * 4.2);
    float shade = 0.34 * exp(-dot(sh, sh) * 1.5) / (0.4 + 0.45 * E.x);

    float s = length(D.zw);
    float2 v = D.zw / max(s, 0.0001);
    p = (p - v * dot(p, v) * (s / (1.0 + s))) * (1.0 + 0.4 * s);
    float r = length(p), aa = max(fwidth(r), 0.0001) * 1.1;

    // ---- ball
    float3 n = float3(p, sqrt(saturate(1.0 - r * r)));
    float3 g = float3(A.xy, sqrt(saturate(1.0 - dot(A.xy, A.xy))));
    float3 gr = normalize(cross(float3(0, 1, 0), g)), gu = cross(g, gr);
    float d = dot(n, g), lit = dot(n, L) * 0.5 + 0.5, rim = pow(1.0 - n.z, 3.0);
    float3 tint = C.rgb, pale = lerp(tint, 1.0, 0.62);

    float3 col = lerp(float3(0.50, 0.54, 0.68), float3(1.0, 0.995, 0.98), smoothstep(0.05, 0.80, lit));
    col = lerp(col, tint, saturate(-n.y * 0.9 - 0.05) * 0.34);             // the coloured floor bounces up
    col = lerp(col, float3(0.86, 0.91, 1.0), rim * 0.55);

    // ---- iris: a disc sunk into the ball, seen through glass, so it shifts as the eye turns
    float3 t = refract(float3(0, 0, -1), n, 0.70);
    float3 q = n + t * ((0.52 - d) / min(dot(t, g), -0.15));
    float2 i = float2(dot(q, gr), dot(q, gu)) / 0.70;
    float ir = length(i), ang = atan2(i.y, i.x) + B.y + E.y * ir * 2.6;
    float fine = 0.5 + 0.5 * sin(ang * 34.0 + 2.4 * sin(ang * 5.0) + ir * 5.0);
    float wide = 0.5 + 0.5 * sin(ang * 5.0 + 1.3 * sin(ang * 2.0));
    float glow = saturate(0.52 - 0.80 * dot(i, L.xy));                      // light gathers on the far side of the glass
    float3 iris = lerp(tint * 0.30, tint * 1.05, smoothstep(0.0, 0.75, glow));
    iris = lerp(iris, lerp(pale, tint.gbr * 0.5 + 0.5, 0.35), smoothstep(0.55, 1.25, glow + 0.16 * wide) * 0.85);
    iris *= 0.90 + 0.22 * fine * smoothstep(1.0, 0.5, ir);
    iris = lerp(iris, pale, E.y * wide * 0.55 * smoothstep(1.0, 0.4, ir));  // thinking: the colours stir
    iris += pale * smoothstep(0.075, 0.0, abs(ir - B.x - 0.085)) * 0.28;    // a bright collar round the pupil
    iris += pale * B.z * 1.2 * smoothstep(0.32, 0.0, abs(frac(ir * 1.3 - B.w * 1.6) - 0.5));    // your voice runs through it as rings
    iris *= 1.0 - 0.72 * smoothstep(0.82, 1.03, ir);
    iris = lerp(iris, float3(0.016, 0.016, 0.040) + tint * 0.10 * glow, smoothstep(B.x + 0.030, B.x - 0.030, ir));
    float edge = length(float2(dot(n, gr), dot(n, gu)));
    float inIris = smoothstep(0.735 + aa, 0.735 - aa, edge) * step(0.0, d);
    col *= 1.0 - 0.35 * smoothstep(0.86, 0.71, edge) * step(0.0, d);
    col = lerp(col, iris, inIris);

    // ---- lids, first their shadow on the ball
    float2x2 tilt = float2x2(cos(E.z), sin(E.z), -sin(E.z), cos(E.z));
    float2 cu = float2(cos(A.z), -sin(A.z)), cl = float2(-cos(A.w), sin(A.w));
    float2 m = float2(mul(tilt, p).y, n.z);
    col *= 1.0 - 0.60 * exp(-saturate(-dot(m, cu)) * 7.0);
    col *= 1.0 - 0.35 * exp(-saturate(-dot(m, cl)) * 11.0);

    float3 nc = normalize(n + (n - g * d) * 0.38 * smoothstep(0.95, 0.35, edge) * step(0.0, d));     // the cornea bulges gently, so highlights slide over it
    float3 rf = reflect(float3(0, 0, -1), nc);
    col = lerp(col, 1.0, 0.94 * softbox(rf));
    col = lerp(col, 1.0, 0.55 * smoothstep(0.968, 0.982, dot(rf, float3(0.46, -0.50, 0.734))));    // a small round second light, low right
    float a = smoothstep(1.0, 1.0 - aa, r);

    float2 pl = p / 1.025; float rl = length(pl);
    float3 nl = float3(pl, sqrt(saturate(1.0 - rl * rl)));
    float2 ml = float2(mul(tilt, pl).y, nl.z);
    float cover = max(dot(ml, cu), dot(ml, cl));
    float3 lid = tint * (0.42 + 0.78 * smoothstep(0.1, 0.95, dot(nl, L) * 0.5 + 0.5));
    lid = lerp(lid, pale, 0.55 * smoothstep(0.075, 0.02, cover) + 0.35 * pow(1.0 - nl.z, 2.5));
    lid = lerp(lid, 1.0, 0.80 * softbox(reflect(float3(0, 0, -1), nl)));
    float la = smoothstep(-aa, aa, cover) * smoothstep(1.0, 1.0 - aa, rl);
    col = lerp(col, lid, la); a = max(a, la);

    // ---- rings in the air while it listens
    float w = frac(B.w * 0.9), ring = smoothstep(0.05, 0.0, abs(r - 1.12 - w * 0.75)) * (1.0 - w) * saturate(B.z * 2.2);
    float air = max(ring * 0.9, 0.0) * (1.0 - a);

    float back = shade * (1.0 - a);
    float3 rgb = saturate(col) * a + tint * air + tint * 0.10 * back;
    return float4(rgb, saturate(a + air + back)) * E.w;
}
