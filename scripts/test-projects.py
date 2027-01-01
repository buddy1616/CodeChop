"""Linux x64 graph QA. Each command starts a fresh compiler process."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

repo = Path(__file__).resolve().parents[1]



def codec(*args, error=None):
    result = subprocess.run(["dotnet", cli, *args], text=True, capture_output=True)
    log = result.stdout + result.stderr
    if error:
        assert result.returncode and error.lower() in log.lower(), log
    else:
        assert not result.returncode, log
    return log


def update(path, **fields):
    data = json.loads(path.read_text())
    path.write_text(json.dumps(dict(data, **fields)))


with tempfile.TemporaryDirectory() as tmp:
    cli = Path(tmp) / "compiler/codec.dll"
    subprocess.run(["dotnet", "build", "CODE.CLI", "--nologo", "-c", "Release", "-o", cli.parent], cwd=repo, check=True)
    work = Path(tmp) / "graph QA"
    shutil.copytree(repo / "examples/Projects", work, ignore=shutil.ignore_patterns("bin"))
    os.chdir(work)
    app = Path("App/App.codeproj")
    core = Path("MathTools/MathTools.codeproj")
    graphics = Path("Graphics/Graphics.codeproj")
    metrics = Path("Metrics/Metrics.codeproj")
    sln = Path("Demo.codesln")
    out = Path("App/bin/linux-x64")
    src = Path("MathTools/Main.code")
    meta = Path("MathTools/bin/linux-x64/MathTools.codemeta")
    shared = Path("Graphics/bin/linux-x64/Graphics.so")
    receipt = out / "App.codebuild.json"
    update(app, projectReferences=["../Graphics/Graphics.codeproj", "../Metrics/Metrics.codeproj",
                                   "../Graphics/Graphics.codeproj"])
    tree = codec("dependencies", sln)
    assert "MathTools 1.2.0" in tree and "StaticLibrary" in tree and not out.exists()
    original = core.read_text()
    update(core, projectReferences=["../Graphics/Graphics.codeproj"])
    cycle = codec("build", sln, error="Circular dependency")
    assert cycle.count("Graphics.codeproj") >= 2 and "MathTools.codeproj" in cycle and not meta.exists()
    core.write_text(original)
    update(core, version="1.3.0")
    log = codec("build", app, error="1.2.0")
    assert "1.3.0" in log and "Graphics.codeproj" in log and "MathTools.codeproj" in log
    core.write_text(original)
    update(core, target="win-x64")
    codec("build", app, error="target linux-x64")
    core.write_text(original)
    update(core, outputType="Exe")
    codec("build", app, error="expected a library")
    core.write_text(original)
    update(metrics, outputName="MathTools")
    codec("build", app, error="Conflicting library identity")
    update(metrics, outputName="Metrics", projectReferences=["missing.codeproj"])
    codec("build", app, error="Missing project")
    update(metrics, projectReferences=["../MathTools/MathTools.codeproj"])
    print("PASS graph inspection and preflight failures", flush=True)

    log = codec("build", sln)
    assert log.count("[Built]") == 4 and log.index("MathTools") < log.index("Graphics") < log.index("App"), log
    assert codec("build", app).count("[Up to date]") == 4
    assert codec("run", sln).strip() == "pixels 21, width 8, unit 7"
    assert codec("rebuild", sln).count("[Built]") == 4
    def definitions(path):
        listing = subprocess.check_output(["nm", "--defined-only", path], text=True)
        return {line.split()[-1] for line in listing.splitlines() if " T CODE_3_" in line}

    math = definitions(meta.with_suffix(".a"))
    assert math and math <= definitions(shared) and not math.intersection(definitions(out / "App"))
    old = src.stat()
    src.write_text(src.read_text().replace("return 7", "return 11"))
    os.utime(src, ns=(old.st_atime_ns, old.st_mtime_ns))
    assert codec("run", app).strip() == "pixels 33, width 12, unit 11"
    extra = Path("App/Extra.code")
    extra.write_text("int unused() { return 123; }")
    assert "[Built] App" in codec("build", app)
    extra.unlink()
    assert "[Built] App" in codec("build", app)
    extra = Path("external.code")
    extra.write_text("int helperForQA() { return 1; }")
    update(app, additionalSources=["../external.code"])
    assert "[Built] App" in codec("build", app)
    extra.write_text("int helperForQA() { return 2; }")
    assert "[Built] App" in codec("build", app)
    update(app, optimize=True)
    assert "[Built] App" in codec("build", app)
    meta.write_text("bad metadata")
    assert "[Built] MathTools" in codec("build", app)
    shared.unlink()
    assert "[Built] Graphics" in codec("build", app)
    (out / "Graphics.so").write_bytes(b"corrupt")
    assert "[Built] App" in codec("build", app)
    saved = receipt.read_bytes()
    original = src.read_text()
    src.write_text("broken")
    log = codec("run", app, error="[Failed]")
    assert "[Blocked]" in log and "pixels 33" not in log and receipt.read_bytes() == saved
    src.write_text(original)
    print("PASS transitive builds, diamond, cache and stale-run protection", flush=True)

    dist = Path("dist")
    dist.mkdir()
    for artifact in (shared, shared.with_suffix(".codemeta"), meta, meta.with_suffix(".a")):
        shutil.copy(artifact, dist)
    update(app, projectReferences=["../Metrics/Metrics.codeproj"],
           compiledReferences=[{"path":"../dist/Graphics.codemeta","version":"1.0.0"}])
    assert codec("run", app).strip() == "pixels 33, width 12, unit 11"
    update(app, projectReferences=[], compiledReferences=["../dist/Graphics.codemeta"])
    Path("App/Main.code").write_text('Terminal.sendLine(Graphics.caption() + " / " + MathTools.unit());')
    assert codec("run", app).strip() == "pixels 33 / 11"
    (dist / meta.name).unlink()
    codec("build", app, error="Missing library metadata")
    update(app, librarySearchPaths=["../MathTools/bin/linux-x64"])
    assert "Precompiled" in codec("dependencies", app)
    (dist / shared.name).write_bytes(b"wrong")
    codec("build", app, error="SHA-256")
    shutil.copy(shared, dist)
    assert codec("run", app).strip() == "pixels 33 / 11"
    marker = out / "keep.txt"
    marker.write_text("untouched")
    codec("clean", app)
    assert not receipt.exists() and not (out / "App").exists() and not (out / "Graphics.so").exists()
    assert marker.read_text() == "untouched" and (dist / shared.name).exists() and src.exists()
    codec("clean", sln)
    assert not shared.exists() and not meta.exists() and marker.exists()
    print("PASS mixed references, precompiled lookup, corruption and safe clean")

    # Require only Graphics. Its own deployment depends on a native companion.
    Path("Graphics/Native.code").write_text('namespace QA { extern "liboffset.so" cdecl "offset" int value(); }')
    Path("Graphics/Main.code").write_text('namespace Graphics { string caption() { return "native " + QA.value(); } }')
    update(graphics, references=[{"libraries":["liboffset.so"],"deploy":["liboffset.so"]}])
    update(app, projectReferences=["../Graphics/Graphics.codeproj"],compiledReferences=[],librarySearchPaths=[])
    for value in [50, 83]:
        subprocess.run(["cc","-fPIC","-shared","-x","c","-","-o","Graphics/liboffset.so"],
                       input=f"int offset(void) {{ return {value}; }}", text=True, check=True)
        assert codec("run", app).strip() == f"native {value} / 11"
    assert (out / "liboffset.so").exists()
    codec("clean", app)
    assert Path("Graphics/liboffset.so").is_file() and not (out / "liboffset.so").exists()
    print("PASS transitive native runtime deployment")
