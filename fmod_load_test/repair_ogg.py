# -*- coding: utf-8 -*-
# Repair ogg keysounds that FMOD Ex refuses to open (ERR_FILE_COULDNOTSEEK).
# The trigger is the original 45-byte zero-comment packet combined with the
# vorbis setup header split across two ogg pages. Remuxing the stream losslessly
# (copy packets, rewrite page layout + granules) makes the file loadable.
import subprocess, sys, os, tempfile

def remux_in_place(path):
    abs_path = os.path.abspath(path)
    parent = os.path.dirname(abs_path)
    with tempfile.NamedTemporaryFile(
            suffix='.ogg', dir=parent, delete=False) as tmp:
        tmp_path = tmp.name
    try:
        r = subprocess.run(
            ['ffmpeg', '-v', 'error', '-i', 'file:' + abs_path, '-c', 'copy', '-y', 'file:' + tmp_path],
            capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=120)
        if r.returncode != 0:
            print(f"ERROR remuxing {path}: {r.stderr.strip()}")
            return False
        old_size = os.path.getsize(abs_path)
        os.replace(tmp_path, abs_path)
        print(f"REMUXED {path} ({old_size} -> {os.path.getsize(abs_path)} bytes)")
        return True
    except subprocess.TimeoutExpired:
        print(f"ERROR remuxing {path}: ffmpeg timed out")
        return False
    finally:
        if os.path.exists(tmp_path):
            os.unlink(tmp_path)

if __name__ == '__main__':
    if len(sys.argv) < 2:
        print("Usage: python repair_ogg.py <file.ogg> [more.ogg ...]")
        sys.exit(2)
    ok = all([remux_in_place(p) for p in sys.argv[1:]])
    sys.exit(0 if ok else 1)
