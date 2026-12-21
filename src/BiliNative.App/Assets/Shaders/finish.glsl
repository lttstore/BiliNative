// What is done to the finished picture, at the size it is shown and in the colours of the display: sharpening,
// then grain. Either is left out when its amount is zero. Both are in one pass, since each further pass over the
// whole window costs an integrated adapter about as much as the work in it.

//!PARAM sharpen
//!TYPE float
//!MINIMUM 0.0
//!MAXIMUM 1.0
0.0

//!PARAM grain
//!TYPE float
//!MINIMUM 0.0
//!MAXIMUM 8.0
0.0

//!HOOK OUTPUT
//!BIND HOOKED
//!DESC sharpen and grain

#define CODE (1.0 / 255.0)

float luma(vec3 color)
{
    return dot(color, vec3(0.2126, 0.7152, 0.0722));
}

// Contrast adaptive sharpening, after AMD FidelityFX CAS: a pixel takes from its four neighbours in proportion to
// the room the brightest and the darkest of the five leave before clipping. Strong edges and dark areas so gain
// little, and nothing is driven into black or white.
vec3 sharpened(vec3 e)
{
    vec3 b = HOOKED_texOff(vec2( 0.0, -1.0)).rgb;
    vec3 d = HOOKED_texOff(vec2(-1.0,  0.0)).rgb;
    vec3 f = HOOKED_texOff(vec2( 1.0,  0.0)).rgb;
    vec3 h = HOOKED_texOff(vec2( 0.0,  1.0)).rgb;
    float le = luma(e), lb = luma(b), ld = luma(d), lf = luma(f), lh = luma(h);
    float low = min(le, min(min(lb, ld), min(lf, lh)));
    float high = max(le, max(max(lb, ld), max(lf, lh)));
    float room = sqrt(clamp(min(low, 1.0 - high) / max(high, 1e-4), 0.0, 1.0));
    // Steps of a few code values in a flat area are noise or what is left of banding, not detail to bring out.
    float w = -0.2 * sharpen * room * smoothstep(1.5 * CODE, 6.0 * CODE, high - low);
    return clamp((e + w * (b + d + f + h)) / (1.0 + 4.0 * w), 0.0, 1.0);
}

// One value per point and frame, evenly spread over 0..1.
float white(ivec2 point, uint seed)
{
    uvec3 v = uvec3(uvec2(point), seed) * 1664525u + 1013904223u;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    return float(v.x >> 8u) * (1.0 / 16777216.0);
}

// Noise of mean 0 and deviation 1, a little coarser than the pixels: it is read between the points of a grid one
// and a half pixels wide. Dividing by the length of the weights keeps its strength the same wherever the pixel
// lies between the points.
float coarse(vec2 at, uint seed)
{
    vec2 p = at / 1.5;
    ivec2 point = ivec2(floor(p));
    vec2 t = p - vec2(point);
    vec4 w = vec4((1.0 - t.x) * (1.0 - t.y), t.x * (1.0 - t.y), (1.0 - t.x) * t.y, t.x * t.y);
    vec4 n = vec4(white(point, seed), white(point + ivec2(1, 0), seed),
                  white(point + ivec2(0, 1), seed), white(point + ivec2(1, 1), seed)) - 0.5;
    return dot(w, n) / length(w) * 3.4641;
}

vec4 hook()
{
    vec4 color = HOOKED_tex(HOOKED_pos);
    if (sharpen > 0.0)
        color.rgb = sharpened(color.rgb);
    if (grain > 0.0) {
        float level = luma(color.rgb);
        // None in black, so that bars and fades stay clean, and less towards white, where it reads as dirt.
        float amount = smoothstep(0.0, 0.06, level) * (1.0 - 0.75 * smoothstep(0.5, 1.0, level));
        // The grain is the same in all three channels: a change of brightness, not of colour.
        color.rgb += grain * CODE * amount * coarse(gl_FragCoord.xy, uint(frame));
    }
    return color;
}
