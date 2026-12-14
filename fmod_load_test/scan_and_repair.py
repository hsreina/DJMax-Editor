# -*- coding: utf-8 -*-
# Scan a song folder for ogg keysounds that FMOD Ex cannot open (the files are
# then silent in the editor), repair them by lossless remux, and re-verify.
#
# Usage:
#   python scan_and_repair.py "G:\path\to\song folder"
#
# Needs: FmodLoadTest.exe next to this script, and ffmpeg in PATH.
import os, re, subprocess, sys, tempfile, shutil
from collections import defaultdict

HERE = os.path.dirname(os.path.abspath(__file__))
TESTER = os.path.join(HERE, 'FmodLoadTest.exe')
# Only match top-level result lines (starting with non-whitespace filename), never indented
# diagnostic lines such as "   playSound FAIL: ...".
FAIL_RE = re.compile(r'^(?P<file>[^\s].*?)\s+FAIL:')


def scan(target):
    """Return {dir: [failed filenames]} using the FMOD test harness."""
    by_dir = defaultdict(list)
    for root, _dirs, files in os.walk(target):
        oggs = [f for f in files if f.lower().endswith('.ogg')]
        if oggs:
            by_dir[root] = oggs

    failures = defaultdict(list)
    total = sum(len(v) for v in by_dir.values())
    scanned = 0
    for root, oggs in sorted(by_dir.items()):
        with tempfile.NamedTemporaryFile(
                'w', suffix='.txt', encoding='utf-8', delete=False) as listfile:
            listfile.write('\n'.join(oggs))
            listfile_path = listfile.name
        try:
            r = subprocess.run([TESTER, root, listfile_path],
                               capture_output=True, text=True,
                               encoding='utf-8', errors='replace', timeout=600)
            if r.returncode not in (0, 1):
                print(f'\n  ERROR running tester on {root} (exit={r.returncode}): {r.stderr.strip()}')
            for line in r.stdout.splitlines():
                m = FAIL_RE.match(line)
                if m and m.group('file').strip():
                    failures[root].append(m.group('file').strip())
        except subprocess.TimeoutExpired:
            print(f'\n  ERROR running tester on {root}: timed out after 600s')
        finally:
            if os.path.exists(listfile_path):
                os.unlink(listfile_path)
        scanned += len(oggs)
        print(f'scanned {scanned:>5}/{total} files...', end='\r')
    print()
    return failures


def remux(path):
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
            print(f'  ERROR remuxing {path}: {r.stderr.strip()}')
            return False
        os.replace(tmp_path, abs_path)
        return True
    except subprocess.TimeoutExpired:
        print(f'  ERROR remuxing {path}: ffmpeg timed out')
        return False
    finally:
        if os.path.exists(tmp_path):
            os.unlink(tmp_path)


def main():
    if len(sys.argv) != 2:
        print(__doc__)
        sys.exit(2)
    target = sys.argv[1]
    if not os.path.isdir(target):
        print(f'not a directory: {target}')
        sys.exit(2)
    if not os.path.isfile(TESTER):
        print(f'FmodLoadTest.exe not found at {TESTER}')
        sys.exit(2)
    if not shutil.which('ffmpeg'):
        print('ffmpeg not found in PATH')
        sys.exit(2)

    print(f'scanning {target} ...')
    failures = scan(target)
    bad = [(d, f) for d, fs in failures.items() for f in fs]
    if not bad:
        print('no broken keysounds found. nothing to do.')
        return

    print(f'\nfound {len(bad)} broken file(s):')
    for d, f in bad:
        print(f'  {os.path.join(d, f)}')

    fixed, still_broken = [], []
    for d, f in bad:
        p = os.path.join(d, f)
        print(f'repairing {p} ...', end=' ')
        (fixed if remux(p) else still_broken).append(p)
        print('ok' if p in fixed else 'FAILED')

    if fixed:
        print('\nre-verifying repaired files with FMOD ...')
        vf = defaultdict(list)
        for p in fixed:
            vf[os.path.dirname(p)].append(os.path.basename(p))
        failed_verify = set()
        for root, files in vf.items():
            with tempfile.NamedTemporaryFile(
                    'w', suffix='.txt', encoding='utf-8', delete=False) as listfile:
                listfile.write('\n'.join(files))
                listfile_path = listfile.name
            try:
                r = subprocess.run([TESTER, root, listfile_path],
                                   capture_output=True, text=True,
                                   encoding='utf-8', errors='replace', timeout=600)
                if r.returncode not in (0, 1):
                    print(f'  ERROR verifying {root} (exit={r.returncode}): {r.stderr.strip()}')
                    for name in files:
                        failed_verify.add(os.path.join(root, name))
                else:
                    for line in r.stdout.splitlines():
                        m = FAIL_RE.match(line)
                        if m and m.group('file').strip():
                            failed_verify.add(os.path.join(root, m.group('file').strip()))
            except subprocess.TimeoutExpired:
                print(f'  ERROR verifying {root}: timed out after 600s')
                for name in files:
                    failed_verify.add(os.path.join(root, name))
            finally:
                if os.path.exists(listfile_path):
                    os.unlink(listfile_path)
        if failed_verify:
            fixed = [p for p in fixed if p not in failed_verify]
            still_broken.extend(sorted(failed_verify))

    print(f'\n==== summary: {len(fixed)} fixed, {len(still_broken)} still broken ====')
    for p in still_broken:
        print(f'  STILL BROKEN: {p}')
    sys.exit(1 if still_broken else 0)


if __name__ == '__main__':
    main()
