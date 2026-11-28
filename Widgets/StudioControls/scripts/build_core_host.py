"""Publish the GTK core host from source, without an apphost or bundled .NET runtime."""

import argparse
import os
import subprocess
import tempfile
from pathlib import Path

PROJECT = Path(__file__).resolve().parents[1]
FILES = (
    "StudioControls.Host.dll",
    "StudioControls.Core.dll",
    "StudioControls.Host.runtimeconfig.json", "Serilog.dll", "Serilog.Sinks.File.dll",
    "StudioControls.Host.deps.json",
)


def publish(destination, project=PROJECT):
    root = Path(project).resolve()
    destination = Path(destination).absolute()
    destination.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".core-build-", dir=destination.parent) as staging:
        output = Path(staging) / "publish"
        subprocess.run([
            "dotnet", "publish", "Shared/StudioControls.Host/StudioControls.Host.csproj",
            "-c", "Release", "--no-self-contained", "-p:UseAppHost=false",
            "-p:DebugSymbols=false", "-p:DebugType=None", "-p:ContinuousIntegrationBuild=true",
            "--artifacts-path", str(root / "artifacts/build/gtk-host"), "-o", str(output),
        ], cwd=root, check=True)
        if set(path.name for path in output.iterdir()) != set(FILES):
            raise RuntimeError("Unexpected shared host payload. Inspect the publish output.")
        # Preserve the last source build if publish or validation fails.
        backup = Path(staging) / "previous"
        if destination.exists():
            os.replace(destination, backup)
        try:
            os.replace(output, destination)
        except OSError:
            if backup.exists():
                os.replace(backup, destination)
            raise
    return destination


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.parse_args()
    print(publish(PROJECT / "artifacts/core-host"))
