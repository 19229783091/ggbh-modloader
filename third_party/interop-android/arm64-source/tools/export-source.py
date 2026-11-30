#!/usr/bin/env python3
"""Export reproducible patches, final changed source, hashes and test evidence."""
from pathlib import Path
import difflib, hashlib, json, shutil, tarfile

root = Path.home() / 'modloader'
source = root / 'build-interop-arm64'
before = root / 'build-interop-work/Il2CppInterop-1.5.0'
destination = root / 'third_party/interop-android/arm64-source'
evidence = root / 'evidence/arm64-implementation'
destination.mkdir(parents=True, exist_ok=True)
evidence.mkdir(parents=True, exist_ok=True)
patch, manifest = [], []
for old in sorted(before.rglob('*')):
    if not old.is_file() or old.suffix not in ['.cs', '.csproj', '.props', '.json'] or any(x in old.parts for x in ['bin', 'obj']):
        continue
    rel = old.relative_to(before)
    new = source / rel
    if not new.is_file() or old.read_bytes() == new.read_bytes():
        continue
    patch.extend(difflib.unified_diff(old.read_text().splitlines(True), new.read_text().splitlines(True), fromfile='a/'+str(rel), tofile='b/'+str(rel)))
    out = destination / 'source' / rel
    out.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(new, out)
    manifest.append(dict(path=str(rel), before_sha256=hashlib.sha256(old.read_bytes()).hexdigest(), after_sha256=hashlib.sha256(new.read_bytes()).hexdigest()))
(destination / 'arm64-minimal.patch').write_text(''.join(patch))
(destination / 'source-manifest.json').write_text(json.dumps(manifest, indent=2)+'\n')
patch = []
with tarfile.open(root / 'build-interop-work/source-v1.5.0.tar.gz') as archive:
    for member in archive.getmembers():
        if not member.isfile():
            continue
        rel = Path(*Path(member.name).parts[1:])
        new = source / rel
        if not new.is_file() or new.suffix not in ['.cs', '.csproj', '.props', '.json'] or any(x in new.parts for x in ['bin', 'obj']):
            continue
        old = archive.extractfile(member).read()
        if old != new.read_bytes():
            patch.extend(difflib.unified_diff(old.decode().splitlines(True), new.read_text().splitlines(True), fromfile='a/'+str(rel), tofile='b/'+str(rel)))
(destination / 'full-from-upstream-1.5.0.patch').write_text(''.join(patch))
for name in ['build.log', 'probe-build.log', 'probe.log']:
    shutil.copy2(source/'artifacts'/name, evidence/name)
hashes = []
for dll in sorted((source/'artifacts').glob('Il2CppInterop.*.dll')):
    hashes.append(f'{hashlib.sha256(dll.read_bytes()).hexdigest()}  {dll.name}\n')
(source/'artifacts/SHA256SUMS').write_text(''.join(hashes))
shutil.copy2(source/'artifacts/SHA256SUMS', evidence/'SHA256SUMS')
print('Exported', len(manifest), 'changed source files')
