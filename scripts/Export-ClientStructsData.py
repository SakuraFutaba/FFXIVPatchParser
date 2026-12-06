"""将 FFXIVClientStructs 的 ida/data.yml 转为按原始 RVA 索引的符号。依赖 PyYAML。"""
import argparse
import hashlib
import json
from pathlib import Path

import yaml


def export(raw, commit):
    data = yaml.safe_load(raw)
    entries = []

    def add(name, kind, address, slot=None, **metadata):
        rva = address - 0x140000000 if address else 0
        if rva < 0 or rva > 0xFFFFFFFF:
            raise ValueError(f"{name}: unexpected VA {address:#x}")
        entries.append(dict(Name=name.replace("::", "."), Kind=kind, Rva=rva,
                            Slot=slot, **metadata))

    for address, name in data["globals"].items():
        add(name, "Constant", address, SourceKind="global")
    for address, name in data["functions"].items():
        add(name, "Function", address)
    for owner, definition in data["classes"].items():
        definition = definition or {}
        scope = "FFXIV." + owner.replace("::", ".")
        for address, name in (definition.get("funcs") or {}).items():
            add(f"{scope}.{name}", "Function", address)
        tables = definition.get("vtbls") or []
        for index, table in enumerate(tables):
            base = table.get("base")
            name = f"{scope}.VirtualTable"
            if index:
                name += "." + (base or str(index))
            add(name, "VirtualTable", table["ea"], Base=base)
        for instance in definition.get("instances") or []:
            pointer = instance.get("pointer", False)
            name = instance.get("name") or ("InstancePointer" if pointer else "Instance")
            add(f"{scope}.{name}", "Instance", instance["ea"], Pointer=pointer)
        for slot, name in (definition.get("vfuncs") or {}).items():
            add(f"{scope}.{name}", "VirtualMethod", tables[0]["ea"] if tables else 0, slot)
    return dict(Build=data["version"], Commit=commit, Sha256=hashlib.sha256(raw).hexdigest(),
                Entries=entries)


def export_virtual_tables(data, structs, commit):
    classes = {}
    for name, definition in data["classes"].items():
        if not definition or not (definition.get("vtbls") or definition.get("vfuncs")):
            continue
        tables = definition.get("vtbls") or []
        primary = tables[0] if tables else {}
        info = dict(Slots={slot: dict(Name=label) for slot, label in (definition.get("vfuncs") or {}).items()})
        if primary.get("base"):
            info["PrimaryBase"] = primary["base"].replace("::", ".")
        if primary.get("size"):
            info["SlotCount"] = primary["size"]
        secondary = {
            table["base"].replace("::", "."): table["size"]
            for table in tables[1:] if table.get("base") and table.get("size")
        }
        if secondary:
            info["SecondaryCounts"] = secondary
        classes[name.replace("::", ".")] = info

    for definition in structs["structs"]:
        size = definition.get("vtable_size")
        functions = definition.get("virtual_functions") or []
        if not size and not functions:
            continue
        name = definition["type"].replace("::", ".")
        info = classes.setdefault(name, dict(Slots={}))
        if size and size % 8 == 0:
            info.setdefault("SlotCount", size // 8)
        for function in functions:
            if not function or function["offset"] % 8 != 0:
                continue
            slot = int(function["offset"] // 8)
            member = info["Slots"].setdefault(slot, dict(Name=function["name"]))
            result = function.get("return_type")
            if result and member["Name"] == function["name"]:
                parameters = ", ".join(f'{arg["type"]} {arg["name"]}' for arg in function.get("parameters") or [])
                member["Prototype"] = f'{result} {function["name"]}({parameters})'
    return dict(Build=data["version"], Commit=commit, Types=classes)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--commit", required=True)
    parser.add_argument("--vtable-metadata", nargs=2, type=Path, metavar=("STRUCTS_YML", "OUTPUT_JSON"))
    args = parser.parse_args()
    raw = args.source.read_bytes()
    args.output.write_text(json.dumps(export(raw, args.commit),
                                     ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    if args.vtable_metadata:
        structs, output = args.vtable_metadata
        loader = getattr(yaml, "CSafeLoader", yaml.SafeLoader)
        metadata = export_virtual_tables(yaml.load(raw, Loader=loader),
                                         yaml.load(structs.read_bytes(), Loader=loader), args.commit)
        output.write_text(json.dumps(metadata, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
