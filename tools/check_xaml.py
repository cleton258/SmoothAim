#!/usr/bin/env python3
"""Verificação estática XAML <-> C# (corre no CI antes do build; apanha erros que só rebentariam ao abrir a janela).
 - cada {Binding X} aponta para uma propriedade pública existente no código da app
 - cada Click/Selection/Mouse... = "OnX" tem o método correspondente no code-behind
 - cada {StaticResource K} / {DynamicResource K} existe como x:Key
 - XML bem formado; x:Class coincide com o code-behind
"""
import re, sys, glob, xml.dom.minidom as md

app = "src/SmoothAim.App"
errors = []
xaml_files = [f"{app}/MainWindow.xaml", f"{app}/App.xaml", f"{app}/TestPage.xaml"]
cs_text = "\n".join(open(f, encoding="utf-8").read() for f in glob.glob(f"{app}/*.cs"))
props = set(re.findall(r"public\s+(?:static\s+)?(?:readonly\s+)?[\w<>\[\],.?\s]+?\s+(\w+)\s*(?:\{|=>|;|=)", cs_text))
props |= set(re.findall(r"public\s+\w+\s+(\w+)\s*\(", cs_text))           # métodos públicos
props |= set(re.findall(r"record\s+\w+\s*\(([^)]*)\)", cs_text) and
             [w for grp in re.findall(r"record\s+\w+\s*\(([^)]*)\)", cs_text) for w in re.findall(r"(\w+)\s*(?:,|$)", grp)])
methods = set(re.findall(r"\b(?:void|bool|Task|int)\s+(\w+)\s*\(", cs_text))
keys, used = set(), []
for f in xaml_files:
    t = open(f, encoding="utf-8").read()
    try: md.parseString(t.encode("utf-8"))
    except Exception as e: errors.append(f"{f}: XML inválido: {e}")
    keys |= set(re.findall(r'x:Key="([^"]+)"', t))
    for m in re.finditer(r"\{Binding\s*([^}]*)\}", t):
        body = m.group(1)
        if "ElementName" in body or "RelativeSource" in body: continue
        pm = re.match(r"(?:Path=)?([^,\s=]+)", body.strip())
        if not pm or not pm.group(1) or "=" in pm.group(1): continue
        for seg in re.split(r"[./]", pm.group(1)):
            seg = re.sub(r"\[.*\]", "", seg)
            if seg and seg not in props: errors.append(f"{f}: binding para '{seg}' (em '{pm.group(1)}') não existe no código")
    for m in re.finditer(r'\b[A-Z]\w*="(On\w+)"', t):
        if m.group(1) not in methods: errors.append(f"{f}: manipulador '{m.group(1)}' não existe no code-behind")
    used += [(f, k) for k in re.findall(r"\{(?:Static|Dynamic)Resource\s+(\w+)\}", t)]
for f, k in used:
    if k not in keys and not k.startswith("{"): errors.append(f"{f}: recurso '{k}' não definido")
cls = re.search(r'x:Class="([^"]+)"', open(f"{app}/MainWindow.xaml", encoding="utf-8").read())
if cls and f"partial class {cls.group(1).split('.')[-1]}" not in cs_text: errors.append("x:Class de MainWindow sem partial class correspondente")
print(f"{len(props)} membros públicos, {len(methods)} métodos, {len(keys)} recursos verificados")
for e in errors: print("ERRO:", e)
sys.exit(1 if errors else 0)
