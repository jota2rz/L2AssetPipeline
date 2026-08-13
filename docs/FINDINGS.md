# Research findings

Notes from converting Interlude packages and mapping the **shipped client renderer** (`Engine.dll`, `D3DDrv.dll`) onto Unity URP. This is the research document for the repo; converter and `L2RenderNotes` code are the implementation.

Image base used for Interlude `Engine.dll` cites: `10300000`. D3DDrv cites use the module’s own addresses (e.g. `SetShaderMaterial` @ `1000ae10`).

---

## 1. Coordinates

| Space | Units | Axes |
|---|---|---|
| Packages / UNR / protocol | Unreal units (cm) | Left-handed Z-up `(X,Y,Z)` |
| GLB file | Meters | Y-up `(X, Z, Y)` |
| Unity after glTFast | Meters | Y-up `(−X, Z, Y)` |

```
UnityPos = (-Ue.X, Ue.Z, Ue.Y) * 0.01
GltfPos  = ( Ue.X, Ue.Z, Ue.Y) * 0.01   // file bytes; glTFast then applies (-X,Y,Z)
```

Do **not** bake an extra −X into the GLB (double mirror). Do **not** reverse triangle winding on static/skel export — UE winding + glTFast `(a,c,b)` index remap keeps outward faces.

Level BSP fans are the exception: after glTFast −X, UE fan `(i0,ia,ib)` disagrees with authored normals. Convert emits `(i0,ib,ia)` so Unity winding matches `DirectionToGltf` normals. `doubleSided` only from `PF_TwoSided` / Shader.TwoSided.

Zero normals: Interlude `SampleIntensity` (`1030ee03`) returns **0** diffuse when `n=0`. URP Lit blooms white instead — convert rebuilds those normals from faces (Unity adaptation, not a client “fullbright”).

Rotations: UE `FRotator` (Pitch/Yaw/Roll, 65536 = 360°) → `UeCoords.RotatorToUnityQuaternion`: build UE `FRotationMatrix`, transform UE +Y / +Z, map with `DirectionToUnity` `(−X,Z,Y)`, then `LookRotation(forward←UE+Y, up←UE+Z)`. Do not use Euler shortcuts from other community clients (they pair with different position bases).

### Terrain (`HeightmapToWorld`)

UE heightmap world (cm):

```
World.X = Loc.X + (x - Hx/2) * SX
World.Y = Loc.Y + (y - Hy/2) * SY
World.Z = Loc.Z + (h - 32767) * (SZ / 256)
```

Unity `Terrain.size.xz` = `Hx * SX/SY` (not `(Hx-1)*scale`); `size.y` = `65535 * (SZ/256)`. Place at UE **(maxX − SX)** / min-Y after X-flip. Height and alphamap flip **X/U** on import. Holes: one Unity cell per invisible UE quad (`hx = Hx−2−ueX`). `height.r16` stays UE top-down on disk; the builder mirrors columns.

Convert **once** at asset export (or at a future network boundary). Do not mix cm meshes with meter placement, or bake glTF −X *and* set `localScale.x = -1`.

---

## 2. D3DDrv → URP (`SetShaderMaterial`)

Interlude `FD3DRenderInterface::SetShaderMaterial` @ `D3DDrv.dll` `FUN_1000ae10` (same error strings / structure as UT2 `D3DMaterialState.cpp`, plus L2 extras).

### OutputBlending / Texture flags

| Source | Framebuffer (D3D) | URP mapping in this research |
|---|---|---|
| `OB_Normal` + Opacity | SRCALPHA / INVSRCALPHA + AlphaTest on (ref often 0); ZWrite from Shader | Transparent + clip. If AlphaTest **and** ZWrite (tree leaves) → **Masked** (Transparent + distance fog ghosted distant canopies) |
| `OB_Masked` / Texture `bMasked` | Opaque + AlphaTest @ **127** | Masked, cutoff `(127+1)/255` |
| Texture `bAlphaTexture` | SRCALPHA + AlphaTest @ **0** + ZWrite | Transparent + clip |
| `OB_Translucent` | **ONE / ONE** | Additive One/One |
| `OB_Brighten` | ONE / INVSRCCOLOR | Additive One/InvSrcColor |
| `OB_Modulate` | DESTCOLOR / SRCCOLOR | Multiply |
| `OB_Darken` / `FB_Darken` | ZERO / INVSRCCOLOR | Darken |
| `OB_Invisible` / `FB_Invisible` | ZERO / ONE | Invisible (skip / dedicated shader) |
| FinalBlend `FB_AlphaBlend` | SRCALPHA / INVSRCALPHA | Transparent |
| FinalBlend `FB_Brighten` | SRCALPHA / ONE | Additive SrcAlpha/One |
| FinalBlend `FB_Add` (L2 extra) | ONE / ONE | Additive One/One |
| FinalBlend `FB_Translucent` | ONE / INVSRCCOLOR | Additive One/InvSrcColor |

`SetSimpleMaterial`: Texture `bMasked` → AlphaRef **127**; `bAlphaTexture` → AlphaRef **0**. Do not use UModel-viewer cutoffs (e.g. 204/26) unless the client path says so — Interlude does not.

### Shader channels → URP Lit

| UE2 `Engine.Shader` | URP |
|---|---|
| Diffuse | `_BaseMap` |
| Opacity | bake α onto `_BaseMap` when Opacity ≠ Diffuse; Transparent when Opacity set |
| Specular (2D Texture) | specular workflow `_SpecGlossMap` |
| Specular (TexEnvMap) | child overlay `L2/Ue2EnvSpecularAdd` (URP cannot extra-pass on one material) |
| SpecularityMask | specular α / env SRCALPHA |
| SelfIllumination (+ mask) | `_EmissionMap` |
| Detail | `_DetailAlbedoMap` |
| TwoSided / `PF_TwoSided` | `_Cull` Off |
| AlphaTest / AlphaRef | `_AlphaClip` + `_Cutoff` = `(ref+1)/255` |
| ZWrite | `_ZWrite`. **Opaque / Masked Pass0 force ZWrite on** (UT2 `D3DMaterialState` Pass0; Interlude `FUN_1000ae10` case 0/1). Shader.uc default `false` is **not** Pass0. `OB_Normal`+Opacity honors authored ZWrite (leaves true, water false). Specular `NEWPASS()` forces ZWrite 0. |

Place-time resolves the glTF material name as `Package[.Group].Name` only — no basename search across `Art/Textures`.

### Combiner

`UCombiner::RequiresSorting` @ `1034cc30` is `xor eax,eax; ret` → **always 0**. Combiners are **not** framebuffer blend modes. Bake Diffuse Combiner at place-time (`Ue2CombinerDiffuseBake`) in **sRGB texel space** (Linear crush blacked water). Combiner JSON entries emit Opaque.

### RequiresSorting (draw order)

| Type | Address | Result |
|---|---|---|
| `UShader::RequiresSorting` | `105de510` | `(OB_Normal && Opacity) \|\| Modulate \|\| Brighten \|\| Darken \|\| Translucent` |
| `UFinalBlend::RequiresSorting` | `105dff70` | FB ∈ {Modulate, AlphaBlend, AlphaModulate, Translucent, Darken, Brighten} |
| `UCombiner` / `UMaterial` | `1034cc30` / `10333470` | always 0 |

Unity transparent queue ≈ RequiresSorting.

### ZWrite on trees vs water

Blindly disabling DepthOnly on all Transparent made canopies see-through. Leaves author `ZWrite=true` with Opacity; water authors `false`. Honor the bit.

---

## 3. Lighting (`FDynamicLight`)

Static `ALight` actors are **not** hundreds of URP realtime lights. `bDynamicLight` defaults **false**. D3D `SetLight` has **8** dynamic slots. Exporting every light as a Unity Light on Talking Island (~2000) hitching is an invented mapping.

| Topic | Cite | Rule |
|---|---|---|
| Color | `FGetHSV` `1030c482`; `FDynamicLight::Update` `10306bef` | HSV then `Color *= LightBrightness / 255`. V uses `* 1.4 / 255` and `* 0.7 / (sqrt + 0.01)` (UT2 `UnTex.cpp` constants in the Interlude pool). |
| Radius | `WorldLightRadius` | `25 * (LightRadius + 1)` Unreal units, then ×0.01 for meters. |
| Attenuation | `SampleIntensity` `1030ee03`; `FUN_10670550` | **Not inverse-square.** Point: `2 * NdotL * (2A³ − 3A² + 1)` for `A = d/R` while facing and `d ≤ R`. |
| Sunlight | LightEffect `0x13` | facing: `(N·Dir) * −2.0`. Maze ZoneInfos author `bSunAffect=false`. |

URP punctual 1/r² cannot match the cubic. This research **bakes** static lights to vertex color (UV2) with a visibility line-check that includes **other faces of the same Level BSP** (otherwise maze lamps bleed through walls). `UV2.w` = per-vertex zone `bSunAffect` (Level BSP is one mesh — a renderer-center flag left dungeons on the outdoor sun).

Shaders: `albedo * saturate(2 * baked + sun * UV2.w)`.

---

## 4. Sky / FakeBackdrop / fog

Interlude `DevMode.ini`: `UseStencil=False`.

UT2 `UnRenderVisibility.cpp`: FakeBackdrop portal → `FSkySceneNode` child (`RenderNode = 0`); when not editor and not stencil, **render child scenes first**, then **depth-only clear**, then terrain / opaque BSP / SMA.

Unity: `L2SkyBackdropFeature` draws layer `L2Sky`, then clears depth.

`FSkySceneNode` world: `-SkyZone.Location * InvRot(SkyZone.Rotation) * ViewOrigin`. Follow is `cam.position - skyZoneAnchor`. **FakeBackdrop local pose must stay identity** — mesh verts are already in SkyZone space; a non-zero child local double-applies the anchor and parks the shell kilometres away.

Near clip: `NEAR_CLIPPING_PLANE = 10` UU = **0.10 m**. Unity’s 0.30 m default clips the Cloud sheet (~0.13 m above the eye).

TI sky shell is an **~8 m box** around the eye, not a kilometre dome. Do not invent a sky sphere.

Haze/Cloud: authored `ZWrite=true` on SkybackgroundColor; Interlude keeps **ZTest LEqual** for Haze/Cloud (not Always — Always drew Haze floor disks over Skybg). Small `Offset -1` so coplanar walls still win.

glTFast already flips V. Authored D3D sampling matches Unity after that flip — do not FlipV again (double-flip turned Haze into an opaque yellow bowl).

Cloud mips: client `UseTrilinear=True`, `LevelOfAnisotropy=1`, `DefaultTexMipBias=-0.5`. Forced aniso 8–16 kept a fake “roof” edge. `alphaIsTransparency` on import premultiplies and **kills sparse WhiteCloud coverage** at high LODs.

Sun: `ANSun::Tick` @ `105d7580` moves the sun sprite; moon `GetMoonModifierInfo` @ `105144e0` is lighting-only (no Location tick). Lens flare (`FUN_10657c00`) projects even when the sun is behind the camera — do not cull on `sp.z <= 0`.

Distance fog: blit must use the **active depth-stencil** so AlphaTest foliage is not far-fogged. Fog *through* masked leaf holes is expected (clip ~52% of `gludio_tree6_leaf` at low AlphaRef).

Opaque SMA vs Level BSP: queue-only is not enough when two converts leave near-equal Z. Swap opaque SMA to `L2/Ue2VertexColorLit`, `_ZBias=-1`, then Geometry+1.

---

## 5. Package / mesh / skeleton / map (Ghidra)

**Static mesh** (`UStaticMesh_Serialize` @ `106f7a40`): after tagged props, Sections → Vertex/Color/Alpha/UV streams → IndexBuffer → Collision (`f108`). Then drop remaining (kDOP / RawTriangles) like UModel. `GetSkin` @ `103786d0`: actor skin else `Materials[SectionIndex].Material`. Corpus: 9187 meshes, **0** strip sections (`IsStrip` always 0 — triangle lists are enough).

`FStaticMeshSection` disk (Ver ≥ 0x70, 14 bytes) @ `103ec2e0`: `IsStrip` INT, then WORDs `FirstIndex`, `MinVertexIndex`, `MaxVertexIndex`, `NumTriangles`, `NumPrimitives` (stored as `NumFaces`). In-memory element size is `0x14` (unused `LegacyMaterial` at 0 is not written). Extra UV streams and non-white `ColorStream` are exported (`TEXCOORD_1+`, `COLOR_0`).

**Skeletal** (`USkeletalMesh_Serialize` @ `106e6180`): Points2 → RefSkeleton → Animation → weights → Attach (`FCoords` = 48 bytes) → LOD0. LineageBoneMap / LineageWedges when `LicenseeVer >= 0x1C`. Moves framing when Ver > `0x7a` && Lic > `0x18`. Empty `land_flag_*` exports have no wedge data in the package.

**Map BSP:** `FBspSurf <<` @ `105ea020` + L2 trailer if Lic > `0x14`; `FPoly` trailer if Lic > `0x15`. Draw skip: `PF_Invisible` (`FUN_1068ad00` tests `PolyFlags+4 & 1`). Do **not** skip bare `PF_NotSolid` (that dropped water/non-sky geometry). World `bsp.glb` skip = Invisible | Portal | FakeBackdrop. Sky is a separate extract.

**Textures / AnimNext:** circular `Texture` linked list (`AnimNext`, `MinFrameRate` / `MaxFrameRate`, `PrimeCount` in UE2 `Texture.uc`). Materials reference one frame; the engine walks the ring. Some nodes have **empty mips** (graph / rate only) — fixture `AdenNew_T2` `Beflame_*` is a 21-node ring with 18 paintable DXT1 frames and 3 empty linkers (`_01` holds `MaxFrameRate = 30`). Other empty mips in that package (`azit_*`, `interior_*` with `AnimNext = None`) are **name stubs**; pixels live in another UTX. Do not conflate the two. Playback is `L2TextureAnimPlayer`, not the PNG batch. Lineage2 UTX extras: licensee ≥16 reserved `int` after property `None`; licensee 30–36 a ~1KB `UMaterial` blob — skip before reading `Mips` (`Ue2TextureReader.SkipLineage2MaterialExtras`).

**Env:** `Env.int` / `timeenvN.int` are Lineage2Ver111 XOR `0xAC`, 8-bit INI. `UL2NEnvManager::Load` @ `1051b800`. Hourly lerp of SkyBox / Haze / Cloud colors.

### Map scene JSON (what convert actually uses)

Visual world geometry is the Level compiled `UModel` BSP (`Geometry/bsp.glb`), not per-brush CSG. Brush actors in JSON are metadata (`csgOper`, location). Place hierarchy: `StaticMeshes/` · empty `Brushes/` · `BSP/` · `Terrain/`.

**StaticMeshActor (using):** mesh ref, location, rotator, `drawScale` / `drawScale3D`, `skins[]`, `bHidden`, non-default `TexModifyInfo`. Omit `bDeleteMe` / `bPendingDelete`. Not exported: instance `ColorStream`, LOD hints, sway, footsteps.

**Level BSP face flags (using):** `PF_Invisible` skip; `PF_FakeBackdrop` → `sky.glb` not world BSP; `PF_Portal` skip; `PF_Unlit` keep unless Portal / ZonePortal; `PF_Translucent` keep + blend; `PF_TwoSided` → glTF `doubleSided`; `PF_Masked` / `PF_AlphaTexture` → MASK/BLEND. `PF_NotSolid` keep when translucent **or** `WaterShader*` material.

**Allowed name filters (BSP draw only — cited, not invented cutoffs):** `L2_Skies.*` (sky shell, even when `PF_FakeBackdrop` is unset on those surfs); `WaterShader*` / `WaterSurfaceShaderSet`; `ZonePortal` + Unlit. Interlude does **not** mark `L2_Skies` shells with FakeBackdrop. Bare `T_texture.g_01` Unlit sheets are zone portals — skip from world BSP; do not draw them as sky solids.

**Also placed:** `TerrainInfo` height/layers/holes; lights (color/radius/`bSunAffect` — see lighting section); `SkyZoneInfo` follow target; zone fog / KillZ fields in JSON. Volumes (blocking, water, music) are location-only and unused at place-time.

---

## 6. What not to invent

- Substitute textures, fake occluders, or “horizon fill” spheres
- UModel-only alpha cutoffs
- Combiner operation → framebuffer blend
- `dynamicLight=true` for every `LightType ≠ 0`
- URP 1/r² as Unreal attenuation
- Baking −X into GLB *and* relying on glTFast’s −X
- Treating missing Opacity/Specular as a reason to author new maps — missing channel means URP default for that slot
- Approximate CSG instead of the Level Model BSP
- AABB “underfloor” skips or inventing occluders for KillZ plates
