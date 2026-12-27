"""After building both plugins in Release, run with the R4 zip and a new output path."""
from hashlib import sha256
import json
from pathlib import Path
import sys
from zipfile import ZIP_DEFLATED, ZipFile

root = Path(__file__).resolve().parents[1]
previous, output = map(Path, sys.argv[1:])
base_hash = sha256(previous.read_bytes()).hexdigest()
if base_hash != "bab04135b8909afb26d6ae8cf3db2876b82859b4035c6e31c34c63e9af6b13d3":
    raise ValueError("Expected the published R4 archive")

css = "addons/counterstrikesharp"
plugins = root / css / "plugins"
inv = plugins / "InventorySimulator"
gg = plugins / "GG1MapChooser" / "bin/Release/net10.0"
config = f"{css}/configs/plugins/GG1MapChooser/GG1MapChooser.json"
changes = {
    config: root / config,
    "THIRD_PARTY_NOTICES.md": root / "THIRD_PARTY_NOTICES.md",
    "licenses/InventorySimulator.txt": inv / "License.txt",
    "RELEASE-NOTES.md": root / "dist/R5-NOTES.md",
    f"{css}/gamedata/inventory-simulator.json": inv / "gamedata/inventory-simulator.json",
}
versions = {"GG1MapChooser": "1.8.0-listen1", "InventorySimulator": "3.8.4-listen1"}
for name, folder in [("GG1MapChooser", gg), ("InventorySimulator", inv / "bin/Release/plugins/InventorySimulator")]:
    for suffix in ("dll", "deps.json", "pdb"):
        path = f"{name}.{suffix}"
        changes[f"{css}/plugins/{name}/{path}"] = folder / path
    deps = json.loads((folder / f"{name}.deps.json").read_bytes())
    if f"{name}/{versions[name]}" not in deps["libraries"]:
        raise ValueError(f"Unexpected build of {name}")
for lang in ("en", "pt-BR", "zh-Hans"):
    changes[f"{css}/plugins/InventorySimulator/lang/{lang}.json"] = inv / f"source/InventorySimulator/lang/{lang}.json"

def encode(obj):
    return (json.dumps(obj, indent=2, ensure_ascii=False) + "\n").encode()

updates = {name: path.read_bytes() for name, path in changes.items()}
with ZipFile(previous) as old:
    meta = json.loads(old.read("release-components.json"))
    meta.update(release="cs2-v1.4.6-skin-map-r5", revision="2026-12-27-listen-r5",
                previous_r4_asset_sha256=base_hash, in_game_validated=False)
    meta["custom_modules"].update(versions)
    for name, data in updates.items():
        meta["preserved_custom_files"].pop(name, None)
        meta["merged_custom_files"][name] = sha256(data).hexdigest()
    updates["release-components.json"] = encode(meta)
    manifest = json.loads(old.read("uninstall-manifest.json"))
    manifest["product_owned_files"] = sorted(set(manifest["product_owned_files"]) | set(updates))
    updates["uninstall-manifest.json"] = encode(manifest)
    names = set(old.namelist()) | set(updates)
    with ZipFile(output, "x", ZIP_DEFLATED) as new:
        for name in sorted(names):
            new.writestr(name, updates[name] if name in updates else old.read(name))
    with ZipFile(output) as new:
        assert new.testzip() is None and set(new.namelist()) == names
        assert names == set(manifest["product_owned_files"]) | set(manifest["steam_managed_files"])
        for name in names:
            assert new.read(name) == (updates[name] if name in updates else old.read(name))
        for key, entries in meta.items():
            if key.endswith("_files"):
                for name, digest in entries.items():
                    assert sha256(new.read(name)).hexdigest() == digest, name
print(len(names), "files;", sha256(output.read_bytes()).hexdigest())
