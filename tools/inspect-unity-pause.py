import os
import sys
from collections import defaultdict

try:
    import UnityPy
except Exception as exc:
    print("UnityPy import failed:", repr(exc))
    raise

root = sys.argv[1]
report_dir = os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(os.path.dirname(root))),), "report")
os.makedirs(report_dir, exist_ok=True)
env = UnityPy.load(root)
objects = list(env.objects)
print("Unity objects:", len(objects))

def data_of(obj):
    try:
        return obj.read_typetree()
    except Exception:
        try:
            return obj.read()
        except Exception:
            return {}

def ptr_id(value):
    if value is None:
        return 0
    if isinstance(value, dict):
        return int(value.get("m_PathID", value.get("path_id", 0)) or 0)
    return int(getattr(value, "path_id", 0) or 0)

scripts = {}
gameobjects = {}
components = defaultdict(list)
transform_by_go = {}
transforms = {}

for obj in objects:
    kind = obj.type.name
    d = data_of(obj)
    if kind == "MonoScript":
        scripts[obj.path_id] = (
            str(d.get("m_Namespace", "")),
            str(d.get("m_ClassName", "")),
            str(d.get("m_AssemblyName", "")),
        )
    elif kind == "GameObject":
        gameobjects[obj.path_id] = str(d.get("m_Name", ""))
    elif kind in ("Transform", "RectTransform"):
        go_id = ptr_id(d.get("m_GameObject"))
        if go_id:
            transform_by_go[go_id] = obj.path_id
        transforms[obj.path_id] = {
            "go": go_id,
            "parent": ptr_id(d.get("m_Father")),
            "children": [ptr_id(x) for x in (d.get("m_Children") or [])],
        }

for obj in objects:
    if obj.type.name != "MonoBehaviour":
        continue
    d = data_of(obj)
    go_id = ptr_id(d.get("m_GameObject"))
    script_id = ptr_id(d.get("m_Script"))
    ns, cls, asm = scripts.get(script_id, ("", "<?>", ""))
    if go_id:
        components[go_id].append({
            "class": (ns + "." if ns else "") + cls,
            "assembly": asm,
            "path_id": obj.path_id,
            "data": d,
        })

def full_path(go_id):
    t_id = transform_by_go.get(go_id, 0)
    names = []
    seen = set()
    while t_id and t_id not in seen:
        seen.add(t_id)
        t = transforms.get(t_id)
        if not t:
            break
        go = t["go"]
        if go:
            names.append(gameobjects.get(go, f"GO#{go}"))
        t_id = t["parent"]
    return "/".join(reversed(names)) or gameobjects.get(go_id, f"GO#{go_id}")

def descendants(go_id):
    root_t = transform_by_go.get(go_id, 0)
    stack = [root_t] if root_t else []
    seen = set()
    while stack:
        t_id = stack.pop()
        if t_id in seen:
            continue
        seen.add(t_id)
        t = transforms.get(t_id)
        if not t:
            continue
        if t["go"]:
            yield t["go"]
        stack.extend(reversed(t["children"]))

touch_buttons = []
demos = []
for go_id, comps in components.items():
    classes = [c["class"] for c in comps]
    if "Rewired.Demos.CustomControllerDemo" in classes:
        demo = next(c for c in comps if c["class"] == "Rewired.Demos.CustomControllerDemo")
        demos.append((go_id, demo))
    if "Rewired.Demos.TouchButtonExample" in classes:
        touch_buttons.append(go_id)

with open(os.path.join(report_dir, "unity-pause-hierarchy.txt"), "w", encoding="utf-8") as f:
    f.write(f"Unity objects: {len(objects)}\\n")
    f.write(f"GameObjects: {len(gameobjects)}; TouchButtonExample: {len(touch_buttons)}; CustomControllerDemo: {len(demos)}\\n\\n")
    for go_id, demo in demos:
        d = demo["data"]
        f.write(f"CONTROLLER DEMO: {full_path(go_id)} (GameObject ID {go_id})\\n")
        for key in ("playerId", "controllerTag", "useUpdateCallbacks"):
            f.write(f"  {key}: {d.get(key, '<not serialized>')}\\n")
        ordered = [g for g in descendants(go_id) if any(c["class"] == "Rewired.Demos.TouchButtonExample" for c in components.get(g, []))]
        f.write(f"  Touch button order ({len(ordered)}):\\n")
        for i, button_id in enumerate(ordered):
            f.write(f"    [{i}] {full_path(button_id)} (GameObject ID {button_id})\\n")
        f.write("\\n")
    f.write("ALL TOUCH BUTTONS:\\n")
    for go_id in sorted(touch_buttons, key=full_path):
        f.write(f"  {full_path(go_id)} (GameObject ID {go_id})\\n")
    f.write("\\nGAMEOBJECTS WITH PAUSE/POWER IN THEIR NAMES:\\n")
    for go_id, name in sorted(gameobjects.items(), key=lambda kv: kv[1].lower()):
        if any(token in name.lower() for token in ("pause", "power", "menu", "home")):
            cls_names = ", ".join(c["class"] for c in components.get(go_id, []))
            f.write(f"  {full_path(go_id)} | components: {cls_names}\\n")

print(open(os.path.join(report_dir, "unity-pause-hierarchy.txt"), encoding="utf-8").read())
