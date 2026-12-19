import os
import sys
from collections import defaultdict, Counter

import UnityPy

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
component_go_by_id = {}
objects_by_id = {obj.path_id: obj for obj in objects}
gameobject_component_refs = {}
transform_by_go = {}
transforms = {}
sprites = {}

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
        gameobject_component_refs[obj.path_id] = d.get("m_Component", []) or []
    elif kind in ("Transform", "RectTransform"):
        go_id = ptr_id(d.get("m_GameObject"))
        if go_id:
            transform_by_go[go_id] = obj.path_id
        transforms[obj.path_id] = {
            "go": go_id,
            "parent": ptr_id(d.get("m_Father")),
            "children": [ptr_id(x) for x in (d.get("m_Children") or [])],
        }
    elif kind == "Sprite":
        sprites[obj.path_id] = str(d.get("m_Name", ""))

for obj in objects:
    if obj.type.name != "MonoBehaviour":
        continue
    d = data_of(obj)
    go_id = ptr_id(d.get("m_GameObject"))
    script_id = ptr_id(d.get("m_Script"))
    ns, cls, asm = scripts.get(script_id, ("", "<?>", ""))
    if go_id:
        entry = {
            "class": (ns + "." if ns else "") + cls,
            "assembly": asm,
            "path_id": obj.path_id,
            "data": d,
        }
        components[go_id].append(entry)
        component_go_by_id[obj.path_id] = go_id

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

def active_state(go_id):
    for obj in objects:
        if obj.type.name != "GameObject" or obj.path_id != go_id:
            continue
        d = data_of(obj)
        return d.get("m_IsActive", "?")
    return "?"

def event_calls(value):
    if isinstance(value, dict):
        if "m_PersistentCalls" in value:
            pc = value.get("m_PersistentCalls") or {}
            calls = pc.get("m_Calls") or []
            for call in calls:
                if isinstance(call, dict):
                    yield call
        for child in value.values():
            yield from event_calls(child)
    elif isinstance(value, list):
        for child in value:
            yield from event_calls(child)

all_classes = Counter()
for comps in components.values():
    for comp in comps:
        all_classes[comp["class"]] += 1

mobile_controllers = []
for go_id, comps in components.items():
    for comp in comps:
        if comp["class"].endswith(".MobileController") or comp["class"] == "MobileController":
            mobile_controllers.append((go_id, comp))

canvas_roots = [
    go_id for go_id, name in gameobjects.items()
    if name == "MenuCanvas" and "MenuManager" in full_path(go_id)
]

lines = []
lines.append(f"Unity objects: {len(objects)}")
lines.append(f"GameObjects: {len(gameobjects)}; MonoBehaviour GameObjects: {len(components)}")
lines.append("")
lines.append("MOBILE CONTROLLER REFERENCES:")
for go_id, comp in mobile_controllers:
    simple = ptr_id(comp["data"].get("simpleControls"))
    lines.append(f"  {full_path(go_id)} component #{comp['path_id']}")
    lines.append(f"    simpleControls id={simple} path={full_path(simple) if simple else '<none>'}")
    if simple:
        for child_go in descendants(simple):
            names = [c["class"] for c in components.get(child_go, [])]
            lines.append(f"      {full_path(child_go)} active={active_state(child_go)} components={', '.join(names)}")

for root_id in canvas_roots:
    lines.append("")
    lines.append(f"MENU CANVAS HIERARCHY: {full_path(root_id)}")
    for child_go in descendants(root_id):
        names = [c["class"] for c in components.get(child_go, [])]
        lines.append(f"  {full_path(child_go)} active={active_state(child_go)} components={', '.join(names)}")
        for comp in components.get(child_go, []):
            cls = comp["class"]
            data = comp["data"]
            if "Button" in cls or "EventTrigger" in cls or cls.endswith(".Image") or cls.endswith(".Graphic"):
                if cls.endswith(".Button") or "EventTrigger" in cls:
                    lines.append(f"    COMPONENT {cls} #{comp['path_id']}")
                    for key in ("m_Interactable", "m_Transition", "m_Navigation"):
                        if key in data:
                            lines.append(f"      {key}={data[key]}")
                    for call in event_calls(data):
                        target_id = ptr_id(call.get("m_Target"))
                        target_go = component_go_by_id.get(target_id, 0)
                        lines.append(
                            "      OnClick target_component="
                            + str(target_id)
                            + " target_path="
                            + (full_path(target_go) if target_go else "<missing>")
                            + " method="
                            + str(call.get("m_MethodName", ""))
                            + " mode="
                            + str(call.get("m_Mode", ""))
                        )
                elif cls.endswith(".Image"):
                    sprite_id = ptr_id(data.get("m_Sprite"))
                    lines.append(
                        f"    IMAGE #{comp['path_id']} sprite_id={sprite_id} sprite={sprites.get(sprite_id, '')!r}"
                    )

lines.append("")
lines.append("RAW COMPONENT REFERENCES FOR ALL MENU CANVAS GAMEOBJECTS:")
for root_id in canvas_roots:
    for child_go in descendants(root_id):
        refs = gameobject_component_refs.get(child_go, [])
        lines.append(f"  {full_path(child_go)} refs={len(refs)}")
        for wrapped in refs:
            ref = wrapped.get("component", wrapped) if isinstance(wrapped, dict) else wrapped
            component_id = ptr_id(ref)
            comp_obj = objects_by_id.get(component_id)
            if comp_obj is None:
                lines.append(f"    component_id={component_id} missing")
                continue
            kind = comp_obj.type.name
            extra = ""
            if kind == "MonoBehaviour":
                cd = data_of(comp_obj)
                sid = ptr_id(cd.get("m_Script"))
                ns, cls, asm = scripts.get(sid, ("", "<?>", ""))
                extra = f" script={ns + '.' if ns else ''}{cls} assembly={asm}"
            lines.append(f"    component_id={component_id} type={kind}{extra}")

lines.append("")
lines.append("ALL MONOBEHAVIOUR ATTACHMENTS:")
for go_id, comps in sorted(components.items(), key=lambda item: full_path(item[0])):
    for comp in comps:
        lines.append(f"  {full_path(go_id)} | {comp['class']} | component #{comp['path_id']}")

lines.append("")
lines.append("ALL BUTTON / EVENT COMPONENT CLASS COUNTS:")
for cls, count in sorted(all_classes.items()):
    if "Button" in cls or "EventTrigger" in cls or "InputModule" in cls or "Raycaster" in cls or "MobileController" in cls:
        lines.append(f"  {cls}: {count}")

lines.append("")
lines.append("GAMEOBJECTS NAMED WITH PAUSE/POWER/MENU/PLAY:")
for go_id, name in sorted(gameobjects.items(), key=lambda kv: kv[1].lower()):
    if any(token in name.lower() for token in ("pause", "power", "menu", "home", "play")):
        cls_names = ", ".join(c["class"] for c in components.get(go_id, []))
        lines.append(f"  {full_path(go_id)} | components: {cls_names}")

report = "\n".join(lines) + "\n"
out_path = os.path.join(report_dir, "unity-pause-hierarchy.txt")
with open(out_path, "w", encoding="utf-8") as f:
    f.write(report)
print(report)
