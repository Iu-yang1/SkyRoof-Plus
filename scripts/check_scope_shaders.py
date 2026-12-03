"""Compile/link the exact embedded scope GLSL with glslangValidator."""

import re
import subprocess
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1] / "SkyRoof" / "IcomLan"


def shader(path, name):
    source = (ROOT / path).read_text(encoding="utf-8")
    quote = '"' * 3
    pattern = r"private const string " + name + r"\s*=\s*" + quote
    match = re.search(pattern + "(.*?)" + quote, source, re.DOTALL)
    if match is None:
        raise ValueError(f"Missing {name} in {path}")
    return match.group(1).strip() + "\n"


def main():
    programs = [
        ("IcomScopeGpuRenderer.cs", "IcomScopeGpuRenderer.cs"),
        ("IcomScopeGpuRenderer.cs", "IcomScopeGpuPlotRenderer.cs"),
        ("IcomScopeGpuSurface3DRenderer.cs", "IcomScopeGpuSurface3DRenderer.cs"),
        ("IcomScopeGpuDepthTarget.cs", "IcomScopeGpuDepthTarget.cs"),
        ("IcomScopeGpuReduction.cs", "IcomScopeGpuReduction.cs"),
    ]
    with tempfile.TemporaryDirectory() as directory:
        vertex = Path(directory) / "scope.vert"
        fragment = Path(directory) / "scope.frag"
        for vertex_file, fragment_file in programs:
            vertex.write_text(shader(vertex_file, "VertexShader"), encoding="utf-8")
            fragment_source = shader(fragment_file, "FragmentShader")
            fragment.write_text(fragment_source, encoding="utf-8")
            command = ["glslangValidator", "-l", str(vertex), str(fragment)]
            subprocess.run(command, check=True)
            print(f"GLSL 330 compile/link passed: {fragment_file}", flush=True)


if __name__ == "__main__":
    main()
