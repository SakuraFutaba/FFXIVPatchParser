"""将固定提交的 FFCS IDA 布局和 C# XML 文档导出为嵌入资源。依赖 PyYAML 和 .NET SDK。"""

import argparse
import gzip
import hashlib
import json
import subprocess
import tempfile
from collections import defaultdict
from pathlib import Path

import yaml


REPOSITORY = "https://github.com/Dalamud-DailyRoutines/FFXIVClientStructs"
ROOT = Path(__file__).resolve().parent.parent
LAYOUT_PATH = "ida/ffxiv_structs.yml"


def git(repo, *arguments):
    return subprocess.check_output(["git", "-C", repo, *arguments])


def read_docs(repo, commit):
    with tempfile.TemporaryDirectory() as cache:
        output = Path(cache) / "docs.json"
        subprocess.run(["dotnet", "run", "--project", ROOT / "scripts/ClientStructsSignatureCatalog",
                        "--", repo, output, "--docs"], check=True)
        docs = json.loads(output.read_bytes())
    if docs["Commit"] != commit:
        raise ValueError("C# 文档与 IDA 布局来自不同提交")
    result = defaultdict(list)
    for entry in docs["Entries"]:
        result[entry["Name"]].append(entry)
    return result


def one_doc(docs, name, *, is_type=False, parameters=None):
    candidates = [entry for entry in docs.get(name, ()) if entry["IsType"] == is_type]
    if parameters is not None:
        candidates = [entry for entry in candidates if entry["Parameters"] == parameters]
    if len(candidates) == 1:
        return candidates[0]
    summaries = [entry for entry in candidates if entry["Summary"]]
    if summaries and len({entry["Summary"] for entry in summaries}) == 1:
        return summaries[0]
    return None


def with_documentation(row, entry):
    if entry is None:
        return row
    if entry["Summary"]:
        row["Description"] = entry["Summary"]
    row.update(SourcePath=entry["File"], SourceLine=entry["Line"])
    return row


def parameters(row):
    return [{"Name": arg["name"], "Type": arg["type"]} for arg in row.get("parameters", [])]


def field(row, docs, owner, sizes):
    result = dict(Name=row["name"], Type=row["type"], Offset=row["offset"])
    for source, target in (("size", "Count"), ("is_string", "IsString"), ("base", "IsBase"),
                           ("return_type", "ReturnType")):
        if source in row:
            result[target] = row[source]
    if "parameters" in row:
        result["Parameters"] = parameters(row)
    byte_size = 8 if row["type"].endswith("*") or "return_type" in row else sizes.get(row["type"])
    if byte_size is not None:
        result["Size"] = byte_size * row.get("size", 1)
    if "bits" in row:
        result["Bits"] = [with_documentation(dict(Name=bit["name"], Type=bit["type"],
                                                  Offset=bit["offset"], Count=bit["size"]),
                                            one_doc(docs, owner + "." + bit["name"])) for bit in row["bits"]]
    return with_documentation(result, one_doc(docs, owner + "." + row["name"]))


def method(row, docs, owner, kind):
    args = parameters(row)
    result = dict(Name=row["name"], Kind=kind, Parameters=args)
    if "return_type" in row:
        result["ReturnType"] = row["return_type"]
    for source, target in (("offset", "VtableOffset"), ("signature", "Signature"),
                           ("is_pointer", "IsPointer"), ("relative_follow_offsets", "RelativeFollowOffsets")):
        if source in row:
            result[target] = row[source]
    names = [arg["Name"] for arg in args if arg["Name"] != "this"]
    return with_documentation(result, one_doc(docs, owner + "." + row["name"], parameters=names))


def erase_type_parameters(name):
    result = []
    depth = 0
    for char in name:
        if char == "<":
            depth += 1
        elif char == ">":
            depth -= 1
        elif depth == 0:
            result.append(char)
    return "".join(result)


def export(raw, commit, docs):
    data = yaml.load(raw, Loader=getattr(yaml, "CSafeLoader", yaml.SafeLoader))
    sizes = {
        "char": 1, "signed char": 1, "unsigned char": 1, "byte": 1, "__int8": 1, "unsigned __int8": 1,
        "short": 2, "unsigned short": 2, "__int16": 2, "unsigned __int16": 2, "wchar_t": 2,
        "int": 4, "unsigned int": 4, "__int32": 4, "unsigned __int32": 4, "float": 4,
        "long": 4, "unsigned long": 4, "__int64": 8, "unsigned __int64": 8, "double": 8,
        "bool": 1,
    }
    for item in data["enums"]:
        if item["underlying"] in sizes:
            sizes[item["type"]] = sizes[item["underlying"]]
    sizes.update((item["type"], item["size"]) for item in data["structs"] if "size" in item)
    output = []
    for item in data["enums"]:
        name = item["type"]
        owner = name.replace("::", ".")
        row = dict(Name=item["name"], QualifiedName=name, Kind=2, UnderlyingType=item["underlying"],
                   Size=sizes.get(name), IsFlags=item["flags"], Values=[
                       with_documentation(dict(Name=member, Value=str(value)), one_doc(docs, owner + "." + member))
                       for member, value in item["values"].items()])
        output.append(with_documentation(row, one_doc(docs, owner, is_type=True)))
    method_groups = (("member_functions", 0), ("virtual_functions", 1), ("static_member_functions", 2), ("static_members", 3))
    for item in data["structs"]:
        name = item["type"]
        owner = erase_type_parameters(name).replace("::", ".")
        row = dict(Name=item["name"], QualifiedName=name, Kind=1 if item["union"] else 0,
                   Fields=[field(member, docs, owner, sizes) for member in item["fields"]])
        for source, target in (("size", "Size"), ("vtable_size", "VtableSize")):
            if source in item:
                row[target] = item[source]
        methods = [method(member, docs, owner, kind)
                   for key, kind in method_groups for member in item.get(key, [])]
        if methods:
            row["Methods"] = methods
        output.append(with_documentation(row, one_doc(docs, owner, is_type=True)))
    output.sort(key=lambda row: row["QualifiedName"])
    if len(output) != len({row["QualifiedName"] for row in output}):
        raise ValueError("上游布局出现重复的全名")
    return dict(Commit=commit, Repository=REPOSITORY, SourcePath=LAYOUT_PATH,
                Sha256=hashlib.sha256(raw).hexdigest(), Types=output)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("repository", type=Path, help="检出固定提交的 FFCS 工作区")
    parser.add_argument("output", type=Path, help="目标 JSON.GZ")
    args = parser.parse_args()
    repo = args.repository.resolve()
    commit = git(repo, "rev-parse", "HEAD").decode().strip()
    raw = git(repo, "show", f"HEAD:{LAYOUT_PATH}")
    data = export(raw, commit, read_docs(repo, commit))
    decoded = json.dumps(data, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    with args.output.open("wb") as file, gzip.GzipFile(filename="", mode="wb", fileobj=file, mtime=0) as compressed:
        compressed.write(decoded)
    print(f"{len(data['Types'])} 种类型，{sum(bool(row.get('Description')) for row in data['Types'])} 条类型说明")


if __name__ == "__main__":
    main()
