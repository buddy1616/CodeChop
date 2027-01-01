"""Run from a Linux x64 host. Pass --bench for timing or --cross for Wine/QEMU."""
import json
import os
from pathlib import Path
import shutil
import statistics
import subprocess
import sys
import tempfile
import time

repo = Path(__file__).resolve().parents[1]
fixture = repo / 'tests/phase12'
cli = repo / 'CODE.CLI/bin/Debug/net10.0/codec.dll'


def run(*args, fails=False):
    p = subprocess.run(args, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    assert (p.returncode != 0) == fails, (args, p.stdout)
    return p.stdout.strip()


def codec(*args, **kwargs):
    return run('dotnet', cli, *args, **kwargs)


def check(program, expected, prefix=()):
    out = run(*prefix, program)
    assert out == expected, (program, out, expected)
    print('PASS', program, flush=True)


def library(kind):
    name = 'Data'
    core = Path('Core')
    core.mkdir(exist_ok=True)
    shutil.copy(fixture/'library/Core.code', core)
    project = core/'Data.codeproj'
    project.write_text(json.dumps(dict(outputName=name, outputType=kind, exports=[
        'Data.' + k for k in ['Answer', 'Item', 'makeItem', 'identify', 'failHere', 'tick']])))
    codec('rebuild', project)
    return dict(outputName='Consumer', entryPoint='Freeball', compiledReferences=['../Core/bin/linux-x64/Data.codemeta'])


def boundaries():
    app = Path('Consumer')
    app.mkdir()
    project = app/'Consumer.codeproj'
    source = app/'App.code'
    for kind in ['StaticLibrary', 'DynamicLibrary']:
        config = library(kind)
        project.write_text(json.dumps(config))
        shutil.copy(fixture/'library/App.code', source)
        binary = Path(codec('rebuild', project).splitlines()[-1])
        check(binary, 'Data\n53\ntrue\ntrue\nmain.Special')
        source.write_text('void caller() { Data.failHere(); } caller();')
        codec('rebuild', project)
        message = run(binary, fails=True)
        assert 'Core.code' in message and 'App.code' in message and 'main.caller' in message, message
        print('PASS', kind, 'exception propagation', flush=True)


def benchmarks():
    config = library('DynamicLibrary')
    folder = Path('Bench')
    folder.mkdir()
    shutil.copy(fixture/'Benchmark.code', folder)
    project = folder/'Bench.codeproj'
    checksums = {}
    for optimize in [False, True]:
        project.write_text(json.dumps(dict(config, optimize=optimize)))
        start = time.perf_counter()
        binary = Path(codec('rebuild', project).splitlines()[-1])
        print(f'optimize={optimize} build={time.perf_counter()-start:.3f}s size={binary.stat().st_size} bytes')
        for name in 'arithmetic call object arc dispatch generic arrays list threads library reflection'.split():
            samples = []
            for _ in range(5):
                start = time.perf_counter()
                result = run(binary, name)
                samples.append(time.perf_counter() - start)
                assert checksums.setdefault(name, result) == result and int(result) > 0
            print(f'{name} {statistics.median(samples)*1000:.2f} ms checksum={result}', flush=True)


def debug():
    src = fixture/'Debug.code'
    codec('build', src, '--debug', '-o', 'debug-linux')
    run('llvm-dwarfdump', '--verify', 'debug-linux')
    if shutil.which('gdb'):
        text = run('gdb', '-nx', '-batch', '-ex', 'break Debug.code:3', '-ex', 'run',
                   '-ex', 'print answer', '-ex', 'next', '-ex', 'print seed', 'debug-linux')
        assert 'Debug.code:3' in text and '$1 = 42' in text and 'return answer' in text and '$2 = 31' in text, text
        print('PASS GDB breakpoint, local, step, parameter', flush=True)
    codec('build', src, '--target', 'win-x64', '--debug', '-o', 'debug.exe')
    assert 'Debug.code' in run('llvm-pdbutil', 'dump', '-files', 'debug.exe.pdb')
    folder = Path('Symbols')
    folder.mkdir()
    shutil.copy(src, folder)
    project = folder/'Symbols.codeproj'
    project.write_text(json.dumps(dict(outputName='Symbols', entryPoint='Freeball', debug=True, target='win-x64')))
    binary = codec('build', project).splitlines()[-1]
    pdb = Path(binary + '.pdb')
    assert pdb.exists() and '[Up to date]' in codec('build', project)
    codec('clean', project)
    assert not pdb.exists()
    print('PASS debug formats, project cache and PDB cleanup', flush=True)


cases = dict(Shifts='shifts', Constants='Phase12\ntrue\n2073600\n14\n256\n102', Reflection='main.Child\nint\ntrue\nint\n47\nchecked\n29\n34',
             Lifetime='73\ntrue\nsecond\n71\n72\n71\nexit\n0\n1', WeakRace='true', Unicode='12\n5\n128512\n中😀\ntrue\nsurrogate')


def fixtures():
    targets = {'linux-x64': []}
    if '--cross' in sys.argv:
        targets['win-x64'] = [os.environ['CODE_WINE']]
        targets['linux-arm64'] = ['qemu-aarch64', '-L', os.environ['CODE_ARM64_LOADER']]
    for target, runner in targets.items():
        for name, expected in cases.items():
            binary = Path(codec('build', fixture/(name+'.code'), '--target', target, '-o', name+'-'+target))
            check(binary, expected, runner)
    for expr in ['1__2', '0x_1', '0b12', '1.0UL', '1e+', '1.0fL', '18446744073709551616UL',
                 '1e900', '1 / 0', 'Environment.getArguments()']:
        Path('invalid.code').write_text('def Wrong as ' + expr + '; int n = 0;')
        assert 'CODE001' in codec('build', 'invalid.code', fails=True)
    Path('invalid.code').write_text('def A as B+1; def B as A+2; int n = 0;')
    assert 'Circular alias' in codec('build', 'invalid.code', fails=True)
    print('PASS invalid constant diagnostics', flush=True)


if __name__ == '__main__':
    if 'CODEC_DLL' in os.environ:
        cli = Path(os.environ['CODEC_DLL']).resolve()
    else:
        run('dotnet', 'build', repo/'CODE.CLI')
    with tempfile.TemporaryDirectory() as folder:
        os.chdir(folder)
        if '--bench' in sys.argv:
            benchmarks()
        elif '--libraries' in sys.argv:
            boundaries()
        else:
            fixtures()
            debug()
            boundaries()
