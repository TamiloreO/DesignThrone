#!/usr/bin/env bash
set -Eeuo pipefail
export LC_ALL=C
fail() { printf 'verify: %s\n' "$*" >&2; exit 1; }
[[ $# == 1 && -d $1 ]] || fail 'usage: verify.sh OUTPUT_DIRECTORY'
for tool in 7z python3 x86_64-w64-mingw32-objdump; do
    command -v "$tool" >/dev/null || fail "missing dependency: $tool"
done
output=$(realpath -- "$1")
setup="$output/DesignThrone-1.1.0-Setup-x64.exe"
portable="$output/DesignThrone-1.1.0-Portable-x64.zip"
[[ -f $setup && -f $portable ]] || fail 'both named release downloads must exist'
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
printf 'Testing installer and ZIP integrity...\n'
7z t "$setup"
7z t "$portable"
7z x -y "-o$work/installer" "$setup" >/dev/null
7z x -y "-o$work/portable" "$portable" >/dev/null
python3 - "$work" "$output" <<'PY'
import hashlib
from pathlib import Path
import re
import struct
import subprocess
import sys

work, output = map(Path, sys.argv[1:])
required = (
    'DesignThrone.exe', 'DesignThrone.exe.config', 'vxcore.dll',
    'LICENSE.txt', 'Quick-start.txt', 'Third-party.txt',
    'Tools/ffmpeg.exe', 'Tools/ffprobe.exe', 'Tools/README.txt', 'Tools/LICENSE',
)

def check(ok, message):
    if not ok:
        sys.exit('verify: ' + message)

def digest(path):
    h = hashlib.sha256()
    with path.open('rb') as f:
        for block in iter(lambda: f.read(1024 * 1024), b''):
            h.update(block)
    return h.hexdigest()

root = work / 'portable' / 'DesignThrone'
check(root.is_dir(), 'ZIP must contain the top-level DesignThrone folder')
check({p.name for p in (work / 'portable').iterdir()} == {'DesignThrone'},
      'unexpected ZIP top-level entries')
portable_files = {p.relative_to(root).as_posix() for p in root.rglob('*') if p.is_file()}
check(portable_files == set(required), 'portable payload is not exactly the required ten files')
installer_files = [p for p in (work / 'installer').rglob('*') if p.is_file()]
for name in required:
    portable_file = root / name
    # NSIS extraction may prefix payload paths with $INSTDIR or another container directory.
    matches = [p for p in installer_files
               if p.relative_to(work / 'installer').as_posix() == name
               or p.relative_to(work / 'installer').as_posix().endswith('/' + name)]
    check(len(matches) == 1, 'installer has missing or ambiguous file: ' + name)
    check(portable_file.stat().st_size > 0, 'empty payload file: ' + name)
    value = digest(portable_file)
    check(digest(matches[0]) == value, 'installer/ZIP SHA-256 mismatch: ' + name)
    if (output / 'staging').exists():
        staged = output / 'staging' / name
        check(staged.is_file() and digest(staged) == value, 'staging SHA-256 mismatch: ' + name)
    print(value + '  ' + name)

system_dlls = set('''advapi32.dll avicap32.dll avrt.dll bcrypt.dll cabinet.dll
comctl32.dll comdlg32.dll crypt32.dll dbghelp.dll dhcpcsvc.dll dnsapi.dll dwmapi.dll
gdi32.dll imm32.dll iphlpapi.dll kernel32.dll ksuser.dll mf.dll mfplat.dll mfreadwrite.dll
mfuuid.dll mscoree.dll msimg32.dll msvcrt.dll ncrypt.dll netapi32.dll normaliz.dll
ntdll.dll ole32.dll oleaut32.dll opengl32.dll powrprof.dll propsys.dll psapi.dll
rpcrt4.dll secur32.dll setupapi.dll shell32.dll shlwapi.dll strmiids.dll user32.dll
userenv.dll ucrtbase.dll usp10.dll version.dll vfw32.dll winhttp.dll wininet.dll
winmm.dll wldap32.dll ws2_32.dll wtsapi32.dll'''.split())

def pe(path, machine, subsystem, dll=False, managed=False):
    # Read only headers; the media executables are large.
    with path.open('rb') as f:
        data = f.read(4096)
        check(data[:2] == b'MZ', 'not a PE executable: ' + str(path))
        offset = struct.unpack_from('<I', data, 0x3c)[0]
        if offset + 1024 > len(data):
            f.seek(0)
            data = f.read(offset + 4096)
        check(data[offset:offset+4] == b'PE\0\0', 'invalid PE signature: ' + str(path))
        actual, sections = struct.unpack_from('<HH', data, offset + 4)
        optional_size, characteristics = struct.unpack_from('<HH', data, offset + 20)
        opt = offset + 24
        magic = struct.unpack_from('<H', data, opt)[0]
        check(actual == machine and magic == (0x20b if machine == 0x8664 else 0x10b),
              'wrong PE architecture: ' + str(path))
        check(struct.unpack_from('<H', data, opt + 68)[0] == subsystem,
              'wrong PE subsystem: ' + str(path))
        check(bool(characteristics & 0x2000) == dll, 'wrong PE DLL flag: ' + str(path))
        if managed:
            dirs = opt + (112 if magic == 0x20b else 96)
            rva, size = struct.unpack_from('<II', data, dirs + 14 * 8)
            check(rva != 0 and size >= 72, 'missing CLR header')
            raw = None
            for i in range(sections):
                sec = opt + optional_size + 40 * i
                virtual_size, address, raw_size, pointer = struct.unpack_from('<IIII', data, sec + 8)
                if address <= rva < address + max(virtual_size, raw_size):
                    raw = pointer + rva - address
                    break
            check(raw is not None, 'unmapped CLR header')
            f.seek(raw + 16)
            flags = struct.unpack('<I', f.read(4))[0]
            check(flags & 1 and not flags & (2 | 0x20000), 'app is not x64 IL-only')
    details = subprocess.check_output(['x86_64-w64-mingw32-objdump', '-p', str(path)], text=True)
    imports = {s.lower() for s in re.findall(r'DLL Name:\s*(\S+)', details)}
    check(bool(imports), 'missing PE imports: ' + str(path))
    unexpected = {s for s in imports if s not in system_dlls
                  and not s.startswith(('api-ms-win-', 'ext-ms-win-'))}
    check(not unexpected, 'non-system DLL dependencies in ' + path.name + ': ' + ', '.join(sorted(unexpected)))
    if managed:
        check(imports == {'mscoree.dll'}, 'unexpected managed app PE imports')
    print('PE/imports OK: ' + path.name + ' -> ' + ', '.join(sorted(imports)))
    return details

pe(root / 'DesignThrone.exe', 0x8664, 2, managed=True)
native = pe(root / 'vxcore.dll', 0x8664, 3, dll=True)
for tool in ('ffmpeg.exe', 'ffprobe.exe'):
    pe(root / 'Tools' / tool, 0x8664, 3)
# Standard NSIS uses an x86 GUI launcher even when its payload is entirely x64.
pe(output / 'DesignThrone-1.1.0-Setup-x64.exe', 0x14c, 2)
exports = set(re.findall(r'\]\s+(vxe_\w+)\s*$', native, re.MULTILINE))
needed = set('''vxe_project_create vxe_project_destroy vxe_clip_count vxe_copy_clips
vxe_cut_range vxe_split_styled vxe_trim_styled
vxe_duration vxe_append vxe_trim_start vxe_trim_end vxe_split vxe_remove
vxe_configure_clip vxe_clip_settings vxe_configure_project vxe_project_settings
vxe_duplicate vxe_reorder vxe_can_undo vxe_can_redo vxe_undo vxe_redo
vxe_last_error vxe_status_string vxe_save_json vxe_load_json'''.split())
check(needed <= exports, 'missing native ABI exports: ' + ', '.join(sorted(needed - exports)))
print('PASS: both archives, ten matching payload hashes, PE/imports and native ABI checks.')
print('This is static packaging verification, not a Windows launch or editing smoke test.')
PY
