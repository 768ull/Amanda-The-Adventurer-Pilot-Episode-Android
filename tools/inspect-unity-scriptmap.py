import os
import sys
import struct
import UnityPy

root = sys.argv[1]
report_dir = sys.argv[2]
os.makedirs(report_dir, exist_ok=True)
env = UnityPy.load(root)
objects = list(env.objects)

def asset_name(obj):
    af = getattr(obj, "assets_file", None)
    return str(getattr(af, "name", getattr(af, "path", type(af).__name__ if af else "<none>")))

def ptr_target_file(obj, file_id):
    if file_id == 0:
        return asset_name(obj)
    externals = getattr(getattr(obj, "assets_file", None), "externals", []) or []
    index = file_id - 1
    if 0 <= index < len(externals):
        ext = externals[index]
        path = getattr(ext, "path", getattr(ext, "name", str(ext)))
        return os.path.basename(str(path).replace("\\", "/"))
    return f"<external-{file_id}-out-of-range>"

scripts = {}
for obj in objects:
    if obj.type.name != "MonoScript":
        continue
    try:
        d = obj.read_typetree()
        scripts[(asset_name(obj), obj.path_id)] = (
            str(d.get("m_Namespace", "")),
            str(d.get("m_ClassName", "?")),
            str(d.get("m_AssemblyName", "")),
        )
    except Exception:
        pass

gameobjects = {}
for obj in objects:
    if obj.type.name != "GameObject":
        continue
    try:
        d = obj.read_typetree()
        gameobjects[(asset_name(obj), obj.path_id)] = str(d.get("m_Name", ""))
    except Exception:
        pass

lines = []
lines.append(f"Objects: {len(objects)}; MonoScripts mapped: {len(scripts)}; GameObjects mapped: {len(gameobjects)}")
lines.append("PAUSE BUTTON SCRIPT:")
for obj in objects:
    if obj.type.name != "GameObject" or gameobjects.get((asset_name(obj), obj.path_id)) != "Pause Button":
        continue
    lines.append(f"  GameObject file={asset_name(obj)} path={obj.path_id}")
    raw_go = obj.read()
    for pair in getattr(raw_go, "m_Component", []) or []:
        pptr = getattr(pair, "component", pair)
        try:
            component = pptr.deref()
        except Exception as exc:
            lines.append(f"    unresolved component: {exc}")
            continue
        if component.type.name != "MonoBehaviour":
            lines.append(f"    {component.type.name} path={component.path_id}")
            continue
        raw = component.get_raw_data()
        if len(raw) < 28:
            lines.append(f"    MonoBehaviour path={component.path_id} raw bytes short={len(raw)}")
            continue
        go_file_id = struct.unpack("<i", raw[0:4])[0]
        go_path_id = struct.unpack("<q", raw[4:12])[0]
        script_file_id = struct.unpack("<i", raw[16:20])[0]
        script_path_id = struct.unpack("<q", raw[20:28])[0]
        go_file = ptr_target_file(component, go_file_id)
        script_file = ptr_target_file(component, script_file_id)
        ns, cls, asm = scripts.get((script_file, script_path_id), ("<unmapped>", "<unmapped>", ""))
        lines.append(
            f"    MonoBehaviour path={component.path_id} GO={go_file}:{go_path_id} "
            f"script={script_file}:{script_path_id} => {ns}.{cls} [{asm}]"
        )

lines.append("")
lines.append("ALL COMPONENTS IN level0:")
for obj in objects:
    if obj.type.name != "MonoBehaviour" or asset_name(obj) != "level0":
        continue
    try:
        raw = obj.get_raw_data()
        if len(raw) < 28:
            continue
        go_file_id = struct.unpack("<i", raw[0:4])[0]
        go_path_id = struct.unpack("<q", raw[4:12])[0]
        script_file_id = struct.unpack("<i", raw[16:20])[0]
        script_path_id = struct.unpack("<q", raw[20:28])[0]
        go_file = ptr_target_file(obj, go_file_id)
        script_file = ptr_target_file(obj, script_file_id)
        ns, cls, asm = scripts.get((script_file, script_path_id), ("<unmapped>", "<unmapped>", ""))
        go_name = gameobjects.get((go_file, go_path_id), "<unknown-gameobject>")
        lines.append(f"  {go_name} GO={go_file}:{go_path_id} component={obj.path_id} script={ns}.{cls} [{asm}]")
    except Exception as exc:
        lines.append(f"  component={obj.path_id} ERROR={exc}")

out = "\n".join(lines) + "\n"
with open(os.path.join(report_dir, "unity-script-components.txt"), "w", encoding="utf-8") as f:
    f.write(out)
print(out)
