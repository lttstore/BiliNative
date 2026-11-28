"""Generate WinUI ThemeDictionaries from docs/ui-spec/01-design-tokens.md sections 2.1/2.2."""
import re
import sys

src, dst = sys.argv[1], sys.argv[2]
text = open(src, encoding="utf-8").read()

sec21 = text[text.index("### 2.1"):text.index("### 2.2")]
sec22 = text[text.index("### 2.2"):text.index("### 2.3")]

base = []  # (name, light, dark)
for m in re.finditer(r"^\| `--([A-Za-z0-9_]+)` \| `(#[0-9A-Fa-f]{6})` \| `(#[0-9A-Fa-f]{6})` \|", sec21, re.M):
    base.append(m.groups())

sem = []
for m in re.finditer(r"^\| `--([A-Za-z0-9_]+)` \| `var\(--[A-Za-z0-9_]+\)` \| `(#[0-9A-Fa-f]{6})` \| `(#[0-9A-Fa-f]{6})` \|", sec22, re.M):
    sem.append(m.groups())


def pascal(name):
    return "".join(p[:1].upper() + p[1:] for p in name.split("_"))


def argb(h):
    return "#FF" + h[1:].upper()


def theme_block(key, idx):
    out = [f'        <ResourceDictionary x:Key="{key}">']
    out.append("            <!-- Base palette -->")
    for row in base:
        out.append(f'            <Color x:Key="{row[0]}">{argb(row[idx])}</Color>')
    for row in base:
        if row[0] in ("Or1", "Or5", "Pi4", "Ga2", "Wh0"):
            out.append(f'            <SolidColorBrush x:Key="{row[0]}Brush" Color="{argb(row[idx])}" />')
    out.append("            <!-- Semantic tokens -->")
    for row in sem:
        n = pascal(row[0])
        out.append(f'            <Color x:Key="{n}Color">{argb(row[idx])}</Color>')
        out.append(f'            <SolidColorBrush x:Key="{n}Brush" Color="{argb(row[idx])}" />')
    # Scrollbar thumb uses Ga5 rgb at fixed alphas
    ga5 = next(r for r in base if r[0] == "Ga5")[idx][1:]
    for a, suffix in ((0x4D, ""), (0x66, "PointerOver"), (0x80, "Pressed")):
        out.append(f'            <SolidColorBrush x:Key="ScrollThumb{suffix}Brush" Color="#{a:02X}{ga5.upper()}" />')
    for a, suffix in ((0x80, ""), (0x99, "PointerOver"), (0xB3, "Pressed")):
        out.append(f'            <SolidColorBrush x:Key="PageScrollThumb{suffix}Brush" Color="#{a:02X}{ga5.upper()}" />')
    out.append("        </ResourceDictionary>")
    return "\n".join(out)


light_only = []
for row in base:
    light_only.append(f'    <Color x:Key="{row[0]}_u">{argb(row[1])}</Color>')

xaml = f'''<?xml version="1.0" encoding="utf-8"?>
<!-- Generated from docs/ui-spec/01-design-tokens.md (sections 2.1-2.4). -->
<ResourceDictionary
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <ResourceDictionary.ThemeDictionaries>
{theme_block("Light", 1)}
{theme_block("Dark", 2)}
    </ResourceDictionary.ThemeDictionaries>

    <!-- Theme-independent colors (suffix _u) -->
{chr(10).join(light_only)}

    <!-- Hard-coded colors shared by both themes -->
    <SolidColorBrush x:Key="BadgeRedBrush" Color="#FFF04C49" />
    <SolidColorBrush x:Key="SearchKeywordBrush" Color="#FFF25D8E" />
    <SolidColorBrush x:Key="ToastBackgroundBrush" Color="#E62F3238" />
    <SolidColorBrush x:Key="ErrorToastBackgroundBrush" Color="#CCE40C0C" />
    <SolidColorBrush x:Key="DialogMaskBrush" Color="#8018191C" />
    <SolidColorBrush x:Key="SwitchOffTrackBrush" Color="#FFDCDFE6" />
    <SolidColorBrush x:Key="CoverPlaceholderBrush" Color="#FFEEEEEE" />
    <SolidColorBrush x:Key="HoverLayerBrush" Color="#B3000000" />
    <SolidColorBrush x:Key="ControlButtonBrush" Color="#4DFFFFFF" />
</ResourceDictionary>
'''
open(dst, "w", encoding="utf-8").write(xaml)
print(f"base={len(base)} semantic={len(sem)}")
