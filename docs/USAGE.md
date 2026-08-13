# Usage

All projects target **.NET 8**. There is no `.sln` — build individual `.csproj` files or `.\build.ps1`.

You need a **legal Interlude client** on disk. This repo does not contain one. Below, `<interlude>` is that install root (the folder that contains `system/`, `textures/`, `staticmeshes/`, `maps/`, …). `<out>` is any empty output directory you choose (for Unity: `Assets/_Project/...`).

## Build

```powershell
.\build.ps1                  # Debug
.\build.ps1 -Configuration Release
```

Or:

```powershell
dotnet build L2.Convert.Cli/L2.Convert.Cli.csproj -c Release
```

## Suggested convert order

Mesh and animation GLBs resolve PNG URIs from texture + material-meta output. Convert in this order:

1. Texture (PNG)
2. Material metadata (JSON)
3. Static mesh (GLB)
4. Skeletal animation (GLB)
5. Audio
6. DAT
7. Env
8. Map (scene JSON + BSP GLB)

`L2.Convert.Cli` covers texture, mesh, audio, dat, env, and map. **Animation** and **MaterialMeta** are separate executables (`scriptmeta` is listed in the CLI but was never implemented).

## CLI (`L2.Convert.Cli`)

```powershell
dotnet run -c Release --project L2.Convert.Cli -- list
dotnet run -c Release --project L2.Convert.Cli -- convert <name> --input <path> --output <path> [options]
```

| Converter | Typical input | Notes |
|---|---|---|
| `texture` | `<interlude>/textures` or `systextures` | `--format png` (default in docs; CLI default is `tga` unless you pass png). Prefer PNG for Unity. Keep raw DDS out of Unity `Assets/`. |
| `mesh` | `<interlude>/staticmeshes` | `--meta`, `--texture-dir`, `--systexture-dir` for PNG URIs |
| `audio` | `<interlude>` (sounds / music / Voice) | `--overwrite` |
| `dat` | `<interlude>` or `system/` | `--schemas` defaults to `L2.Convert.Dat/schemas`. `--validate-fixtures` needs `--fixtures <dir>` of already-decrypted tables (not in this repo) |
| `env` | `<interlude>` or `system/` | `--overwrite` |
| `map` | `<interlude>/maps` | `--overwrite`, `--filter 16_24,16_25`, or `--talking-island` |

Examples:

```powershell
dotnet run -c Release --project L2.Convert.Cli -- convert texture `
  --input <interlude>/textures --output <out>/Art/Textures --format png --overwrite true

dotnet run -c Release --project L2.Convert.Cli -- convert mesh `
  --input <interlude>/staticmeshes --output <out>/Art/StaticMeshes `
  --meta <out>/Data/Materials --texture-dir <out>/Art/Textures `
  --systexture-dir <out>/Art/systextures

dotnet run -c Release --project L2.Convert.Cli -- convert map `
  --input <interlude>/maps --output <out>/Art/Maps --overwrite true --talking-island true
```

## Other executables

```powershell
# Material graphs (run before mesh/anim if you want textured GLBs)
dotnet run -c Release --project L2.Convert.MaterialMeta -- <interlude>/textures <out>/Data/Materials
dotnet run -c Release --project L2.Convert.MaterialMeta -- <interlude>/systextures <out>/Data/Materials

# Skeletal
dotnet run -c Release --project L2.Convert.Animation -- <interlude>/skeletalmeshes <out>/Art/Animations <out>

# Package corpus check (881/881 on a full Interlude install)
dotnet run -c Release --project PackageReaderTest -- validate --root <interlude>

# Layout census (JSON to stdout + audit-gh-*-report.json in the current directory)
dotnet run -c Release --project _AuditGhMesh -- <interlude>/staticmeshes
dotnet run -c Release --project _AuditGhMap -- <interlude>/maps --all
```

`PackageReaderTest` can also dump one package (`-- <file.utx>`) or tagged material properties (`dump-materials <pkg> <export-name>`). The `_AuditGh*` tools count mesh sections / BSP flags; they do not write GLBs.

## Unity after convert

1. Copy PNG/GLB/JSON into a Unity 6 URP project (paths the render notes expect: `Assets/_Project/Art/...`, `Data/Materials`, `Data/Env`).
2. Refresh the Asset Database before trusting import logs.
3. Drop [L2RenderNotes](../L2RenderNotes/README.md) under `Assets/_Project/` (see that README).
4. Build a map scene with **L2 → Maps → Build … Scene** (menu from `MapSceneBuilder`).

## Texture notes

- Default CLI texture format is `tga` if you omit `--format`; pass `--format png`.
- AnimNext rings and empty-mip stubs: [docs/FINDINGS.md](FINDINGS.md) (Textures / AnimNext).
- Lineage2 UMaterial extras (licensee ≥16 / ≥30) must be skipped before reading `Mips` — already in `Ue2TextureReader`.

## DAT notes

Interlude system tables use **Lineage2Ver413** (RSA) on the files this pipeline was tested with. Schemas under `L2.Convert.Dat/schemas` follow L2ClientDat-style XML (chronicle + per-table layout). They describe structure; they are not the game data.

## Optional UModel

Skeletal conversion is native (no `umodel.exe`). An unused compare helper looks for UEViewer via the `UMODEL` environment variable or `umodel.exe` on PATH.
