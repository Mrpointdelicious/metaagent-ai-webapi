"""Inventory, import or verify a trusted, read-only legacy patient report directory.

For --apply and --verify install psycopg[binary]>=3.1,<4 and set libpq PG*
connection settings. No signing key or patient mapping is required. Keep the
optional pending file private because each reference grants access to a PNG.
"""

import argparse
import hashlib
import os
import string
import sys
import zlib
from contextlib import ExitStack
from pathlib import Path


def read_report(path, limit):
    # Mirror IReGoArtifactReference.IsValid. Never infer ownership from a ref.
    prefixes = (("irego_img_v1_", 32), ("irego_img_v2_", 64), ("irego_scope_v2_", 64))
    ref = path.stem
    if not any(ref.startswith(p) and len(ref) == len(p) + n
               and all(c in string.hexdigits for c in ref[len(p):]) for p, n in prefixes):
        raise ValueError("invalid reference")
    if path.is_symlink() or not path.is_file() or path.suffix != ".png":
        raise ValueError("expected regular .png file")
    with path.open("rb") as src:
        png = src.read(limit + 1)
    if len(png) > limit:
        raise ValueError("exceeds MaxImageBytes")
    if png[:8] != b"\x89PNG\r\n\x1a\n" or png[8:16] != b"\0\0\0\rIHDR":
        raise ValueError("invalid PNG header")

    # Verify framing and CRCs without decoding or re-encoding the image.
    pos, has_data = 8, False
    while pos + 12 <= len(png):
        length = int.from_bytes(png[pos:pos + 4], "big")
        kind = png[pos + 4:pos + 8]
        end = pos + 8 + length
        if end + 4 > len(png) or zlib.crc32(png[pos + 4:end]) != int.from_bytes(png[end:end + 4], "big"):
            raise ValueError("corrupt PNG chunk")
        pos = end + 4
        if kind == b"IDAT" and length:
            has_data = True
        if kind == b"IEND":
            if has_data and not length and pos == len(png):
                return png
            break
    raise ValueError("incomplete PNG")


def check_row(db, ref, png, digest, apply):
    with db.transaction():
        inserted = False
        if apply:
            inserted = db.execute("""
                INSERT INTO report.patient_report_artifact
                    (artifact_ref, png, size_bytes, sha256, access_mode, state)
                VALUES (%s, %s, %s, %s, 'legacy_public', 'active')
                ON CONFLICT (artifact_ref) DO NOTHING
            """, (ref, png, len(png), digest)).rowcount == 1
        row = db.execute("""
            SELECT size_bytes, octet_length(png), sha256, pg_catalog.sha256(png),
                   access_mode, state, patient_id IS NULL
            FROM report.patient_report_artifact WHERE artifact_ref = %s
        """, (ref,)).fetchone()
        if row is None:
            raise ValueError("missing database row")
        if row[:6] != (len(png), len(png), digest, digest, "legacy_public", "active"):
            raise ValueError("content or access conflict")
        return inserted, row[6]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--apply", action="store_true", help="insert missing PNGs and verify each row")
    mode.add_argument("--verify", action="store_true", help="compare every source file with PostgreSQL")
    parser.add_argument("--max-bytes", type=int, default=5 * 1024 * 1024)
    parser.add_argument("--pending-file", type=Path, help="new private file for unassigned references")
    args = parser.parse_args()
    if not 256 * 1024 <= args.max_bytes <= 20 * 1024 * 1024:
        parser.error("--max-bytes must match the effective MaxImageBytes (256 KiB to 20 MiB)")

    count = total = added = errors = pending = 0
    with ExitStack() as stack:
        db = None
        if args.apply or args.verify:
            import psycopg
            db = stack.enter_context(psycopg.connect(autocommit=True))
        paths = sorted(p for p in args.directory.iterdir() if p.suffix.lower() == ".png")
        if not paths:
            parser.error("no PNG files in source directory")
        output = None
        if args.pending_file:
            output = stack.enter_context(open(
                args.pending_file, "x", encoding="ascii",
                opener=lambda path, flags: os.open(path, flags, 0o600)))
        for path in paths:
            label = hashlib.sha256(path.name.encode()).hexdigest()[:16]
            try:
                png = read_report(path, args.max_bytes)
                digest = hashlib.sha256(png).digest()
                inserted, unassigned = (False, True) if db is None else check_row(
                    db, path.stem, png, digest, args.apply)
            except (ValueError, OSError) as exc:
                errors += 1
                reason = type(exc).__name__ if isinstance(exc, OSError) else str(exc)
                print(f"{label} failed={reason}", file=sys.stderr)
                continue
            count += 1
            total += len(png)
            added += inserted
            pending += unassigned
            if unassigned and output:
                print(path.stem, file=output)
            print(f"{label} bytes={len(png)} sha256={digest.hex()} pending_owner={unassigned}")
    action = "apply" if args.apply else "verify" if args.verify else "dry-run"
    print(f"{action} ok={count} bytes={total} inserted={added} pending_owner={pending} failed={errors}")
    return int(errors != 0)


if __name__ == "__main__":
    try:
        sys.exit(main())
    except Exception as exc:
        # Database errors may include connection details, full refs or image data.
        code = getattr(exc, "sqlstate", None) or type(exc).__name__
        print(f"Import stopped ({code}). Check directory, psycopg and PG settings.", file=sys.stderr)
        sys.exit(1)
