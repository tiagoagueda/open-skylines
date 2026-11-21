# Networks in parallel

The parallel tool lays several strands side by side along **one drawn path**,
each at its own offset and with its own preset: a street with a row of trees
and a cycle track beside it, two single railway tracks of different presets,
a dual carriageway, a rural road with a power line alongside. It works for
every network that has presets, and for rows of props and trees.

Press **B**, or open the parallel menu on the toolbar (the pictogram with
three rows). Keys and mouse are in [COMMANDS.md](COMMANDS.md); the `parallel`
console command edits a template to the centimetre.

## Strands and offsets

A **template** (`ParallelTemplate`) is a list of **strands**
(`ParallelStrand`). Each strand has:

| Field | Meaning |
| --- | --- |
| kind | `road` (any road preset: streets, cycle tracks, footpaths, motorways), `rail` (any rail preset), `utility` (any line type: power lines, cables, mains, sewers, storm drains), `props` (a row of a prop or tree) |
| preset | Road preset id (`core.cycle-track`), rail preset id or words (`heavy single none`, composed in the rules in force, so the gauge and power system follow the country), line type id (`power.mv_overhead`), prop full id (`core.europe-starter/tree-plane`) |
| offset | True metres from the drawn path to the strand's **centre line**, positive to the right looking along the path, negative to the left |
| spacing | Props: metres between props, measured **along** the strand (on a bend too). Lines: the longest span between poles or joints (50 m by default) |
| phase | Props: metres before the first prop |
| turn | Props: degrees each prop turns from the direction of the row |
| reversed | Builds the strand from the end of the path to its start: the far carriageway of a dual carriageway, a track's running direction |

Everything is at true scale (1:1). A strand's width is its preset's real
width: a 12 m local street has its edges at ±6 m, so a 3 m cycle track
touching it sits at 7.5 m, and with a 2 m verge for trees at 9.5 m. The
menu and the console show the clear gap from each strand to the next on its
right, edge to edge.

## Curves

The true parallel of a Bezier curve is not a Bezier curve, so
`ParallelOffset` fits each piece of the path with cubic pieces that start
and end exactly on the parallel, with its direction and speed there, and
splits a piece until every sample is within **2 cm** of the exact parallel.
A straight path gives one exact piece; a road bend usually one or two. On a
bend each strand keeps its offset all the way round, so strands on the
inside are shorter (a quarter circle of radius 80 m gives 125.7 m at the
path, 118.6 m for a strand 4.5 m inside).

A strand cannot be laid where its inner edge would pass the centre of a
bend (offset plus half its width at least the radius on that side): the
preview turns it red and says the radius it needs.

Props are spaced by distance **along** their strand, so a row of trees on a
bend keeps its spacing; each prop faces the direction of the row there plus
its turn. Lines follow bends with straight spans that cut the bend by at
most 25 cm.

## Overlaps and snapping

Strands may not overlap: roads, tracks, props and overhead lines each need
their own room. Two exceptions:

- Two rail strands may share their **cess** (the ballast shoulders), so two
  single tracks 4 m apart (the heavy-rail track spacing) are allowed: their
  shoulders merge into the space between them.
- Cables and pipes are **underground**: they pass under anything on the
  surface, but not through each other.

Each strand's ends join existing networks of its own kind, as the road tool
and the line tools do. When two strands of the same network lie closer than
the usual snap radius (8 m for roads, 12 m for lines), their ends snap only
within 45 % of the distance between them, so siblings laid together never
join each other at their ends. Where a strand crosses an existing road, the
usual junction or grade separation happens.

## Drawing the path

- **Straight** or **curved**, like the road tool: click the start (the bend
  point), then the end. The path's ends snap to existing roads like a road.
- **Beside existing roads**: click a road to lay the template beside it,
  Shift+click to add the next road on from either end; click a chosen road
  again or press Enter to build. Strands at offset 0 (the road itself) are
  not built again.
- **X** turns the path round, so the strands swap sides.

The whole template is built by one `BuildParallelCommand`, which plans the
strands again from the path and the template (the same pure code as the
preview), checks every road piece and line span first and builds **all or
nothing**. Roads follow the slope mode of the road tool (G), each strand
graded on its own.

**Rail strands** are planned and drawn in purple, with their widths and
shared cess, but are not built until the rail network exists; the command
counts them (`RailDeferred`).

## Traffic side

Templates are written for right-hand traffic. In a game with left-hand
traffic they are mirrored (offsets change side), so the far carriageway and
the kerbside cycle track keep their place relative to the traffic. A
template can turn that off (`"mirror": false`).

## Templates

Built in (`ParallelTemplates`):

| Id | Strands |
| --- | --- |
| `core.parallel.cycle-track-trees` | Cycle track on the path, trees every 8 m 3 m to its right |
| `core.parallel.street-cycle-track-trees` | Local street, trees at 7 m, cycle track at 9.5 m (2 m verge for the trees) |
| `core.parallel.two-tracks` | Two single heavy-rail tracks 4 m apart, one with overhead wire, one without |
| `core.parallel.dual-carriageway` | Two one-way streets 13.7 m apart (the far one reversed), trees every 10 m on the 3 m median |
| `core.parallel.road-power-line` | Rural road, 15 kV overhead line 9 m to its right with spans up to 60 m |
| `core.parallel.tree-avenue` | Two rows of trees 8 m apart |

**Saving**: Ctrl+S (or the save pictogram, or `parallel save <name>`) saves
the template being laid as the player's own, as one JSON file in
`<persistent data>/ParallelTemplates`, read again when the game starts. A
saved built-in template gets a `user.` id from its name. The files can be
copied between computers:

```json
{
  "format": 1,
  "id": "user.my-street",
  "name": "My street",
  "mirror": true,
  "strands": [
    {"kind": "road", "preset": "core.local-street", "offset": 0},
    {"kind": "props", "preset": "core.europe-starter/tree-plane", "offset": 7, "spacing": 8, "phase": 4},
    {"kind": "road", "preset": "core.cycle-track", "offset": 9.5}
  ]
}
```

## Code

| Where | What |
| --- | --- |
| `Core/Networks/Parallel` (pure .NET, `ParallelLayoutTests`) | `PlanarCubic` (double-precision curves), `ParallelOffset` (exact parallels), `ParallelLayout` (plans, overlaps, gaps, snap radii), `ParallelTemplate`, `ParallelTemplates` |
| `Core/Networks/ParallelStrandCatalog.cs` | Real widths from road presets, rail presets, line types and package props |
| `Commands/ParallelCommands.cs` | `BuildParallelCommand` |
| `Presentation/Tools/ParallelTool.cs`, `ParallelTemplateFiles.cs` | The tool, its preview and the saved files |
| `UI/Hud/ParallelHud.cs`, `UI/Console/ParallelConsoleCommands.cs` | Pictogram menu, console |

`RoadNetworkEditor.WithEndpointSnap` and `UtilityEditor.WithEndpointSnap`
let a build use a smaller snap radius at its ends.

## Not yet

- Building rail strands (waits for the rail network and its tool).
- Bridges and tunnels for a whole template at once: strands follow the road
  tool's slope mode, each graded on its own, so parallel strands on a
  viaduct get separate viaducts.
- Templates from packages (`ParallelTemplates.Register` is ready; the
  package loader does not read them yet).
- Editing a strand's preset with a picker in the menu: N cycles through the
  presets of its kind, and `parallel set <n> preset <id>` names one.
