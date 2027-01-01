#!/usr/bin/env python3
"""Compile the shared system prefix from a trusted, locally built Unity QA player."""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import zipfile

from check_apk import verify
from bound_prefetch import LOADER_SHA, build_loader
from stage import SHA

# The sequence format is internal to llama.cpp. Use the pinned CPU-only build
# for both targets. Rebuild both from clean sources for every dependency update.
LLAMA_HEADER_SHA = "c959c06ffe64453f92101420bcd152dae5874a7751232b84679bb637322580a0"


def digest(path):
    h = hashlib.sha256()
    with path.open("rb") as f:
        for b in iter(lambda: f.read(1048576), b""):
            h.update(b)
    return h.hexdigest()


def libraries(build, llama, target):
    cache = (build / "CMakeCache.txt").read_text().splitlines()
    values = dict(line.split("=", 1) for line in cache if "=" in line and not line.startswith(("#", "//")))
    keys = {k.split(":")[0]: value for k, value in values.items()}
    if (Path(keys["LLAMA_CPP_DIR"]).resolve() != llama or keys["CMAKE_BUILD_TYPE"] != "Release"
            or keys["GGML_METAL"] != "OFF" or keys["GGML_CPU_ARM_ARCH"] != target):
        raise ValueError("Expected matched release CPU builds of the pinned llama.cpp")
    return [build / "llama" / f for f in ("src/libllama.a", "ggml/src/libggml.a",
                                         "ggml/src/libggml-cpu.a", "ggml/src/libggml-base.a")]


def make_header(raw, target):
    count, = struct.unpack_from("<I", raw)
    if not 0 < count < 1024 or len(raw) <= 4 + 4 * count:
        raise ValueError("Invalid compiled prefix")
    tokens = struct.unpack_from(f"<{count}i", raw, 4)
    state = raw[4 + 4 * count:]
    with target.open("w") as f:
        f.write("static constexpr llama_token guide_tokens[] = {" + ",".join(map(str, tokens)) + "};\n")
        f.write("alignas(64) static constexpr char guide_state[] =\n")
        for i in range(0, len(state), 128):
            f.write('"' + ''.join('\\x%02x' % b for b in state[i:i + 128]) + '"\n')
        f.write(";\n")
    return count, len(state)


def build(args):
    if sys.byteorder != "little":
        raise ValueError("Target requires a little-endian host")
    llama = Path(os.environ["LLAMA_CPP_DIR"]).resolve()
    ndk = Path(os.environ["ANDROID_NDK_HOME"])
    tools = next((ndk / "toolchains/llvm/prebuilt").glob("*/bin"))
    if digest(llama / "include/llama.h") != LLAMA_HEADER_SHA or digest(args.model) != SHA:
        raise ValueError("Expected pinned llama.cpp API and Pocket GGUF")
    host = libraries(args.host, llama, "armv8.2-a+dotprod")
    device = libraries(args.device, llama, "armv8-a")
    runtime = args.native / "pocket_native.cpp"
    if "POCKET_GUIDE_PREFIX_HEADER" not in runtime.read_text():
        raise ValueError("Pocket runtime needs optional compiled-prefix support")
    subprocess.run(["apksigner", "verify", args.apk], check=True)
    with zipfile.ZipFile(args.apk) as z:
        verify(args.apk, tools, "lib/arm64-v8a/libpocket_ears.so" in z.namelist())
        launch = z.read("assets/Pocket/launch.txt")
    guides = [base64.b64decode(s, validate=True) for s in launch.splitlines()]
    payload = b"".join(struct.pack("<I", len(s)) + s for s in guides)
    flags = ["-std=c++17", "-I", args.native, "-I", llama / "include", "-I", llama / "ggml/include"]
    args.out.mkdir(parents=True, exist_ok=False)
    with tempfile.TemporaryDirectory() as root:
        tmp = Path(root)
        source = Path(__file__).with_suffix(".cpp")
        subprocess.run(["xcrun", "clang++", "-O2", *flags, source, *host, "-o", tmp / "compile"], check=True)
        subprocess.run([tmp / "compile", args.model, tmp / "common.bin"], input=payload, check=True)
        raw = (tmp / "common.bin").read_bytes()
        count, size = make_header(raw, tmp / "guide.h")
        if args.test_guides:
            subprocess.run(["xcrun", "clang++", "-O2", *flags, "-DPOCKET_MAPPED_WEIGHTS",
                            f'-DPOCKET_GUIDE_PREFIX_HEADER="{tmp}/guide.h"', source.with_name("test_guide.cpp"),
                            *host, "-o", tmp / "check"], check=True)
            subprocess.run([tmp / "check", args.model], input=payload, check=True)
        if args.bound_prefetch:
            # Resolve the modified translation unit before the static library.
            compiler = tools / "aarch64-linux-android26-clang++"
            device.insert(0, build_loader(llama, args.device, compiler, tmp))
        output = args.out / "libpocket_native.so"
        trace = ["-include", source.with_name("guide_trace.h")] if args.qa_trace else []
        subprocess.run([tools / "aarch64-linux-android26-clang++", *flags, *trace, "-O3", "-fPIC", "-shared",
                        "-fdata-sections", "-ffunction-sections", "-DNDEBUG", "-DPOCKET_MAPPED_WEIGHTS",
                        f'-DPOCKET_GUIDE_PREFIX_HEADER="{tmp}/guide.h"', runtime, *device, "-static-libstdc++",
                        "-Wl,-z,max-page-size=16384", "-Wl,-z,common-page-size=16384", "-Wl,--exclude-libs,ALL",
                        "-Wl,--gc-sections", "-Wl,-soname,libpocket_native.so", "-Wl,--no-undefined",
                        "-lm", "-ldl", *(["-llog"] if trace else []), "-pthread", "-latomic", "-o", output], check=True)
        subprocess.run([tools / "llvm-strip", "--strip-unneeded", output], check=True)
    report = dict(guide_count=len(guides), common_tokens=count, state_bytes=size, model_sha256=SHA,
                  launch_sha256=hashlib.sha256(launch).hexdigest(), llama_header_sha256=LLAMA_HEADER_SHA,
                  runtime_sha256=digest(runtime), prefix_sha256=hashlib.sha256(raw).hexdigest(),
                  binary_sha256=digest(output), qa_trace=args.qa_trace)
    if args.bound_prefetch:
        report.update(prefetch="tensor-range", loader_sha256=LOADER_SHA)
    (args.out / "provenance.json").write_text(json.dumps(report, indent=2) + "\n")


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    for name in ("apk", "model", "native", "host", "device", "out"):
        p.add_argument("--" + name, type=Path, required=True)
    p.add_argument("--qa-trace", action="store_true", help="Private emulator builds only. Log restored byte counts.")
    p.add_argument("--bound-prefetch", action="store_true",
                   help="Limit read-ahead in the Android mapping to the packed model weights.")
    p.add_argument("--test-guides", action="store_true", help="Test every guide with the host model before linking.")
    build(p.parse_args())
