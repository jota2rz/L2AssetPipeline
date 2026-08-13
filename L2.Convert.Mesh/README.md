# L2.Convert.Mesh

USX → GLB static mesh converter (native reader, not UModel).

```powershell
dotnet run -c Release --project L2.Convert.Mesh -- <interlude>/staticmeshes <out>/StaticMeshes
```

Prefer `L2.Convert.Cli convert mesh` when you also pass `--meta` and `--texture-dir` so GLB materials get external PNG URIs. Coordinates and section layout: [docs/FINDINGS.md](../docs/FINDINGS.md).
