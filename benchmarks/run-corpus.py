"""Fetch pinned source without compiling it and summarize efvet JSON diagnostics."""

import argparse
from collections import Counter
from concurrent.futures import ThreadPoolExecutor
import json
from pathlib import Path
import re
import subprocess
from tempfile import TemporaryDirectory
from urllib.parse import quote


HERE = Path(__file__).resolve().parent
ROOT = Path('/tmp/efvet-corpus')


def fetch(root, repo, sha, path):
    target = root / repo / path
    if not target.resolve().is_relative_to(root.resolve()):
        raise ValueError(path)
    url = f'repos/{repo}/contents/{quote(path)}?ref={sha}'
    data = subprocess.check_output(['gh', 'api', url, '-H', 'Accept: application/vnd.github.raw+json'])
    if not re.search(rb':\s*(?:[\w.]+\.)?Migration\b', data) or not re.search(rb'\bUp\s*\(\s*MigrationBuilder\b', data):
        raise ValueError(f'Expected an EF Core migration: {repo}/{path}')
    target.parent.mkdir(parents=True, exist_ok=True)
    with target.open('xb') as file:
        file.write(data)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('dll', type=Path, nargs='?', default=HERE.parent / 'src/EfVet.Cli/bin/Release/net10.0/EfVet.Cli.dll')
    parser.add_argument('--keep', action='store_true', help='Keep sources and findings under /tmp/efvet-corpus for review')
    parser.add_argument('--auto', action='store_true', help='Use auto for every repository, including on 0.1.0')
    args = parser.parse_args()
    cli = ['dotnet', str(args.dll.resolve(strict=True))]
    repos = json.loads((HERE / 'corpus-manifest.json').read_text())['repositories']
    ROOT.mkdir(mode=0o700, exist_ok=True)
    with TemporaryDirectory(dir=ROOT, delete=not args.keep) as directory:
        root = Path(directory)
        if args.keep:
            print(f'Review directory: {root}')
        with ThreadPoolExecutor(max_workers=4) as pool:
            jobs = [pool.submit(fetch, root, entry['repo'], entry['sha'], path)
                    for entry in repos for path in entry['paths']]
            for job in jobs:
                job.result()

        (root / 'config.json').write_text('{}')
        findings = []
        for entry in repos:
            dialect = 'auto' if args.auto else entry.get('dialect', 'auto')
            output = subprocess.check_output([*cli, 'check', entry['repo'], '--config', 'config.json',
                                              '--format', 'json', '--fail-on', 'off', '--dialect', dialect], cwd=root)
            findings.extend(json.loads(output))
        if args.keep:
            (root / 'findings.json').write_text(json.dumps(findings, indent=2))
        print('efvet', subprocess.check_output([*cli, '--version'], text=True).strip())
        print(f'{len(repos)} repositories, {len(jobs)} files, {len(findings)} diagnostics')
        for entry in repos:
            rows = [d for d in findings if d['filePath'].startswith(entry['repo'] + '/')]
            print(entry['repo'], len(entry['paths']), 'files:', len(rows), 'diagnostics')
        for direction in ('Up', 'Down'):
            counts = Counter(d['ruleId'] for d in findings if d['direction'] == direction)
            print(direction, counts.total(), dict(sorted(counts.items())))


if __name__ == '__main__':
    main()
