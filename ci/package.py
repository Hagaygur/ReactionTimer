"""Validate DH 4 + DH 5 plugin archives, build the source archive, and write SHA256SUMS.txt."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import tempfile
import zipfile

from sign_dh5 import _find_openssl, _load_key_bytes, _run_quiet, _tool_env

SOURCE_DIRS = ('src', 'src-dh5', 'tests', 'ci', '.github', '.vscode', 'docs')
SOURCE_FILES = (
    'README.md', 'INSTALL.txt', 'GITHUB.md', 'AGENTS.md', 'LICENSE.txt',
    'build.ps1', '.gitignore', 'ReactionTimer.sln', 'global.json',
    '.vsconfig', '.editorconfig', '.gitattributes',
)
EXCLUDED_DIRS = {'bin', 'obj', '__pycache__'}
EXCLUDED_SUFFIXES = {'.pyc', '.user', '.key', '.pfx'}
FORBIDDEN_NAMES = {'src.zip'}


def iter_source_files(repo_root=Path('.')):
    for directory in SOURCE_DIRS:
        base = repo_root / directory
        if not base.exists():
            continue
        for path in sorted(base.rglob('*')):
            rel = path.relative_to(repo_root)
            if (path.is_file()
                    and not set(rel.parts) & EXCLUDED_DIRS
                    and path.suffix.lower() not in EXCLUDED_SUFFIXES
                    and not path.name.lower().startswith('signing.')
                    and path.name not in FORBIDDEN_NAMES):
                yield rel, path
    for name in SOURCE_FILES:
        path = repo_root / name
        if path.is_file():
            yield Path(name), path


def validate_dh4_archive(plugin_path, version):
    expected = ['plugins/ReactionTimer/VoK.ReactionTimer.' + ext for ext in ('dll', 'deps.json', 'metadata')]
    with zipfile.ZipFile(plugin_path) as archive:
        if archive.namelist() != expected:
            raise AssertionError('DH 4 installer must contain exactly three runtime files, DLL first')
        if archive.testzip() is not None:
            raise AssertionError('DH 4 installer archive failed CRC check')
        metadata = json.loads(archive.read(expected[2]).decode('utf-8-sig'))
        if metadata['Version'] != version + '.0':
            raise AssertionError('DH 4 installer metadata version mismatch')


def validate_dh5_archive(plugin_path, version):
    required = {'VoK.ReactionTimer.dll', 'VoK.ReactionTimer.deps.json', 'plugin.metadata'}
    signed_set = required | {
        'Alch Reaction Timer.entitlement',
        'Alch Reaction Timer.entitlement.sig',
        'Alch Reaction Timer.manifest',
        'Alch Reaction Timer.manifest.sig',
        'Alch Reaction Timer.pem',
    }
    with zipfile.ZipFile(plugin_path) as archive:
        if archive.testzip() is not None:
            raise AssertionError('DH 5 installer archive failed CRC check')
        names = archive.namelist()
        if not names or not required.issubset(names):
            raise AssertionError(f'DH 5 installer missing required root files: {names}')
        for name in names:
            if (name.startswith(('plugins/', './', '/'))
                    or '\\' in name or '..' in name
                    or name.lower().endswith(('.pdb', '.key', '.pfx'))
                    or Path(name).name.lower() == 'vok.sdk.dll'):
                raise AssertionError(f'Forbidden or non-canonical DH 5 archive entry: {name}')
        if 'Alch Reaction Timer.manifest' in names and set(names) != signed_set:
            raise AssertionError(f'Signed DH 5 installer must have exact 8 root entries, got {sorted(names)}')
        metadata = json.loads(archive.read('plugin.metadata').decode('utf-8-sig'))
        if metadata['PluginName'] != 'Alch Reaction Timer':
            raise AssertionError('DH 5 plugin.metadata PluginName mismatch')
        if metadata['CurrentVersion'] != version + '.0':
            raise AssertionError('DH 5 plugin.metadata CurrentVersion mismatch')
        if metadata.get('UpdateSource') != 'https://github.com/Hagaygur/ReactionTimer/releases/latest/download/plugin.metadata':
            raise AssertionError('DH 5 plugin.metadata UpdateSource mismatch')


def compute_feed_sequence(version):
    parts = str(version).removeprefix('v').split('.')
    if len(parts) < 3:
        raise ValueError(f'Expected semantic version major.minor.patch, got: {version!r}')
    major, minor, patch = int(parts[0]), int(parts[1]), int(parts[2])
    if major < 0 or minor < 0 or patch < 0:
        raise ValueError(f'Version components must be non-negative, got: {version!r}')
    return major * 1_000_000 + minor * 1_000 + patch


def write_update_metadata(dh5_plugin, version, output_path=Path('dist/plugin.metadata')):
    dh5_plugin = Path(dh5_plugin)
    output_path = Path(output_path)
    checksum = hashlib.sha512(dh5_plugin.read_bytes()).hexdigest().upper()
    full_version = f'{version}.0'
    payload = {
        'PluginName': 'Alch Reaction Timer',
        'ProductInfoUrl': 'https://github.com/Hagaygur/ReactionTimer',
        'UpdateSource': 'https://github.com/Hagaygur/ReactionTimer/releases/latest/download/plugin.metadata',
        'CurrentVersion': full_version,
        'Sequence': compute_feed_sequence(version),
        'MinimumVersion': None,
        'AllowedVersions': [
            {
                'Version': full_version,
                'Url': f'https://github.com/Hagaygur/ReactionTimer/releases/download/v{version}/ReactionTimer-{version}-dh5-plugin.zip',
                'Checksum': checksum,
            }
        ],
    }
    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_text(json.dumps(payload, indent=2) + '\n', encoding='utf-8')
    return output_path


def sign_update_metadata(metadata_path, key_file=None, require_signed=False):
    metadata_path = Path(metadata_path)
    key_bytes = _load_key_bytes(key_file)
    if key_bytes is None:
        if require_signed:
            raise RuntimeError(
                'Author signing key is required to sign update metadata '
                '(set --key-file, DH_AUTHOR_KEY_FILE, or DH_AUTHOR_KEY_B64).'
            )
        return None

    sig_path = metadata_path.with_name(metadata_path.name + '.sig')
    env = _tool_env()
    openssl = _find_openssl()
    with tempfile.TemporaryDirectory(prefix='alch-feed-sign-') as tmp:
        tmp_dir = Path(tmp)
        key_path = tmp_dir / 'author.key'
        key_path.write_bytes(key_bytes)
        if os.name != 'nt':
            os.chmod(key_path, 0o600)

        pub_path = tmp_dir / 'author.pem'
        pub_pem = _run_quiet([openssl, 'pkey', '-in', str(key_path), '-pubout'], env)
        pub_path.write_bytes(pub_pem)

        _run_quiet(
            [openssl, 'dgst', '-sha256', '-sign', str(key_path),
             '-out', str(sig_path), str(metadata_path)],
            env,
        )
        _run_quiet(
            [openssl, 'dgst', '-sha256', '-verify', str(pub_path),
             '-signature', str(sig_path), str(metadata_path)],
            env,
        )
    return sig_path


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--key-file', default=None)
    parser.add_argument('--require-signed', action='store_true')
    args = parser.parse_args(argv)

    version = json.loads(Path('dist/version.json').read_text(encoding='utf-8'))['version']
    dh4_plugin = Path(f'dist/ReactionTimer-{version}-dh4-plugin.zip')
    dh5_plugin = Path(f'dist/ReactionTimer-{version}-dh5-plugin.zip')
    validate_dh4_archive(dh4_plugin, version)
    validate_dh5_archive(dh5_plugin, version)
    update_metadata = write_update_metadata(dh5_plugin, version)
    update_metadata_sig = sign_update_metadata(
        update_metadata,
        key_file=args.key_file,
        require_signed=args.require_signed,
    )

    # Explicit source allowlist: never ship downloaded SDKs, build output, private keys, or git internals.
    source = Path(f'dist/ReactionTimer-{version}-source.zip')
    with zipfile.ZipFile(source, 'w', zipfile.ZIP_DEFLATED) as archive:
        for rel, path in iter_source_files(Path('.')):
            archive.write(path, rel.as_posix())

    files = [dh4_plugin, dh5_plugin, update_metadata]
    if update_metadata_sig is not None:
        files.append(update_metadata_sig)
    files.extend([source, Path('dist/contracts.json'), Path('dist/version.json')])
    Path('dist/SHA256SUMS.txt').write_text(
        ''.join(f'{hashlib.sha256(p.read_bytes()).hexdigest()}  {p.name}\n' for p in files),
        encoding='utf-8',
    )
    sig_status = 'signed' if update_metadata_sig is not None else 'unsigned'
    print(f'PASS DH 4 and DH 5 installers verified; update metadata ({sig_status}), separate source archive, and SHA256SUMS.txt created')


if __name__ == '__main__':
    main()
