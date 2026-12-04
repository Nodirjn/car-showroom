<div align="center">

<img src="Docs/images/banner.jpg" alt="Aurelle: VR car showroom and city test drive" width="100%" />

# Aurelle: VR Car Showroom & City Test Drive

**Walk into a premium car dealership in virtual reality, take a concept car apart down to its last bolt, then drive any car on the floor through a living city.**

![Unity](https://img.shields.io/badge/Unity-6000.3.12f1-000000?logo=unity)
![URP](https://img.shields.io/badge/URP-17.3-0a7cff)
![OpenXR](https://img.shields.io/badge/OpenXR-1.17-7b2ff7)
![XR Interaction Toolkit](https://img.shields.io/badge/XRI-3.5-6b4fbb)
![C#](https://img.shields.io/badge/C%23-53k%20lines-239120?logo=csharp&logoColor=white)
![Platform](https://img.shields.io/badge/Meta%20Quest%203%2C%20macOS%2C%20Windows-1c1e21?logo=meta)
![License](https://img.shields.io/badge/License-MIT-green)

AR/VR course project, Central Asian University, Tashkent

</div>

---

## Overview

**Aurelle** is a fictional car brand, and this project is its virtual flagship store. A visitor wearing a **Meta Quest 3**, or walking in first person on a desktop, arrives at a glazed showroom and can:

1. **Explore** the hero concept car as an interactive engineering model from a glass panel that floats beside it: switch to X-ray, explode it into a showcase of every level, cut it with a section plane, watch it assemble stage by stage, and take any of its **1,302 parts** out one level at a time, with technical callouts, estimated masses and descriptions in English and Uzbek.
2. **Test-drive** any car in the collection: walk to it, open the door, sit in a head-tracked cabin and drive through a city with a day/night cycle, traffic, pedestrians, enterable shops, a beach and birds.

Everything runs from a single scene. The desktop walkthrough is the default, and the XR rig takes over automatically when a headset is active.

<p align="center">
  <img src="Docs/images/concept-1.jpg" width="32%" alt="Hero concept car, carmine" />
  <img src="Docs/images/concept-2.jpg" width="32%" alt="Hero concept car, silver" />
  <img src="Docs/images/concept-3.jpg" width="32%" alt="Hero concept car, blue" />
</p>
<p align="center"><sub>Studio renders made in the project (<code>InteriorPosterRenderer</code>). Hero car: "CarConcept" by Eric Chadwick, Darmstadt Graphics Group GmbH (Khronos glTF Sample Assets), <a href="https://creativecommons.org/licenses/by/4.0/">CC BY 4.0</a>, rendered and modified.</sub></p>

## Highlights

| | Feature | What it does |
| --- | --- | --- |
| 🏛️ | **Showroom** | Glazed dealership with baked lighting, a studio softbox and planar reflection over the hero car, automatic glass doors and a premium collection (BMW M3 E30, BMW M4 Competition, Tesla Model 3) |
| 🔧 | **Car Explorer** | A structure tree of **13 systems, 54 assemblies and 1,302 parts**. Normal, X-ray and an exploded showcase of every level. Assemblies fly out toward the visitor along collision-free paths and open level by level. One semi-transparent glass panel beside the car, the same on desktop and in VR, and an Engineer tab with technical callouts, an assembly sequence, a section view and estimated masses |
| 🚗 | **Test drive** | Every display car is drivable, chosen at a glass Test Drive window floating beside it: door, seat, steering wheel and gauges come from the model's own geometry. Automatic gearbox (P/R/N/D), ABS, traction control and synthesised engine sound per car |
| 🌆 | **Living city** | 24-minute day/night cycle, street lighting, 24 vehicle types in two-way traffic, pedestrians, cyclists, enterable shops, parks, a beach and sea, pigeons and gulls |
| 🥽 | **Quest-ready** | One-click Android build, a separate Low quality tier with a draw-call budget for Quest, reduced crowds and lights on the headset |

## The Car Explorer in short

| View | What happens |
| --- | --- |
| **Normal** | The assembled car. Click a part and its whole assembly lifts out of the car and comes toward you; click again to open the next level, down to a single part. Turn it, isolate it, or in VR pull a part out by hand and leave it in the air |
| **X-ray** | The body fades into light-blue glass with bright edges; the V6, suspension, seats and internals stay solid in their own materials |
| **Exploded** | The whole car comes apart at once, every level, into a frozen showcase that keeps its silhouette: the base on the podium, the cabin lifted, the body hovering and the top shell floating above. The Expand slider sets how far |

The explorer's **glass panel** floats in the room beside the car on your side, never between you and the car and never following your head; it moves round the car only when you do, and folds to a pill when you stand close. Its **Engineer** tab labels the parts in the room with leader lines, their material and estimated mass, builds the car from the exploded showcase in engineering order (frame, suspension, wheels, powertrain, interior, body, glass, trim), cuts it with a section plane with a measuring grid and ruler, and shows the estimated mass of anything selected, computed from the meshes and materials like a CAD weight estimate.

The car's internals (double-wishbone and multi-link suspension, steering, brake hydraulics, transaxle, hybrid module, fuel, cooling and electrics: **1,025 parts, ~283k triangles**) are **generated by an editor tool** in a clean CAD style, measured against the car and checked for interference. Each part carries an English and Uzbek name, a description, its system and its material.

## Architecture

```mermaid
flowchart LR
  subgraph Start["Startup"]
    SP[ExteriorSpawnPlacement] -->|no headset| DW[Desktop walkthrough]
    SP -->|OpenXR active| XR[XR Origin rig<br/>XR Interaction Toolkit]
  end
  DW & XR --> SHOW
  subgraph SHOW["Showroom"]
    CE[CarExplorerController<br/>structure tree, views, layout,<br/>assembly, section, mass] --- HUD[CarExplorerHud<br/>glass panel beside the car,<br/>callouts]
    CE --- LOW[Low proxies + Quest budget]
  end
  SHOW -->|G / Start test drive| TD
  subgraph TD["Test drive (built at runtime)"]
    CAR[Drivable car from any model] --- CITY[City generator<br/>traffic, people, shops, birds]
    CITY --- DAY[Day/night cycle]
  end
  subgraph Editor["Editor tools (Aurelle menu)"]
    REAL[Realism tools<br/>materials, lighting, bake]
    INT[Car Internals builder]
    BUILD[Quest APK build + checks]
    CHK[Car Explorer checks]
  end
  Editor -. generate assets .-> SHOW
```

- **One scene, two modes.** `ExteriorSpawnPlacement` decides desktop or XR before any other script runs, and falls back to desktop if no headset display starts.
- **Generated content.** The exterior district, the car internals, the bicycles and the realistic materials are built by idempotent editor tools (the **Aurelle** menu), so the look can be rebuilt in a fixed order from scripts.
- **Two quality tiers.** PC runs *Ultra* (HDR, Forward+, SSAO, post-processing, planar reflection); Quest runs *Low* with a draw-call budget, LOD culling and the explorer's low-poly proxies.

Details: [Docs/ARCHITECTURE.md](Docs/ARCHITECTURE.md); full technical reference: [Docs/REFERENCE.md](Docs/REFERENCE.md).

## Tech stack

| Area | Tools |
| --- | --- |
| Engine | Unity **6000.3.12f1**, C# (~53k lines of project scripts and editor tools) |
| Rendering | Universal Render Pipeline 17.3: Forward+ and HDR on PC, a separate Quest renderer |
| XR | OpenXR 1.17.1, XR Plug-in Management 4.6, XR Interaction Toolkit 3.5.1, XR Hands, Meta Quest support |
| Input | Input System 1.19 (the legacy input manager is disabled) |
| Assets | glTFast 6.20 (GLB/glTF), KTX for Unity 3.7 (KTX2/Basis textures), CC0 Poly Haven and ambientCG materials |
| Tooling | Custom editor tools for realism, internals and builds; Git LFS for large binaries |

## Quick start

```sh
git lfs install
git clone https://github.com/Nodirjn/car-showroom.git
```

1. Open the folder in **Unity Hub** with Unity **6000.3.12f1**. For Quest, add **Android Build Support** with OpenJDK and the Android SDK and NDK.
2. Open `Assets/Scenes/SampleScene.unity` and press **Play**.
3. On the desktop, walk with **WASD**, look with the mouse, and press **G** while looking at a car to start a test drive.
4. For the headset, run **Aurelle > Build > Quest APK**, then `adb install -r Builds/Aurelle-Quest.apk` with the Quest in developer mode. The app appears under *Unknown Sources*.

## Controls

**Showroom (desktop):** WASD walk, mouse look, **Tab** free the cursor to use the panel, **click** a part to take it out or open a level, **F** inspect, **T** X-ray, **O** explode, **- / =** expand less / more, **X** isolate, **B** place in front of me, **, / .** rotate the part that is out, **R** one step back, **Home** complete car, **1 to 4** panel tabs (Adjust, Explore, Engineer, Options), **P** structure tree, **C** fold the panel, **I** hide it, **Q / U** English / Uzbek, **H** help.
**Showroom (Quest):** trigger selects along the controller ray and presses the panel, grip grabs a part (let it go and it stays there; let it go at its blue outline and it goes back), **A** next view, **B** one step back, the white bar under the panel moves it, thumbsticks move and turn. With hand tracking: a short pinch selects, pinch and pull takes a part, a fingertip presses the panel.

**Test drive:**

| Action | Meta Quest 3 | Desktop |
| --- | --- | --- |
| Accelerate / brake | Right trigger / left trigger | W / S |
| Steer | Thumbstick | A / D |
| Handbrake | Right grip | Space |
| Door / get in / get out | A / A / B | E |
| Horn / headlights | Y / X | H / L |
| Chase camera | - | V |
| Back to the showroom | Hold Menu 1.2 s | Hold Backspace |

Every key and button is listed in the [technical reference](Docs/REFERENCE.md#controls) and in [Docs/TEST_DRIVE.md](Docs/TEST_DRIVE.md).

## Repository layout

```text
Assets/Scenes/        SampleScene.unity: the only scene in the build
Assets/Scripts/       Car Explorer and its glass panel, desktop walkthrough, exterior agents, rendering, presenter component (not in the scene)
Assets/Scripts/TestDrive/  City test drive, built at runtime
Assets/Editor/        Realism tools, Car Internals builder, Quest build, Car Explorer checks
Assets/Models/        Hero car, V6, showroom collection, Remy (the crowd's model), generated meshes
Docs/                 Architecture, technical reference, test drive, credits, images
```

## Team

| Role | Member | Responsibilities |
| --- | --- | --- |
| Project coordinator & documentation | **Ibrohim Abralov** | Requirements, README, slides, repository organisation |
| Unity XR & interaction | **Bobur Uchqunov** | XR Origin, OpenXR / Quest setup, `CarExplorerController`, XRI interactions |
| 3D assets, environment & optimisation | **Nodirjon Habibullaev** | Vehicle hierarchy, showroom scene, Remy, Quest performance, city test drive |
| Testing, evaluation & presentation | **Abdurashid Abdusattarov** | Device testing, usability sessions, demo rehearsal |

## Status and known limitations

The APK builds and its manifest was checked, but it **has not yet been run on a headset**: XR paths were tested in Editor simulations with a Quest-like camera. The heaviest explorer states exceed the Quest draw-call budget. Some third-party assets have open licensing questions. All of this is documented in [Known limitations](Docs/REFERENCE.md#known-limitations).

## Documentation

- [Docs/REFERENCE.md](Docs/REFERENCE.md): getting started in depth, building for Quest, what the scene contains, visual quality, editor tools, all controls, packages, known limitations
- [Docs/ARCHITECTURE.md](Docs/ARCHITECTURE.md): scripts, startup order, the Car Explorer, its panel and Engineer tab and their contracts, the presenter, editor tools, rendering, measured frame cost
- [Docs/TEST_DRIVE.md](Docs/TEST_DRIVE.md): the city test drive, its scripts, controls and tuning
- [CONTRIBUTING.md](CONTRIBUTING.md), [CHANGELOG.md](CHANGELOG.md), [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)

## License

The project's own code and content are under the [MIT License](LICENSE). Third-party models, textures, fonts, samples, shader code and packages keep their own licences, listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
