// Smooths out banding: the steps that a low bit rate leaves in gradients and in dark scenes, where whole blocks of
// the picture come out as one flat value each.
//
// The picture is looked at in cells, small squares of the size the codecs code flat areas in. Banding moves the
// level of whole cells, so it is the levels of the cells that are smoothed, over a wide area; what a cell holds
// that is finer than itself is detail and stays. Luma and chroma planes are treated alike, each in its own cells.
//
// The limits are in 8-bit code values of an SDR picture. In PQ or HLG the same value is a far larger step, so the
// player does not load this for HDR video.

//!PARAM strength
//!TYPE float
//!MINIMUM 0.0
//!MAXIMUM 16.0
3.0

//!HOOK LUMA
//!HOOK CHROMA
//!BIND HOOKED
//!SAVE DEBAND_MEAN
//!WIDTH HOOKED.w 4 4 HOOKED.h 1500 > * + /
//!HEIGHT HOOKED.h 4 4 HOOKED.h 1500 > * + /
//!COMPONENTS 2
//!DESC deband: cell means

// A cell is four samples wide, eight in a plane of more than 1500 lines, where everything is twice the size.
// Each tap lies between four samples and so reads their mean.
vec4 hook()
{
    int half_cell = HOOKED_size.y > 1500.0 ? 4 : 2;
    vec2 sum = vec2(0.0);
    for (int y = 0; y < half_cell; y++)
        for (int x = 0; x < half_cell; x++)
            sum += HOOKED_tex(HOOKED_pos + (2.0 * vec2(x, y) + 1.0 - float(half_cell)) * HOOKED_pt).xy;
    return vec4(sum / float(half_cell * half_cell), 0.0, 1.0);
}

//!HOOK LUMA
//!HOOK CHROMA
//!BIND HOOKED
//!SAVE DEBAND_RANGE
//!WIDTH HOOKED.w 4 4 HOOKED.h 1500 > * + /
//!HEIGHT HOOKED.h 4 4 HOOKED.h 1500 > * + /
//!COMPONENTS 4
//!DESC deband: cell ranges

// The lowest and the highest sample of the cell, for each of the plane's two components.
vec4 hook()
{
    int half_cell = HOOKED_size.y > 1500.0 ? 4 : 2;
    vec2 low = vec2(1e9), high = vec2(-1e9);
    for (int y = 0; y < half_cell; y++)
        for (int x = 0; x < half_cell; x++) {
            vec2 at = HOOKED_pos + (2.0 * vec2(x, y) + 1.0 - float(half_cell)) * HOOKED_pt;
#ifdef HOOKED_gather
            vec4 a = HOOKED_gather(at, 0);
            vec4 b = HOOKED_gather(at, 1);
            low = min(low, vec2(min(min(a.x, a.y), min(a.z, a.w)), min(min(b.x, b.y), min(b.z, b.w))));
            high = max(high, vec2(max(max(a.x, a.y), max(a.z, a.w)), max(max(b.x, b.y), max(b.z, b.w))));
#else
            for (int i = 0; i < 4; i++) {
                vec2 value = HOOKED_tex(at + (vec2(i & 1, i >> 1) - 0.5) * HOOKED_pt).xy;
                low = min(low, value);
                high = max(high, value);
            }
#endif
        }
    return vec4(low, high);
}

//!HOOK LUMA
//!BIND DEBAND_MEAN
//!SAVE DEBAND_LEVEL
//!WIDTH DEBAND_MEAN.w
//!HEIGHT DEBAND_MEAN.h
//!COMPONENTS 1
//!DESC deband: brightness

// The luma cells, kept for the chroma planes: reading the brightness there from the luma plane itself costs as
// much as the rest of their passes together.
vec4 hook()
{
    return vec4(DEBAND_MEAN_tex(DEBAND_MEAN_pos).x);
}

//!HOOK LUMA
//!BIND DEBAND_MEAN
//!BIND DEBAND_RANGE
//!SAVE DEBAND_FLAT
//!WIDTH DEBAND_MEAN.w
//!HEIGHT DEBAND_MEAN.h
//!COMPONENTS 4
//!DESC deband: flat cells

#define CODE (1.0 / 255.0)
// How far beyond the cells around it a cell may reach, in code values, before it counts as detail.
#define DETAIL 0.75

// The step that still counts as banding. It is twice as large in the dark, where the blocks are coarsest and a
// step shows most.
float limit(float luma)
{
    return strength * CODE * (2.0 - smoothstep(32.0 * CODE, 128.0 * CODE, luma));
}

// Banding leaves a cell flat, or with one step or ramp between the levels of the cells around it. A cell holding
// anything brighter or darker than every cell around it holds detail: a line, a point, texture.
// Returns the cell's mean, the brightness of the picture there, and how flat the cell is.
vec4 hook()
{
    vec2 mean = DEBAND_MEAN_tex(DEBAND_MEAN_pos).xy;
    vec4 range = DEBAND_RANGE_tex(DEBAND_RANGE_pos);
    vec2 low = mean, high = mean;
    for (int i = 0; i < 9; i++) {
        vec2 near = DEBAND_MEAN_tex(DEBAND_MEAN_pos + (vec2(i % 3, i / 3) - 1.0) * DEBAND_MEAN_pt).xy;
        low = min(low, near);
        high = max(high, near);
    }
    vec2 beyond = max(max(range.zw - high, low - range.xy), 0.0);
    vec2 spread = range.zw - range.xy;
    float luma = mean.x;
    float t = limit(luma);
    float flatness = (1.0 - smoothstep(0.5 * DETAIL * CODE, DETAIL * CODE, max(beyond.x, beyond.y)))
                   * (1.0 - smoothstep(0.75 * t, 1.25 * t, max(spread.x, spread.y)));
    return vec4(mean, luma, flatness);
}

//!HOOK CHROMA
//!BIND DEBAND_LEVEL
//!BIND DEBAND_MEAN
//!BIND DEBAND_RANGE
//!SAVE DEBAND_FLAT
//!WIDTH DEBAND_MEAN.w
//!HEIGHT DEBAND_MEAN.h
//!COMPONENTS 4
//!DESC deband: flat cells

#define CODE (1.0 / 255.0)
#define DETAIL 0.75

float limit(float luma)
{
    return strength * CODE * (2.0 - smoothstep(32.0 * CODE, 128.0 * CODE, luma));
}

// As for luma, with the brightness read from the luma cells.
vec4 hook()
{
    vec2 mean = DEBAND_MEAN_tex(DEBAND_MEAN_pos).xy;
    vec4 range = DEBAND_RANGE_tex(DEBAND_RANGE_pos);
    vec2 low = mean, high = mean;
    for (int i = 0; i < 9; i++) {
        vec2 near = DEBAND_MEAN_tex(DEBAND_MEAN_pos + (vec2(i % 3, i / 3) - 1.0) * DEBAND_MEAN_pt).xy;
        low = min(low, near);
        high = max(high, near);
    }
    vec2 beyond = max(max(range.zw - high, low - range.xy), 0.0);
    vec2 spread = range.zw - range.xy;
    float luma = DEBAND_LEVEL_tex(DEBAND_MEAN_pos).x;
    float t = limit(luma);
    float flatness = (1.0 - smoothstep(0.5 * DETAIL * CODE, DETAIL * CODE, max(beyond.x, beyond.y)))
                   * (1.0 - smoothstep(0.75 * t, 1.25 * t, max(spread.x, spread.y)));
    return vec4(mean, luma, flatness);
}

//!HOOK LUMA
//!HOOK CHROMA
//!BIND DEBAND_FLAT
//!BIND DEBAND_RANGE
//!SAVE DEBAND_ZONE
//!WIDTH DEBAND_FLAT.w
//!HEIGHT DEBAND_FLAT.h
//!COMPONENTS 4
//!DESC deband: lone cells

#define CODE (1.0 / 255.0)

float limit(float luma)
{
    return strength * CODE * (2.0 - smoothstep(32.0 * CODE, 128.0 * CODE, luma));
}

// A line runs through several cells. One cell of detail with flat cells all around it is what is left of a
// block's corner, and would stand out as a speck once everything around it is smooth.
vec4 hook()
{
    vec4 here = DEBAND_FLAT_tex(DEBAND_FLAT_pos);
    if (here.a >= 1.0)
        return here;

    float around = 1.0;
    for (int i = 0; i < 9; i++)
        if (i != 4)
            around = min(around, DEBAND_FLAT_tex(DEBAND_FLAT_pos + (vec2(i % 3, i / 3) - 1.0) * DEBAND_FLAT_pt).a);
    vec4 range = DEBAND_RANGE_tex(DEBAND_RANGE_pos);
    vec2 spread = range.zw - range.xy;
    float t = limit(here.z);
    float lone = smoothstep(0.5, 1.0, around) * (1.0 - smoothstep(2.0 * t, 3.0 * t, max(spread.x, spread.y)));
    return vec4(here.xyz, max(here.a, lone));
}

//!HOOK LUMA
//!HOOK CHROMA
//!BIND DEBAND_ZONE
//!SAVE DEBAND_SMOOTH
//!WIDTH DEBAND_ZONE.w
//!HEIGHT DEBAND_ZONE.h
//!COMPONENTS 4
//!DESC deband: smooth

#define CODE (1.0 / 255.0)
// How far the smoothing reaches, in cells.
#define RADIUS 10.0
#define TAPS 40

float limit(float luma)
{
    return strength * CODE * (2.0 - smoothstep(32.0 * CODE, 128.0 * CODE, luma));
}

// The mean of a flat cell becomes the mean of the flat cells around it that are within the limit of it. The
// result is weighted by how flat the cell is, for the next pass to read between cells.
vec4 hook()
{
    vec4 here = DEBAND_ZONE_tex(DEBAND_ZONE_pos);
    if (here.a <= 0.0)
        return vec4(0.0);

    float t = limit(here.z);
    vec2 sum = here.xy;
    float total = 1.0;
    // A spiral out to the radius, turned by the golden angle from one cell to the next.
    for (int i = 1; i <= TAPS; i++) {
        float r = RADIUS * sqrt(float(i) / float(TAPS));
        float angle = 2.39996323 * float(i);
        vec4 there = DEBAND_ZONE_tex(DEBAND_ZONE_pos + r * vec2(cos(angle), sin(angle)) * DEBAND_ZONE_pt);
        float w = (1.0 - smoothstep(0.5, 1.0, length(there.xy - here.xy) / t)) * there.a;
        sum += w * there.xy;
        total += w;
    }
    return vec4(sum / total, here.z, 1.0) * here.a;
}

//!HOOK LUMA
//!HOOK CHROMA
//!BIND HOOKED
//!BIND DEBAND_SMOOTH
//!DESC deband: apply

#define CODE (1.0 / 255.0)

float limit(float luma)
{
    return strength * CODE * (2.0 - smoothstep(32.0 * CODE, 128.0 * CODE, luma));
}

// A sample moves to the smoothed level around it when it is within the limit of it, so a line or an edge that
// stands out of a flat area stays.
vec4 hook()
{
    vec4 color = HOOKED_tex(HOOKED_pos);
    vec4 smoothed = DEBAND_SMOOTH_tex(HOOKED_pos);
    if (smoothed.a <= 0.0)
        return color;

    vec3 level = smoothed.xyz / smoothed.a;
    float w = 1.0 - smoothstep(0.5, 1.0, length(level.xy - color.xy) / limit(level.z));
    color.xy += smoothed.a * w * (level.xy - color.xy);
    return color;
}
