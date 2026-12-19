"""Build the single-file language pack consumed by TranslationFiles."""
import json
import sys
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo


def unique_keys(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"Duplicate key: {key}")
        result[key] = value
    return result


data = Path("Localization/zh-CN.json").read_bytes()
strings = json.loads(data.decode("utf-8-sig"), object_pairs_hook=unique_keys)
if not isinstance(strings, dict) or not strings or len(data) > 2 * 1024 * 1024:
    raise ValueError("Expected a non-empty translation dictionary of at most 2 MiB")
for key, entry in strings.items():
    if not key.strip() or not isinstance(entry, dict) or not isinstance(entry.get("message"), str) or not entry["message"].strip():
        raise ValueError(f"Invalid translation: {key!r}")

target = Path(sys.argv[1])
name = "zh-CN/strings.json"
with ZipFile(target, "w") as archive:
    archive.writestr(ZipInfo(name), data, compress_type=ZIP_DEFLATED)
with ZipFile(target) as archive:
    if archive.namelist() != [name] or archive.read(name) != data:
        raise ValueError("Translation archive failed verification")
print(f"Verified {len(strings)} translations in {target}")
