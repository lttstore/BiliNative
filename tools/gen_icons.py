"""Generate Themes/Icons.xaml: one ControlTemplate per icon, keyed Icon.<Name>, for BiliIcon.

Icons come from the SVG files in tools/icons/svg (file name in kebab case -> Name); their currentColor
maps to the host control's Foreground.

Usage: python tools/gen_icons.py tools/icons src/BiliNative.App/Themes/Icons.xaml
"""
import os
import re
import sys
import xml.etree.ElementTree as ET

icons_dir, dst = sys.argv[1], sys.argv[2]
src_dir = os.path.join(icons_dir, "svg")
NS = "{http://www.w3.org/2000/svg}"
CMD_ARGS = {"m": 2, "l": 2, "h": 1, "v": 1, "c": 6, "s": 4, "q": 4, "t": 2, "a": 7, "z": 0}
NUM = re.compile(r"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?")


def tokenize_path(d):
    """Yield (command, args) with one argument group per command (implicit repeats made explicit)."""
    groups, i, cmd, args = [], 0, None, []
    while i < len(d):
        ch = d[i]
        if ch.isspace() or ch == ",":
            i += 1
            continue
        if ch.isalpha():
            cmd = ch
            if cmd.lower() == "z":
                groups.append((cmd, []))
            i += 1
            continue
        if cmd.lower() == "a" and len(args) in (3, 4):
            args.append(float(ch))  # single-digit arc flag
            i += 1
        else:
            m = NUM.match(d, i)
            if not m:
                raise ValueError(f"bad path near {d[i:i+20]!r}")
            args.append(float(m.group(0)))
            i = m.end()
        if len(args) == CMD_ARGS[cmd.lower()]:
            groups.append((cmd, args))
            args = []
            # Extra coordinate pairs after a moveto are implicit linetos.
            if cmd == "m":
                cmd = "l"
            elif cmd == "M":
                cmd = "L"
    return groups


def drop_spikes(groups):
    """Remove a relative lineto that is immediately retraced. Browsers bevel the resulting 180-degree join,
    while XAML draws a miter spike up to the miter limit."""
    out = []
    for cmd, a in groups:
        if cmd == "l" and out and out[-1][0] == "l":
            p = out[-1][1]
            if abs(p[0] + a[0]) < 0.01 and abs(p[1] + a[1]) < 0.01:
                out.pop()
                continue
        out.append((cmd, a))
    return out


def normalize_path(d):
    """Emit XAML path markup. XAML resolves a relative moveto after Z against the previous
    segment end instead of the subpath start, so such movetos are rewritten as absolute."""
    out = []
    x = y = sx = sy = 0.0
    prev = None
    for cmd, a in drop_spikes(tokenize_path(d)):
        low, rel = cmd.lower(), cmd.islower()
        if low == "z":
            out.append(cmd)
            x, y = sx, sy
        elif low == "m":
            nx, ny = (x + a[0], y + a[1]) if rel else (a[0], a[1])
            if rel and prev is not None and prev.lower() == "z":
                out.append(f"M {nx:g} {ny:g}")
            else:
                out.append(f"{cmd} {a[0]:g} {a[1]:g}")
            x, y = sx, sy = nx, ny
        else:
            out.append(cmd + " " + " ".join(f"{v:g}" for v in a))
            if low == "h":
                x = x + a[0] if rel else a[0]
            elif low == "v":
                y = y + a[0] if rel else a[0]
            else:
                ex, ey = a[-2], a[-1]
                x, y = (x + ex, y + ey) if rel else (ex, ey)
        prev = cmd
    return " ".join(out)


def color(v, inherited):
    if v is None:
        return inherited
    v = v.strip()
    if v == "none":
        return None
    if v == "currentColor":
        return "{TemplateBinding Foreground}"
    if v == "white":
        return "#FFFFFFFF"
    if v.startswith("#"):
        h = v[1:]
        if len(h) == 3:
            h = "".join(c * 2 for c in h)
        return "#FF" + h.upper() if len(h) == 6 else "#" + h[6:8].upper() + h[:6].upper()
    raise ValueError(v)


def style_attrs(el):
    attrs = dict(el.attrib)
    for part in attrs.pop("style", "").split(";"):
        if ":" in part:
            k, v = part.split(":", 1)
            attrs[k.strip()] = v.strip()
    return attrs


def shape_props(a, ctx):
    fill = color(a.get("fill"), ctx["fill"])
    stroke = color(a.get("stroke"), ctx["stroke"])
    props = []
    if fill:
        props.append(f'Fill="{fill}"')
    if stroke:
        props.append(f'Stroke="{stroke}"')
        props.append(f'StrokeThickness="{a.get("stroke-width", ctx["sw"])}"')
        cap = a.get("stroke-linecap", ctx["cap"])
        if cap:
            c = {"round": "Round", "square": "Square", "butt": "Flat"}[cap]
            props.append(f'StrokeStartLineCap="{c}" StrokeEndLineCap="{c}"')
        join = a.get("stroke-linejoin", ctx["join"])
        if join:
            props.append(f'StrokeLineJoin="{ {"round": "Round", "miter": "Miter", "bevel": "Bevel"}[join] }"')
    op = a.get("opacity")
    if op:
        props.append(f'Opacity="{float(op):g}"')
    return props


def walk(el, ctx, out):
    a = style_attrs(el)
    tag = el.tag.replace(NS, "")
    ctx = dict(ctx)
    for k, ck in (("fill", "fill"), ("stroke", "stroke")):
        if k in a and tag in ("g", "svg"):
            ctx[ck] = color(a[k], ctx[ck])
    for k, ck in (("stroke-width", "sw"), ("stroke-linecap", "cap"), ("stroke-linejoin", "join"), ("fill-rule", "rule")):
        if k in a and tag in ("g", "svg"):
            ctx[ck] = a[k]
    if "transform" in a:
        raise ValueError("transform unsupported")
    if tag in ("svg", "g"):
        for c in el:
            walk(c, ctx, out)
    elif tag == "path":
        rule = a.get("fill-rule", ctx["rule"])
        data = ("F0 " if rule == "evenodd" else "F1 ") + normalize_path(a["d"])
        out.append(f'<Path Data="{data}" {" ".join(shape_props(a, ctx))} />')
    elif tag == "rect":
        x, y = float(a.get("x", 0)), float(a.get("y", 0))
        rx = a.get("rx", a.get("ry", "0"))
        out.append(f'<Rectangle Canvas.Left="{x:g}" Canvas.Top="{y:g}" Width="{a["width"]}" Height="{a["height"]}" '
                   f'RadiusX="{rx}" RadiusY="{rx}" {" ".join(shape_props(a, ctx))} />')
    elif tag == "circle":
        cx, cy, r = float(a["cx"]), float(a["cy"]), float(a["r"])
        out.append(f'<Ellipse Canvas.Left="{cx - r:g}" Canvas.Top="{cy - r:g}" Width="{2 * r:g}" Height="{2 * r:g}" '
                   f'{" ".join(shape_props(a, ctx))} />')
    elif tag in ("defs", "clipPath", "title"):
        pass
    else:
        raise ValueError(f"unsupported <{tag}>")


def pascal(stem):
    return "".join(p.capitalize() for p in stem.split("-"))


templates = {}
for fn in sorted(os.listdir(src_dir)):
    if not fn.endswith(".svg"):
        continue
    root = ET.parse(os.path.join(src_dir, fn)).getroot()
    vb = [float(v) for v in root.attrib["viewBox"].replace(",", " ").split()]
    # SVG default fill is black; the client colors such icons through CSS, so map it to Foreground.
    ctx = {"fill": "{TemplateBinding Foreground}", "stroke": None, "sw": "1", "cap": None, "join": None, "rule": None}
    shapes = []
    walk(root, ctx, shapes)
    name = pascal(fn[:-4])
    canvas = f'<Canvas Width="{vb[2]:g}" Height="{vb[3]:g}"'
    if vb[0] or vb[1]:
        canvas += f'><Canvas.RenderTransform><TranslateTransform X="{-vb[0]:g}" Y="{-vb[1]:g}" /></Canvas.RenderTransform'
    canvas += ">"
    body = "\n                ".join(shapes)
    templates[name] = f'''    <ControlTemplate x:Key="Icon.{name}" TargetType="ContentControl">
        <Viewbox Stretch="Uniform">
            {canvas}
                {body}
            </Canvas>
        </Viewbox>
    </ControlTemplate>'''

xaml = '''<?xml version="1.0" encoding="utf-8"?>
<!-- Generated by tools/gen_icons.py from tools/icons. Do not edit by hand. -->
<ResourceDictionary
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
''' + "\n".join(templates[n] for n in sorted(templates)) + "\n</ResourceDictionary>\n"
open(dst, "w", encoding="utf-8").write(xaml)
print(len(templates), "icons")
