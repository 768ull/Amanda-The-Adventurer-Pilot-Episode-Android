import os
import sys
import shutil
import UnityPy

root = sys.argv[1]
report_dir = sys.argv[2]
os.makedirs(report_dir, exist_ok=True)
video_path = os.path.join(os.environ.get('GITHUB_WORKSPACE', '.'), 'Screen_Recording_20261219_132723.mp4')
if os.path.isfile(video_path):
    shutil.copy2(video_path, report_dir)
env = UnityPy.load(root)
objects = list(env.objects)

def value(obj, name, default=None):
    if isinstance(obj, dict):
        return obj.get(name, default)
    return getattr(obj, name, default)

def asset_name(obj):
    af = getattr(obj, "assets_file", None)
    if af is None:
        return "<no-assets-file>"
    return str(getattr(af, "name", getattr(af, "path", type(af).__name__)))

def pptr_info(ptr):
    return {
        "type": type(ptr).__name__,
        "file_id": value(ptr, "m_FileID", value(ptr, "file_id", "?")),
        "path_id": value(ptr, "m_PathID", value(ptr, "path_id", "?")),
        "repr": repr(ptr)[:300],
    }

def try_deref(ptr):
    for method_name in ("deref", "read", "deref_parse_as_dict"):
        method = getattr(ptr, method_name, None)
        if callable(method):
            try:
                return method(), method_name
            except Exception as exc:
                last = f"{method_name}: {type(exc).__name__}: {exc}"
    return last if 'last' in locals() else ("no resolver method", "")

lines = []
lines.append(f"Unity objects: {len(objects)}")
types = {}
for obj in objects:
    key = (asset_name(obj), obj.type.name)
    types[key] = types.get(key, 0) + 1
lines.append("OBJECT TYPE COUNTS BY ASSET FILE:")
for (af, typ), count in sorted(types.items()):
    if typ in ("GameObject", "Transform", "RectTransform", "MonoBehaviour", "MonoScript", "CanvasRenderer"):
        lines.append(f"  {af} | {typ}: {count}")

target = None
for obj in objects:
    if obj.type.name != "GameObject":
        continue
    try:
        d = obj.read_typetree()
        if d.get("m_Name") == "MenuCanvas":
            target = obj
            break
    except Exception:
        pass

if target is None:
    lines.append("MenuCanvas GameObject not found.")
else:
    lines.append("")
    lines.append(f"MENU CANVAS OBJECT READER: asset={asset_name(target)} path_id={target.path_id} type={target.type.name}")
    raw = target.read()
    lines.append(f"RAW OBJECT TYPE: {type(raw).__name__}")
    lines.append(f"RAW ATTRS: {[x for x in dir(raw) if not x.startswith('_')][:120]}")
    pairs = value(raw, "m_Component", [])
    lines.append(f"COMPONENT PAIRS: {len(pairs or [])}")
    for index, pair in enumerate(pairs or []):
        ptr = value(pair, "component", pair)
        lines.append(f"  [{index}] PAIR TYPE={type(pair).__name__} ATTRS={[x for x in dir(pair) if not x.startswith('_')][:30]}")
        lines.append(f"      PPTR={pptr_info(ptr)}")
        resolved, method = try_deref(ptr)
        if hasattr(resolved, "type") and hasattr(resolved, "path_id"):
            lines.append(f"      RESOLVED BY {method}: reader type={resolved.type.name} path_id={resolved.path_id} asset={asset_name(resolved)}")
            try:
                raw_component = resolved.read()
                lines.append(f"      RAW COMPONENT TYPE={type(raw_component).__name__}")
                attrs = [x for x in dir(raw_component) if not x.startswith('_')][:80]
                lines.append(f"      COMPONENT ATTRS={attrs}")
                for attr in ("m_Script", "m_GameObject", "m_Name", "m_Enabled", "m_OnClick"):
                    field = value(raw_component, attr, None)
                    if field is not None:
                        if attr == "m_Script":
                            lines.append(f"      {attr}={pptr_info(field)}")
                            script_resolved, script_method = try_deref(field)
                            if hasattr(script_resolved, "type") and hasattr(script_resolved, "path_id"):
                                lines.append(f"      SCRIPT READER type={script_resolved.type.name} path_id={script_resolved.path_id} asset={asset_name(script_resolved)}")
                                try:
                                    script_raw = script_resolved.read()
                                    lines.append(f"      SCRIPT RAW TYPE={type(script_raw).__name__} class={value(script_raw,'m_ClassName','?')} ns={value(script_raw,'m_Namespace','?')} assembly={value(script_raw,'m_AssemblyName','?')}")
                                except Exception as exc:
                                    lines.append(f"      SCRIPT READ ERROR={exc}")
                        else:
                            lines.append(f"      {attr}={repr(field)[:500]}")
            except Exception as exc:
                lines.append(f"      COMPONENT READ ERROR={type(exc).__name__}: {exc}")
        else:
            lines.append(f"      RESOLVE RESULT BY {method}: {repr(resolved)[:500]}")

lines.append("")
lines.append("HIERARCHY AND FULL TYPE TREE FOR MOBILE/PAUSE TOUCH GAMEOBJECTS:")
go_by_name = {}
for obj in objects:
    if obj.type.name != "GameObject":
        continue
    try:
        gd = obj.read_typetree()
        nm = str(gd.get("m_Name", ""))
        if nm in ("Pause Button", "MobileController", "Interact Button", "Run Button", "LookBehind Button", "Item Button", "Crouch Button"):
            go_by_name.setdefault(nm, []).append(obj)
    except Exception:
        pass

for name, gos in sorted(go_by_name.items()):
    for go_obj in gos:
        lines.append(f"  OBJECT {name!r} file={asset_name(go_obj)} path_id={go_obj.path_id}")
        try:
            raw_go = go_obj.read()
            for i, pair in enumerate(value(raw_go, "m_Component", []) or []):
                ptr = value(pair, "component", pair)
                comp_reader, method = try_deref(ptr)
                if not (hasattr(comp_reader, "type") and hasattr(comp_reader, "path_id")):
                    lines.append(f"    [{i}] unresolved: {repr(comp_reader)[:300]}")
                    continue
                lines.append(f"    [{i}] {comp_reader.type.name} file={asset_name(comp_reader)} path_id={comp_reader.path_id}")
                if comp_reader.type.name == "MonoBehaviour":
                    try:
                        raw_bytes = comp_reader.get_raw_data()
                        lines.append(f"         RAW_BYTES={len(raw_bytes)} HEX32={raw_bytes[:40].hex()}")
                        if len(raw_bytes) >= 28:
                            import struct
                            script_file_id = struct.unpack("<i", raw_bytes[16:20])[0]
                            script_path_id = struct.unpack("<q", raw_bytes[20:28])[0]
                            lines.append(f"         RAW SCRIPT POINTER file_id={script_file_id} path_id={script_path_id}")
                        af = getattr(comp_reader, "assets_file", None)
                        externals = getattr(af, "externals", []) if af is not None else []
                        lines.append(f"         ASSET EXTERNALS={[(getattr(x,'path','?'), getattr(x,'name','?')) for x in externals]}")
                    except Exception as exc:
                        lines.append(f"         RAW DATA ERROR={type(exc).__name__}: {exc}")
                    try:
                        td = comp_reader.read_typetree()
                        lines.append(f"         TYPE TREE KEYS={list(td.keys()) if isinstance(td, dict) else type(td).__name__}")
                        if isinstance(td, dict):
                            sp = td.get("m_Script")
                            lines.append(f"         m_Script={pptr_info(sp) if sp is not None else None}")
                            for key in ("m_Name", "m_Enabled", "m_OnClick", "m_Interactable", "m_TargetGraphic", "m_UseGUILayout"):
                                if key in td:
                                    lines.append(f"         {key}={repr(td[key])[:2000]}")
                            if isinstance(sp, dict):
                                sf = int(sp.get("m_FileID", sp.get("file_id", 0)) or 0)
                                sid = int(sp.get("m_PathID", sp.get("path_id", 0)) or 0)
                                lines.append(f"         SCRIPT FILE POINTER file_id={sf} path_id={sid}")
                    except Exception as exc:
                        lines.append(f"         TYPE TREE ERROR={type(exc).__name__}: {exc}")
        except Exception as exc:
            lines.append(f"    GAMEOBJECT READ ERROR={type(exc).__name__}: {exc}")

lines.append("")
lines.append("ALL GAMEOBJECTS UNDER MENU CANVAS BY RAW FILE-LOCAL REFERENCES:")
# Report every candidate GameObject in paths with Button/Power/Pause/Control names.
for obj in objects:
    if obj.type.name != "GameObject":
        continue
    try:
        d = obj.read_typetree()
        name = str(d.get("m_Name", ""))
    except Exception:
        continue
    if any(token in name.lower() for token in ("button", "power", "pause", "control", "resume", "quit")):
        lines.append(f"  asset={asset_name(obj)} path_id={obj.path_id} name={name!r}")
        raw = obj.read()
        for i, pair in enumerate(value(raw, "m_Component", []) or []):
            ptr = value(pair, "component", pair)
            resolved, method = try_deref(ptr)
            if hasattr(resolved, "type") and hasattr(resolved, "path_id"):
                lines.append(f"    [{i}] {resolved.type.name} path_id={resolved.path_id} asset={asset_name(resolved)} via={method}")
                if resolved.type.name == "MonoBehaviour":
                    try:
                        cr = resolved.read()
                        script = value(cr, "m_Script")
                        if script is not None:
                            sr, sm = try_deref(script)
                            if hasattr(sr, "type") and hasattr(sr, "read"):
                                sd = sr.read()
                                lines.append(f"         script={value(sd,'m_Namespace','')}.{value(sd,'m_ClassName','?')} asm={value(sd,'m_AssemblyName','?')}")
                    except Exception as exc:
                        lines.append(f"         MonoBehaviour read error: {exc}")
            else:
                lines.append(f"    [{i}] unresolved {pptr_info(ptr)}: {repr(resolved)[:200]}")

out = "\n".join(lines) + "\n"
path = os.path.join(report_dir, "unity-raw-pointers.txt")
with open(path, "w", encoding="utf-8") as f:
    f.write(out)
print(out)
