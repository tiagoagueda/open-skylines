# Fish stocks and fishing fleets (#218)

The map's water holds fish. Fishing fleets work from premises at the
water's edge (or by a port), their trawlers go out to the grounds in the
morning and come back with the catch, and a stock fished harder than it
grows runs down. The catch goes into the economy as the `fish` good, and
fish processing plants turn it into food.

Code: `Core/Fishing/FishingGrounds.cs` (`FishingGrounds`,
`FishingResources`, `IFishingHarbours`) and `Core/Fishing/FishingTrips.cs`
(`FishingTrips`), Unity-free and tested in .NET by `FishingTests`;
`Simulation/Zoning/FishingSystem.cs` (`FishingSession`, `FishingSystem`, the
`fishing.grounds` save section); `Presentation/Transport/FishingFleetView.cs`
(the trawlers, along the waterway network's routes from
`Core/Shipping/Waterways.cs`); `WeatherEffects.SeaWorkPermille` (gales).

## Grounds

The map is cut into 128 m cells (`FishingGrounds.CellMetres`, 1.6 ha). The
water is sampled at the centres of each cell's four quarters (depth of the
effective water, so play-time reservoirs count; whether it is the tidal sea;
whether it lies in a nature reserve). A cell with at least one quarter under
0.5 m or more of water is a **ground**:

| Kind | Where | Most fish a km² of water | Growth (r, a year) |
| --- | --- | --- | --- |
| Coastal | The sea under 50 m deep (the shelf) | 40 t | 0.4 |
| Offshore | The sea deeper than 50 m | 25 t | 0.4 |
| Inland | Rivers, lakes and reservoirs (water with its own level) | 8 t | 0.5 |

A cell is of the sea when at least half its wet quarters are. Its capacity
(the most fish it holds) is the kind's figure times its area times the share
of its quarters that are wet. Water in a nature reserve (the protected-areas
layer's `Nature` bit, or protected land in the plan) is a **marine reserve**:
its fish grow but are never caught.

The first time the grounds are laid out (a new game, or a save from
before #218) the map's waters come stocked at 70 % of what they hold
(`StartShare`: fished, but healthy). After that, new water (a reservoir
filling, a basin dug out) starts at 10 % (`NewWaterShare`) and fills by
growth; water that goes takes its fish with it, and less water holds fewer.

## Growth

Every 7 days (`GrowthIntervalDays`) each stock grows by the logistic curve
over the days since: B + r B (1 - B / K) t, up to its capacity K. A stock
grows back fastest at half its capacity, where it gives at most r K / 4 a
year (the maximum sustainable yield). Only + and x, so the same bits on
every machine.

The grounds follow the map's water when it changes (play water, terraforming,
the protected areas or the plan): on the first tick, after a load, and
otherwise on the next growth day, because laying them out samples the whole
map.

## Fishing fleets

The fishing fleet (core.economy's goods.lua, `fishery`, resource `fish`)
stands on industrial premises and needs somewhere to land its catch
(`FishingGrounds.TryLanding`):

- a port's berth within 2 km of its premises (`HarbourMetres`), when the
  ports and piers (#213) are hooked up through `IFishingHarbours`
  (`FishingSession.Harbours`); a fish market by the port;
- otherwise water at least 3 m deep (`DraughtMetres`, a trawler's draught)
  within 300 m of its premises' edge (`LandingMetres`; the premises a disc of
  their floor area): its own quay on the shore or a river bank.

It opens only where the grounds within 15 km of that landing place
(`ReachMetres`, about an hour's steaming each way) hold at least 50 t it may
catch (`MinimumCatchableTonnes`). The economy asks the map's natural
resources (`FishingResources`, in front of the forests' and the deposits',
hooked up by `FirmSitesHookupSystem`) as for any extraction site
(docs/ECONOMY.md "Natural resources"): the day's catch comes out of the
grounds in reach, at the full rate while they hold a year of it, slowing over
the last year of it.

A ground is fished only down to a fifth of what it holds (`ClosedShare`):
below that it is closed and left to recover, like a stock under its limit
reference point. The fleets fish the grounds with the most to catch first
(ties by index), so they spread over the water. A fleet landing more than its
grounds grow fishes them down to the closed share, and its catch falls to
what grows back; a few small fleets can fish a coast for ever.

Gales keep the boats in (`WeatherEffects.SeaWorkPermille`, set on the
economy each hour as `WeatherSeaWorkPermille`): a mean wind of 17.2 m/s
(force 8) stops all work at sea, 13.9 m/s (force 7) more than half (400
thousandths), 10.8 m/s (force 6) some (800); a thunderstorm keeps 700
thousandths in, thick fog (visibility under 200 m) 300. The fleet keeps
early hours (04:00 to 16:00, Monday to Saturday), so its workers' shifts
start before dawn. Under the unlimited-resources cheat a fleet opens on any
industrial premises and catches without taking fish from the grounds, as
before.

Fish goes on to **fish processing plants** (`fish_processing`: 0.2 t of fish,
gas, paper for packing and business services a worker a day make 0.3 t of
food: frozen, filleted and canned, with oil, brine and tins), and is traded
like any other good.

## Boats

A fleet has a trawler (core.europe-vehicles' `fishing-trawler`, 22 m, a crew
of six) for every six workers (`FishingTrips.BoatsFor`). On a day it opens,
each boat sails from the landing place at the fleet's opening time, ten
minutes after the one before (`StaggerMinutes`), steams to its ground at
18 km/h (`CruiseKmh`) along its course, trawls round a 150 m circle at
6 km/h (`TrawlKmh`), heads back to the ground's end of the course and steams
home along it to be in by closing time, ten minutes apart again. The b-th
boat fishes the b-th fullest ground in reach (`FishingGrounds.TryFishingSpot`).
When the ground is too far to get there and back in the day, it turns for
home half way through. On days off, when an outage shuts the fleet and in
gales (`FishingTrips.BoatsAtSea`: the share of the boats the sea weather
allows) they stay moored side by side at the landing place.

The **course** (`FishingTrips.Course`) is the waterway network's route
(#214, `WaterwayNetwork.FindRoute`, Core/Shipping) for the `fishing-trawler`
boat type (3.2 m draught, 9 m air draught): through water deep enough, under
bridges high enough or through movable ones that open for it, joined to the
network within 1 km of the landing place and of the ground
(`NetworkReachMetres`), with a straight leg at each end. So boats go round
headlands and up the channels a port dredged. With no network, or no route,
the course is a straight line. The steaming time is the course's length at
18 km/h, so a ground behind a headland takes longer to reach.

The landing place is a port's berth when the ports (#213) have one within
2 km of the fleet's premises (`PortSession` sets `FishingSession.Harbours`),
else the fleet's own shore.

The trips are worked out from the fleet, the day, the grounds and the
network (`FishingTrips.Plan`, `FishingTrips.At`), on calendar time, so
nothing about them is saved and a loaded game shows the same boats in the
same places. They are not `BoatTraffic` agents: those move on movement
seconds and are saved with the shipping, while a fishing day runs on the
calendar (at fast speeds a whole day passes in minutes), so a boat drawn
from its trip is where its day says it is at any game speed. Fishing boats
therefore do not take part in the boat traffic's gates (a movable bridge
does not wait for them; their route only counts on it opening) or in its
counts. `FishingFleetView` draws the trawlers on the water (the sea at the
tide's height now), up to 12 a fleet, and works each fleet's day out once a
game day, or again when the weather, the fleets or the network change.

## Saving

`fishing.grounds` (version 1, Order 418, after the farm fields and the
forests): whether there are grounds, then the format, the grid's origin and
size, the last day stocks grew, whether they were laid out, the fish landed
all game, then every ground by index: kind, reserve, water share, depth,
capacity, stock. A save without it lays the grounds out afresh on the first
tick, stocked at 70 %.

## Not yet

- Fishing boats are drawn from their trips, not run as `BoatTraffic`
  agents: they do not queue at movable bridges, meet other boats or show in
  the boat counts. A fishing ground that no route reaches is still fished
  (the course falls back to a straight line); the economy does not yet ask
  the network whether the grounds can be reached.
- One stock a ground, no species, seasons, spawning grounds, migration,
  spillover from reserves, by-catch, quotas set by politics, aquaculture,
  shellfish or anglers.
- The fishing grounds beyond the map's edge are not modelled: fleets fish
  only the water on the map.
- Pollution in the water (sewage outfalls, #108) does not harm the fish yet.
- No overlay, inspect panel or console command for the grounds yet
  (`FishingGrounds.Totals` gives km², capacity and stock).
- Households do not buy fresh fish at the fishmonger: fish reaches them as
  food through the processing plants.
