# Changelog

Notable changes to this project are recorded here. The project has no tagged releases; dated entries name the commit that introduced them.

## [Unreleased]

### Car Explorer panel, Engineer tab and showcase

The explorer's screen-space HUD became one glass panel standing in the room beside the car, the same on the desktop and in XR; the exploded view became a showcase of every level; a new Engineer tab adds technical callouts, an assembly sequence, a section view and estimated masses; the showroom presenter was removed.

- **Glass panel** (`CarExplorerPanel*.cs` and the reworked `CarExplorerHud*.cs`). One semi-transparent smoked-glass panel with a bright rim: a rail with the tabs Adjust, Explore, Engineer and Options and the help, the selected node's strip on top (Back, kind and status, name, fold, close), tiles, sliders and pills, all on one sprite atlas so it batches. On both platforms it sits on a world canvas (0.42 x 0.28 m at scale 1) scaled with its distance, so it keeps one size in the view. It replaces the STRUCTURE tab, the view switch, the card, the explore chip and the welcome toast of the desktop HUD and the XR plate; on the desktop only the key hint row and the eye button stay on the screen, and `CarExplorerHud.DesktopScreenDock` brings back a flat dock at the top right.
- **Placement beside the car** (`CarExplorerPanelPlacement`). The panel is a satellite of the car: world-locked beside it on the visitor's side, just outside the car's silhouette, never between the visitor and the car and never following the head. It is planned again (and glides there in 0.5 s) only once the visitor has walked 30 degrees round the car, come 35 % nearer or gone 35 % further, or the panel would cover the car from where they stand; where the car fills the view it tucks into a 520 x 80 pill at the edge of the view. C, the strip's chevron or a press on the pill fold and open it by hand.
- **Input.** XR: controller rays, hand rays and fingertip pokes on the panel, the white grab bar under it to move it (it then stays where it was put; Follow me: beside the car and Bring panel to me put it back), a short pinch on the car to select and a pinch that holds to grab. A hand busy on the panel (`CarExplorerModels.HudHands`) never also picks the car, and taken-out assemblies keep out from behind the panel (`HudOccluder`). Desktop: the mouse once Tab frees the cursor, and the keys 1 to 4 (the tabs), C (fold), X (isolate), B (place in front of me), `-` and `=` (Expand), `,` and `.` (Rotate) and Home (complete car), with P, H and I as before. English and Uzbek moved to Options.
- **Manipulation** (`CarExplorerManipulation.cs`). Expand sets how far the exploded view is apart (0 to 100 %, the parts following the slider directly); Rotate turns the taken-out assembly with its open levels (-180 to 180 degrees, first moving it to a place with room to turn); Isolate draws one node alone, where it is, with an invisible box keeping walkers out of the car; Place in front of me brings the selection's assembly to the visitor by the same placement rule; Reset pose undoes all of these. In XR a part pulled out by hand and let go of away from its slot stays where it was released, drawn solid, with a pale-blue ghost (`Car Explorer Slot Ghost`) in its slot; let go of at the ghost it glides home, and Return parts brings them all back.
- **Exploded showcase.** The exploded view takes the whole car apart at once, every level, frozen like a sculpture that keeps the car's silhouette: the floor tub and underbody stay on the podium with the V6 and the internals expanding about them and the wheels slid out past their brakes, the cabin lifts, the body hovers and the top shell floats over it. Deeper levels come apart inside their parents by a share that shrinks with depth, capped per level, with the body's panels close to what they sit on, nested shells nested and fasteners riding with their parent. Mirrored pairs are fitted together (left and right within 5 mm), the half shafts stay in their hubs, the doors come straight out of their sides, and a floating Test Drive window counts by its own box, not the blocker under it. It replaces the three workshop tiers and the internals' ring of height tiers on the podium.
- **Engineer tab** (`CarExplorerPanelEngineer`). Callouts on or off, Assemble and Disassemble with the stage ("Stage 3 of 8: Powertrain") and its progress, the section (on or off, Length, Width or Height, Cut at), and ENGINEERING DATA for the selection or the vehicle: the estimated mass ("est. 1,023 kg, modelled parts, dry" for the vehicle), the parts, the material or the class the estimate assumed, and the heaviest unit or the share of the unit above.
- **Callouts** (`CarExplorerCallouts`, `CarExplorerCalloutLines`, `CarExplorerCalloutAnchor.cs`). Up to 12 near-opaque glass labels (6 in a desktop window under 1440 x 810) with the part's name, material and estimated mass, each with a leader line to a point of the part that the eye can see (`TryGetVisibleAnchor`, the same ray walk as a selection). They stand in two columns around what is exploded, taken out or apart, laid out by a score of leader length, slope, crossings and cover, and twins share one label ("Wheel x4"). In XR they stay inside a comfort window and do not move when the head turns. They hide while parts move, a press on one selects its part, and the plates and leaders draw in one batch.
- **Assembly sequence** (`CarExplorerAssembly.cs`). From the exploded showcase the car is built in engineering order, Frame, Suspension, Wheels, Powertrain, Interior, Body, Glass and Trim, each stage in phases (supports, the backbone, couplings, the transmission, the rest, then the connections such as half shafts and harness), parts mounted on others waiting for them, and the stages two or more ahead waiting as X-ray glass; Disassemble runs it backwards. The whole build takes 27.9 s in SampleScene. A selection or any command stops it after the stage under way, and Assemble goes on from there; the car ends exactly at rest.
- **Section** (`CarExplorerSection.cs`). A cutting plane across the car's length, width or height: the side toward the eye is removed, the parts the plane runs through turn to faint X-ray glass (fainter for the body shell and long runs), and `Car Explorer Section Plane` shows an almost clear sheet with a 0.5 m grid, a frame and a ruler ticked every 0.1 m. The removed side flips only after the eye has stood past the plane for 0.75 s, selection boxes switch at most 150 a frame, and Back, Reset pose, Reset all and the exploded view end it, with an exact restore.
- **Estimated mass** (`CarExplorerMass.cs`). From the meshes and materials, as a CAD weight estimate: one job on a worker thread measures each renderer's area, vector area and closed volume (open borders capped), and the main thread classifies the parts within 1 ms a frame by material class (19 classes with densities, sheet thicknesses and wall rules) and by the sheet, pipe, plate, solid or hollow rule. Labelled as an estimate everywhere.
- **Low proxies and contact shadow.** The Quest's low proxies stay off while a slider scrubs, a node is isolated, a part is left where released or the section cuts the car (`IsLowProxyClean`); the hero car's contact shadow also fades out while a node is isolated.
- **Test Drive windows** (`TestDriveKiosk`). The stands beside the display cars are now glass windows in the panel's semi-transparent style, floating at chest height with the panel's grab-bar line under them and no post or foot; the Start test drive button also takes a fingertip, and an invisible box under each keeps the walking body out.
- **Presenter removed.** `Remy Presenter` is no longer in SampleScene. Without him the explorer shows no greeting and plays no voice, the doors open only for the visitor, the test drive and the Quest budget find no presenter, and the people and render tools log that they skipped him. `ShowroomPresenterAgent` and `Remy.fbx` stay (the exterior pedestrians and riders are `Remy.fbx` instances).
- **Checks** (`Assets/Editor/CarExplorerChecks`, menu **Aurelle > Checks**). `CarExplorerPanelChecks.Run` (the panel, its placement, manipulation, mass and callouts; `AAC_STEPS` runs a subset), `CarExplorerExplodeShots.Run` (the showcase and the assembly sequence, with a mesh sweep and exact-restore checks) and `CarExplorerSectionShots.Run` (the section, its cost and its restore) write their results and screenshots to `$AAC_OUT`, by default `AAC_Out/`, which `.gitignore` now leaves out.
- **Documentation.** The architecture notes, the technical reference, the contributing guide and the README describe the panel and its placement, the manipulation, the showcase, the Engineer tab, the assembly sequence, the section, the mass estimate, the new contracts and runtime objects, the check tools and the new known limitations; Remy is described as optional throughout.

### City test drive

- Every car of the premium collection and the hero CarConcept can be test-driven: choose it at its stand, open the door, sit in a head-tracked cabin and drive with the Quest controllers or the keyboard. Automatic gearbox with P/R/N/D on the car's own instrument cluster, ABS, traction control and a synthesised engine sound per car ([Docs/TEST_DRIVE.md](Docs/TEST_DRIVE.md)).
- The district grows into a city: Ocean Drive, a beach and the sea, new blocks with ground-floor shops, parks, playgrounds, parking lots and bus stops; a day/night cycle with street lighting on every street and headlights on every car.
- Traffic: 24 vehicle types (CC BY 4.0, see [Docs/CREDITS_TEST_DRIVE.md](Docs/CREDITS_TEST_DRIVE.md)) in both directions with drivers, keeping their distance and stopping at shops.
- People: a stride-based walking gait for all pedestrians, shoppers, seated office workers, bench sitters; enterable shop interiors; pigeons and gulls.

### Realism

Editor tools under **Aurelle > Realism** rebuilt the look of the showroom, the cars, the people and the cyclists' bicycles. The run order is in the README.

#### Rendering & lighting

- PC (quality level Ultra, now also the Editor's default) renders in HDR with Forward+ and SSAO. A global post-processing volume adds ACES tonemapping, colour adjustments, white balance, bloom and a light vignette, and the desktop camera adds SMAA and dithering.
- PC shadows are soft (high quality), 4096 px, in four cascades over 90 m (previously 50 m). Additional-light shadows are enabled, and reflection probes blend and use box projection.
- Quest (Low) keeps its pipeline: no HDR, no post-processing and no SSAO.
- The showroom has baked lighting: Baked Indirect, GPU lightmapper and baked ambient occlusion.
  - The six recessed spots, 21 new ceiling downlights (each with a visible lens) and seven wall washers, now mounted at the ceiling, are baked.
  - The hero car's key and rim spots are Mixed, and the key casts a real-time soft shadow on PC.
  - The fill light is off. The showroom's real-time lights drop from 13 to 2.
- Reflection probes are baked: a box-projected probe for the hall, one for each car on display (the hero car and the three premium cars) and one for the glazing. About 1,500 light probes cover the showroom, with a coarse grid over the district.
- The floor has soft contact shadows under the premium cars.
- Sky ambient light (0.62 to 1.0) and sky reflections (0.55 to 0.8) are stronger, so shaded facades stay bright without the fill light. Street lamps are dimmed for daylight (30 to 12).
- On Android, lightmaps import at up to 1024 px and reflection cubemaps at 128 px.

#### Hero car studio

- The render setup builds `Aurelle Hero Studio` under `Showroom Lighting`:
  - A softbox canopy over the podium: four flush ceiling light boxes in a 2.1 x 4.8 m frame, baked emissive, so the paint shows long, clean highlight lines.
  - A contact shadow: a quad on the podium deck with a texture that the tool rasterises from the car's meshes (tyre contact, underbody and footprint layers). It renders at every quality level, fades out while the explorer's view is exploded or an assembly is out, and fades back once the car is whole.
  - A planar reflection of the car in the podium deck on PC (Ultra, not in XR or in the X-ray view), through the new shader `Aurelle/Planar Reflective Lit`, a mirror renderer (`AurelleMirrorRenderer`) and layer 30 (`Aurelle Planar Mirror`).
- The hero reflection probe is 512 px (256 px on Android) and sees the canopy overhead. The key and rim spots are lower, so the clear coat's and the deck's highlights stay out of the clipped range.
- Grid downlights inside the canopy's plan are skipped.

#### Cars

- CarConcept, with 19 textures generated by the car tool's own code:
  - Carmine metallic paint with fine flakes under a smooth clear coat (the flakes glint up close and even out at a distance), and a gloss black second paint. The GLB's tiled noise normal map, which made the paint look speckled, is gone. The flakes are a metallic-roughness mask only: a tiled flake normal map tried during development washed the carmine and the gloss black out to silver-white at low and grazing views, so neither paint has a normal map.
  - Two-tone wheels: gloss black spokes and barrel with bright machined faces. Tyres with ridged sidewalls and raised AURELLE SPORT, size and TUBELESS RADIAL lettering in place of the GLB's sidewall logos.
  - Cross-drilled brake discs with a machined hat and turning marks, and clear-coated red calipers with an AURELLE logo (on planar-UV copies of the caliper meshes).
  - A lighter-tinted windscreen with a black ceramic frit border (on a planar-UV copy of the windscreen mesh), darker side windows and mirror glass. Transparent glass keeps full reflections, so the interior is visible.
  - HDR emissive LED headlights and deeper red tail lights: they bloom on PC and clip to a flat colour on Quest. The fake white glow on the rims, calipers, trims and hardware is gone.
  - Inside: pebbled leather in black and carmine, perforated Alcantara seat inserts, carbon twill seat shells, brushed aluminium hardware and a generated instrument display.
  - An AURELLE / MOTOR HOUSE rear plate in place of the GLB's KHRONOS logo atlas.
- V6: 19 materials by part instead of one flat material: cast and satin aluminium, polished supercharger housings, wrinkle-black valve covers, heat-tinted cast-iron manifolds, forged and hardened steels, blued valve springs, bronze bearing shells, zinc fasteners, rubber and filter media.
- BMW M3 E30: Brilliantrot clear-coat paint, transparent tinted glass and rubber tyres.
- BMW M4: Alpine White paint and livery with a clear coat, a clear-coated carbon roof, gloss black trim, smoked headlight lenses, gold calipers and transparent glass.
- Tesla Model 3: pearl white clear coat, tinted glass, a darker glass roof, satin chrome and white leather.
- Traffic cars use the same materials. E30s are red, blue, black or silver; Teslas are white, midnight silver or blue.
- The premium cars use compressed texture copies of at most 1024 px instead of the uncompressed RGBA32 textures that glTFast imported. The texture memory of the car materials, measured in the Editor, dropped from 907.5 MB to 88.5 MB.
- The Car Explorer highlight still works on every part.

#### Interior

- Floor: polished anthracite granite in 1.2 m tiles inside the glass, and the same stone honed on the forecourt.
- Walls and ceiling:
  - A board-marked concrete feature wall with a shadow-gap skirting.
  - A white plaster rear wall and ceiling. The ceiling no longer glows.
  - Low-iron clear glazing, black powder-coated mullions, sills and beams, and stainless reveals.
- Glazed front: four glass bays with mullions, transoms and sills, an entrance frame with transom glass, silicone joints, manifestation films (a generated texture) and a glazing reflection probe, so the glass reflects the room from inside.
- Podium: a polished black marble deck (now with the hero car's planar reflection on PC), a brushed stainless band, a steel inlay and a flush LED line.
- Reception:
  - A white marble worktop and a fluted walnut front over a recessed kick.
  - One walnut slat wall instead of 14 oak battens, and a dark bronze brand plaque.
  - Three opal globe pendants, a desk plant, a vase and a money tree.
- Lounge: more compact, so it no longer blocks the way to the reception desk.
  - A modelled fabric sofa, two black leather armchairs, a round coffee table and a side table with vases.
  - A wool rug, two pendants and money trees in fibre-cement planters.
- Rear-wall displays: slim black lightbox frames with backlit studio renders of the CarConcept in red, silver and blue (GT COUPE, S EXECUTIVE, ELECTRA GT). They replace the cartoon pictograms and coloured accent bars.
- Ceiling fixtures: suspended LED ring luminaires, surface-mounted downlight cans, a wall-wash track with spot heads, a pendant head for the rim spot and four linear LED lines.
- The textures and the furniture and plant models are CC0 assets from Poly Haven and ambientCG (`Assets/ThirdParty`).

#### People

- Remy's materials are built from the maps embedded in `Remy.fbx`, which were never extracted before. He has textured skin, hair, eyelashes and clothes, and his eyes no longer glow. His eyes and eyelashes no longer cast shadows.
- The eight pedestrians and the two cyclists' riders are no longer pale and untextured. Each one has its own top, bottoms, shoes, hair colour and skin tone.

#### Bicycles

- New tool **Aurelle > Realism > Bicycles** (`AurelleBicycles.Batch`) rebuilds the two cyclists' bicycles in place, without regenerating the district, and the district builder builds the same bike through the shared `ExteriorBicycleBuilder`.
- A procedural 700x35c city bike on a size M aluminium frame, about 25,000 triangles: tyres with tread, alloy rims with 32 three-cross spokes, hub dynamo, disc brakes with hoses, a 1x8 drivetrain with chain and rear derailleur, platform pedals, a swept handlebar with grips, levers, shifter and bell, and a sprung saddle; fenders and a kickstand on both colour schemes (racing green, midnight blue), a rear rack and dynamo lights on one. It replaces the builder's earlier, simpler bicycle.
- The seat post is set so the rider's knee bends 30° at the bottom of the stroke. Meshes go to `Assets/Models/Bicycle` and materials to `Assets/Materials/Realism/Bicycle`, refilled in place.

### Car Explorer

The explorer of `65e4de9` (seven stages) became, first, three views with one take-out per assembly and then a structure explorer that takes the car apart level by level.

- **Structure tree.** The car is a tree of systems, assemblies, sub-assemblies and parts: 13 systems, 54 assemblies (15 of CarConcept's own, the V6 and 38 internals assemblies) and 1,653 nodes in SampleScene, at most six levels deep. Nodes tagged with the new `CarPartInfo` component (kind, id, English and Uzbek names and descriptions, system, material, explode hints, fine detail) define the tree under them; CarConcept's own glTF nodes are grouped by name rules.
- **Views.** Normal: the complete car. X-ray: the body shell fades in 0.6 s into light-blue glass with a bright rim (shader `Aurelle/X-Ray Ghost` in `Assets/Resources`) and a soft spot light fades in over the car. Exploded: every assembly comes out over 1.5 s, CarConcept's own in three workshop-manual tiers (floor tub with the wheels and the V6, seats and cockpit, body frame with the roof, windscreen, doors and sections on top) and the internals outward on a height tier per system, on the podium. The layouts keep clear of the floor, the ceiling, the other display cars, the furniture and the viewer.
- **Drill-down.** A click on a part takes its assembly out of the car in one piece (0.8 s); the next click makes it come apart one level, and every further click opens the next level along the clicked part's chain, down to the single part. A click on another assembly's part puts the first back and then takes that one out (0.6 s each); in the exploded view a click opens the assembly in place. Opening a deeper node from the tree opens every level above it in one move. R, `[` or Page Down closes the deepest level, then puts the assembly back, then steps the view back (exploded, X-ray, normal); a click on empty space only clears the selection. Assemblies inside the body switch the normal view to X-ray when they come out; the cabin floor and the underbody stay in place and only come apart.
- **The assembly comes toward the visitor, outside the car.** One placement rule serves every assembly (`FindVisitorPlace`): its place lies on the horizontal line from its rest centre to the visitor's eye, so on screen it comes nearer instead of sliding across the view, about 1.4 to 2.6 m from the eye (from 0.9 m in XR) at chest height where there is room.
  - Two rules are never broken: its box, in one piece and with every open level, ends outside the car's footprint (the car's rest bounds seen from above, grown by 0.15 m; over the roof or the bonnet counts as inside), and the car's box never stands between the eye and its centre.
  - Where the line has no room it first comes nearer (its box down to 0.5 m from the eye on the desktop, 0.35 m in XR, and at most 65 % of the view's height), then turns round the eye as little as it must (3° steps growing to 180°) to be in the free view (`HudSafeViewport`, `XrViewArea` in XR) and clear of Remy, the other cars, the furniture and the walls. A visitor pressed against the car gets the nearest place beside them outside the footprint, in view where possible.
  - On the desktop, when no place keeps every rule for the eye as it is (the visitor stands too close to the car), the visitor glides straight back from the car during the move, up to 1.5 m in 0.15 m steps and as far as the walking body can go, and the assembly is placed for the eye there; its path keeps clear of the visitor all along the glide, and a walking key or mouse look ends it (`CarExplorerStepBack`, provided by the walkthrough). Never in XR and never while inspecting.
  - In XR the distances are tried in 0.05 m steps, an open level comes 0.9 m from the eye keeping 0.35 m, and an opened assembly too big for the view so near backs toward the car, up to 1.5 m, until its levels are in view.
  - A place out of view, or in the way of something, also pays for filling more than 65 % of the view's height, so a wheel or a door no longer ends beside the eye bigger than the view.
  - Opening levels leaves the assembly where it is; a spread that would reach into the footprint (any part, or the whole box with its open levels) moves it toward the visitor as little as it must (`KeepOutOfFootprint`). Where that push keeps 0.5 m from the eye but leaves the levels partly out of view, it stands unless a new place shows more of them within 15° round the eye (or anywhere, when the push shows less than half of them); only where no push keeps 0.5 m from the eye does the whole assembly take a new place by the same rules.
  - What is out stays while the visitor walks; an open, a close or a click again brings it to them again when it is out of view or behind the car from where they stand (`RefitTakenOut`).
- **Paths instead of straight lines.** A travelling assembly lifts straight up until its bottom clears the car's top along its way by 0.12 m (a door or a wheel leaves sideways from its own place, when the whole sideways leg keeps 0.35 m from a visitor standing there), travels over the car and settles; a path that would pass within 0.35 m of the visitor below head height goes over their head. Every path is checked as it will run, at 240 points: where it touches another part after leaving its place it goes higher, and where any leg (rounded corners included) comes nearer the visitor's eye below their head than 0.35 m, it goes over their head. Put back runs the path in reverse. Corners are rounded, the speed is even along the path with smoothstep easing, and the car's top comes from a 0.1 m height map of its exact picking meshes, built once at start (`EnsureBodyHeights`, `BuildPath`).
- **Moves in stages.** Levels close, an assembly goes home, an assembly comes out, levels open, one after another (`SetMoveWindows`): a take-out takes 0.8 s, a put back with a level open 0.96 s, a switch to another assembly 0.6 s home and 0.6 s out. Doors, wheels and the seats keep their heading (turned, the seats' parts ran into the car); only the cockpit turns toward the viewer, unless a part hangs under another assembly's part.
- **X-ray with the internals.** The floor tub and the cabin trims (dash, binnacle, centre console, cage, pillars) turn to faint glass, so the suspension, the bulkhead systems, the cross-car beam, the seat frames and the steering column show; the seats, the steering wheel, the pedals, the wheels, the V6 and the internals stay solid. The fade starts from a stand-in lit like the paint (real-time lights, blended reflection probes, clear coat), so the body no longer darkens for a moment; windows cast no shadow while they fade; a missing glass shader logs one warning instead of one per renderer per frame.
- **Inner content.** The V6 and the internals are drawn only where they can be seen (X-ray, exploded, their own assembly or the front section out, and during moves into or out of such a state), never cast shadows, and have their selection boxes off while hidden.
- **Picking.** The car's parts, the V6 (through its merged meshes) and the internals are picked by their exact meshes, cooked on worker threads into a separate physics scene and ready on the first Play Mode frame: 1,302 parts (819 at Low). In the X-ray view a click passes through the glass to the part behind it. Walls, glazing, other cars and furniture in front block the selection, and clicks on the HUD never select what is behind them.
- **Selection.** The highlight also lowers metallic and takes more of the accent on dark colours, so it shows on dark metal and on the glTFast materials of the car and the engine. While anything is apart, the parts outside the deepest open level are darkened by 40 %. Parts show readable names (for example Hood instead of BodyHood) in English and Uzbek.
- **Rest pose.** After any view, take-out or drill-down, the car returns exactly to its authored pose and its own materials, also when the explorer is disabled or destroyed. A command given during a move continues from where the parts are.
- **XR grabs.** In the X-ray view the glass shell cannot be grabbed, and a part that is held or still gliding back when a move starts returns to its place instead of staying where it was dropped.
- **Model contract.** The explorer creates no UI. It implements `ICarExplorerModel` (`CarExplorerModel.cs`: the views, the tree, `Select`, `Open`, `CloseTo`, `PutBack`, `Back`, `ResetAll`, `Highlight`, `TryGetNodeBounds`, `Changed`) and registers in `CarExplorerModels`, which the HUD, Remy and the inspect camera read. The controller is split into `CarExplorerController.cs`, `CarExplorerStructure.cs` and `CarExplorerLayout.cs`.
- The console panels, the part card and WELCOME panel next to Remy, and Remy's nameplate of the earlier explorer are gone; the HUD replaces them.
- Selection colliders fit each part's mesh, and the bootstrap no longer logs an error in scenes without the car.

### Car Explorer HUD

- New CAD-style HUD (`CarExplorerHud*.cs`), created at runtime and the explorer's only UI: the STRUCTURE tab with a pooled tree and a breadcrumb top left, the view switch (Normal / X-ray / Explode), EN / UZ and `?` on top, the selected node's card on the right, and a bottom row with the key hint for the current state, an explore chip and an eye button.
- The tree opens the path to the selection, marks nodes that are apart and fits long names so siblings stay distinguishable; a click selects, a double click or the row's explode icon opens, hovering highlights.
- The card shows the kind and status (OUT OF THE CAR, APART), the name, "system, parent", the description (More / Less), the material and the units and parts the node holds, and the buttons Take out or Explode, Inspect or Exit inspect, Collapse and Put back. Materials read in Uzbek through a phrase table with a term-by-term fallback.
- Small Game views and windows: under 1440 x 810 pixels a compact layout (smaller scale, tighter margins, a narrower card, a seven-row tree, short hints). On every screen size the tree opens only from its tab or P, the card shows only while something is selected, and I or the eye button hides every panel but the hint. With a part selected at 708 x 440 the panels cover about 20 to 23 % of the view (28 % with the tree open, 2 % hidden); at 1080p about 11 %.
- H or `?` shows every key for the active mode, in the active language.
- The HUD publishes the free part of the view (`CarExplorerModels.HudSafeViewport`) for the explorer's placement and the inspect camera, keeps Remy's welcome toast clear of the panels, and reports when the pointer is over a control (`PointerOverHud`), so pressing the HUD never also clicks the car.
- XR: the same panels with the full layout stand on a world-space plate beside the car (1.06 m wide, 1.15 m from the head), pressed with the controller rays; it moves only when the visitor turns away or walks off.

### Inspect camera

- New on the desktop: F, the card's Inspect or a double click on a part flies the camera in 0.6 s to frame the selected node (else the deepest open level, else the taken-out assembly) in the free part of the view, from the visitor's side and clear of walls, furniture, Remy and other parts.
- Left drag orbits, right drag pans and the wheel zooms (down to a 0.02 m near plane); a click still selects and opens levels when the pointer moved less than 4 px.
- A new selection, or new bounds of the node after a move, re-frames it. A node that the current state does not draw cannot be inspected, and when the inspected node stops being drawn the camera flies back.
- F, Esc, Tab or a walking key flies back to the eye; the visitor's body never moves while inspecting. The state is shared through `CarExplorerInspect` with the HUD, the explorer and Remy. XR ignores it.

### Car internals

- New tool **Aurelle > Car Internals > Build** (`AurelleCarInternals.Batch`, `Assets/Editor/CarInternals`) builds the car's internals procedurally in a clean CAD style, measured against the car, and tags them with `CarPartInfo`: 1,025 parts in 38 assemblies of 9 systems, 283,268 triangles, 522 readable meshes in `Assets/Models/CarInternals` and 30 `CI_*` materials.
  - Suspension: double-wishbone front and multi-link rear corners with coilovers, anti-roll bars and subframes.
  - Steering: rack and pinion with electric assistance, tie rods and a column with two universal joints.
  - Brakes: pedal box, electromechanical booster and tandem master cylinder, ABS and ESC modulator, two diagonal circuits with braided hoses, electric parking-brake actuators.
  - Powertrain and driveline: clutch and flywheel, transaxle with final drive and differential, engine and transmission mounts, front and rear half shafts, an electric rear drive unit and a hybrid battery module.
  - Fuel: tank, lines and rail. Cooling: radiator module, coolant circuit, accessory belt drive and A/C circuit. Electrical: battery, power distribution, charging and starting, engine control unit and main harness.
  - Structure: sills and floor rails, the cross-car beam, seat frames, the roll structure and the rear crash structure.
- Each subsystem is one file under `Systems/`, found through an attribute, built with a shared mesh kit (`CarMeshKit.cs`) and palette (`CarPalette.cs`).
- An interference check raycasts every part against the car's body, cabin, wheels, V6 and floor and between assemblies; only declared contacts may touch. The current build reports "clear".
- The V6 is regrouped into 19 functional groups (crank train, block, heads, valve trains with camshafts, rockers and valves, intake with superchargers and filters, exhaust manifolds, timing, lubrication), tagged as the Powertrain's engine, with readable names and descriptions.
- Surface finishes: 14 tileable surfaces (sand-cast, machined, drawn, e-coat, zinc plating, forged, rubber, moulded plastic, stainless braid, embossed heat shield, heat-exchanger fins, corrugated loom, translucent reservoir, friction lining), synthesised in C# as 28 maps, 512 px on PC and 256 px ASTC 6x6 on Android. The meshes carry tangents and UVs in metres.
- Fine-detail parts (471 of the internals' parts, and the V6's 12 valve springs) are not drawn at Low.
- The exhaust, the front crash structure, the HVAC module and the timing-end engine mount clashed with the combined layout and are switched off.
- Half shafts replace the renderer of CarConcept's `Axles` bar.

### Performance

- The internals tool gives each of the V6's 182 renderers a merged one-submesh copy of its glTF mesh (37 copies in `Assets/Models/CarInternals/V6`), so the V6 draws 182 submeshes instead of 6,250 and SampleScene stores 182 V6 material slots instead of 6,250. **Aurelle > Car Internals > Restore V6 glTF Meshes** goes back.
- Measured with everything in place (Editor, Play Mode in batch mode, lab Mac): the normal view draws 107 submeshes and 213k triangles; X-ray or exploded 1,328 and 1.12 M at Ultra, 845 and 819k at Low; the main thread took 0.5 to 0.6 ms a frame in the latest run (1.9 to 3.5 ms in an earlier, busier one), with 136 to 368 B of allocations a frame.
- The HUD coalesces the model's changes to one diff a frame and pools the tree's rows (1,653 rows on 15 row objects).
- Render cost of the hero car's look and studio, against the build before them (1920 x 1080, render plus GPU sync, Editor medians): Ultra front 3/4 21.8 to 22.5 ms, wheel 18.9 to 20.3 ms, interior through the door 25.7 to 28.9 ms, the V6 alone 11.2 to 11.4 ms; Low 10.7 to 11.2, 9.5 to 9.4, 12.1 to 12.6 and 4.5 to 4.6 ms. The planar reflection costs about 1 ms at Ultra and nothing at Low; nothing at Low needed dropping.
- The hero reflection probe is 512 px; 1024 px would have grown Forward+'s probe atlas to 8192 px.

### Quest

- **Budget at Low** (`Rendering/AurelleQuestBudget.cs`, quality levels 0 and 1 only; nothing changes at Ultra): every second traffic car, pedestrian and cyclist is switched off before they start, the district's static boxes are merged per 40 m cell and material (3,138 renderers into 436 in SampleScene) and each premium car per material, small and flat pieces and the indoor cars, furniture and Remy stop casting real-time shadows, and cull-only LOD groups drop small district pieces, distant cars and people and the hero car's inner parts.
- **Low proxies of the hero car** (`CarExplorerLowProxy.cs`): at Low the car at rest is drawn from merged meshes, 27 draws in the normal view (95 renderers) and 61 in the X-ray overview (757); a proxy hides in the frame a part is selected, hovered, dimmed, moved or grabbed, so picking, highlight, take-out and the exact restore see the real parts.
- Measured in the Editor with a Quest 3-like stereo view at Low (`QPerfLab.RunLowXR`, lab branch), batches before and after: spawn 1,492 to 507, street with traffic 1,478 to 204, entrance from outside 1,681 to 492, the hero car from the front 1,158 to 384, the X-ray overview 1,958 to 429; the V6 out or apart and the exploded view stay at about 700 to 950 batches.
- The district's four 2K asphalt and concrete maps import at 1024 px on Android (the scene's estimated Android texture memory 71.1 to 64.0 MB).

### Glazed front and entrance doors

- The interior tool builds the glazed front (see Interior), and the desktop walkthrough hangs two hinged glass doors in its entrance frame.
- The doors open by themselves when the visitor's body or Remy comes within 2.5 m of the opening, on either side, swinging away from whoever opens them over 1.6 s, and close 3 s after the doorway is clear. E toggles them by hand within 4.5 m; a manual close holds until somebody next comes into the zone.
- One box collider per leaf covers it at every swing angle. In XR the opening has no doors.

### XR and desktop startup

- The scene chooses between desktop and XR before any other script starts. With an active headset or XR loader, the VR template rig is switched on at the exterior spawn and the desktop camera is switched off; once tracking settles, the headset is placed at the spawn facing the showroom. Previously the rig stayed inactive and the headset showed an untracked view.
- If an XR loader is running but no headset display starts within 6 s, the scene falls back to desktop mode.
- Without an XR rig in the scene, XR mode falls back to a head-tracked camera.
- In XR mode the Android XR hand-tracking permission is requested, and the rig's jump is disabled because A advances the explorer.
- Falling below y = -25 returns the player to the spawn, on desktop and in XR.
- Foveated rendering is requested at runtime; it takes effect only once the OpenXR Foveated Rendering feature is enabled (see the README).
- Android players (Quest) always start in XR mode and wait for the headset display; the 6 s desktop fallback now applies only to desktop platforms, so a slow headset start can no longer leave a Quest user in a desktop view without keyboard or mouse.

### Quest build

- **Aurelle > Build > Quest APK** and the batch method `AurelleBuild.BuildQuestApk` (`Assets/Editor/AurelleBuild.cs`) build SampleScene as a non-development IL2CPP ARM64 APK at `Builds/Aurelle-Quest.apk`. The build switches to Android if needed, sets IL2CPP, ARM64, ASTC textures and APK output, stops when the OpenXR loader is off or the OpenXR project validation for Android reports errors, writes a summary with the commit (`Builds/Aurelle-Quest.txt`) and the settings check (`Builds/Aurelle-Quest-check.txt`), and exits with code 1 on failure. **Aurelle > Build > Check Quest Settings** (`AurelleBuild.CheckQuestSettings`) only reports the settings and the validation.
- Project identity: product name Aurelle Showroom, company Aurelle and application ID `com.aurelle.showroom` (Android and Standalone) replace the template defaults; the version stays 1.0 (code 1).
- The Meta Quest target devices are Quest 2, Quest Pro, Quest 3 and Quest 3S; the original Quest is no longer listed in the manifest.
- Android builds leave out the Ultra quality level, which the Quest never uses: its pipeline (post-processing, SSAO, Forward+, HDR) no longer adds shader variants and build time to the APK.

### Input

- Arrow keys only walk; the explorer uses T, O, R, `[`, `]`, Page Up and Page Down.
- New keys: F inspects the selection (a double click on a part too), P opens and closes the STRUCTURE tree, I hides and shows the panels, H shows the help.
- A crosshair is shown while the cursor is locked, and clicks select at the screen centre. Tab frees the cursor for the HUD.
- Esc frees the cursor, clears the selection and closes the greeting; while inspecting it only takes the camera back, and the selection stays.
- The HUD's key hint and help match the active mode (desktop or XR), the state and the language.
- In XR, the trigger on either controller selects along that controller's ray, and the grip grabs parts.

### Collisions

- Walls, the three premium cars and floor-standing furniture get colliders at runtime in both modes, so neither the visitor nor Remy walks through them.
- The podium's colliders follow its shape instead of forming 3 m domes.
- The showroom floor gets a solid 1 m deep collider under its thin plane, so characters can no longer sink through it; if anything still pushes Remy below the floor, he is put back on it.
- The desktop eye height no longer drops when looking down.
- The entrance doors swing open and shut over 1.6 s instead of snapping (see Glazed front and entrance doors).

### Presenter (Remy)

- Remy starts his greeting whenever the visitor enters the showroom, from any side, and walks to a reachable spot 1.6 to 1.9 m in front of them instead of walking in place. His welcome shows as a toast on the HUD once he has arrived.
- He stays with the visitor while the welcome shows, leaves sooner once they start exploring, and stays at most 20 s after arriving.
- Afterwards he keeps a station beside the car the visitor attends (the hero car, or a premium display they look at for 3 s): never between them and the car, out of their sight lines to it, and not among or behind the parts they study (the taken-out assembly, the exploded car, or the node the inspect camera frames, once that camera holds still). He moves only when he has to, and after the greeting his routes go round the podium, never across it.
- He looks and points at the selected part's centre; head tilt and arm swing are corrected.

### Exterior agents

- Cars, cyclists and signals rebuild their runtime state when the scene loads, so cars no longer start their first lap the wrong way and signal lamps are correct from the first frame.
- Cars round corners, stop at stop lines, keep braking distance and yield to cyclists, pedestrians and crossing cars; a deadlock breaker resolves standoffs at junctions.
- Traffic car wheels turn: each moving car rigs its wheels at start from the model's geometry, with a steer and a spin pivot at each hub. The wheels roll by their own travel over their radius and stand still while the car stands, and the front wheels steer with the path (Ackermann, at most 35°); the E30's modelled steer angle is taken out. Nothing is serialized, so rebuilt prefabs need no extra step.
- Pedestrians no longer walk in a T-pose; the crossing pedestrian waits only at the curb and always finishes a crossing.
- Cyclists ride the new city bicycle: the rider sits on the saddle and holds the grips through a two-bone arm solve, the wheels roll by distance over radius, the cranks turn with the rear wheel through the 38/21 gear while the rider pedals and freewheel as the bike slows, and the feet stay on the pedals and the tyres on the cycle track.

### Exterior generator (Aurelle > Build Exterior District)

- Trees, lamps, signal heads, signs and street furniture are placed individually instead of being stacked at one point.
- Traffic loops follow the streets' right-hand lanes as straight lines between the corners.
- The ground steps down under the showroom floor, so grass no longer shows through the marble.
- Curbs and sidewalks stop at cross streets and buildings, with dropped curbs at driveways and crossings. Trees and lamps keep clear of roads, paths and buildings, walk-signal posts stand on sidewalks, and lane arrows and stop lines are corrected.
- The cyclists ride the procedural city bicycle of `ExteriorBicycleBuilder`, built for a seated rider; riders are sized to fit.
- Tesla traffic cars drive nose first, moving parts are never static-batched, storefront canopies and pylons no longer hide the signs' depth-tested labels, and street lamps are dimmer.
- The builder saves the scene that contains it, also finds an inactive district root, and records Undo for its lighting changes.
- The builder ends the traffic build by dressing every pedestrian and rider in a saved crowd look (`ApplyCrowdLooks`). It no longer tints the cyclists' shirts with a property block that the scene did not keep, and pedestrians no longer tint textured outfits at runtime.
- The district in SampleScene was regenerated with this builder in Unity 6000.3.12f1; the regeneration also rewrote the exterior materials and the traffic prefabs it owns and added tiled sidewalk materials.

### Rendering

- Text labels no longer show through walls, buildings and the car (a depth-tested text shader in `Assets/Resources`).
- Additional lights (showroom spots, street lamps) render at quality level Low, Android's default, and shadows at that level reach 35 m with two cascades. For Ultra, see Realism.
- New `Aurelle/Planar Reflective Lit` shader (`Assets/Scripts/Rendering`): URP 17.3's Lit, pass for pass, with the planar reflection swapped in for the probe reflection where the car covers the deck. With the reflection off it renders like URP Lit.
- The five emissive showroom materials have their emission keyword on (SampleScene no longer uses them after the realism pass); the exterior signal and lamp materials are flagged so that the material inspector no longer strips their emission.
- The Android OpenXR settings use the SRP foveation API; the Foveated Rendering feature stays disabled.

### Scene

- The premium cars are placed from the imported GLBs instead of being loaded from an absolute local path, so they appear on every machine; the Tesla faces out and the M4 is centred on its display.
- The V6 is mounted upright and centred in the car.
- The showroom floor is level, and the district ground lies below it.
- Traffic waypoints follow straight lanes and the six moving cars start on them; the Tesla traffic prefab is turned so those cars drive nose first; the cyclists' pedals are no longer static-batched.
- Storefront canopies, the pylon displays, the reception desk mark and seven sign texts were adjusted so the depth-tested labels stay visible.
- SampleScene and the generated assets were rebuilt with all the tools in their run order, and the showroom was baked again (3 lightmaps, 7 reflection cubemaps, 1,504 light probes).

### Fixes

- A double click on the bonnet inspects the front section it raised: the second press of a double click no longer picks the V6 that the raised section uncovered.
- Esc while inspecting keeps the selection, and the card has no close button while the inspect camera shows its node.
- The inspect camera never frames a node that the current state does not draw, and flies back when its node stops being drawn.
- A taken-out assembly (the V6, a wheel, a door, a section or an internals assembly) no longer slides straight through the body and the other parts and no longer stops inside, under, over or behind the car: it travels up, over and down, and where there is room between the car and the visitor it comes straight toward them (see Car Explorer). Close to the car it still ends to the side, often out of view (README, Known limitations).
- Opening a level keeps a taken-out assembly where it stands unless a level would reach into the car, and after inspecting the assembly takes a new place for the walking eye only when it no longer fits there.
- Exploded internals stay on the podium; those longer than the podium overhang it least.
- Remy ends his greeting company once the visitor explores the car, and holds his station while the inspect camera orbits.
- The rear towing-eye bush has geometry.
- The hero contact shadow keeps its render queue (2990) through URP's material validation: the tool also sets `_QueueOffset` to -10.
- The bicycle materials settle on the tool's second run, when URP copies `_BaseColor` into `_Color`; a third run changes nothing.

### Documentation

- Rewrote the README, architecture notes, contributing guide and changelog for the current project, added third-party notices, and anchored the `.gitignore` patterns to the repository root.
- Added a root `.gitattributes` that stores new third-party textures, model buffers, baked lighting and the textures that the realism tools generate in Git LFS.
- Documented the realism tools and their run order, the visual quality per platform, the new third-party assets and the new known limitations.
- Documented the structure explorer (tree, drill-down, placement, picking, glass shell), the HUD, the inspect camera and their contracts (`ICarExplorerModel`, `CarPartInfo`, `HudSafeViewport`, `CarExplorerInspect`), Remy's station, the automatic doors, the car internals tool and its subsystems, the hero studio, the bicycles, the traffic wheels, the tools' run order with the bicycles and the internals, and the measured scale and frame cost.
- The README covers the current scene, every desktop and XR control and the new known limitations; the contributing guide covers changing and adding internals, the explorer's contracts and the tools' order; the notices list the new generated content and the shader code copied from URP.
- Documented how a taken-out assembly finds its place and travels (README, architecture notes) and, in the README's known limitations, what a lab run from 17 visitor spots measured: where assemblies stop close to the car and how the seats travel.
- Documented the desktop step back, the XR placement and where to stand in XR, the Quest budget and the low proxies, building the Quest APK, the Android players' XR start, and that the APK has not been run on a headset.
- Removed three Editor-only lab folders (`Assets/Editor/ZZ_integrate`, `ZZ_integration_lab`, `ZZ_xray_lab`) that were not part of the showroom.

## 2026-10-21: Expanded showroom and exterior environment (`65e4de9`)

- Added the generated exterior district around the showroom (`ExteriorEnvironmentBuilder`, menu **Aurelle > Build Exterior District**): streets, buildings, landscaping, street furniture, signalised junctions, moving and parked traffic, pedestrians, cyclists, an exterior spawn point, the Kloppenheim HDRI sky and Poly Haven asphalt and concrete textures. Runtime behaviour lives in `ExteriorTrafficSignal`, `ExteriorTrafficCarAgent`, `ExteriorPedestrianAgent`, `ExteriorCyclistAgent` and `ExteriorSpawnPlacement`.
- Added the premium collection: BMW M3 E30, BMW M4 Competition and Tesla Model 3 GLBs with `CREDITS.md`, loaded in the scene by glTFast runtime loaders from absolute local file paths.
- Added the V6 engine model inside the CarConcept and rewrote `CarExplorerController`: seven stages instead of three, every mesh selectable, English and Uzbek panels, XR grabbing and integration with Remy.
- Added `ShowroomPresenterAgent` (Remy's greeting and follow behaviour) and `DesktopWalkthroughController` (first-person desktop controls with an entrance door).
- Added the unused `EnginePartsExplorer` prototype, the unused `Maya_RelaxedWalk.glb` and the scene snapshot `SampleScene_Before_ShowroomCollection_20261019.unity`.
- The documentation was not updated in this commit.

## 2026-10-11: Project documentation (`24572b4`)

- Added the README, architecture notes, contributing guide and changelog, describing the project as of `8f8b55a`.

## 2026-10-10: Unity project (`8f8b55a`)

- Imported the Unity project created from the VR template (`com.unity.template.vr` 10.0.0): the showroom scene with the CarConcept and the Remy presenter, `CarExplorerController` with three disassembly levels, XR packages and settings, and earlier scene snapshots.
