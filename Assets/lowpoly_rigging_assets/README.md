# Low-poly rigging asset pack

Six game-ready props: a crate with a lifting sling, an electric drum winch, a crane hook, single and double pulley blocks, and a hook block.

| Asset | Tris | Parts (child objects) | Pivot |
|---|---|---|---|
| SM_Crate | 640 | `SM_Crate_Sling` (removable) | crate bottom centre; sling origin = master ring |
| SM_Winch | 1804 | `_Drum`, `_Pinion` (spin on X), `_CableStub` | base bottom centre, front = +Y |
| SM_Hook | 350 | – | eye centre |
| SM_Pulley_Single | 668 | `_Sheave` (spins on Y) | hanging eye centre |
| SM_Pulley_Double | 1068 | `_Sheave_A`, `_Sheave_B` | hanging eye centre |
| SM_HookBlock | 806 | `_Sheave` (spins on Y), `_Hook` (swivels on Z) | sheave axle |

## Files
- `lowpoly_rigging_assets.blend`: the **Assets** scene has the six assets in a row. The **Showcase** scene has them assembled on a gantry (winch → head pulley → hook block → crate), with a camera and light already set up.
- `glb/`: one GLB per asset, with the texture embedded. Use these for Godot, Unity (glTFast), Unreal 5 and three.js.
- `fbx/`: one FBX per asset, with the texture embedded. They are exported with "Apply Scale: All" and baked space transform, so they import into Unity at scale 1 with no rotation.
- `textures/T_Palette.png`: a 4×4 colour palette, sRGB. `T_Palette_ORM.png` holds roughness in G and metallic in B (glTF layout). FBX only carries the colour texture.
- `build_assets.py`: regenerates everything. Run `blender -b -P build_assets.py -- <out_dir>`, or run it from Blender's Text Editor. It only adds new scenes and does not touch your current ones.

## Notes
- Units are metres and the crate is 1 m³. All assets use flat shading.
- Every asset shares the material `M_LowPoly_Palette`. Each face's UVs are collapsed onto the centre of one palette swatch. To recolour the whole pack, edit `T_Palette.png`. The texture uses Closest filtering.
- Rotating parts are separate objects whose origin sits on their axis, so you can spin them directly in-engine.
