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

<!-- city-2026-12-begin -->
## City, December 2026 update: depth, ground floors, facade kit, day skies, surfaces and street dressing

All CC0 1.0 Universal, credited as a courtesy; each folder has a `SOURCE.txt`. The full list, with the changes, is in [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md).

| Asset | Author (Poly Haven, ambientCG) | Source | Used for |
| --- | --- | --- | --- |
| Facade018A (`Facade018A`) | ambientCG (Lennart Demes) | https://ambientcg.com/view?id=Facade018A | Backdrop blocks behind the street rows (brick tower facade) |
| Facade018C (`Facade018C`) | ambientCG (Lennart Demes) | https://ambientcg.com/view?id=Facade018C | Lit windows of the backdrop blocks at night |
| Facade019A (`Facade019A`) | ambientCG (Lennart Demes) | https://ambientcg.com/view?id=Facade019A | Backdrop blocks (concrete tower facade) |
| Facade020A (`Facade020A`) | ambientCG (Lennart Demes) | https://ambientcg.com/view?id=Facade020A | Backdrop blocks and the landmark towers |
| Facade020C (`Facade020C`) | ambientCG (Lennart Demes) | https://ambientcg.com/view?id=Facade020C | Lit windows of the backdrop blocks at night |
| Facade012 (`Facade012`) | ambientCG (Lennart Demes) | https://ambientcg.com/view?id=Facade012 | Distant skyline towers (and their lit windows) |
| Facade006 (`Facade006`) | ambientCG (Lennart Demes) | https://ambientcg.com/view?id=Facade006 | Distant skyline towers (office ribbon windows) |
| Rollershutter Door (`rollershutter_door`) | MP | https://polyhaven.com/a/rollershutter_door | Service doors on the ground floors |
| Rollershutter Window 01 (`rollershutter_window_01`) | MP | https://polyhaven.com/a/rollershutter_window_01 | Window shutters beside the service doors |
| Modular Urban Apartments Facade (`modular_urban_apartments_facade`) | James Ray Cock | https://polyhaven.com/a/modular_urban_apartments_facade | Facade kit of the apartment blocks |
| Modular Factory Facade (`modular_factory_facade`) | James Ray Cock | https://polyhaven.com/a/modular_factory_facade | Facade kit of the brick blocks (doors and garage textures not included) |
| Modular Metal Gutter (`modular_metal_gutter`) | Maxim Domnin | https://polyhaven.com/a/modular_metal_gutter | Gutters and downpipes on the kit facades |
| Modular Fire Escape (`modular_fire_escape`) | Juniix | https://polyhaven.com/a/modular_fire_escape | Fire escapes on the kit facades |
| Qwantani Mid Morning (Pure Sky) (`qwantani_mid_morning_puresky`) | Greg Zaal, Jarod Guest | https://polyhaven.com/a/qwantani_mid_morning_puresky | Day sky key (mid morning) |
| Qwantani Noon (Pure Sky) (`qwantani_noon_puresky`) | Greg Zaal, Jarod Guest | https://polyhaven.com/a/qwantani_noon_puresky | Day sky key (noon) |
| Qwantani Afternoon (Pure Sky) (`qwantani_afternoon_puresky`) | Greg Zaal, Jarod Guest | https://polyhaven.com/a/qwantani_afternoon_puresky | Day sky key (afternoon) |
| Qwantani Late Afternoon (Pure Sky) (`qwantani_late_afternoon_puresky`) | Greg Zaal, Jarod Guest | https://polyhaven.com/a/qwantani_late_afternoon_puresky | Day sky key (late afternoon) |
| Qwantani Sunset (Pure Sky) (`qwantani_sunset_puresky`) | Greg Zaal, Jarod Guest | https://polyhaven.com/a/qwantani_sunset_puresky | Day sky key (sunset) |
| Qwantani Dusk 2 (Pure Sky) (`qwantani_dusk_2_puresky`) | Greg Zaal, Jarod Guest | https://polyhaven.com/a/qwantani_dusk_2_puresky | Day sky key (dusk) |
| Painted Plaster Wall (`painted_plaster_wall`) | Amal Kumar | https://polyhaven.com/a/painted_plaster_wall | Plaster facades |
| Yellow Plaster (`yellow_plaster`) | Rob Tuytel | https://polyhaven.com/a/yellow_plaster | Plaster facades |
| Red Plaster Weathered (`red_plaster_weathered`) | Amal Kumar | https://polyhaven.com/a/red_plaster_weathered | Plaster facades |
| Brick Wall 003 (`brick_wall_003`) | Rob Tuytel, Dimitrios Savva | https://polyhaven.com/a/brick_wall_003 | Brick facades |
| Concrete Wall 003 (`concrete_wall_003`) | Dimitrios Savva, Rico Cilliers | https://polyhaven.com/a/concrete_wall_003 | Concrete facades |
| ManholeCover009 (`ManholeCover009`) | ambientCG (Lennart Demes) | https://ambientcg.com/view?id=ManholeCover009 | Manhole covers (road detail atlas) |
| AsphaltDamageSet001 (`AsphaltDamageSet001`) | ambientCG (Lennart Demes) | https://ambientcg.com/view?id=AsphaltDamageSet001 | Cracks and patches (road detail atlas) |
| AsphaltDamageSet002 (`AsphaltDamageSet002`) | ambientCG (Lennart Demes) | https://ambientcg.com/view?id=AsphaltDamageSet002 | Cracks and patches (road detail atlas) |
| Leaking016A (`Leaking016A`) | ambientCG (Lennart Demes) | https://ambientcg.com/view?id=Leaking016A | Rain streaks on the facades (LeakMask.png) |
| Utility Box 01 (`utility_box_01`) | James Ray Cock | https://polyhaven.com/a/utility_box_01 | Street utility boxes |
| Utility Box 02 (`utility_box_02`) | James Ray Cock | https://polyhaven.com/a/utility_box_02 | Street utility boxes |
| Standing Chalkboard 01 (`standing_chalkboard_01`) | ParzivalCG | https://polyhaven.com/a/standing_chalkboard_01 | Cafe chalkboards |
| Outdoor Table Chair Set 01 (`outdoor_table_chair_set_01`) | James Ray Cock | https://polyhaven.com/a/outdoor_table_chair_set_01 | Cafe seating |
| Planter Box 01 (`planter_box_01`) | James Ray Cock | https://polyhaven.com/a/planter_box_01 | Planters on the sidewalks |
| Trashbag (`trashbag`) | Benny Weimer | https://polyhaven.com/a/trashbag | Trash bags beside the bins |
| PaintedMetal009 (`PaintedMetal009`) | ambientCG (Lennart Demes) | https://ambientcg.com/view?id=PaintedMetal009 | Painted metal of the street props |
| PaintedMetal006 (`PaintedMetal006`) | ambientCG (Lennart Demes) | https://ambientcg.com/view?id=PaintedMetal006 | Painted metal of the street props |

The street sign atlas (`Assets/Resources/TestDrive/Props/SignAtlas.png`) is rendered with Liberation Sans (SIL Open Font License 1.1). The awnings reuse ambientCG Fabric030; the stripe textures, the back rows, the skyline ring and the horizon hills are generated by this project (`TestDriveSkyline.cs`, `TestDriveSkylineMaterials.cs`).
<!-- city-2026-12-end -->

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
