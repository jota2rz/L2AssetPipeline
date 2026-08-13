# L2RenderNotes

Unity 6 / URP research code rescued from an unfinished Interlude client. **This is not a Unity project.** There are no scenes, imported art, or `Packages/manifest.json` here.

Drop this folder into a Unity **6.x LTS URP** project as:

```
Assets/_Project/Scripts/   ← contents of Scripts/
Assets/_Project/Shaders/   ← contents of Shaders/
```

(or keep the `L2RenderNotes` folder name and fix asmdef paths if you prefer). Expected companion assets from the converters:

| Convert output | Unity path the code looks for |
|---|---|
| Textures PNG | `Assets/_Project/Art/Textures/`, `Art/systextures/` |
| Static / skel GLB | `Art/StaticMeshes/`, `Art/Animations/` |
| Map JSON + `bsp.glb` / `sky.glb` | `Art/Maps/<tile>/` |
| Material JSON | `Data/Materials/` |
| Env JSON | `Data/Env/` |
| DAT `.asset` | `Data/` (`L2DatTableAsset`) |

Dependencies the original project used: **URP**, **glTFast** (GLB import; it applies `(-X,Y,Z)` — see `docs/FINDINGS.md`). Editor scripts need the Unity Editor module (asmdef `L2.Editor` is Editor-only).

## Layout

| Path | Role |
|---|---|
| `Scripts/Core/Coords/UeCoords.cs` | UE cm Z-up ↔ Unity meters (must match pipeline `L2.Core`) |
| `Scripts/Data/L2DatTableAsset.cs` | ScriptableObject wrapper for DAT JSON |
| `Scripts/Editor/Maps/MapSceneBuilder.cs` | `*.scene.json` → hierarchy (SMA, BSP, terrain, sky, lights) |
| `Scripts/Editor/Maps/MapSceneJson.cs` | DTOs matching `L2.Convert.Map` |
| `Scripts/Editor/Maps/MapSkinMaterialResolver.cs` | Actor `Skins[]` → material slots |
| `Scripts/Editor/Maps/MapSceneLightBaker.cs` | Static ALight → vertex bake |
| `Scripts/Editor/Rendering/` | Place-time channel bake, Combiner, env cubemap overlay |
| `Scripts/Rendering/Ue2UrpMaterialApplicator.cs` | D3DDrv blend / channels → URP |
| `Scripts/Rendering/L2Ue2Light*.cs` | `FGetHSV`, SampleIntensity, bake |
| `Scripts/Rendering/L2TextureAnimPlayer.cs` | AnimNext / TexPanner |
| `Scripts/Gameplay/Maps/` | FakeBackdrop follow, sun/moon/flares, zone markers, env JSON |
| `Shaders/` | URP shaders (`L2/Ue2*`, sky, distance fog, Unreal cubic attenuation) |

Empty Networking / UI assemblies from the original client were **not** copied. `L2.Gameplay.asmdef` no longer references them.

## How to use (once assets exist)

1. Import GLBs with glTFast; do not add a second X mirror.
2. Set the game camera **near clip to 0.10 m** (Interlude `NEAR_CLIPPING_PLANE`).
3. Quality: anisotropic textures **per texture**, not Forced On (sky clouds use aniso 1).
4. Menu **L2 → Maps** (see `MapSceneBuilder`) to build a tile such as `16_25`.
5. Menu **L2 → Rendering → P6.0 Apply UE2 Channels To Selection** to proof a mesh without a full map build.
6. Add `L2SkyBackdropFeature` to the URP renderer so FakeBackdrop draws before the depth clear.

## What this is not

- A complete Lineage II client
- A drop-in replacement for the official renderer
- Licensed game content

Read [docs/FINDINGS.md](../docs/FINDINGS.md) before changing blend, ZWrite, lights, or sky. The failure modes (yellow haze bowl, maze sun leak, canopy fog, 2000 realtime lights) are documented there on purpose.
