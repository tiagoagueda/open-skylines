# Vegetation growth and forestry (#311)

Trees grow over the years, land left to nature grows back, and forestry
fells mature woods and replants them. The logs go into the economy, and
the tree cover follows the trees.

Code: `Core/Forestry/ForestStands.cs` (`ForestStands`, `TreeKinds`,
`ForestResources`), Unity-free and tested in .NET by `ForestryTests`;
`Simulation/Zoning/ForestrySystem.cs` (`ForestrySession`, `ForestrySystem`,
the `forestry.stands` save section).

## Stands

The map is cut into 64 m stands (`ForestStands.CellMetres`, 0.41 ha). What
the land-use plan says at a stand's centre decides it: natural land (woods
and heath) holds a **managed** stand, protected land a **reserve**, any
other land none. A stand built over or ploughed up goes.

Each stand has a kind of trees, an age, standing timber (m³ a hectare)
and a site factor from the soil under it (`ForestStands.SiteFactor`, the
mean soil fertility of the stand: 0.35 on bare ground rising in a straight
line to 1 from prime soil, 0.75; the fertility already holds the climate,
#120). Trees take poor soil better than crops.

| Kind | Most volume, prime soil | Curve tops at | Felled from | Canopy closes |
| --- | --- | --- | --- | --- |
| Conifer (pine, spruce, fir) | 550 m³/ha | 60 years | 45 years | 15 years |
| Broadleaf (oak, beech, chestnut) | 450 m³/ha | 110 years | 80 years | 20 years |

Which kind a stand is comes from a hash of its index and the climate
(`ForestStands.BroadleafPermille`): 600 thousandths broadleaf in mild, wet
climates (annual mean 6 °C or more, 700 mm or more), 300 in dry ones (under
600 mm), 250 in cold ones.

The first time the stands are laid out (a new game, or a save from before
#311), the woods already on the map come **uneven-aged**: each stand's age
from a hash of its index, 1 to 90 years (conifers) or 1 to 140
(broadleaf), with the timber the curve gives at that age. After that, a
new stand is land newly left to nature: it **regrows from bare ground**,
age 0, no timber, no canopy.

## Growth

Every 30 days (`GrowthIntervalDays`) the stands are brought in line with
the plan and the soil, then every stand ages by the days since and puts on
the timber its curve gives over them: volume = most x site x S(age / top),
S(x) = 3x² - 2x³ up to 1 (only + and x, so the same bits on every
machine). A stand partly felled puts on the same amount, so it grows back
only by its own age; none grows past the most its site holds.

## Forestry

The forestry industry (core.economy's goods.lua) needs the `forest`
resource and now stands on **agricultural** premises: a yard on a rural
plot. It opens where the managed stands of rotation age within 2.5 km of
its yard (`ForestStands.Reach`: the yard's disc and `ReachMetres`) hold at
least 1,000 t of logs (`MinimumMatureTonnes`; 0.7 t of logs a cubic metre
of standing timber, `TonnesPerCubicMetre`). The economy asks the map's
natural resources (`ForestResources`, in front of the deposits'
`ExtractionSites`, hooked up by `FirmSitesHookupSystem`) as for any
extraction site (docs/ECONOMY.md "Natural resources"): a day's logs come
out of the mature stands in reach, at the full rate while they hold a year
of output, slowing over the last year of them.

It fells the oldest mature stands first (ties by index). A stand felled to
the last tree is **replanted** at once, same kind, age 0; one only begun
keeps the rest for another day. Reserves are never felled. So a firm
working its woods harder than they grow runs short, and its output falls,
until the replanted stands come of age again: a rotation.

A forestry firm on a farm works the woods, not the fields: the farm's
fields lie fallow (`FarmingSystem.RoleAt`) and their yield does not scale
its output (`EconomyWorld`). The weather holds it up like other outdoor
work (#339). Under the unlimited-resources cheat it opens anywhere and
fells nothing, as before.

Logs go on to sawmills (lumber) as any other good.

## Tree cover

The tree cover layer (`tree-cover`, [LAYERS.md](LAYERS.md) "Tree cover and
green space") takes each stand's canopy on natural and protected land
(`ForestStands.CanopyOf`): 0.5 for managed woods and heath, 0.6 for
reserves (the land cover's old defaults), times the share of its canopy
closing age it has reached, times the share of the timber its age would
hold that is still standing. It is rebuilt every time the stands grow, so
felled woods thin the cover and the heat island, land value and wellbeing
follow within a month.

## Saving

`forestry.stands` (version 1, Order 417, after the farm fields): whether
there are stands, then the format, the grid's origin and size, the last
day trees grew, whether they were laid out, the tonnes felled and stands
replanted all game, then every stand by index: use, kind, age, standing
timber, site factor. A save without it lays the woods out afresh,
uneven-aged. On a growth day the layout catches up before the trees grow,
so a loaded game grows as the saved one would.

## Not yet

- Placed tree props do not age or grow; only the stands do. Stands are
  not drawn: the woods look the same felled or grown (no 3D forest yet;
  seasonal looks #387 do not see them).
- Abandoned farmland that stays farmland in the plan does not regrow:
  only land the plan gives back to nature does.
- One kind of tree per stand; no eucalyptus or cork rotations, thinning,
  coppice, wildfire, pests or storms.
- Forestry yards are only on agricultural premises (natural zones grow no
  buildings).
- No inspect panel, overlay or console command for stands yet
  (`ForestStands.Totals` gives hectares, timber and the mature part).
- Fisheries now fish the map's water: [FISHING.md](FISHING.md) (#218).
