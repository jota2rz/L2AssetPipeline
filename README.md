# L2 Interlude asset pipeline (research)

> **Disclaimer.** This is unfinished research, not a finished or verified product. Converters, Unity notes, Ghidra cites, and the findings in `docs/` may be incomplete, outdated, or wrong for some packages, maps, or renderer paths. Treat every rule and output as a starting point: **double-check against the Interlude client and UE2 sources** before relying on it.

.NET 8 converters and Unity render notes from an unfinished **Lineage II Interlude → Unity 6 / URP** client.

This is **not a game**. There is no login, protocol, UI, or playable world in this repository. What shipped is:

1. A **package conversion pipeline** that reads Interlude UE2 packages (UTX, USX, UKX, UAX, UNR, DAT, Env) and writes Unity-importable PNG / GLB / JSON.
2. **Render research** rescued from the Unity project: D3DDrv blend mapping, static light bake, FakeBackdrop sky, distance fog, and a map scene builder.

You must supply your own legally obtained Interlude client. **No original client files, textures, meshes, or decrypted game tables are included.** See [NOTICE.md](NOTICE.md).

## What’s in this repo

| Path | What it is |
|---|---|
| `L2.UnrealPackageReader` | UE2/L2 package header, name/import/export tables, object load |
| `L2.Core` | Shared helpers, including `UeCoords` (cm → meters, Y↔Z, Unity X = −UE.X) |
| `L2.Convert.Texture` | UTX → PNG (DXT1/3/5, P8, RGBA8, …) |
| `L2.Convert.MaterialMeta` | Shader / Combiner / FinalBlend / TexEnvMap → JSON |
| `L2.Convert.Mesh` | USX → GLB (external PNG URIs) |
| `L2.Convert.Animation` | UKX → skinned GLB + AnimSeq clips |
| `L2.Convert.Audio` | UAX → WAV; L2 OGG header fix; legacy Vorbis → WAV |
| `L2.Convert.Dat` | l2encdec-style decrypt + schema parse → JSON / Unity `.asset` |
| `L2.Convert.Map` | UNR → `*.scene.json` + BSP/terrain GLB |
| `L2.Convert.Env` | `Env.int` / `timeenv*.int` (Ver111 XOR) → JSON |
| `L2.Convert.Cli` | `l2convert` batch entry for several converters |
| `PackageReaderTest` | Corpus check: load every Interlude package (the 881/881 figure) |
| `_AuditGhMesh` / `_AuditGhMap` | Census tools: walk USX/UNR and print layout stats (strips, UVs, PolyFlags) |
| `L2RenderNotes/` | Unity C# + URP shaders (not a full Unity project) |
| `docs/USAGE.md` | How to build and run converters |
| `docs/FINDINGS.md` | Research notes: D3DDrv → URP, lighting, sky, coords, package layout |

## Features (what actually works)

Verified against a full Interlude package corpus (counts from the original conversion campaign):

- **881/881** packages parse (`.u` / `.uax` / `.ukx` / `.unr` / `.usx` / `.utx`)
- **Textures:** tens of thousands of PNG exports; 12 known empty-mip stubs in `AdenNew_T2` (AnimNext linkers / name stubs — not converter crashes)
- **Static meshes:** 9187 GLBs; material slots follow `UStaticMesh::GetSkin`
- **Skeletal:** 3066 GLBs; Lineage wedges + IBM; AnimSeq embedded in 1404
- **Maps:** 163/163 UNR; skip `PF_Invisible` / Portal; BSP triangulation
- **DAT:** RSA Ver413 decrypt + 9 key tables (npcgrp, armor, weapon, char, skills, …)
- **Unity place/render (notes only):** Talking Island-style scene build, UE2 channel materials, vertex light bake, FakeBackdrop sky, distance fog

Not implemented: `.u` script metadata dump, login/network, gameplay, UI.

## Quick start

Requires **.NET 8 SDK**. From this directory:

```powershell
.\build.ps1 -Configuration Release
```

Point converters at *your* Interlude install (placeholders only — this repo has no client):

```powershell
dotnet run -c Release --project L2.Convert.Cli -- convert texture `
  --input <interlude>/textures --output <out>/Textures --format png
```

Full command list and conversion order: [docs/USAGE.md](docs/USAGE.md).

Verification tools (optional; they only *measure* a client you already have):

- `PackageReaderTest validate --root <interlude>` — parse all packages; this is how 881/881 was counted.
- `_AuditGhMesh` / `_AuditGhMap` — JSON census of static-mesh sections and BSP PolyFlags vs the rules in [docs/FINDINGS.md](docs/FINDINGS.md) §5. Names are leftover from a Ghidra audit pass; they are not converters.

To study how those assets were meant to look in URP, start at [L2RenderNotes/README.md](L2RenderNotes/README.md) and [docs/FINDINGS.md](docs/FINDINGS.md).

## Research stance

Implementation used **UE2 / UT2004 engine source** as the structural base, then **verified against Interlude** `Engine.dll` and `D3DDrv.dll` in Ghidra before treating a path as done. UModel / UEViewer were study aids only — viewer-only heuristics (for example Texture AlphaRef 204/26) were not shipped without a matching client cite.

Port as-is: honor flags such as `PF_Unlit` / Invisible / Portal; do not invent substitute textures or occluders.

## Coordinates (one-line)

Unreal units are centimetres, Z-up. GLB files are meters, Y-up `(X, Z, Y)`. After glTFast’s `(-X, Y, Z)`, Unity placement is `(-Ue.X, Ue.Z, Ue.Y) * 0.01`. Details: [docs/FINDINGS.md](docs/FINDINGS.md) §1.

## License / affiliation

Not affiliated with NCSOFT or the Lineage II franchise. See [NOTICE.md](NOTICE.md).
