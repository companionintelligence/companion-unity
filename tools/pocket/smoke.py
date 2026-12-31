#!/usr/bin/env python3
"""Run Unity's CPU worker on a Mac with real user-supplied Pocket inputs."""
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

if len(sys.argv) != 3:
    raise SystemExit("Usage: smoke.py /abs/path/libpocket_native.dylib /abs/path/model.gguf")
root = Path(__file__).resolve().parents[2]
with tempfile.TemporaryDirectory() as temp:
    path = Path(temp)
    for source in ["tools/pocket/Smoke.cs", "Assets/Apps/Avatar/Scripts/PocketDeviceBrain.cs",
                   "Packages/com.companionintelligence.ai/Runtime/AI/Llm/SafetyPrompt.cs"]:
        shutil.copy(root / source, path)
    (path / "Run.csproj").write_text("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net8.0</TargetFramework>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
</Project>""")
    subprocess.run(["dotnet", "build", "-c", "Release", "Run.csproj"], cwd=temp, check=True)
    out = path / "bin/Release/net8.0"
    shutil.copy(sys.argv[1], out / "libpocket_native.dylib")
    subprocess.run(["dotnet", out / "Run.dll", sys.argv[2]], check=True)
