# Test drive

The visitor picks a car of the premium collection, or the hero CarConcept (as the "Aurelle GT Concept"), in the showroom, appears beside it on the dealership plaza, opens the driver's door, gets in and drives through the district, with the head tracked on Meta Quest 3 or the mouse on the desktop. Everything is built at run time from the scene as it is: no scene, prefab or asset changes are needed, and nothing in the existing showroom behaviour changes until a test drive starts.

## Files

| File | Responsibility |
| --- | --- |
| `Assets/Scripts/TestDrive/TestDriveManager.cs` | Installs itself `AfterSceneLoad` when the scene has `Showroom Premium Collection`. Copies every display car at load (before the Quest budget merges or culls them), puts a stand beside each, and runs the states: showroom → beside the car → seated → showroom. Pauses the Car Explorer and Remy while the visitor is out. |
| `TestDriveCarBuilder.cs` | Turns a copy of a display car into a drivable car (once per car): nose along +Z, wheels on y = 0, wheel rig, wheel colliders, door hinge, steering pivot, driver's eye, body colliders, rigid body, headlights. |
| `TestDriveWheelRig.cs` | The traffic agents' wheel rig (tyre per quarter, steer and spin pivots at the hubs, shared meshes split per wheel). |
| `TestDriveMeshCut.cs` | Triangle selection, clipping, connected pieces (islands) and a CPU ray cast. The M4's door is taken as the model's own door pieces (outer panel, frame, inner card, found as islands); the E30's door is cut along straight lines; the Tesla uses its own `door_lf_dummy`. |
| `TestDriveCluster.cs` | A live display laid over the car's own instrument cluster (P R N D, gear, speed, revs), placed by casting rays from the eye past the steering wheel. |
| `TestDriveDriver.cs` | Seated people made from the city's pedestrians: the visitor's own body (head hidden, hands follow the steering wheel, legs to the pedals) and a driver in every traffic car (baked to static meshes). |
| `TestDriveTrees.cs` | Replaces the 47 sphere-and-cylinder street trees with generated trees from `Assets/Resources/TestDrive/Trees` (ez-tree, MIT); cull-only LOD and no leaf shadows on Quest. |
| `TestDriveCity.cs` | The bigger city: Ocean Drive and the beach, the avenue and the south street out to the outer streets at x = ±320, about seventy new blocks with ground-floor shops (clothing, gun shops, cafés, markets, bakeries, books, furniture, pharmacies, surf shops, offices), interior-mapped shop windows everywhere (`Resources/TestDriveShopWindow.shader`), the sea (`Resources/TestDriveWater.shader`), umbrellas, loungers and lifeguard towers, bins and dumpsters, lanterns on every street where it was dark, trees, parks, playgrounds, parking lots, bus stops and hydrants. |
| `TestDriveTrafficVariety.cs`, `TestDriveCurbStops.cs` | Twenty-four kinds of vehicle on the roads at their own pace and spacing, traffic in both directions round every block, and cars that pull in to the kerb while the driver goes into a shop and back. |
| `TestDrivePeople.cs`, `TestDriveShoppers.cs`, `TestDriveIdlePerson.cs`, `TestDriveGait.cs` | Walkers on the promenade, shoppers going in and out of shops, the odd pair chatting by a shop window, people on benches and loungers, office workers at their desks; a stride-based walking gait (foot placement, pelvis, arm swing) for every pedestrian. |
| `TestDriveBirds.cs` | Feral pigeons on the forecourt (head-bob walk, pecking, flock take-off and landing) and gulls over the sea, built from lofted meshes with painted plumage. |
| `TestDriveShopInteriors.cs` | Enterable shops: the nearest ground-floor shops open as you walk up (sliding glass door, tiled entrance level with the sidewalk) into furnished, lit interiors: pharmacy, market, clothing, surf, gun shop, café, bakery, books, furniture and a small office, each with staff. |
| `TestDriveNight.cs` | Night lighting of the traffic: lens glare on every car's four lamps (`Resources/TestDriveGlare.shader`), light pools on the road, brake, reversing, broken and hazard lamps from each car's lamp state. |
| `TestDriveLamps.cs`, `TestDriveLampCookie.cs` | The test car's own lamps: shaped low-beam headlights (generated cookie, real-time shadows on the desktop), tail lamps that brighten into brake lamps, reversing lamps, the dome light, and everything that must stay dark. |
| `TestDriveStreetLights.cs` | The street lanterns at night: only the nearest few are real lights (48 on a PC, 6 on the Quest), the rest show a cheap glow pool (`Resources/TestDrive/CitySurfaces/LanternGlow.shader`). |
| `TestDriveCityLook.cs`, `TestDriveCityBuildings.cs`, `TestDriveFacadeKit.cs`, `TestDriveGrassTufts.cs` | The city's look: CC0 PBR facades, roads, sidewalks, curbs, roofs and lawns (`Resources/TestDriveWorldLit.shader`, world-space box mapping), rooms behind the upper-floor windows (`Resources/TestDriveWindow.shader`), facade detail (sills, cornices, balconies), grass tufts, and the night sky (`Resources/TestDriveSkyBlend.shader`). The materials are written by `Assets/Editor/TestDrive/TestDriveCityMaterials.cs` and `TestDriveBuildingMaterials.cs`. |
| `TestDriveLaneGuard.cs` | Keeps traffic routes and cars out of buildings. |
| `TestDriveContracts.cs`, `TestDriveCrash.cs` | The crash bus and the shared hooks; the crash intake turns the test car's contacts into impacts (wall, pole, car, generic). |
| `TestDriveDeform.cs`, `TestDriveDeformJobs.cs` | Dents and crush (Burst jobs, only at the moment of impact) on cloned meshes, with per-region limits and the driver's eye kept clear; repaired with the car. |
| `TestDriveCarParts.cs`, `TestDriveCarGlass.cs`, `TestDriveCrashFx.cs`, `TestDriveCrashAudio.cs`, `TestDriveCrashHaptics.cs` | Bumpers and mirrors that hang loose and break off, cracked and shattered glass and broken lamps, sparks and steam, synthesised crash sounds, controller haptics. |
| `TestDriveTrafficCrash.cs` | Traffic and parked cars that are hit: real masses at the moment of contact, then dented, hazards on, towed away. |
| `TestDriveWheelGrab.cs`, `TestDriveHandPose.cs` | The visitor's hands: in VR the grips take hold of the steering wheel rim; the fingers wrap the rim on every driver. |
| `TestDriveDayNight.cs` | Time of day while driving: sun path, colour, moonlight, sky exposure, ambient, fog, street lanterns at dusk and automatic headlights. 24 real minutes per day, starting at 16:30. |
| `TestDriveVehicle.cs` | Physics and drivetrain: torque curve, automatic gearbox with shift time and kick-down, rev limiter, creep, engine braking or regeneration, ABS, traction control, Ackermann steering with speed-sensitive lock, anti-roll bars, drag and rolling resistance. Moves the wheels (suspension travel, steering, rolling), the steering wheel and the door. |
| `TestDriveCarProfile.cs` | Real figures per car (mass, power, torque, gear ratios, steering ratio, top speed). |
| `TestDriveAudio.cs` | Synthesised sound on the audio thread: engine harmonics from rpm and load (or motor whine), intake, road, wind, tyre squeal, horn, starter, doors, gear shifts. |
| `TestDriveDashboard.cs` | Head-up display 2.3 m ahead of the eye: speed, 60 km/h town limit, P R N D and gear, rev (or power) bar, status, controls card, hold-to-leave bar. |
| `TestDrivePlayer.cs` | Stands the visitor, seats them with the head at the driver's eye (XR Origin parented to the car, locomotion paused) and gets them out; desktop mouse look and V chase camera. |
| `TestDriveKiosk.cs`, `TestDriveHint.cs`, `TestDriveFader.cs`, `TestDriveUi.cs`, `TestDriveInput.cs` | Stands, floating prompts, fades, shared UI look and every control binding. |
| `TestDriveTraffic.cs` | Solid boxes for the traffic and parked cars, and the registry the traffic agents read to yield to the test car. |
| `Assets/Resources/TestDriveOverlay.shader` | Draws the HUD, prompts and fades on top of the cabin (single-pass instanced and multiview). |

Two small additions to existing scripts: `DesktopWalkthroughController.PlaceBody`, `ReattachCamera` and `Body`, and five lines in `ExteriorTrafficCarAgent.Update` that make traffic yield to the test car.

## Controls

| Action | Meta Quest 3 | Desktop |
| --- | --- | --- |
| Choose a car | Trigger on the stand's "Start test drive" | Look at the car or stand, press G |
| Open the door | Grip the door handle, or A near the door | E near the door |
| Get in | A (door open) | E |
| Accelerate / brake | Right trigger / left trigger | W / S (arrows) |
| Steer | Grip the steering wheel's rim with one or both grips and turn it; with no hand on the rim, the left or right thumbstick | A / D (arrows) |
| Reverse | Hold the left trigger when stopped (then the left trigger drives backwards, the right trigger brakes and, when stopped, returns to D); or A | Hold S when stopped; or R |
| Handbrake | Right thumbstick click | Space |
| Get out | B (below 3 km/h) | E |
| Horn / lights | Y / X | H / L |
| Recentre the seat | Left thumbstick click (a short click) | C |
| Repair the car, or recover it when it is stuck or on its roof | Hold the left thumbstick click (1.5 s) | Hold T (1 s) |
| Show the controls card | Hold the menu button | Hold F1 |
| Camera | Head tracking | Mouse; V toggles the chase camera |
| Back to the showroom | Hold the menu button 1.2 s (the controls card shows meanwhile) | Hold Backspace (1.2 s) |

A gamepad works too: left stick to steer, triggers to drive and brake, B (East) handbrake, Y (North) drive / reverse, A (South) door and get in, X (West) get out, left stick click horn, D-pad up lights, right stick click recentre, hold Select (View) to repair or recover, hold Start for the showroom.

In the headset, a hand takes hold of the rim when the grip is squeezed (more than half way) with the palm within 10 cm of it; the hand snaps onto the rim with a short buzz, and the held hands turn the wheel one to one. A hand lets go when the grip is relaxed or the controller moves 25 cm away. After a crash the car stays drivable, with the damage felt in the steering; every visitor starts with a pristine car.

The engine starts by itself after the door closes. Pressing the accelerator in P selects D. The glass of the test car is made clear so the city is visible from the seat. The engine sound is modelled from per-cylinder firing pulses through exhaust pipe resonances (four-cylinder rasp on the E30; inline six with turbo whistle, blow-off and overrun crackle on the M4).

## Tuning

- Car figures: `TestDriveCarProfile`. Grip: the friction curves in `TestDriveCarBuilder.BuildPhysics`. Steering feel: `TestDriveVehicle.Steer` and the response curve in `TestDriveManager.UpdateSeated`.
- Spawn point: `TestDriveManager.SpawnPosition` (the plaza, nose towards the avenue). The physics step is 1/90 s while a car is out and goes back afterwards.
- If the seat height feels wrong on the headset, click the left thumbstick to recentre; the driver's eye comes from the seat cushion and headlining of each model.
- Damage: the region limits (front crumple zone 0.55 m, rear 0.45 m, sides 0.16 m, pillars and roof 0.10 m, cabin 0.06 m) and the vertex budgets are in `TestDriveDeform`; the part thresholds in `TestDriveCarParts`. In the Editor and development builds the crash bench (`TestDriveCrashBench`) launches the seated car at a wall (F5), a pole (F6) or a parked car (F7) set up 25 m ahead of the spawn point, at 40 km/h (Shift 20, Ctrl 60; Alt aims the front-left corner).
- Batch checks in `Assets/Editor/TestDrive`: `TestDriveLookShots.Run` (20 fixed shots by day and night, with stats and before/after comparisons), `TestDriveRoadAudit.Run` (lanes, ground, z-fighting, holes, traffic in buildings) and `TestDriveCrashChecks.Run` (crush depth, eye bubble, allocations, repair, for every car).

The scripts compile against Unity 6000.3.12f1's assemblies and were tried in Play Mode in the Editor on macOS during development; the test drive has not yet been run on a headset.
