"""Validate a CleanFin catalog and all records it references."""

import json
from pathlib import Path

from jsonschema import Draft202012Validator


def read(path):
    with path.open(encoding="utf-8") as stream:
        return json.load(stream)


def main():
    root = Path(__file__).resolve().parent
    catalog_path = root / "manifest.json"
    if catalog_path.stat().st_size > 4_000_000:
        raise ValueError("manifest.json exceeds the 4 MB download limit")
    catalog = read(catalog_path)
    Draft202012Validator(read(root / "schema/manifest.schema.json")).validate(catalog)
    validate_record = Draft202012Validator(read(root / "schema/filtering-record.schema.json")).validate
    seen = set()
    fields = ("tmdbId", "imdbId", "edition", "runtimeMs", "audioLanguage", "revision")
    for entry in catalog["records"]:
        path = entry["path"]
        if path in seen:
            raise ValueError(f"Duplicate catalog path: {path}")
        seen.add(path)
        record_path = (root / path).resolve()
        if not record_path.is_relative_to(root) or record_path.stat().st_size > 1_000_000:
            raise ValueError(f"{path}: record path or file size is invalid")
        record = read(record_path)
        validate_record(record)
        if differences := [field for field in fields if record.get(field) != entry.get(field)]:
            raise ValueError(f"{path}: catalog mismatch in {', '.join(differences)}")
        for index, event in enumerate(record["events"], start=1):
            if not 0 <= event["startMs"] < event["endMs"] <= record["runtimeMs"]:
                raise ValueError(f"{path}: event {index} falls outside the record timeline")
    print(f"Validated {len(seen)} CleanFin records.")


if __name__ == "__main__":
    main()
