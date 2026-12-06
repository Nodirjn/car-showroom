# Test drive: third-party assets

## Traffic vehicles (`Assets/Resources/TestDrive/Traffic/*.glb`)

- "Generic passenger car pack" by comrade1280, https://sketchfab.com/3d-models/20f9af9b8a404d5cb022ac6fe87f21f5, licensed under CC BY 4.0 (https://creativecommons.org/licenses/by/4.0/).
- "Generic civil service vehicles pack" by comrade1280, https://sketchfab.com/3d-models/8ff2a13f30914932a70c7950cfa58465, licensed under CC BY 4.0.

Taken from the squared-up, atlas-packed build in the open-source project skywright (https://github.com/anielsud/skywright, `assets/traffic/`). Changed for this project: split into one file per vehicle (most detailed level only), each with its own cropped texture, a body colour baked in, wheels and lamp markers named for the wheel rig and the night lights, turned nose-first.

## Trees (`Assets/Resources/TestDrive/Trees/*.glb`)

Generated with ez-tree by Daniel Greenheck (https://github.com/dgreenheck/ez-tree), MIT licence, Copyright 2024 Daniel Greenheck. The tree models are unchanged; `aspen_g.glb` is no longer used at run time (the file stays). The leaf and bark materials, the softened canopy normals, the extra leaf cards (desktop only) and the procedural shrubs are made at run time by this project's code (`TestDriveTrees.cs`).

## City textures and night sky (`Assets/ThirdParty/PolyHaven/`, `Assets/ThirdParty/ambientCG/`)

All CC0 1.0 Universal (public domain dedication), so no attribution is required; the authors are credited here as a courtesy. Each folder has a `SOURCE.txt` with the source page, the download date and the changes (the ARM maps are packed into URP Lit masks; nothing else is modified). The full list, with what each texture is used for, is in [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md#city-test-drive-textures-and-sky-poly-haven-ambientcg).

| Asset | Author (Poly Haven, ambientCG) | Source |
| --- | --- | --- |
| Beige Wall 001 (`beige_wall_001`) | Dimitrios Savva, Rico Cilliers | https://polyhaven.com/a/beige_wall_001 |
| Sandstone Blocks 08 (`sandstone_blocks_08`) | Rob Tuytel | https://polyhaven.com/a/sandstone_blocks_08 |
| Red Bricks 04 (`red_bricks_04`) | Rob Tuytel | https://polyhaven.com/a/red_bricks_04 |
| Brick Wall 001 (`brick_wall_001`) | Rob Tuytel, Dimitrios Savva | https://polyhaven.com/a/brick_wall_001 |
| Concrete Panels (`concrete_panels`) | Amal Kumar | https://polyhaven.com/a/concrete_panels |
| Rectangular Facade Tiles (`rectangular_facade_tiles`) | Charlotte Baglioni | https://polyhaven.com/a/rectangular_facade_tiles |
| Concrete Floor Worn 001 (`concrete_floor_worn_001`) | Dimitrios Savva, Rico Cilliers | https://polyhaven.com/a/concrete_floor_worn_001 |
| Concrete Pavement (`concrete_pavement`) | Charlotte Baglioni | https://polyhaven.com/a/concrete_pavement |
| Asphalt 02 (`asphalt_02`, normal and mask maps) | Rob Tuytel | https://polyhaven.com/a/asphalt_02 |
| Tarred Gravel (`tarred_gravel`) | Dimitrios Savva | https://polyhaven.com/a/tarred_gravel |
| Bark Platanus (`bark_platanus`) | Dimitrios Savva | https://polyhaven.com/a/bark_platanus |
| Kloppenheim 02 (Pure Sky) (`kloppenheim_02_puresky`, night sky) | Greg Zaal, Jarod Guest | https://polyhaven.com/a/kloppenheim_02_puresky |
| Grass004 (`Grass004`) | ambientCG (Lennart Demes) | https://ambientcg.com/view?id=Grass004 |

The city also reuses the showroom's Poly Haven `granite_tile` (plinths, parapets, planters) and `synthetic_wood` (bench slats).

## Detachable car parts

The bumpers and door mirrors that hang loose and break off in a crash (`Assets/Scripts/TestDrive/TestDriveCarParts.cs`) adapt the detach logic of Randomation Vehicle Physics by Justin Couch (https://github.com/JustInvoke/Randomation-Vehicle-Physics, `DetachablePart.cs` and its `PartJoint` class), MIT License, Copyright (c) 2021 Justin Couch. No code is copied. Full licence text: `Assets/ThirdParty/Licenses/RVP_MIT.txt`.

The dents (`TestDriveDeform.cs`, `TestDriveDeformJobs.cs`) are written for this project; their Burst and mesh-data patterns follow keenanwoodall/Deform (MIT), Unity-Technologies/MeshApiExamples (MIT) and Randomation Vehicle Physics' `VehicleDamage` (MIT), with no code copied.

## City surface shader

`Assets/Resources/TestDriveWorldLit.shader` (`Aurelle/World Box Lit`) and `TestDriveWorldBox.hlsl` are a modified copy of the Lit shader of Universal RP 17.3, "com.unity.render-pipelines.universal copyright (c) 2020 Unity Technologies ApS", under the Unity Companion License for Unity-dependent projects (not the MIT License). Details in [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md#shader-code-derived-from-universal-rp).

## People

The seated drivers, shoppers, office workers, promenade walkers and bench sitters are copies of the scene's own pedestrians (Remy, Mixamo).

## Drivable concept car

The showroom's hero car, "CarConcept" by Eric Chadwick, Darmstadt Graphics Group GmbH (CC BY 4.0, Khronos glTF Sample Assets), is also offered for a test drive as the "Aurelle GT Concept". Its full notice is in [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md#carconcept).

## Shop interiors

The ten shop atlases in `Assets/Resources/TestDrive/Shops/` were drawn procedurally for this project.

## Birds

The pigeons and gulls are built procedurally in `TestDriveBirds.cs` (meshes and plumage textures generated in code); no third-party data.

## Made for this project (no third-party data)

- Sky, windows, grass and lights: `TestDriveSkyBlend.shader` (the blend of the day and night panoramas), `TestDriveWindow.shader` (rooms behind the upper-floor windows), `TestDriveGrass.shader` and `TestDriveGrassTufts.cs` (grass tufts), `TestDriveGlare.shader` (lamp glare), `LanternGlow.shader` and `TestDriveStreetLights.cs` (lantern pools and cookies), the generated `MacroNoise.png` and `PaintWear.png`.
- Buildings: the facade detail kit (`TestDriveFacadeKit.cs`) and the window and roof setup (`TestDriveCityBuildings.cs`).
- Car lamps: the headlamp beam and rear glow textures (`TestDriveLampCookie.cs`) and the lamp logic (`TestDriveLamps.cs`).
- Crashes: the procedural windscreen cracks (`TestDriveCrackTexture.cs`), glass and lamp breakage (`TestDriveCarGlass.cs`), sparks, steam and smoke (`TestDriveCrashFx.cs`), synthesised crash sounds (`TestDriveCrashAudio.cs`, nothing sampled), haptics (`TestDriveCrashHaptics.cs`) and the traffic crash response (`TestDriveTrafficCrash.cs`).
- Hands: the hand poses on the steering wheel (`TestDriveHandPose.cs`) and the VR wheel grab (`TestDriveWheelGrab.cs`); the hands themselves belong to the Remy character above (Mixamo; see its open licensing issue in [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md#remy-mixamo-open-issue)).
