"""Linux package integration tests. Uses a private HTTPS server and isolated cache."""
import http.server
import json
import os
from pathlib import Path
import shutil
import ssl
import subprocess
import tempfile
import threading
import zipfile

repo = Path(__file__).resolve().parents[1]


def codec(*args, cwd="App", error=None):
    p = subprocess.run(["dotnet", cli, *args], cwd=cwd, text=True, capture_output=True)
    result = p.stdout + p.stderr
    assert (p.returncode == 0 if error is None else p.returncode != 0 and error in result), (args, result)
    return result.strip()


def save(path, **changes):
    data = json.loads(path.read_text())
    data.update(changes)
    path.write_text(json.dumps(data))


def publish(file, error=None):
    return codec("package", "publish", file, "--repository", "Repository", cwd=".", error=error)


with tempfile.TemporaryDirectory() as work:
    os.chdir(work)
    cli = os.environ.get("PACKAGE_TEST_CLI", str(Path(work)/"tools/codec.dll"))
    if "PACKAGE_TEST_CLI" not in os.environ:
        subprocess.run(["dotnet", "build", repo/"CODE.CLI", "-o", "tools"], check=True)
    os.environ["CODE_PACKAGE_CACHE"] = str(Path(work)/"cache")
    shutil.copytree(repo/"examples/Packages", ".", dirs_exist_ok=True,
                    ignore=shutil.ignore_patterns("bin", "out", "Repository", "*.codelock"))
    proj = Path("App/App.codeproj")
    lock = proj.with_suffix(".codelock")
    numbers = Path("Numbers/Numbers.codeproj")
    original = json.loads(proj.read_text())
    codec("pack", error="requires a library")
    codec("package", "remove", "buddy.display", cwd=".", error="--project")
    save(numbers, packageFiles=["Main.code"])
    for target in ("linux-x64", "win-x64"):
        log = codec("pack", "--target", target, "--output", "out", cwd=".")
        assert log.count("[Packed]") == 2 and log.index("Numbers.codeproj") < log.index("Display.codeproj")
    for file in sorted(Path("out").glob("*.codepkg")):
        publish(file)
    n = Path("out/buddy.numbers.1.0.0.linux-x64.codepkg")
    publish(n)
    with zipfile.ZipFile(n) as z:
        assert "extra-Main.code.txt" in z.namelist()
        files = {name:z.read(name) for name in z.namelist()}
    for bad in ["../escape", "/absolute", "C:\\escape", "NUMBERS.A"]:
        with zipfile.ZipFile("bad.codepkg", "w") as z:
            for name, data in files.items():
                z.writestr(name, data)
            z.writestr(bad, "oops")
        publish("bad.codepkg", "afe")
    assert not Path("escape").exists()
    for error, name, data in [
        ("Immutable", "manifest.json", json.dumps(dict(json.loads(files["manifest.json"]), description="changed"))),
        ("ABI", "manifest.json", json.dumps(dict(json.loads(files["manifest.json"]), abi=1))),
        ("SHA-256", "Numbers.a", b"corrupt")]:
        with zipfile.ZipFile("bad.codepkg", "w") as z:
            for key, value in files.items():
                z.writestr(key, data if name == key else value)
        publish("bad.codepkg", error)
    print("PASS pack, publish, immutable releases, unsafe paths, ABI and integrity", flush=True)

    codec("restore", "--locked", error="Missing lock")
    codec("run", error="codec restore")
    codec("restore", "--offline")
    old = lock.read_bytes()
    codec("restore", "--locked")
    assert lock.read_bytes() == old and work.encode() not in old
    codec("restore", "--target", "win-x64")
    codec("build", proj, "--target", "win-x64", cwd=".")
    assert Path("App/bin/win-x64/Display.dll").is_file()
    assert set(json.loads(lock.read_text())["targets"]) == {"win-x64", "linux-x64"}
    assert codec("run") == "value 42 / 17"
    assert "buddy.numbers" in codec("dependencies")
    codec("package", "add", "Buddy.Numbers", "--version", ">=1.1.0", "--source", "local")
    codec("restore", error="conflict")
    codec("package", "remove", "buddy.display")
    codec("package", "add", "buddy.numbers", "--version", ">=1.0.0 <2.0.0", "--source", "local")
    assert "buddy.numbers" in codec("package", "list")
    assert "buddy.numbers" in codec("package", "search", "numbers", "--source", "local")
    codec("restore")
    main = Path("App/Main.code")
    main.write_text("Terminal.sendLine(Numbers.offset(10));")
    assert codec("run") == "23"
    save(numbers, version="1.2.0")
    Path("Numbers/Main.code").write_text("namespace Numbers { int offset(int x) { return x + 65; } }")
    codec("pack", numbers, "--output", "out", cwd=".")
    publish("out/buddy.numbers.1.2.0.linux-x64.codepkg")
    assert "1.0.0" in codec("restore")
    assert "1.2.0" in codec("restore", "--update")
    assert codec("run") == "75"
    print("PASS local restore, locks, targets, transitive links, ranges, upgrade", flush=True)

    # A second root constrains the ranged consumer. Both project-relative
    # aliases identify the same repository even at different directory depths.
    peer = Path("Nested/Peer/Peer.codeproj")
    peer.parent.mkdir(parents=True)
    peer.write_text(json.dumps(dict(outputName="Peer",packageSources={"local":"../../Repository"},
        packageReferences=[dict(id="buddy.numbers",version="1.0.0",source="local")])))
    sln = Path("Clients.codesln")
    sln.write_text(json.dumps(dict(projects=[str(proj),str(peer)],startupProject=str(proj))))
    codec("restore", sln, "--update", cwd=".")
    codec("restore", sln, "--locked", cwd=".")
    assert codec("run") == "23"
    codec("package", "add", "buddy.numbers", "--version", "1.2.0", "--source", "local")
    codec("restore", sln, "--update", cwd=".", error="conflict")
    codec("restore", "--locked", error="conflict")
    print("PASS solution-wide backtracking and incompatible locked requirements", flush=True)

    shutil.rmtree("Numbers")
    shutil.rmtree("Display")
    Path("Other").mkdir()
    Path("Other/Other.codeproj").write_text(json.dumps(dict(outputName="Other", outputType="StaticLibrary", exports=["Other.unit"])))
    Path("Other/Main.code").write_text("namespace Other { int unit() { return 39; } }")
    save(proj, **original, projectReferences=["../Other/Other.codeproj"])
    main.write_text('Terminal.sendLine(Display.label(Other.unit()) + " / " + Numbers.offset(4));')
    refs = original["packageReferences"]
    save(proj, packageReferences=refs*2)
    codec("restore", error="Duplicate package")
    save(proj, packageSources={"a":"../Repository","b":"../Repository"},
         packageReferences=[dict(id="buddy.display", version="1.0.0")])
    codec("restore", "--update", error="Ambiguous")
    requests = []

    class Server(http.server.SimpleHTTPRequestHandler):
        def __init__(self, *args):
            super().__init__(*args, directory="Repository")

        def log_message(self, *args):
            requests.append(self.path)

    subprocess.run(["openssl","req","-x509","-newkey","rsa:2048","-nodes","-days","1","-subj","/CN=localhost",
                    "-addext","subjectAltName=DNS:localhost","-keyout","key.pem","-out","cert.pem"], check=True, stderr=subprocess.DEVNULL)
    os.environ.update(SSL_CERT_FILE=str(Path("cert.pem").resolve()), NO_PROXY="localhost", no_proxy="localhost")
    tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    tls.load_cert_chain("cert.pem","key.pem")
    server = http.server.ThreadingHTTPServer(("127.0.0.1",0),Server)
    server.socket = tls.wrap_socket(server.socket,server_side=True)
    threading.Thread(target=server.serve_forever,daemon=True).start()
    save(proj, packageSources={"local":f"https://localhost:{server.server_port}"},packageReferences=refs)
    shutil.rmtree("cache")
    lock.unlink()
    codec("restore","--offline",error="unavailable")
    assert not requests
    codec("restore")
    assert len(requests) == 3, requests
    requests.clear()
    old = lock.read_bytes()
    lock.unlink()
    codec("restore","--offline")
    assert old == lock.read_bytes()
    codec("restore","--locked")
    codec("build")
    codec("rebuild")
    assert codec("run") == "value 52 / 17"
    codec("clean")
    cached = next(Path("cache").rglob("Numbers.a"))
    cached.write_bytes(b"modified")
    codec("build",error="SHA-256")
    shutil.rmtree("cache")
    codec("build",error="codec restore")
    codec("restore","--offline",error="Missing cached")
    assert not requests,requests
    server.shutdown()
    print("PASS HTTPS, offline reuse, mixed projects, source independence, cache tamper and missing cache")

    Path("Native").mkdir()
    native = Path("Native/Native.codeproj")
    native.write_text(json.dumps(dict(outputName="Bridge", packageId="qa.bridge", outputType="DynamicLibrary",
        exports=["Bridge.read"], references=[dict(libraries=["libanswer.so"], deploy=["libanswer.so"])])))
    Path("Native/Main.code").write_text('namespace QA { extern "libanswer.so" cdecl "answer" int value(); }'
                                       'namespace Bridge { int read() { return QA.value(); } }')
    subprocess.run(["cc","-fPIC","-shared","-x","c","-","-o","Native/libanswer.so"],
                   input="int answer(void) { return 804; }", text=True, check=True)
    codec("pack", native, "--output", "out", cwd=".")
    publish("out/qa.bridge.1.0.0.linux-x64.codepkg")
    shutil.rmtree("Native")
    save(proj, packageSources=original["packageSources"], projectReferences=[],
         packageReferences=[dict(id="qa.bridge", version="1.0.0", source="local")])
    main.write_text("Terminal.sendLine(Bridge.read());")
    codec("restore", "--offline")
    assert codec("run") == "804"
    assert Path("App/bin/linux-x64/libanswer.so").is_file()
    print("PASS packaged native runtime deployment")
